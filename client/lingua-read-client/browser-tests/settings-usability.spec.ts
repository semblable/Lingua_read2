import type { Locator, Page } from '@playwright/test';
import { expect, test } from './settings-usability.fixture';
import { expectInside, expectPageFits, horizontalOverflow } from './bounds';

const desktopSections = (page: Page) => page.getByRole('navigation', { name: 'Settings section' });
const mobileSections = (page: Page) => page.getByRole('combobox', { name: 'Settings section' });
const settingsHeader = (page: Page) => page.locator('.settings-header');

async function jumpTo(page: Page, name: string) {
  const mobile = mobileSections(page);
  if (await mobile.isVisible()) {
    await mobile.selectOption({ label: name });
    await page.getByRole('button', { name: 'Go', exact: true }).press('Enter');
  } else {
    await desktopSections(page).getByRole('button', { name, exact: true }).press('Enter');
  }
  const heading = page.getByRole('heading', { level: 2, name, exact: true });
  await expect(heading).toBeFocused();
  await expect(heading).toBeInViewport({ ratio: 1 });
  await expectBelowHeader(heading, page);
  return heading;
}

async function expectBelowHeader(control: Locator, page: Page) {
  await expect.poll(async () => {
    const header = await settingsHeader(page).boundingBox();
    const item = await control.boundingBox();
    return !!header && !!item && item.y + 1 >= header.y + header.height;
  }, { message: 'Settings header must leave the focused content visible' }).toBe(true);
}

async function setManualScroll(heading: Locator) {
  await heading.evaluate(element => {
    const toolbarHeight = document.querySelector('.settings-header')!.getBoundingClientRect().height;
    window.scrollBy(0, element.getBoundingClientRect().top - toolbarHeight - 4);
  });
}

test('navigation menus open above the sticky settings header', { tag: '@desktop-only' }, async ({ page, openSettings }) => {
  await openSettings();
  for (const id of ['account-dropdown', 'add-content-dropdown', 'srs-dropdown']) {
    await page.locator('#' + id).click();
    const firstItem = page.locator('.app-navigation .dropdown-menu.show .dropdown-item').first();
    await firstItem.click({ trial: true, timeout: 3000 });
    await page.keyboard.press('Escape');
    await expect(firstItem).toBeHidden();
  }
});

test('settings navigation stays reachable, tracks scrolling and focuses the destination', async ({ page, openSettings }, info) => {
  await openSettings();
  await expect(page.getByRole('heading', { level: 1, name: 'Settings' })).toBeVisible();
  const picker = mobileSections(page);
  const navigation = desktopSections(page);
  const isNarrow = (page.viewportSize()?.width ?? 1280) < 768;
  const headings = page.getByRole('heading', { level: 2 });
  const sections = isNarrow ? picker.getByRole('option') : navigation.getByRole('button');
  expect(await headings.count()).toBeGreaterThanOrEqual(9);
  await expect(sections).toHaveCount(await headings.count());

  if (isNarrow) {
    await expect(picker).toBeInViewport({ ratio: 1 });
    await expect(navigation).toBeHidden();
    await picker.focus();
    await picker.selectOption({ label: 'Reading' });
    await expect(picker).toBeFocused();
    await expect(page.getByRole('heading', { level: 2, name: 'Appearance' })).toBeInViewport({ ratio: 1 });
  } else {
    await expect(navigation).toBeInViewport({ ratio: 1 });
    await expect(picker).toBeHidden();
  }

  await jumpTo(page, 'Reading');
  await page.keyboard.press('Tab');
  expect(await page.getByRole('region', { name: 'Reading', exact: true }).evaluate(region => (
    region.contains(document.activeElement)
  ))).toBe(true);
  if (!isNarrow) await expect(navigation.getByRole('button', { name: 'Reading', exact: true })).toHaveAttribute('aria-current', 'location');
  await expect(isNarrow ? picker : navigation).toBeInViewport({ ratio: 1 });

  await setManualScroll(page.getByRole('heading', { level: 2, name: 'Account', exact: true }));
  if (isNarrow) {
    await expect(picker.getByRole('option', { name: 'Account', exact: true })).toHaveJSProperty('selected', true);
  } else {
    await expect(navigation.getByRole('button', { name: 'Account', exact: true })).toHaveAttribute('aria-current', 'location');
  }
  await expect(isNarrow ? picker : navigation).toBeInViewport({ ratio: 1 });
  await expectPageFits(page);
  expect(await horizontalOverflow(page, '.settings-header, .settings-section-card')).toEqual([]);

  await jumpTo(page, 'Appearance');
  if ([390, 1280].includes(page.viewportSize()!.width)) {
    await page.evaluate(() => {
      (document.activeElement as HTMLElement).blur();
      window.scrollTo({ top: 0, behavior: 'instant' });
    });
    await page.screenshot({ path: info.outputPath('settings-overview.png'), animations: 'disabled' });
  }
});

