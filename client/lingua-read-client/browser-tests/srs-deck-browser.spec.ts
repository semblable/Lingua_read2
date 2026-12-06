import type { Locator, Page } from '@playwright/test';
import { test, expect } from './srs-deck-browser.fixture';
import { expectPageFits } from './bounds';

async function selectTheme(page: Page, theme: string) {
  await page.evaluate(selected => {
    document.documentElement.setAttribute('data-bs-theme', selected);
    document.documentElement.setAttribute('data-theme', selected);
  }, theme);
}

async function openCardFromList(page: Page, term: string) {
  const isMobile = page.viewportSize()!.width < 992;
  const container: Locator = isMobile
    ? page.locator('.srs-deck-mobile-card', { hasText: term })
    : page.locator('.srs-deck-table');
  await container.getByRole('button', { name: term }).click();
}

test.describe('SRS Deck Browser & Editor', () => {
  test('supports full browse, search, preview, unsaved guard, save error/retry, filter exclusion, reload, and Study', async ({ page, harness }) => {
    await harness.openHome();

    // 1. Navigate via SRS -> Flashcard decks (handling mobile collapsed navbar if viewport < 992)
    const navToggle = page.getByRole('button', { name: 'Toggle navigation' });
    if (await navToggle.isVisible()) {
      await navToggle.click();
    }
    await page.locator('#srs-dropdown').click();
    await page.locator('.dropdown-menu.show').getByRole('link', { name: 'Flashcard decks' }).click();

    await expect(page).toHaveURL(/\/srs\/decks$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Flashcard decks' })).toBeVisible();

    // Verify deck list fits viewport across light & dark themes
    for (const theme of ['light', 'dark']) {
      await selectTheme(page, theme);
      await expectPageFits(page);
    }
    await selectTheme(page, 'light');

    // Open a deck with 0 due cards (Español) cleanly
    const espanolCard = page.locator('.srs-deck-summary-card', { hasText: 'Español' });
    await espanolCard.getByRole('link', { name: 'Browse cards' }).click();
    await expect(page).toHaveURL(/\/srs\/decks\/22$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Español deck' })).toBeVisible();
    await page.getByRole('link', { name: '← Flashcard decks' }).click();
    await expect(page).toHaveURL(/\/srs\/decks$/);

    // Open Français deck
    const francaisCard = page.locator('.srs-deck-summary-card', { hasText: 'Français' });
    await francaisCard.getByRole('link', { name: 'Browse cards' }).click();
    await expect(page).toHaveURL(/\/srs\/decks\/21$/);

    // Accented search finds "époustouflant" via "epoustouflant"
    const searchInput = page.getByLabel('Search term or translation');
    await searchInput.fill('epoustouflant');
    await expect(page).toHaveURL(/q=epoustouflant/);

    await openCardFromList(page, 'époustouflant');
    await expect(page).toHaveURL(/cardId=501/);

    // Read-only Preview: flip and toggle Mixed style without any write calls
    harness.resetWriteCount();
    const preview = page.getByTestId('srs-card-preview');
    await expect(preview).toContainText('Ce paysage est ___.');
    await preview.getByRole('button', { name: 'Show answer' }).click();
    await expect(preview).toContainText('breathtaking');
    await preview.getByRole('button', { name: 'Translation' }).click();
    await expect(preview.getByRole('button', { name: 'Show answer' })).toBeVisible();
    expect(harness.getWriteCount()).toBe(0);

    await expectPageFits(page);

    // Keyboard navigation & focus restoration when closing editor without edits
    await page.getByRole('button', { name: 'Edit card' }).click();
    const editor = page.getByTestId('srs-inline-card-editor');
    await expect(editor).toBeVisible();
    await editor.getByRole('button', { name: 'Cancel' }).click();
    await expect(editor).toBeHidden();
    await expect(page.getByRole('button', { name: 'Edit card' })).toBeFocused();

    // Unsaved draft guard: Cancel, Keep editing focus return, All decks, page.goBack()
    await page.getByRole('button', { name: 'Edit card' }).click();
    const translationBox = editor.getByLabel('Translation');
    await translationBox.fill('temporary draft');

    await editor.getByRole('button', { name: 'Cancel' }).click();
    const modal = page.getByTestId('unsaved-changes-modal');
    await expect(modal).toBeVisible();
    await modal.getByRole('button', { name: 'Keep editing' }).click();
    await expect(modal).toBeHidden();
    await expect(translationBox).toHaveValue('temporary draft');
    await expect(translationBox).toBeFocused();

    // Navigating via link prompts guard
    await page.getByRole('link', { name: '← Flashcard decks' }).click();
    await expect(modal).toBeVisible();
    await modal.getByRole('button', { name: 'Keep editing' }).click();
    await expect(modal).toBeHidden();

    // Browser Back triggers Data Router blocker; Keep editing stays on card with draft intact
    await expectPageFits(page);
    await page.evaluate(() => window.history.back());
    await expect(modal).toBeVisible();
    await modal.getByRole('button', { name: 'Keep editing' }).click();
    await expect(modal).toBeHidden();
    await expect(page).toHaveURL(/cardId=501/);
    await expect(translationBox).toHaveValue('temporary draft');

    // Simulate failed save -> draft stays intact & retry succeeds; edit drops card from current search!
    harness.setFailNextSave(true);
    await translationBox.fill('astonishing');
    await editor.getByRole('button', { name: 'Save changes' }).click();
    await expect(editor.getByRole('alert')).toContainText('Temporary save outage.');
    await expect(translationBox).toHaveValue('astonishing');

    // Browser Back + Discard changes proceeds back cleanly
    await page.evaluate(() => window.history.back());
    await expect(modal).toBeVisible();
    await modal.getByRole('button', { name: 'Discard changes' }).click();
    await expect(page).not.toHaveURL(/cardId=/);

    await searchInput.fill('breathtaking');
    await expect(page).toHaveURL(/q=breathtaking/);
    await openCardFromList(page, 'époustouflant');
    await expect(page).toHaveURL(/cardId=501/);

    await page.getByRole('button', { name: 'Edit card' }).click();
    await editor.getByLabel('Translation').fill('astonishing');
    await editor.getByRole('button', { name: 'Save changes' }).click();

    // Card no longer matches q=breathtaking; banner explains why while filter remains in URL
    await expect(page.getByTestId('srs-deck-status-banner')).toContainText('it no longer matches "breathtaking"');
    await expect(page).toHaveURL(/q=breathtaking/);

    // Clear filters -> reopen card 501 -> reload restores URL & selection
    await searchInput.fill('');
    await expect(page).not.toHaveURL(/q=/);
    await page.reload();
    await page.evaluate(() => document.fonts.ready);
    await expect(page.getByTestId('srs-deck-card-detail')).toBeVisible();
    await expect(page.getByTestId('srs-card-preview')).toContainText('Ce paysage est ___.');

    // Focus returns to card row after closing detail on desktop (or shows list on mobile)
    const isMobile = page.viewportSize()!.width < 992;
    await page.getByTestId('srs-deck-card-detail').getByRole('button', { name: isMobile ? /Back to cards/ : 'Close' }).click();
    await expect(page).not.toHaveURL(/cardId=/);
    if (!isMobile) {
      await expect(page.locator('.srs-deck-table').getByRole('button', { name: 'époustouflant' })).toBeFocused();
    }

    // Check dark theme fit on browser page as well
    await selectTheme(page, 'dark');
    await expectPageFits(page);
    await selectTheme(page, 'light');

    // Study opens /srs?languageId=21 with Français selected and Browse cards visible
    await page.getByRole('link', { name: 'Study' }).click();
    await expect(page).toHaveURL(/\/srs\?languageId=21$/);
    await expect(page.getByLabel('Language')).toHaveValue('21');
    await expect(page.getByRole('link', { name: 'Browse cards' })).toHaveAttribute('href', '/srs/decks/21');
  });
});
