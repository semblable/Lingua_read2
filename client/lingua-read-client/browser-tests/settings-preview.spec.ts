import { test, expect } from '@playwright/test';

test('a fresh settings visit renders marker styles without loading the reader', async ({ page, context, baseURL }) => {
  const unexpected: string[] = [];
  const readerRequests: string[] = [];
  await context.route('**/*', async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (/TextDisplay\.(?:tsx|css)/.test(url.pathname)) readerRequests.push(url.pathname);
    if (url.origin === baseURL && request.method() === 'GET' && !url.pathname.startsWith('/api/')) await route.continue();
    else { unexpected.push(`${request.method()} ${url.href}`); await route.abort('blockedbyclient'); }
  });
  await page.goto('/settings-preview.html');
  const words = page.locator('.settings-reading-preview [class*="word-status-"]');
  await expect(words).toHaveCount(7);
  const decorations = () => words.evaluateAll(elements => elements.map(element => ({
    line: getComputedStyle(element).textDecorationLine, style: getComputedStyle(element).textDecorationStyle,
  })));
  expect((await decorations()).slice(0, 5)).toEqual(['dotted', 'solid', 'dashed', 'double', 'wavy']
    .map(style => ({ line: 'underline', style })));
  expect((await decorations()).slice(5).map(({ line }) => line)).toEqual(['none', 'none']);
  await page.evaluate(() => document.body.classList.remove('reader-status-markers'));
  expect((await decorations()).map(({ line }) => line)).toEqual(Array(7).fill('none'));
  expect(readerRequests).toEqual([]);
  expect(unexpected).toEqual([]);
});

test('the reading preview shows width, paragraph spacing, and indentation and resets live', async ({ page }, info) => {
  await page.goto('/settings-preview.html');
  const preview = page.getByRole('figure', { name: 'Synthetic reading preview' });
  const text = preview.locator('.settings-reading-preview-text');
  const paragraphs = text.locator('p');
  await expect(paragraphs).toHaveCount(2);
  await expect(text).toHaveCSS('max-width', '740px');
  await expect(paragraphs.first()).toHaveCSS('text-indent', '24px');

  await page.getByRole('slider', { name: 'Text column width' }).fill('520');
  await page.getByRole('combobox', { name: 'Paragraph Spacing' }).selectOption('1.6');
  await page.getByRole('checkbox', { name: 'Indent body paragraphs' }).uncheck();
  await expect(text).toHaveCSS('max-width', '520px');
  await expect(text).toHaveCSS('row-gap', '25.6px');
  await expect(paragraphs.first()).toHaveCSS('text-indent', '0px');
  await preview.screenshot({ path: info.outputPath('appearance-preview.png') });

  await page.getByRole('button', { name: 'Reset reading appearance' }).click();
  await expect(text).toHaveCSS('max-width', '740px');
  await expect(text).toHaveCSS('row-gap', '16px');
  await expect(paragraphs.first()).toHaveCSS('text-indent', '24px');
});