test('Inter remains a saved choice and resetting the reader restores Literata', async ({ page, openSettings }) => {
  const { writes } = await openSettings();
  const font = page.getByRole('combobox', { name: 'Font Family' });
  const preview = page.locator('.settings-reading-preview-text');
  await expect(preview).toHaveCSS('font-family', /^"Literata Variable"/);
  await font.selectOption('inter');
  await expect.poll(() => writes).toEqual([{ textFont: 'inter' }]);
  await page.reload();
  await expect(font).toHaveValue('inter');
  await expect(preview).toHaveCSS('font-family', /^Inter/);
  await page.getByRole('button', { name: 'Reset reading appearance' }).click();
  await expect(preview).toHaveCSS('font-family', /^"Literata Variable"/);
  await expect.poll(() => writes).toEqual([{ textFont: 'inter' }, { textFont: 'default' }]);
});

test('reading appearance opens with the live preview close to the typography controls', async ({ page, openSettings }) => {
  const { writes } = await openSettings();
  const font = page.getByRole('combobox', { name: 'Font Family', exact: true });
  const paragraphSpacing = page.getByRole('combobox', { name: 'Paragraph Spacing', exact: true });
  await font.scrollIntoViewIfNeeded();
  const preview = page.getByRole('figure', { name: 'Synthetic reading preview' });
  await expect(preview).toBeInViewport({ ratio: 0.4 });
  for (const control of [
    font,
    page.getByRole('slider', { name: /Text size/i }),
    page.getByRole('combobox', { name: 'Line Spacing', exact: true }),
    paragraphSpacing,
  ]) {
    await control.evaluate(element => element.scrollIntoView({ block: 'start', behavior: 'instant' }));
    await expect(control).toBeInViewport({ ratio: 1 });
    await expect(preview).toBeInViewport({ ratio: 0.8 });
    const controlBox = await control.boundingBox();
    const previewBox = await preview.boundingBox();
    expect(previewBox!.y + previewBox!.height).toBeLessThanOrEqual(controlBox!.y + 1);
  }
  await paragraphSpacing.selectOption('1.6');
  await expect(preview.locator('.settings-reading-preview-text')).toHaveCSS('row-gap', '30.4px');
  await expect.poll(() => writes).toEqual([{ paragraphSpacing: 1.6 }]);
  await expect(page.locator('[data-status]')).toHaveAttribute('data-status', 'saved');
  await expect(page.getByRole('slider', { name: /Reader pane width.*desktop/i })).toHaveCount(1);
  await expect(page.getByRole('slider', { name: 'Text column width' })).toHaveCount(1);

  await page.reload();
  await expect(paragraphSpacing).toHaveValue('1.6');
  await expect(preview.locator('.settings-reading-preview-text')).toHaveCSS('row-gap', '30.4px');
  expect(writes).toEqual([{ paragraphSpacing: 1.6 }]);
});

