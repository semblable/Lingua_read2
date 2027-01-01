import { assertHostOperationsDenied, studyWorkflow } from './study';
import { expect, test } from '@playwright/test';

const password = 'synthetic-profile-password';
const protocol = { 'X-LinguaRead-Protocol': '1' };

test('two profiles study independently and a stale tab cannot act after switching', async ({ page, context }) => {
  const title = 'The same book';
  const create = async (name: string, locked: boolean) => {
    await page.getByRole('button', { name: 'Create profile' }).click();
    await page.getByLabel('Profile name').fill(name);
    if (locked) await page.getByLabel(/New password/).fill(password);
    await page.getByRole('button', { name: 'Create profile' }).click();
    await expect(page.getByRole('button', { name, exact: true })).toBeVisible();
    const response = await context.request.get('/api/auth/status', { headers: protocol });
    const status = await response.json();
    expect(status.displayName).toEqual(name);
    return { ...protocol, 'X-LinguaRead-Context': status.sessionContext };
  };
  const { study, illustratedBook } = studyWorkflow(page, title);
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
  expect((await context.request.get('/api/books', { headers: protocol })).status()).toBe(401);
  const a = await create('Reader A', true);
  await assertHostOperationsDenied(page, a);
  expect((await context.request.get('/api/accounts/learners', { headers: a })).status()).toBe(403);
  expect((await context.request.put('/api/usersettings', {
    headers: { ...a, 'X-Requested-With': 'XMLHttpRequest' }, data: { textSize: 26 }
  })).ok()).toBe(true);
  await page.goto('/settings');
  const language = page.getByLabel('Default study language');
  const [spanish] = await language.selectOption({ label: 'Spanish' });
  await expect(page.getByLabel(/Reader text size/)).toHaveCount(0);
  await expect.poll(async () => (await (await context.request.get('/api/usersettings', { headers: a })).json()).defaultLanguageId)
    .toBe(Number(spanish));
  expect((await (await context.request.get('/api/usersettings', { headers: a })).json()).textSize).toBe(26);
  const word = await study('first definition');
  const phrases = word.replace(/\/words\//i, '/srs/phrases/');
  const sentence = await context.request.get(phrases, { headers: a });
  expect(await sentence.json()).toEqual(expect.arrayContaining([
    expect.objectContaining({ sentence: expect.stringContaining('El gato mira la luna') })
  ]));
  const media = await illustratedBook();
  const head = await context.request.head(media, { headers: a });
  expect(head.status()).toBe(200);
  expect((await context.request.post('/api/Internal/upload/session', { headers: a })).status()).toBe(404);
  expect(head.headers()['cache-control']).toContain('no-store');
  const etag = head.headers().etag;
  expect(etag).toBeTruthy();
  const partial = await context.request.get(media, { headers: { ...a, Range: 'bytes=0-8' } });
  expect(partial.status()).toBe(206);
  expect(await partial.body()).toHaveLength(9);
  expect((await context.request.get(media, { headers: { ...a, 'If-None-Match': etag } })).status()).toBe(304);
  expect((await context.request.get(media, { headers: protocol })).status()).toBe(409);
  const stale = await context.newPage();
  await stale.goto('/library');
  await expect(stale.getByText(title).first()).toBeVisible();
  await page.getByRole('button', { name: 'Reader A' }).click();
  await page.getByText('Lock and sign out').click();
  await expect(stale.getByText('Study session closed')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
  const b = await create('Reader B', false);
  expect((await context.request.get(word, { headers: a })).status()).toBe(409);
  expect((await context.request.get(word, { headers: b })).status()).toBe(404);
  for (const denied of [
    await context.request.head(media, { headers: b }),
    await context.request.get(media, { headers: { ...b, Range: 'bytes=0-8' } }),
    await context.request.get(media, { headers: { ...b, 'If-None-Match': etag } })
  ]) {
    expect(denied.status()).toBe(404);
    expect(denied.headers().etag).toBeUndefined();
    expect(denied.headers()['content-range']).toBeUndefined();
  }
  expect((await context.request.post('/api/books/upload', {
    headers: { ...a, 'X-Requested-With': 'XMLHttpRequest' }, data: 'stale'
  })).status()).toBe(403);
  expect((await context.request.put('/api/usersettings', {
    headers: { ...a, 'X-Requested-With': 'XMLHttpRequest' }, data: { textSize: 33 }
  })).status()).toBe(409);
  expect(await (await context.request.get('/api/books', { headers: b })).json()).toEqual([]);
  expect(await (await context.request.get(phrases, { headers: b })).json()).toEqual([]);
  expect((await (await context.request.get('/api/usersettings', { headers: b })).json()).textSize).not.toBe(26);
  expect(await study('second definition')).not.toBe(word);
  expect(await illustratedBook()).not.toBe(media);
  await page.getByRole('button', { name: 'Reader B' }).click();
  await page.getByText('Lock and sign out').click();
  await page.getByRole('button', { name: /Reader A/ }).click();
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Unlock profile' }).click();
  await expect(page.getByRole('button', { name: 'Reader A', exact: true })).toBeVisible();
  const status = await (await context.request.get('/api/auth/status', { headers: protocol })).json();
  const own = await context.request.get(word, { headers: { ...protocol, 'X-LinguaRead-Context': status.sessionContext } });
  expect((await own.json()).translation).toBe('first definition');
  await page.goto('/settings');
  await expect(language).toHaveValue(spanish);
  await context.setOffline(true);
  await expect(page.getByRole('heading', { name: 'Unable to verify session' })).toBeVisible();
  await expect(language).toBeHidden();
  await context.setOffline(false);
  await expect(language).toHaveValue(spanish);

  const folderResponse = await context.request.post('/api/folders', {
    headers: { ...protocol, 'X-LinguaRead-Context': status.sessionContext, 'X-Requested-With': 'XMLHttpRequest' },
    data: { name: 'Private folder A' },
  });
  expect(folderResponse.ok()).toBe(true);
  const { folderId } = await folderResponse.json();
  await page.goto(`/library/${folderId}`);
  await page.getByRole('button', { name: 'Edit Folder' }).click();
  const dialog = page.getByRole('dialog');
  const draft = page.locator('.modal input[type=text]');
  await expect(draft).toHaveValue('Private folder A');
  await draft.fill('Private draft A');

  let unavailable = true;
  await page.route('**/api/auth/status', route => unavailable ? route.fulfill({ status: 503 }) : route.continue());
  await context.setOffline(true);
  await expect(page.getByRole('heading', { name: 'Unable to verify session' })).toBeVisible();
  await expect(dialog).toBeHidden();
  await expect(draft).toBeHidden();
  await draft.evaluate((input: HTMLInputElement) => input.focus());
  await expect(draft).not.toBeFocused();
  const retry = page.getByRole('button', { name: 'Retry' });
  await retry.focus();
  await expect(retry).toBeFocused();

  const onlineCheck = page.waitForResponse(response => response.url().endsWith('/api/auth/status') && response.status() === 503);
  await context.setOffline(false);
  await onlineCheck;
  unavailable = false;
  await retry.press('Enter');
  await expect(dialog).toBeVisible();
  await expect(draft).toHaveValue('Private draft A');

  await page.unroute('**/api/auth/status');

  // Simulate a background return while a status request waits on the server.
  let releaseStatus!: () => void;
  const statusPaused = new Promise<void>(resolve => { releaseStatus = resolve; });
  let markIntercepted!: () => void;
  const statusIntercepted = new Promise<void>(resolve => { markIntercepted = resolve; });
  let held = false;
  const holdHandler = async (route: import('@playwright/test').Route) => {
    if (!held) {
      held = true;
      markIntercepted();
      await statusPaused;
    }
    await route.continue();
  };
  await page.route('**/api/auth/status', holdHandler);
  await page.evaluate(() => window.dispatchEvent(new PageTransitionEvent('pagehide', { persisted: true })));
  await expect(dialog).toBeHidden();
  const resumedStatus = page.waitForResponse(r => r.url().endsWith('/api/auth/status') && r.status() === 200);
  await page.evaluate(() => window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true })));
  await statusIntercepted;
  await expect(dialog).toBeHidden();
  releaseStatus();
  await resumedStatus;
  await page.unroute('**/api/auth/status', holdHandler);
  await expect(draft).toHaveValue('Private draft A');
  await expect(dialog).toBeVisible();

  await page.route('**/api/auth/status', route => route.fulfill({
    json: { accountMode: 'shared-local', isAuthenticated: false },
  }));
  await page.evaluate(() => window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true })));
  await expect(page.getByRole('heading', { name: 'Study session closed' })).toBeVisible();
  await expect(draft).toHaveCount(0);
});

