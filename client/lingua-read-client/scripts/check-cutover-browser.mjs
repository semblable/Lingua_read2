import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { chromium, expect } from '@playwright/test';

// Called only by verification/cutover.py with an isolated Chromium profile.
const [phase, port, directory, textId, edit] = process.argv.slice(2);
if (!/^\d+$/.test(port) || !/^\d+$/.test(textId) || !directory || !edit) {
  throw new Error('Missing fixture arguments');
}
const baseURL = 'http://localhost:' + port;
const readerPath = '/texts/' + textId;
const checkpointFile = path.join(directory, 'browser-checkpoint.json');
const context = await chromium.launchPersistentContext(path.join(directory, 'browser'), { baseURL });

async function readRecords(page, dbName, storeName) {
  return page.evaluate(async ({ dbName, storeName }) => {
    const db = await new Promise((resolve, reject) => {
      const open = indexedDB.open(dbName, 1);
      open.onupgradeneeded = () => open.transaction.abort();
      open.onerror = () => reject(open.error);
      open.onsuccess = () => resolve(open.result);
    });
    try {
      return await new Promise((resolve, reject) => {
        const read = db.transaction(storeName).objectStore(storeName).getAll();
        read.onsuccess = () => resolve(read.result);
        read.onerror = () => reject(read.error);
      });
    } finally {
      db.close();
    }
  }, { dbName, storeName });
}

const pendingQueue = page => readRecords(page, 'lingua-read-offline', 'pending-ops');
const recoveryCopies = page => readRecords(page, 'lingua-read-legacy-recovery', 'snapshots');

async function checkLegacyWorker(page, entryScript) {
  await expect.poll(() => page.evaluate(async entryScript => {
    const controller = navigator.serviceWorker.controller;
    const active = (await navigator.serviceWorker.getRegistration('/'))?.active;
    return {
      // The pinned previous release uses sw.js. Later rollback releases can
      // use the current name. In either case verify the controlling worker.
      controlling: !!controller && controller.scriptURL === active?.scriptURL &&
        [location.origin + '/sw.js', location.origin + '/lingua-read-sw.js'].includes(controller.scriptURL),
      active: active?.state,
      precached: !!await caches.match(entryScript, { ignoreSearch: true })
    };
  }, entryScript), { timeout: 20_000 })
    .toEqual({ controlling: true, active: 'activated', precached: true });
}

try {
  const page = await context.newPage();
  const password = page.getByLabel('Password', { exact: true });
  const login = page.getByRole('button', { name: 'Log In', exact: true });
  const account = page.getByRole('button', { name: 'Account', exact: true });
  const term = page.locator('.clickable-word').filter({ hasText: /^gato$/ }).first();
  const translation = page.getByRole('textbox', { name: 'Translation', exact: true });
  const entryScript = () => page.locator('script[type="module"][src]').getAttribute('src');
  const hasTextCache = () => page.evaluate(() => caches.has('lr-text-content'));
  const writes = [];
  const navigations = [];
  context.on('request', request => {
    if (request.method() !== 'GET' && request.url().startsWith(baseURL + '/api/')) writes.push(request);
  });
  page.on('request', request => {
    if (request.isNavigationRequest() && request.frame() === page.mainFrame()) {
      navigations.push(request.url());
    }
  });

  if (phase === 'queue') {
    await page.goto(readerPath);
    await password.fill('synthetic-learner-password');
    await login.click();
    await expect(account).toBeVisible();
    const entry = await entryScript();
    await checkLegacyWorker(page, entry);
    await page.goto(readerPath);
    await term.click();
    await expect(translation).toHaveValue('cat');
    await expect.poll(hasTextCache).toBe(true);
    await context.setOffline(true);
    await translation.fill(edit);
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page.getByRole('status').filter({ hasText: /^gato: Queued offline\.$/ })).toBeAttached();
    const queue = await pendingQueue(page);
    expect(queue).toEqual([expect.objectContaining({
      type: 'wordStatusUpdate', payload: expect.objectContaining({ translation: edit })
    })]);
    await writeFile(checkpointFile, JSON.stringify({ entry, queue }));
  } else {
    const { entry, queue } = JSON.parse(await readFile(checkpointFile, 'utf8'));
    const snapshot = { queue, positions: [], bookmarks: null, bookmarkAnchors: null };
    if (phase === 'return') {
      await page.goto('/');
      await expect(page.getByText('This browser contains unsynced work', { exact: false })).toBeVisible({ timeout: 20_000 });
      expect(await entryScript()).not.toBe(entry);
      expect(await page.evaluate(async () => ({
        worker: !!navigator.serviceWorker.controller,
        registrations: (await navigator.serviceWorker.getRegistrations()).length,
        cached: await caches.has('lr-text-content')
      }))).toEqual({ worker: false, registrations: 0, cached: false });
      expect(await pendingQueue(page)).toEqual(queue);
      expect(await recoveryCopies(page)).toEqual([snapshot]);
      expect(writes).toHaveLength(0);
      // The old controller can require one reload to release the document.
      expect(navigations.length).toBeLessThanOrEqual(2);
    } else if (phase === 'rollback') {
      await page.goto(readerPath);
      await expect(login).toBeVisible();
      expect(await entryScript()).toBe(entry);
      await checkLegacyWorker(page, entry);
      expect(await pendingQueue(page)).toEqual(queue);
      expect(await recoveryCopies(page)).toEqual([snapshot]);
      expect(writes).toHaveLength(0);

      const wordUrl = baseURL + '/api/words/' + queue[0].payload.wordId;
      await password.fill('synthetic-learner-password');
      const [replay] = await Promise.all([
        page.waitForResponse(response => response.url() === wordUrl && response.request().method() === 'PUT'),
        login.click()
      ]);
      await expect(account).toBeVisible();
      expect(replay.ok()).toBe(true);
      await expect.poll(() => pendingQueue(page)).toEqual([]);
      expect(navigations.length).toBeLessThanOrEqual(2);

      // Reopen the reader after replay to verify persisted state and a usable
      // worker-controlled reload. The separate recovery copy is still intact.
      await page.reload();
      await expect(account).toBeVisible();
      await checkLegacyWorker(page, entry);
      await term.click();
      await expect(translation).toHaveValue(edit);
      await expect.poll(hasTextCache).toBe(true);
      expect(await recoveryCopies(page)).toEqual([snapshot]);
      expect(writes.filter(request => request.url() === wordUrl)).toHaveLength(1);
      expect(navigations.length).toBeLessThanOrEqual(3);
    } else throw new Error('Unexpected cutover phase');
  }
} finally {
  await context.close();
}