test('save feedback is inside the settings header and a rejected change can be retried', async ({ page, openSettings }, info) => {
  const { writes, interceptNextSave } = await openSettings();
  const status = page.locator('[data-status]');
  const error = 'Synthetic server could not save the selected reading setting. Please reconnect and retry.';
  let releaseSave: () => void = () => {};
  const pendingSave = new Promise<void>(resolve => { releaseSave = resolve; });
  interceptNextSave(async route => {
    await pendingSave;
    await route.fulfill({ status: 503, json: { message: error } });
  });

  await jumpTo(page, 'Reading');
  const translation = page.getByLabel(/translate words when clicked/i);
  await expect(translation).toBeChecked();
  try {
    await translation.press('Space');
    await expect(status).toHaveAttribute('data-status', 'saving');
    await expect(status).toContainText('Saving');
    await expectInside(status, settingsHeader(page));
    await translation.evaluate(element => {
      const headerBottom = document.querySelector('.settings-header')!.getBoundingClientRect().bottom;
      window.scrollBy({ top: element.getBoundingClientRect().top - headerBottom - 6, behavior: 'instant' });
    });
    await expectBelowHeader(translation, page);
  } finally {
    releaseSave();
  }

  await expect(status).toHaveAttribute('data-status', 'error');
  await expect(status).toContainText(error);
  const retry = status.getByRole('button', { name: 'Retry', exact: true });
  await expect(retry).toBeInViewport({ ratio: 1 });
  await expectInside(status, settingsHeader(page));
  await expectBelowHeader(translation, page);
  expect(await horizontalOverflow(page, '.settings-header')).toEqual([]);
  await expect(translation).not.toBeChecked();
  expect(writes).toEqual([{ autoTranslateWords: false }]);

  const failedScroll = await page.evaluate(() => window.scrollY);
  await retry.focus();
  await expect(retry).toBeFocused();
  expect(await page.evaluate(() => window.scrollY)).toBeCloseTo(failedScroll, 0);
  expect(writes).toEqual([{ autoTranslateWords: false }]);
  await page.keyboard.press('Enter');
  await expect(status).toHaveAttribute('data-status', 'saved');
  await expect(status).toBeFocused();
  await expect(status).toContainText('All changes saved');
  await expectInside(status, settingsHeader(page));
  await expect(translation).toBeInViewport({ ratio: 1 });
  await expectBelowHeader(translation, page);
  expect(writes).toEqual([{ autoTranslateWords: false }, { autoTranslateWords: false }]);
  if ([390, 1280].includes(page.viewportSize()!.width)) {
    await page.screenshot({ path: info.outputPath('settings-saved.png'), animations: 'disabled' });
  }

  await page.reload();
  await expect(translation).toBeVisible();
  await expect(translation).not.toBeChecked();
  expect(writes).toEqual([{ autoTranslateWords: false }, { autoTranslateWords: false }]);
});

test('password and data tools have separate homes', async ({ page, openSettings }) => {
  await openSettings();
  await jumpTo(page, 'Account');
  const account = page.getByRole('region', { name: 'Account', exact: true });
  await expect(account.getByLabel('Current password')).toBeVisible();
  await expect(account.getByRole('button', { name: 'Change password' })).toBeVisible();
  await expect(account.getByRole('button', { name: /download backup/i })).toHaveCount(0);
  const data = page.getByRole('region', { name: /data management/i });
  await expect(data.getByRole('button', { name: /download backup/i })).toBeVisible();
  const irreversible = data.getByRole('group', { name: 'Irreversible actions' });
  await expect(irreversible.getByRole('button', { name: /restore from backup/i })).toBeDisabled();
  await expect(irreversible.getByRole('button', { name: /reset .*statistics/i })).toBeVisible();
  await expect(data.getByLabel('Current password')).toHaveCount(0);
});

