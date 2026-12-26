import { fileURLToPath } from 'node:url';
import { expect, test } from '@playwright/test';

const source = '/@fs/' + fileURLToPath(new URL('../src/utils/', import.meta.url)).replace(/\\/g, '/');
const fixture = '/account-offline-fixture';

test.beforeEach(async ({ context }) => {
  await context.route(`**${fixture}`, route => route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>Offline vault fixture</title>' }));
});

test('isolates offline study across an A–B–A profile switch and replays only for A', async ({ context, page }) => {
  const load = (name: string) => source + name;
  const modules = {
    session: load('accountSession.ts'), vault: load('offline/accountOffline.ts'), reads: load('offline/accountReads.ts'),
    queue: load('offline/syncQueue.ts'), client: load('api/client.ts'), images: load('offline/accountImages.ts'),
  };
  const account = (userId: string, sessionContext: string) => ({
    userId, sessionContext, installationId: 'offline-fixture', accountMode: 'shared-local' as const,
    isAuthenticated: true, capabilities: ['offline-study'],
  });
  const secret = 'synthetic offline passphrase';
  const imagePath = '/epub_assets/A/book/plaza.png';
  const mutation = { type: 'srsReview' as const, payload: { cardId: 7, grade: 4, clientEventId: 'fixture-event' } };
  await page.goto(fixture);
  await page.evaluate(async ({ modules, identity, secret, mutation, imagePath }) => {
    const [session, vault, reads, queue, images] = await Promise.all([
      import(modules.session), import(modules.vault), import(modules.reads), import(modules.queue), import(modules.images),
    ]);
    localStorage.setItem(session.modeKey, identity.accountMode);
    session.bindAccount(identity);
    await vault.openVerifiedOfflineVault(secret, true);
    await reads.rememberAccountStudy(vault.captureAccountOffline(), '/texts/7', { textId: 7, title: 'Private A text' });
    const scope = vault.captureAccountOffline();
    const signal = new AbortController().signal;
    await images.rememberAccountStudyImage(scope, imagePath, 'image/png', new Blob(['Synthetic private raster bytes']), signal);
    const invalid = imagePath + '?format=svg';
    await images.rememberAccountStudyImage(scope, invalid, 'image/svg+xml', new Blob(['<svg />']), signal);
    if (await images.readAccountStudyImage(scope, invalid)) throw new Error('Unsupported image type was saved');
    const oversized = imagePath + '?size=oversized';
    await images.rememberAccountStudyImage(scope, oversized, 'image/png', new Blob([new Uint8Array(2_000_001)]), signal);
    if (await images.readAccountStudyImage(scope, oversized)) throw new Error('Oversized image was saved');
    await queue.enqueue(mutation);
  }, { modules, identity: account('A', 'a-first'), secret, mutation, imagePath });

  const disconnected = await context.newPage();
  await disconnected.goto(fixture);
  await disconnected.evaluate(async ({ modules, secret }) => {
    const [vault, client, queue] = await Promise.all([import(modules.vault), import(modules.client), import(modules.queue)]);
    await vault.openDisconnectedStudy(secret);
    const text = await client.fetchApi('/texts/7');
    if (text.title !== 'Private A text' || (await queue.listPending()).length !== 1) throw new Error('Private study did not reopen');
    if ((await queue.drain({})).attempted !== 0) throw new Error('Disconnected queue replayed');
  }, { modules, secret });

  const second = await context.newPage();
  await second.goto(fixture);
  await second.evaluate(async ({ modules, identity, secret, imagePath }) => {
    const [session, vault, reads, queue, images] = await Promise.all([
      import(modules.session), import(modules.vault), import(modules.reads), import(modules.queue), import(modules.images),
    ]);
    session.announceChange();
    session.bindAccount(identity);
    await vault.openVerifiedOfflineVault(secret, true);
    if ((await reads.listAccountOfflineTexts()).length || (await queue.listPending()).length) throw new Error('Cross-account study');
    if (await images.readAccountStudyImage(vault.captureAccountOffline(), imagePath)) throw new Error('Cross-account image');
  }, { modules, identity: account('B', 'b'), secret, imagePath });
  await expect.poll(() => page.evaluate(async path => (await import(path)).accountOfflineOwner() ?? null, modules.vault)).toBeNull();
  await expect.poll(() => disconnected.evaluate(async path => (await import(path)).accountOfflineOwner() ?? null, modules.vault)).toBeNull();

  const returned = await context.newPage();
  await returned.goto(fixture);
  const newest = account('A', 'a-new');
  await returned.route('**/api/auth/status', route => route.fulfill({ json: newest }));
  const result = await returned.evaluate(async ({ modules, identity, secret, imagePath }) => {
    const [session, vault, reads, queue, images] = await Promise.all([
      import(modules.session), import(modules.vault), import(modules.reads), import(modules.queue), import(modules.images),
    ]);
    session.announceChange();
    session.bindAccount(identity);
    await vault.openVerifiedOfflineVault(secret, false);
    const texts = await reads.listAccountOfflineTexts();
    const replayed: unknown[] = [];
    const sync = await queue.drain({ srsReview: (op: unknown) => { replayed.push(op); } });
    const image = await images.readAccountStudyImage(vault.captureAccountOffline(), imagePath);
    return { texts, image: await image?.text(), replayed, sync, pending: await queue.pending() };
  }, { modules, identity: newest, secret, imagePath });
  expect(result).toMatchObject({ texts: [{ id: 7, title: 'Private A text' }], pending: 0,
    image: 'Synthetic private raster bytes', replayed: [mutation], sync: { succeeded: 1 } });
});

test('requires a device passphrase, locks idle study, and rejects expired offline access', async ({ context, page }) => {
  const sessionPath = source + 'accountSession.ts';
  const vaultPath = source + 'offline/accountOffline.ts';
  const secret = 'different synthetic passphrase';
  await page.goto(fixture);
  await page.evaluate(async ({ sessionPath, vaultPath, secret }) => {
    const session = await import(sessionPath);
    const vault = await import(vaultPath);
    localStorage.setItem(session.modeKey, 'online');
    session.bindAccount({ accountMode: 'online', isAuthenticated: true, userId: 'A', sessionContext: 'a',
      installationId: 'offline-fixture', capabilities: ['offline-study'] });
    await vault.openVerifiedOfflineVault(secret, true);
    vault.lockAccountOffline();
  }, { sessionPath, vaultPath, secret });
  const cold = await context.newPage();
  await cold.goto(fixture);
  const wrong = await cold.evaluate(async path => {
    const vault = await import(path);
    return vault.openDisconnectedStudy('incorrect passphrase').then(() => null, (error: Error) => error.message);
  }, vaultPath);
  expect(wrong).toContain('Incorrect offline passphrase');
  await cold.clock.install();
  await cold.evaluate(async ({ vaultPath, secret }) => (await import(vaultPath)).openDisconnectedStudy(secret), { vaultPath, secret });
  expect(await cold.evaluate(async path => (await import(path)).accountOfflineOwner(), vaultPath)).toBe('A');
  await cold.clock.fastForward(5 * 60 * 1000 + 1);
  expect(await cold.evaluate(async path => (await import(path)).accountOfflineOwner(), vaultPath)).toBeUndefined();
  await cold.clock.setSystemTime(new Date(Date.now() + 25 * 60 * 60 * 1000));
  expect(await cold.evaluate(async path => (await import(path)).hasOfflineAdmission(), vaultPath)).toBe(false);
});
