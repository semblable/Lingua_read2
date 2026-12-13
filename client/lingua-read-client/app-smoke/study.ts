import { expect, type Page } from '@playwright/test';

export async function assertHostOperationsDenied(page: Page, headers: Record<string, string>) {
  for (const controller of ['admin', 'datamanagement']) {
    for (const operation of ['backup', 'restore']) {
      const response = await page.request.post('/api/' + controller + '/' + operation, {
        headers: { ...headers, 'X-Requested-With': 'XMLHttpRequest' }, data: {}
      });
      expect(response.status()).toBe(403);
    }
  }
}

export function studyWorkflow(page: Page, title: string) {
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
  return { study, illustratedBook };
}
