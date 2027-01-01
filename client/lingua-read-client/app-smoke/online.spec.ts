import { expect, test, type Page } from '@playwright/test';
import { setTimeout as delay } from 'node:timers/promises';
import { createHash } from 'node:crypto';
import { assertHostOperationsDenied, studyWorkflow } from './study';

const password = 'synthetic-only-credential';
const protocol = { 'X-LinguaRead-Protocol': '1' };
const operator = 'operator@example.test';
const alice = 'reader-a@example.test';
const bob = 'reader-b@example.test';

async function status(page: Page) {
  const response = await page.request.get('/api/auth/status', { headers: protocol });
  expect(response.status()).toBe(200);
  expect(response.headers()['cache-control']).toContain('no-store');
  expect(response.headers()['referrer-policy']).toBe('no-referrer');
  return response.json();
}

async function mail(address: string, subject: string) {
  type Envelope = { ID: string; Subject: string; To: { Address: string }[] };
  let message: Envelope | undefined;
  await expect.poll(async () => {
    const { messages } = await (await fetch('http://mail:8025/api/v1/messages')).json() as { messages: Envelope[] };
    message = messages.find(m => m.Subject === subject && m.To.length === 1 && m.To[0].Address === address);
    return !!message;
  }, { message: 'Expected SMTP delivery for ' + subject }).toBe(true);
  const { Text } = await (await fetch('http://mail:8025/api/v1/message/' + message!.ID)).json() as { Text: string };
  return Text;
}