test('reopening Settings waits for changes still saving', { tag: '@desktop-only' }, async ({ page, openSettings }) => {
  const { writes, interceptNextSave } = await openSettings();
  const translation = page.getByLabel(/translate words when clicked/i);
  const paragraphSpacing = page.getByRole('combobox', { name: 'Paragraph Spacing', exact: true });
  let releaseFirst = () => {};
  let releaseSecond = () => {};
  const firstSave = new Promise<void>(resolve => { releaseFirst = resolve; });
  const secondSave = new Promise<void>(resolve => { releaseSecond = resolve; });
  interceptNextSave(async (_route, persist) => {
    await firstSave;
    await persist();
  });

  try {
    await translation.uncheck();
    await expect.poll(() => writes).toEqual([{ autoTranslateWords: false }]);
    interceptNextSave(async (_route, persist) => {
      await secondSave;
      await persist();
    });
    await paragraphSpacing.selectOption('1.6');
    await page.getByRole('link', { name: 'Library', exact: true }).click();
    await expect(page.getByRole('main')).toHaveText('Library fixture destination');
    await page.goBack();

    const loading = page.getByText('Loading settings...', { exact: true });
    await expect(loading).toBeAttached();
    releaseFirst();
    await expect.poll(() => writes).toEqual([{ autoTranslateWords: false }, { paragraphSpacing: 1.6 }]);
    await expect(loading).toBeAttached();
  } finally {
    releaseFirst();
    releaseSecond();
  }

  await expect(translation).toBeVisible();
  await expect(translation).not.toBeChecked();
  await expect(paragraphSpacing).toHaveValue('1.6');
});

test('password-free local mode stays in the Account section', async ({ page, openSettings }) => {
  await openSettings({ localMode: true });
  const account = page.getByRole('region', { name: 'Account', exact: true });
  await expect(account.getByText('Password-free local mode', { exact: true })).toBeVisible();
  await expect(account.getByLabel('Current password')).toHaveCount(0);
});

test('settings restores shared scroll styles when navigating to another page', { tag: '@desktop-only' }, async ({ page, openSettings }) => {
  await openSettings();
  const root = page.locator('html');
  const navigation = page.getByRole('navigation').filter({ has: page.getByRole('link', { name: 'LinguaRead' }) });
  await expect(root).toHaveClass(/settings-page-open/);
  await navigation.getByRole('link', { name: 'Library', exact: true }).click();
  await expect(page.getByRole('main')).toHaveText('Library fixture destination');
  await expect(root).not.toHaveClass(/settings-page-open/);
  expect(await root.evaluate(element => [
    element.style.getPropertyValue('--settings-header-height'),
    element.style.getPropertyValue('--settings-offline-height'),
  ])).toEqual(['', '']);
});

test('a short desktop sidebar scrolls its active item into view', { tag: '@desktop-only' }, async ({ page, openSettings }) => {
  await page.setViewportSize({ width: 1280, height: 360 });
  await openSettings();
  const account = desktopSections(page).getByRole('button', { name: 'Account', exact: true });
  await setManualScroll(page.getByRole('heading', { level: 2, name: 'Account', exact: true }));
  await expect(account).toHaveAttribute('aria-current', 'location');
  await expect(account).toBeInViewport({ ratio: 1 });
  await expectInside(account, desktopSections(page));
});

test('the offline badge and settings header stay visible together', { tag: '@narrow-only' }, async ({ page, context, openSettings }) => {
  await openSettings();
  const reading = await jumpTo(page, 'Reading');
  await context.setOffline(true);
  const badge = page.getByTestId('offline-indicator');
  await expect(badge).toHaveText('Offline');
  await expect(badge).toBeInViewport({ ratio: 1 });
  await expect.poll(async () => {
    const header = await settingsHeader(page).boundingBox();
    const offline = await badge.boundingBox();
    return !!header && !!offline && header.y + 1 >= offline.y + offline.height;
  }).toBe(true);
  await expect(page.getByText('Changes are saved automatically.', { exact: true })).toBeInViewport({ ratio: 1 });
  await expectBelowHeader(reading, page);
  await jumpTo(page, 'Account');
  await context.setOffline(false);
  await expect(badge).toBeHidden();
  await expect.poll(async () => Math.round((await settingsHeader(page).boundingBox())!.y)).toBe(0);
});
