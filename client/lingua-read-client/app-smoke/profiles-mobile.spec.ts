import { expect, test, type Page } from '@playwright/test';

const portrait = { width: 390, height: 844 };
const landscape = { width: 844, height: 390 };
const password = 'synthetic-mobile-password';
const title = 'Una noche de luna';
const translation = 'cat';

test.use({ viewport: portrait, isMobile: true, hasTouch: true, deviceScaleFactor: 3 });

async function expectViewport(page: Page, width: number) {
  expect(await page.evaluate(() => ({
    viewport: document.documentElement.clientWidth,
    content: document.documentElement.scrollWidth,
  }))).toEqual({ viewport: width, content: width });
}

test('touch reader saves, reviews and reopens study in a protected profile', async ({ page }) => {
  const profile = 'Touch Reader';
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
  await expectViewport(page, portrait.width);
  await page.getByRole('button', { name: 'Create profile' }).tap();
  await page.getByLabel('Profile name').fill(profile);
  await page.getByLabel(/New password/).fill(password);
  await page.getByRole('button', { name: 'Create profile' }).tap();

  const nav = page.getByRole('navigation');
  const toggle = nav.getByRole('button', { name: 'Toggle navigation' });
  await toggle.tap();
  await nav.getByRole('button', { name: 'Add', exact: true }).tap();
  await nav.getByRole('link', { name: 'Add Book' }).tap();
  await page.getByLabel('Book Title', { exact: true }).fill(title);
  const languages = page.getByLabel('Language', { exact: true });
  await languages.selectOption({ label: 'Spanish' });
  const language = await languages.inputValue();
  await page.getByRole('tab', { name: 'Upload File (.txt, .epub)' }).tap();
  await page.getByLabel('Select Book File').setInputFiles({
    name: 'book.txt', mimeType: 'text/plain', buffer: Buffer.from('El gato mira la luna. Una amiga saluda.'),
  });
  const upload = page.waitForResponse(response => response.url().endsWith('/api/books/upload'));
  await page.getByRole('button', { name: 'Create Book from File' }).tap();
  expect((await upload).status()).toBe(201);
  await page.getByRole('button', { name: 'Start Reading' }).tap();
  const word = page.locator('.clickable-word').filter({ hasText: /^gato$/ });
  await word.tap();
  const lookup = page.getByRole('dialog', { name: 'Word information' });
  await expect(lookup).toBeVisible();
  await expect(word.locator('xpath=ancestor::*[@inert]')).toHaveCount(1);
  await expectViewport(page, portrait.width);
  const definition = lookup.getByRole('textbox', { name: 'Translation', exact: true });
  await definition.tap();
  await definition.fill(translation);
  const wordSaved = page.waitForResponse(response => /\/api\/words\/\d+$/.test(response.url()) && response.request().method() === 'PUT');
  await lookup.getByRole('button', { name: 'Learning (2)', exact: true }).tap();
  expect((await wordSaved).status()).toBe(204);
  await lookup.getByRole('button', { name: 'Close word information' }).tap();
  await expect(lookup).toBeHidden();
  await expect(word.locator('xpath=ancestor::*[@inert]')).toHaveCount(0);

  // Rotate portrait -> landscape while WordLookupSheet is open and confirm inert clears and landscape panel keeps translation.
  await word.tap();
  await expect(lookup).toBeVisible();
  await expect(word.locator('xpath=ancestor::*[@inert]')).toHaveCount(1);
  await page.setViewportSize(landscape);
  await expect(lookup).toBeHidden();
  await expect(word.locator('xpath=ancestor::*[@inert]')).toHaveCount(0);
  await expectViewport(page, landscape.width);
  const landscapeDefinition = page.getByRole('textbox', { name: 'Translation', exact: true });
  await expect(landscapeDefinition).toHaveValue(translation);
  await page.setViewportSize(portrait);
  await expect(lookup).toBeHidden();
  await toggle.tap();
  await nav.getByRole('button', { name: 'SRS', exact: true }).tap();
  await nav.getByRole('link', { name: 'Card Review' }).tap();
  await page.getByRole('combobox', { name: 'Language', exact: true }).selectOption(language);
  await page.getByRole('button', { name: /Start Review/i }).tap();
  const card = page.getByTestId('translation-review-card');
  await expectViewport(page, portrait.width);
  await card.tap();
  await expect(card).toContainText(translation);
  const review = page.waitForResponse(response => new URL(response.url()).pathname === '/api/srs/review' && response.request().method() === 'POST');
  await page.getByRole('button', { name: /^Good/ }).tap();
  expect((await review).ok()).toBe(true);

  await toggle.tap();
  await nav.getByRole('button', { name: profile, exact: true }).tap();
  await nav.getByRole('button', { name: 'Lock and sign out' }).tap();
  await expect(page.getByRole('heading', { name: 'Choose a profile' })).toBeVisible();
  await page.getByRole('button', { name: /Touch Reader/ }).tap();
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Unlock profile' }).tap();
  await toggle.tap();
  await nav.getByRole('link', { name: 'Library', exact: true }).tap();
  await page.getByText(title, { exact: true }).tap();
  await page.getByRole('button', { name: /Continue Reading|Start Reading/ }).tap();
  await word.tap();
  await expect(definition).toHaveValue(translation);
});
