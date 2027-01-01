import { expect, test, type Page } from '@playwright/test';

const protocol = { 'X-LinguaRead-Protocol': '1' };

async function createProfile(page: Page, name: string) {
  await page.goto('/');
  await page.getByRole('button', { name: 'Create profile' }).click();
  await page.getByLabel('Profile name').fill(name);
  await page.getByRole('button', { name: 'Create profile' }).click();
  await expect(page.getByRole('link', { name: 'Library', exact: true })).toBeVisible();
  const status = await page.request.get('/api/auth/status', { headers: protocol });
  const account = await status.json();
  expect(account.displayName).toBe(name);
  return {
    ...protocol,
    'X-LinguaRead-Context': account.sessionContext as string,
    'X-Requested-With': 'XMLHttpRequest'
  };
}

test('personal archive previews and restores through the production proxy', async ({ browser, page }) => {
  const title = 'Portable account lesson';
  const headers = await createProfile(page, 'Backup source');
  const response = await page.request.get('/api/languages', { headers });
  const languages = await response.json() as { code: string; languageId: number }[];
  const languageId = languages.find(language => language.code === 'es')?.languageId;
  expect(languageId).toBeTruthy();
  const created = await page.request.post('/api/texts', {
    headers, data: { title, content: 'El gato lee un libro.', languageId }
  });
  expect(created.status()).toBe(201);
  const archive = await page.request.get('/api/personal-backup', { headers });
  expect(archive.ok()).toBeTruthy();
  expect(archive.headers()['content-type']).toContain('application/zip');
  expect(archive.headers()['cache-control']).toContain('no-store');
  const file = { name: 'personal.zip', mimeType: 'application/zip', buffer: await archive.body() };
  const other = await browser.newContext();
  try {
    const target = await other.newPage();
    const targetHeaders = await createProfile(target, 'Backup destination');
    await target.goto('/settings#settings-data');
    await target.getByLabel('Personal backup file (.zip)').setInputFiles(file);
    await target.getByRole('button', { name: 'Preview backup' }).click();
    await expect(target.getByText('Texts and lessons 1')).toBeVisible();
    const restore = target.getByRole('button', { name: 'Restore into this account' });
    await expect(restore).toBeDisabled();
    await target.getByLabel(/Restore this backup and apply its study preferences/).check();
    await restore.click();
    await expect(target.getByText('Your personal backup was restored into this account.')).toBeVisible();
    const restored = await target.request.get('/api/texts', { headers: targetHeaders });
    expect(restored.ok()).toBeTruthy();
    expect(await restored.json()).toEqual(expect.arrayContaining([expect.objectContaining({ title })]));
  } finally { await other.close(); }
});
