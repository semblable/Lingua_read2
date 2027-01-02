import { expect, test, type Page } from '@playwright/test';

async function uploadBook(page: Page, title: string, text: string) {
  await page.getByRole('button', { name: 'Add', exact: true }).click();
  await page.getByRole('link', { name: 'Add Book', exact: true }).click();
  await page.getByLabel('Book Title', { exact: true }).fill(title);
  await page.getByLabel('Language', { exact: true }).selectOption({ label: 'Spanish' });
  await page.getByRole('tab', { name: 'Upload File (.txt, .epub)' }).click();
  await page.getByLabel('Select Book File').setInputFiles({
    name: 'lesson.txt', mimeType: 'text/plain', buffer: Buffer.from(text),
  });
  await page.getByRole('button', { name: 'Create Book from File' }).click();
  await expect(page.getByRole('heading', { name: title, exact: true })).toBeVisible();
}

async function fontPicker(page: Page) {
  const show = page.getByRole('button', { name: 'Show lesson controls panel' });
  if (await show.isVisible()) await show.click();
  await page.getByRole('button', { name: 'Appearance', exact: true }).click();
  return page.getByRole('combobox', { name: 'Font family' });
}

// Inspect the fonts Chromium used to draw the word. Computed CSS still names
// the requested family when its file is unavailable and fallback is visible.
async function renderedWord(page: Page) {
  const session = await page.context().newCDPSession(page);
  await session.send('DOM.enable');
  await session.send('CSS.enable');
  return async () => {
    const { root } = await session.send('DOM.getDocument');
    const { nodeId } = await session.send('DOM.querySelector', {
      nodeId: root.nodeId, selector: '.text-content .clickable-word',
    });
    if (!nodeId) return [];
    const { fonts } = await session.send('CSS.getPlatformFontsForNode', { nodeId });
    return fonts.filter(font => font.glyphCount > 0);
  };
}

test('a first offline read uses Literata, a cached font and a readable fallback until reconnect', async ({ context, page }) => {
  await page.goto('/');
  await page.getByRole('button', { name: 'Create profile' }).click();
  await page.getByLabel('Profile name').fill('Offline fonts');
  await page.getByRole('button', { name: 'Create profile' }).click();
  await expect(page.getByRole('button', { name: 'Offline fonts', exact: true })).toBeVisible();
  await expect.poll(() => page.evaluate(async () =>
    (await navigator.serviceWorker.getRegistration())?.active?.scriptURL)).toContain('/lingua-read-sw.js');
  const cachedFonts = () => page.evaluate(async () => {
    const entries = await Promise.all((await caches.keys()).map(async name =>
      (await (await caches.open(name)).keys()).map(request => `${name} ${request.url}`)));
    return entries.flat().filter(entry => entry.includes('.woff2'));
  });
  expect(await cachedFonts()).toContainEqual(expect.stringMatching(/precache.*\/literata-latin-standard-normal-/));
  await page.goto('/settings');
  await page.getByRole('button', { name: 'Enable offline study' }).click();
  await expect(page.getByText('Offline study is unlocked.', { exact: false })).toBeVisible();

  // Warm the Spanish language data and one optional family in another lesson.
  await uploadBook(page, 'La noche', 'Una amiga mira la luna.');
  await page.getByRole('button', { name: 'Start Reading' }).click();
  await expect(page.locator('.text-content .clickable-word').first()).toBeVisible();
  const onlinePicker = await fontPicker(page);
  await onlinePicker.selectOption('eb-garamond');
  await expect.poll(cachedFonts).toContainEqual(expect.stringMatching(/^lr-reader-fonts .*\/eb-garamond-latin-wght-normal-/));
  await onlinePicker.selectOption('default');
  await page.keyboard.press('Escape');

  // The book editor downloads the chapter through the app's encrypted read
  // cache without navigating to it or rendering it with the reader styles.
  const paragraph = 'Mañana caminamos por el jardín. Vemos los árboles junto a la fuente y seguimos el sendero.';
  await uploadBook(page, 'El camino', Array(30).fill(paragraph).join('\n\n'));
  const chapter = page.waitForResponse(response => /\/api\/texts\/\d+$/.test(response.url()));
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  const { textId } = await (await chapter).json();
  await expect(page.getByLabel('Content', { exact: true })).toHaveValue(/Mañana/);
  await page.getByRole('button', { name: 'Cancel', exact: true }).click();
  expect(await cachedFonts()).not.toContainEqual(expect.stringContaining('/source-serif-4-'));

  // Drop the HTTP cache and the previous document's decoded fonts, preserving
  // only the app's service worker, Cache Storage and offline study data.
  await page.close();
  const offline = await context.newPage();
  const network = await context.newCDPSession(offline);
  await network.send('Network.clearBrowserCache');
  await network.detach();
  await context.setOffline(true);
  expect((await offline.goto('/downloads'))?.fromServiceWorker()).toBe(true);
  await offline.getByRole('button', { name: 'Open offline study' }).click();
  await offline.locator(`a[href="/texts/${textId}"]`).click();
  const word = offline.locator('.text-content .clickable-word').first();
  await expect(word).toHaveText('Mañana');
  await expect(word).toBeInViewport();
  const rendered = await renderedWord(offline);
  const custom = (family: RegExp) => expect.objectContaining({ familyName: expect.stringMatching(family), isCustomFont: true });
  await expect.poll(rendered).toEqual([custom(/Literata/)]);
  const picker = await fontPicker(offline);
  await picker.selectOption('eb-garamond');
  await expect.poll(rendered).toEqual([custom(/EB Garamond/)]);
  await picker.selectOption('source-serif-4');
  await expect(word).toHaveCSS('font-family', /Source Serif 4/);
  await offline.keyboard.press('Escape');
  await offline.evaluate(() => document.fonts.ready);
  await expect.poll(rendered).toEqual([expect.objectContaining({ isCustomFont: false })]);
  await expect(word).toBeVisible();
  await expect(word).toBeInViewport();
  await expect(offline.locator('.text-content')).toContainText(paragraph);
  const middle = offline.locator('.text-content .clickable-word').nth(225);
  await middle.evaluate(node => node.scrollIntoView({ block: 'center', behavior: 'instant' }));
  const before = (await middle.boundingBox())!.y;

  await context.setOffline(false);
  await expect.poll(rendered).toEqual([custom(/Source Serif 4/)]);
  await expect(offline.getByRole('button', { name: 'Reconnect and sync' })).toBeVisible();
  await offline.evaluate(() => document.fonts.ready);
  expect(Math.abs((await middle.boundingBox())!.y - before)).toBeLessThan(80);

  // An online event can also arrive while the reader is unmounted.
  await context.setOffline(true);
  await (await fontPicker(offline)).selectOption('roboto-slab');
  await offline.keyboard.press('Escape');
  await expect(word).toHaveCSS('font-family', /Roboto Slab/);
  await offline.evaluate(() => document.fonts.ready);
  await expect.poll(rendered).toEqual([expect.objectContaining({ isCustomFont: false })]);
  await offline.getByRole('navigation', { name: 'Offline study' }).getByRole('link', { name: 'Downloads' }).click();
  const saved = offline.locator(`a[href="/texts/${textId}"]`);
  await expect(saved).toBeVisible();
  await context.setOffline(false);
  await saved.click();
  await expect(word).toHaveText('Mañana');
  await expect.poll(rendered).toEqual([custom(/Roboto Slab/)]);
});
