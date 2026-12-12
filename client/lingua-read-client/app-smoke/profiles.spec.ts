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
  const study = async (translation: string) => {
    await page.goto('/books/create');
    await page.getByLabel('Book Title', { exact: true }).fill(title);
    await page.getByLabel('Language', { exact: true }).selectOption({ label: 'Spanish' });
    const language = await page.getByLabel('Language', { exact: true }).inputValue();
    await page.getByRole('tab', { name: 'Upload File (.txt, .epub)' }).click();
    await page.getByLabel('Select Book File').setInputFiles({
      name: 'book.txt', mimeType: 'text/plain', buffer: Buffer.from('El gato mira la luna. Una amiga saluda.')
    });
    const uploaded = page.waitForResponse(r => r.url().endsWith('/api/books/upload'));
    await page.getByRole('button', { name: 'Create Book from File' }).click();
    expect((await uploaded).status()).toBe(201);
    await page.getByRole('button', { name: 'Start Reading' }).click();
    await page.locator('.clickable-word').filter({ hasText: /^gato$/ }).first().click();
    await page.getByRole('textbox', { name: 'Translation', exact: true }).fill(translation);
    const saved = page.waitForResponse(r => /\/api\/words\/\d+$/.test(r.url()) && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Learning (2)', exact: true }).click();
    const word = await saved;
    expect(word.status()).toBe(204);
    await page.goto('/srs');
    await page.getByRole('combobox', { name: 'Language', exact: true }).selectOption(language);
    await page.getByRole('button', { name: /Start Review/i }).click();
    const card = page.getByTestId('translation-review-card');
    await card.click();
    await expect(card).toContainText(translation);
    const reviewed = page.waitForResponse(r => new URL(r.url()).pathname === '/api/srs/review' && r.request().method() === 'POST');
    await page.getByRole('button', { name: /^Good/ }).click();
    expect((await reviewed).ok()).toBe(true);
    await page.goto('/terms');
    await page.locator('#languageSelect').selectOption(language);
    const file = page.waitForEvent('filechooser');
    await page.getByRole('button', { name: 'Import CSV' }).click();
    await (await file).setFiles({
      name: 'terms.csv', mimeType: 'text/csv',
      buffer: Buffer.from('Term,Translation,Status,Language\nsombrero,hat,5,Spanish\ncasa,house,0,Spanish')
    });
    await expect(page.getByRole('dialog')).toContainText('1 to add · 0 to update · 1 skipped');
    await page.getByRole('button', { name: 'Confirm import' }).click();
    await expect(page.getByText('1 added, 0 updated, 1 skipped.')).toBeVisible();
    return new URL(word.url()).pathname;
  };
  const illustratedBook = async () => {
    await page.goto('/books/create');
    await page.getByLabel('Book Title', { exact: true }).fill('La plaza');
    await page.getByLabel('Language', { exact: true }).selectOption({ label: 'Spanish' });
    await page.getByRole('tab', { name: 'Upload File (.txt, .epub)' }).click();
    await page.getByLabel('Select Book File').setInputFiles('app-smoke/plaza.epub');
    const uploaded = page.waitForResponse(r => r.url().endsWith('/api/books/upload'));
    await page.getByRole('button', { name: 'Create Book from File' }).click();
    expect((await uploaded).status()).toBe(201);
    const image = page.waitForResponse(r => new URL(r.url()).pathname.startsWith('/epub_assets/'));
    await page.getByRole('button', { name: 'Start Reading' }).click();
    const response = await image;
    expect(response.ok()).toBe(true);
    expect(response.headers()['cache-control']).toContain('no-store');
    await expect(page.locator('img[src^="blob:"]').first()).toBeVisible();
    return new URL(response.url()).pathname;
  };
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
  expect((await context.request.get('/api/books', { headers: protocol })).status()).toBe(401);
  const a = await create('Reader A', true);
  expect((await context.request.get('/api/accounts/learners', { headers: a })).status()).toBe(403);
  await page.goto('/settings');
  await page.getByLabel('Study language').selectOption({ label: 'Spanish' });
  await page.getByLabel('Reader text size').fill('26');
  await page.getByRole('button', { name: 'Save preferences' }).click();
  await expect(page.getByText('Study preferences saved.')).toBeVisible();
  const word = await study('first definition');
  const phrases = word.replace(/\/words\//i, '/srs/phrases/');
  const sentence = await context.request.get(phrases, { headers: a });
  expect(await sentence.json()).toEqual(expect.arrayContaining([
    expect.objectContaining({ sentence: expect.stringContaining('El gato mira la luna') })
  ]));
  const media = await illustratedBook();
  const stale = await context.newPage();
  await stale.goto('/library');
  await expect(stale.getByText(title).first()).toBeVisible();
  await page.getByRole('button', { name: 'Reader A' }).click();
  await page.getByText('Lock and sign out').click();
  await expect(stale.getByText('Study session closed')).toBeVisible();
  const b = await create('Reader B', false);
  expect((await context.request.get(word, { headers: a })).status()).toBe(409);
  expect((await context.request.get(word, { headers: b })).status()).toBe(404);
  expect([403, 404]).toContain((await context.request.get(media, { headers: { ...b, Range: 'bytes=0-8' } })).status());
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
  await expect(page.getByLabel('Reader text size')).toHaveValue('26');
});