async function openProof(page: Page, address: string, subject: string, purpose: string) {
  const text = await mail(address, subject);
  const link = text.match(/https:\/\/web:8443\/#account=[\w-]+&token=[\w-]+/)?.[0];
  if (!link || !link.includes('account=' + purpose + '&')) throw new Error('Missing canonical proof link');
  // Open in a fresh document, as from a mail client. No proof in query or server logs.
  await page.goto('about:blank');
  await page.goto(link);
  await expect(page.getByText(address, { exact: true })).toBeVisible();
  expect(new URL(page.url()).hash.length).toBe(0);
}

test('trusted HTTPS, STARTTLS enrollment, two private libraries, reset, suspension and verified email change', async ({ browser, page, baseURL }) => {
  // All browser contexts share one nginx address. Respect the real 5/minute,
  // burst-five auth limit, including on fast CI machines.
  let calls = 1; // The rejected local profile selection also uses this zone.
  let first = 0;
  async function submit(tab: Page, name: string) {
    if (!first) first = Date.now();
    const availableAt = first + Math.max(0, ++calls - 6) * 12_500;
    if (availableAt > Date.now()) await delay(availableAt - Date.now());
    const response = tab.waitForResponse(r => r.url().includes('/api/auth/') && r.request().method() === 'POST'
      && !r.url().endsWith('/preview'));
    await tab.getByRole('button', { name, exact: true }).click();
    const result = await response;
    expect(result.ok(), name + ' returned HTTP ' + result.status()).toBe(true);
  }
  async function verify(tab: Page, address: string) {
    await openProof(tab, address, 'Confirm your LinguaRead email address', 'verify');
    await tab.getByLabel(/New password/).fill(password);
    await submit(tab, 'Verify and set password');
    await expect(tab.getByRole('status')).toContainText('updated');
    expect((await status(tab)).isAuthenticated).toBe(false);
  }
  async function login(tab: Page, address: string, credential = password) {
    await tab.goto('/');
    await tab.getByLabel('Email', { exact: true }).fill(address);
    await tab.getByLabel('Password', { exact: true }).fill(credential);
    await submit(tab, 'Sign in');
    await expect(tab.getByRole('button', { name: address, exact: true })).toBeVisible();
    const account = await status(tab);
    expect(account.email).toBe(address);
    const session = (await tab.context().cookies()).find(c => c.name === '__Host-LinguaRead.Session');
    // Chromium may compensate for small differences between server and browser clocks.
    expect(session?.expires).toBeGreaterThan(Date.now() / 1000 + 89 * 86400);
    expect(session?.expires).toBeLessThan(Date.now() / 1000 + 91 * 86400);
    return { ...protocol, 'X-LinguaRead-Context': account.sessionContext as string };
  }
  const initial = await status(page);
  expect(initial).toMatchObject({ accountMode: 'online', setupState: 'operator-enrollment', isAuthenticated: false });
  expect((await page.request.get('/api/auth/profiles', { headers: protocol })).status()).toBe(403);
  expect((await page.request.post('/api/auth/profiles/select', {
    headers: { ...protocol, 'X-Requested-With': 'XMLHttpRequest' }, data: {}
  })).status()).toBe(403);
  await page.goto(process.env.LINGUA_BOOTSTRAP!);
  await page.getByLabel('Email', { exact: true }).fill(operator);
  expect(new URL(page.url()).hash.length).toBe(0);
  await submit(page, 'Set up the operator account');
  await verify(page, operator);
  const op = await login(page, operator);
  if (process.env.VERIFY_CONVERTED_AUDIO) {
    const get = async (path: string) => {
      const response = await page.request.get(path, { headers: op });
      expect(response.status()).toBe(200);
      return response;
    };
    expect((await (await get('/api/usersettings')).json()).hasGoogleTranslateApiKey).toBe(true);
    expect(await (await get('/api/words/export')).text()).toContain('gato');
    expect((await (await get('/api/srs/stats')).json()).totalCards).toBeGreaterThan(0);
    const texts = await (await get('/api/texts')).json();
    const audio = texts.find((text: { isAudioLesson: boolean }) => text.isAudioLesson);
    const lesson = await (await get('/api/texts/' + audio.textId)).json();
    const raw = '/' + lesson.audioFilePath.replace(/^\/+/, '');
    expect((await page.request.get(raw, { headers: op })).status()).toBe(403);
    const query = new URLSearchParams({ protocol: '1', context: op['X-LinguaRead-Context'] });
    const bytes = await (await get('/api/media/audio-lessons/' + audio.textId + '?' + query)).body();
    expect(createHash('sha256').update(bytes).digest('hex')).toBe(process.env.VERIFY_CONVERTED_AUDIO);
  }
  await assertHostOperationsDenied(page, op);
  await page.goto('/settings');
  for (const name of ['Allow new invitations', 'Allow invitation redemption', 'Allow learner access']) {
    const toggle = page.getByLabel(name);
    await expect(toggle).not.toBeChecked();
    // Controlled switches update only after the new controls are read back.
    await toggle.click();
    await expect(toggle).toBeChecked();
    await expect(toggle).toBeEnabled();
  }

  async function enroll(address: string, definition: string) {
    await page.getByLabel('Learner email').fill(address);
    await page.getByRole('button', { name: 'Invite', exact: true }).click();
    await expect(page.getByText(address + ' (pending)', { exact: false })).toBeVisible();
    const reader = await browser.newContext({ baseURL });
    const tab = await reader.newPage();
    await openProof(tab, address, 'Your LinguaRead invitation', 'enroll');
    await submit(tab, 'Accept invitation');
    await verify(tab, address);
    const headers = await login(tab, address);
    expect((await tab.request.get('/api/accounts/learners', { headers })).status()).toBe(403);
    const workflow = studyWorkflow(tab, 'The same book');
    const word = await workflow.study(definition);
    const media = await workflow.illustratedBook();
    const review = await (await tab.request.get('/api/srs/last-review', { headers })).json();
    expect(review.srsReviewLogId).toBeTruthy();
    return { tab, headers, word, media, reviewId: review.srsReviewLogId };
  }
  const a = await enroll(alice, 'first definition');
  const b = await enroll(bob, 'second definition');
  for (const [reader, peer] of [[a, b], [b, a]]) {
    for (const { tab, headers } of [peer, { tab: page, headers: op }]) {
      expect((await tab.request.get(reader.word, { headers })).status()).toBe(404);
      const mediaResponse = await tab.request.get(reader.media, { headers: { ...headers, Range: 'bytes=0-8' } });
      expect(mediaResponse.status()).toBe(404);
      expect(mediaResponse.headers()['etag']).toBeUndefined();
      expect(mediaResponse.headers()['content-range']).toBeUndefined();
    }
  }
  expect((await page.request.post('/api/Internal/upload/session', { headers: op })).status()).toBe(404);

  const reset = await browser.newPage({ baseURL });
  await reset.goto('/');
  await reset.getByRole('button', { name: 'Forgot password?' }).click();
  await reset.getByLabel('Email', { exact: true }).fill(alice);
  await submit(reset, 'Send reset link');
  const unrelated = await b.tab.context().newPage();
  await openProof(unrelated, alice, 'Reset your LinguaRead password', 'reset-password');
  expect((await status(a.tab)).isAuthenticated).toBe(true);
  const replacement = 'replacement-synthetic-password';
  await unrelated.getByLabel(/New password/).fill(replacement);
  await submit(unrelated, 'Reset password');
  await expect(unrelated.getByRole('status')).toContainText('different account');
  await expect(b.tab.getByRole('button', { name: bob, exact: true })).toBeVisible();
  expect((await status(b.tab)).sessionContext).toBe(b.headers['X-LinguaRead-Context']);
  expect((await a.tab.request.get(a.word, { headers: a.headers })).status()).toBe(401);
  expect(await mail(alice, 'LinguaRead password changed')).toContain('reset');
  await unrelated.close();
  await reset.close();

  await page.reload();
  const row = page.locator('section > div, fieldset > div').filter({ hasText: bob }).filter({ hasText: 'Suspend' }).last();
  await row.getByRole('button', { name: 'Suspend' }).click();
  await expect(page.getByRole('button', { name: 'Reinstate' })).toBeVisible();
  expect((await b.tab.request.get(b.word, { headers: b.headers })).status()).toBe(401);
  await page.getByRole('button', { name: 'Reinstate' }).click();
  await expect(page.getByRole('button', { name: 'Suspend' })).toHaveCount(2);
  for (const [reader, address, credential, definition] of [
    [a, alice, replacement, 'first definition'], [b, bob, password, 'second definition']
  ] as const) {
    const headers = await login(reader.tab, address, credential);
    expect((await (await reader.tab.request.get(reader.word, { headers })).json()).translation).toBe(definition);
    expect((await (await reader.tab.request.get('/api/srs/last-review', { headers })).json()).srsReviewLogId).toBe(reader.reviewId);
    if (reader === a) {
      const nextAddress = 'new-reader-a@example.test';
      await reader.tab.goto('/settings');
      const form = reader.tab.locator('form').filter({ has: reader.tab.getByLabel('New email') });
      await form.getByLabel('Current password').fill(credential);
      await form.getByLabel('New email').fill(nextAddress);
      await submit(reader.tab, 'Verify new email');
      await expect(reader.tab.getByText('Check your new inbox for a verification link.')).toBeVisible();
      const proof = await browser.newPage({ baseURL });
      await openProof(proof, nextAddress, 'Confirm your new LinguaRead email address', 'verify-email');
      expect((await status(reader.tab)).email).toBe(address);
      await submit(proof, 'Confirm email change');
      await expect(proof.getByRole('status')).toContainText('updated');
      expect((await reader.tab.request.get(reader.word, { headers })).status()).toBe(401);
      expect(await mail(address, 'LinguaRead email address changed')).toContain('changed');
      const changed = await login(proof, nextAddress, credential);
      expect((await (await proof.request.get(reader.word, { headers: changed })).json()).translation).toBe(definition);
      expect((await status(page)).sessionContext).toBe(op['X-LinguaRead-Context']);
      await proof.close();
    }
    await reader.tab.context().close();
  }
});