test('a returning legacy browser retires its worker and preserves pending edits for recovery', async ({ page, context, browser, baseURL }) => {
  // Start without the new app so the browser can hold the production legacy worker
  // and a v1 queue record with no owner before first contact with shared-local.
  await page.route('**/legacy-browser-fixture', route => route.fulfill({ contentType: 'text/html', body: '<title>Legacy browser fixture</title>' }));
  await page.goto('/legacy-browser-fixture');
  const pendingEdit = {
    id: 21, type: 'srsReview', enqueuedAt: Date.parse('2026-01-01T10:00:00Z'),
    payload: { cardId: 421, grade: 1, clientEventId: 'legacy-review-event' },
  };
  const privateReaderText = { content: 'Cached private legacy text' };
  await page.evaluate(async ({ pendingEdit, privateReaderText }) => {
    localStorage.setItem('linguaReadAccountMode', 'legacy-owner');
    localStorage.setItem('linguaReadLastAuthUserId', 'legacy-owner');
    localStorage.setItem('linguaReadOfflineAccount', JSON.stringify({ id: 'legacy-owner', localMode: true }));
    localStorage.setItem('linguaReadBookmarks', '{"421":[2]}');
    localStorage.setItem('audioPos:pending:legacy-owner:421', '{"position":2,"clientUpdatedAt":"2026-01-01T10:00:00Z"}');
    await new Promise<void>((resolve, reject) => {
      const request = indexedDB.open('lingua-read-offline', 1);
      request.onupgradeneeded = () => request.result.createObjectStore('pending-ops', { keyPath: 'id', autoIncrement: true });
      request.onerror = () => reject(request.error);
      request.onsuccess = () => {
        const tx = request.result.transaction('pending-ops', 'readwrite');
        tx.oncomplete = () => { request.result.close(); resolve(); };
        tx.onabort = () => { request.result.close(); reject(tx.error); };
        tx.objectStore('pending-ops').add(pendingEdit);
      };
    });
    await new Promise<void>((resolve, reject) => {
      const request = indexedDB.open('lingua-read-downloads', 1);
      request.onupgradeneeded = () => {
        const store = request.result.createObjectStore('audio-lessons', { keyPath: ['owner', 'textId'] });
        store.createIndex('owner', 'owner');
      };
      request.onerror = () => reject(request.error);
      request.onsuccess = () => {
        const tx = request.result.transaction('audio-lessons', 'readwrite');
        tx.oncomplete = () => { request.result.close(); resolve(); };
        tx.onabort = () => { request.result.close(); reject(tx.error); };
        tx.objectStore('audio-lessons').add({ owner: 'legacy-owner', textId: 421, audio: new Blob(['legacy audio']) });
      };
    });
    await navigator.serviceWorker.register('/lingua-read-sw.js');
    await navigator.serviceWorker.ready;
    await (await caches.open('lr-text-content')).put('/api/texts/90001', new Response(JSON.stringify(privateReaderText)));
    await caches.open('lr-thai-dict-v1');
  }, { pendingEdit, privateReaderText });
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller?.scriptURL)).toContain('/lingua-read-sw.js');
  await context.setOffline(true);
  expect(await page.evaluate(async () => (await fetch('/api/texts/90001')).json())).toEqual(privateReaderText);
  await context.setOffline(false);

  const replayRequests: string[] = [];
  page.on('request', request => {
    if (new URL(request.url()).pathname === '/api/srs/review') replayRequests.push(request.method());
  });
  const assertBlocked = async () => {
    await expect(page.getByRole('heading', { name: 'Unable to open LinguaRead' })).toBeVisible();
    await expect(page.getByText('This browser contains unsynced work from legacy study.', { exact: false })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Choose a profile' })).toHaveCount(0);
    expect(await page.evaluate(async () => ({
      controlled: !!navigator.serviceWorker.controller,
      registrations: (await navigator.serviceWorker.getRegistrations()).length,
      privateCache: await caches.has('lr-text-content'),
      publicCache: await caches.has('lr-thai-dict-v1'),
      legacyOfflineAccount: localStorage.getItem('linguaReadOfflineAccount'),
      mode: localStorage.getItem('linguaReadAccountMode'),
    }))).toEqual({ controlled: false, registrations: 0, privateCache: false, publicCache: true,
      legacyOfflineAccount: null, mode: 'shared-local' });
  };
  await page.goto('/');
  await assertBlocked();
  await page.getByRole('button', { name: 'Retry' }).click();
  await assertBlocked();

  const cleanBrowser = await browser.newContext({ baseURL });
  try {
    const clean = await cleanBrowser.newPage();
    await clean.goto('/');
    await clean.getByRole('button', { name: 'Create profile' }).click();
    await clean.getByLabel('Profile name').fill('Reader after legacy conversion');
    await clean.getByRole('button', { name: 'Create profile' }).click();
    await expect(clean.getByRole('button', { name: 'Reader after legacy conversion', exact: true })).toBeVisible();
    const status = await (await cleanBrowser.request.get('/api/auth/status', { headers: protocol })).json();
    const headers = { ...protocol, 'X-LinguaRead-Context': status.sessionContext };
    expect(await (await cleanBrowser.request.get('/api/books', { headers })).json()).toEqual([]);
    await clean.getByRole('button', { name: 'Reader after legacy conversion', exact: true }).click();
    await clean.getByText('Lock and sign out').click();
    await expect(clean.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
  } finally {
    await cleanBrowser.close();
  }

  const readStore = (dbName: string, storeName: string) => page.evaluate(({ dbName, storeName }) => new Promise<unknown[]>((resolve, reject) => {
    const request = indexedDB.open(dbName, 1);
    request.onerror = () => reject(request.error);
    request.onsuccess = () => {
      const db = request.result;
      const tx = db.transaction(storeName, 'readonly');
      const records = tx.objectStore(storeName).getAll();
      tx.oncomplete = () => { db.close(); resolve(records.result); };
      tx.onabort = () => { db.close(); reject(tx.error); };
    };
  }), { dbName, storeName });
  expect(await readStore('lingua-read-offline', 'pending-ops')).toEqual([pendingEdit]);
  expect(await readStore('lingua-read-downloads', 'audio-lessons')).toEqual([]);
  expect(await readStore('lingua-read-legacy-recovery', 'snapshots')).toEqual([{
    queue: [pendingEdit], bookmarks: '{"421":[2]}', bookmarkAnchors: null,
    positions: [['audioPos:pending:legacy-owner:421', '{"position":2,"clientUpdatedAt":"2026-01-01T10:00:00Z"}']],
  }]);
  expect(replayRequests).toEqual([]);
});
