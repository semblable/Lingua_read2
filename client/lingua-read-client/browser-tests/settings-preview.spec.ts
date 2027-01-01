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
  // Legacy layouts can use the new default font at 16 px and 1.5 spacing.
  await page.getByRole('slider', { name: /Text Size/i }).fill('16');
  await page.getByRole('combobox', { name: 'Line Spacing' }).selectOption('1.5');
  await page.evaluate(() => document.fonts.ready);
  await expect(words.first()).toHaveCSS('line-height', '24px');
  await expect(words.first()).toHaveCSS('border-bottom-width', '0px');
  await expect(words.first()).toHaveCSS('padding-top', '0px');
  await expect(words.first()).toHaveCSS('padding-bottom', '0px');
  await page.emulateMedia({ forcedColors: 'active' });
  await expect(words.first()).toHaveCSS('text-decoration-line', 'underline');
  expect(readerRequests).toEqual([]);
  expect(unexpected).toEqual([]);
});

test('book fonts load in the live preview', async ({ page }) => {
  await page.goto('/settings-preview.html');
  const font = page.getByRole('combobox', { name: 'Font Family' });
  const text = page.locator('.settings-reading-preview-text');
  await expect(font).toHaveValue('default');
  for (const [value, family] of [
    ['default', 'Literata Variable'], ['source-serif-4', 'Source Serif 4 Variable'], ['eb-garamond', 'EB Garamond Variable'],
  ]) {
    await font.selectOption(value);
    await expect(text).toHaveCSS('font-family', new RegExp(`^"${family}"`));
    const loaded = await page.evaluate(async name => {
      const faces = await document.fonts.load(`19px "${name}"`, 'A');
      return faces.some(face => face.status === 'loaded');
    }, family);
    expect(loaded).toBe(true);
  }
});

test('the reading preview shows width, paragraph spacing, and indentation and resets live', async ({ page }, info) => {
  await page.goto('/settings-preview.html');
  const preview = page.getByRole('figure', { name: 'Synthetic reading preview' });
  const text = preview.locator('.settings-reading-preview-text');
  const paragraphs = text.locator('p');
  await expect(paragraphs).toHaveCount(2);
  await expect(text).toHaveCSS('font-size', '19px');
  await expect(paragraphs.first()).toHaveCSS('line-height', '33.25px');
  await expect(text).toHaveCSS('max-width', '680px');
  await expect(paragraphs.first()).toHaveCSS('text-indent', '0px');

  await page.getByRole('slider', { name: 'Text column width' }).fill('520');
  await page.getByRole('combobox', { name: 'Paragraph Spacing' }).selectOption('1.6');
  await page.getByRole('checkbox', { name: 'Indent body paragraphs' }).check();
  await expect(text).toHaveCSS('max-width', '520px');
  await expect(text).toHaveCSS('row-gap', '30.4px');
  await expect(paragraphs.first()).toHaveCSS('text-indent', '28.5px');
  await preview.screenshot({ path: info.outputPath('appearance-preview.png') });

  await page.getByRole('button', { name: 'Reset reading appearance' }).click();
  await expect(text).toHaveCSS('max-width', '680px');
  await expect(text).toHaveCSS('row-gap', '19px');
  await expect(paragraphs.first()).toHaveCSS('text-indent', '0px');
});
