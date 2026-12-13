import { chromium, expect } from '@playwright/test';

// Called only by verification/cutover.py with a fresh Chromium data directory.
const [phase, port, directory, textId] = process.argv.slice(2);
if (!/^\d+$/.test(port) || !/^\d+$/.test(textId) || !directory) throw new Error('Missing fixture arguments');
const baseURL = 'http://localhost:' + port;
const context = await chromium.launchPersistentContext(directory, { baseURL });
try {
  const page = await context.newPage();
  if (phase === 'queue') {
    await page.goto('/texts/' + textId);
    await page.getByLabel('Password', { exact: true }).fill('synthetic-learner-password');
    await page.getByRole('button', { name: 'Log In', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Account', exact: true })).toBeVisible();
    await page.goto('/texts/' + textId);
    await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller?.scriptURL)).toContain('/sw.js');
    await page.locator('.clickable-word').filter({ hasText: /^gato$/ }).first().click();
    const translation = page.getByRole('textbox', { name: 'Translation', exact: true });
    await expect(translation).toHaveValue('cat');
    await context.setOffline(true);
    await translation.fill('pending legacy edit');
    await page.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page.getByRole('status').filter({ hasText: /^gato: Queued offline\.$/ })).toBeAttached();
  } else if (phase === 'return') {
    const writes = [];
    context.on('request', request => {
      if (request.method() !== 'GET' && request.url().includes('/api/')) writes.push(request.method());
    });
    await page.goto('/');
    await expect(page.getByText('This browser contains unsynced work', { exact: false })).toBeVisible({ timeout: 20_000 });
    expect(await page.evaluate(async () => ({
      worker: !!navigator.serviceWorker.controller,
      registrations: (await navigator.serviceWorker.getRegistrations()).length,
      cached: await caches.has('lr-text-content')
    }))).toEqual({ worker: false, registrations: 0, cached: false });
    expect(writes).toEqual([]);
  } else throw new Error('Unexpected cutover phase');
  const records = await page.evaluate(async () => {
    const db = await new Promise((resolve, reject) => {
      const open = indexedDB.open('lingua-read-offline', 1);
      open.onsuccess = () => resolve(open.result);
      open.onerror = () => reject(open.error);
    });
    return new Promise((resolve, reject) => {
      const read = db.transaction('pending-ops').objectStore('pending-ops').getAll();
      read.onsuccess = () => { db.close(); resolve(read.result); };
      read.onerror = () => reject(read.error);
    });
  });
  expect(records).toContainEqual(expect.objectContaining({
    type: 'wordStatusUpdate', payload: expect.objectContaining({ translation: 'pending legacy edit' })
  }));
} finally {
  await context.close();
}
