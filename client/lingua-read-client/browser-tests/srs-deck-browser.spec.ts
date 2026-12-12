import type { Locator, Page } from '@playwright/test';
import { test, expect } from './srs-deck-browser.fixture';
import { expectPageFits } from './bounds';

async function selectTheme(page: Page, theme: 'light' | 'dark' | 'high-contrast-dark') {
  await page.evaluate(selected => {
    const classes = ['light-theme', 'dark-theme', 'classic-dark-theme', 'high-contrast-light-theme', 'high-contrast-dark-theme'];
    document.body.classList.remove(...classes);
    document.body.classList.add(`${selected}-theme`);
    document.body.style.colorScheme = selected === 'light' ? 'light' : 'dark';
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
  test('removes one card, undoes removal, and offers restoration from Add Card', async ({ page, harness }) => {
    harness.resetWriteCount();
    await page.goto('/srs/decks/21');
    await openCardFromList(page, 'époustouflant');
    const detail = page.getByTestId('srs-deck-card-detail');
    const activeList = page.getByRole('button', { name: 'époustouflant', exact: true });
    const remove = detail.getByRole('button', { name: 'Remove from flashcards' });
    await remove.click();
    await expect(detail.getByRole('button', { name: 'Restore card' })).toBeVisible();
    await expect(page.getByTestId('srs-bulk-result-banner')).toContainText('Removed 1 card from flashcards.');
    await detail.getByRole('button', { name: /Close|Back to cards/ }).click();
    await expect(activeList).toHaveCount(0);
    await page.getByTestId('srs-bulk-undo-button').click();
    await expect(activeList).toBeVisible();

    await openCardFromList(page, 'époustouflant');
    await remove.click();
    await expect(detail.getByRole('button', { name: 'Restore card' })).toBeVisible();
    await detail.getByRole('button', { name: /Close|Back to cards/ }).click();
    await page.getByRole('button', { name: /Add card/i }).click();
    const addCard = page.getByRole('dialog', { name: 'Add flashcard — Français' });
    await addCard.getByRole('button', { name: 'Open removed card' }).click();
    await expect(addCard).toBeHidden();
    await detail.getByRole('button', { name: 'Restore card' }).click();
    await expect(detail.getByRole('button', { name: 'Remove from flashcards' })).toBeEnabled();
    await detail.getByRole('button', { name: /Close|Back to cards/ }).click();
    await expect(activeList).toBeVisible();
    expect(harness.getWriteCount()).toBe(4);
  });

  test('bulk removes cards and restores the selection from the Removed filter', async ({ page, harness }) => {
    harness.resetWriteCount();
    await page.goto('/srs/decks/21');
    const selectAll = page.getByRole('checkbox', { name: 'Select all cards on this page' });
    const actions = page.getByRole('region', { name: 'Bulk card actions' });
    const result = page.getByTestId('srs-bulk-result-banner');
    await selectAll.check();
    await actions.getByRole('button', { name: 'Remove from flashcards' }).click();
    await expect(result).toContainText('Removed 3 cards from flashcards.');
    await expect(page.getByTestId('srs-deck-empty')).toBeVisible();

    await page.getByRole('button', { name: /Filters/ }).click();
    const availability = page.getByLabel('Availability');
    await availability.selectOption('removed');
    await expect(page).toHaveURL(/availability=removed/);
    await expect(page.getByRole('button', { name: 'Practice these cards' })).toBeDisabled();
    await selectAll.check();
    await expect(page.getByTestId('srs-deck-empty')).toHaveCount(0);
    await actions.getByRole('button', { name: 'Restore selected' }).click();
    await expect(result).toContainText('Restored 3 cards.');
    await expect(page.getByRole('heading', { name: 'No matching removed cards' })).toBeVisible();
    await availability.selectOption('');
    await expect(page.getByRole('button', { name: 'silence', exact: true })).toBeVisible();

    await page.getByTestId('srs-bulk-undo-button').click();
    await expect(page.getByTestId('srs-deck-empty')).toBeVisible();
    await availability.selectOption('removed');
    await expect(page.getByRole('button', { name: 'silence', exact: true })).toBeVisible();
    expect(harness.getWriteCount()).toBe(3);
  });

  test('runs a saved search after reload and practices its results without a grade write', async ({ page, harness }) => {
    await page.goto('/srs/decks/21');
    const search = page.getByLabel('Search term or translation');
    await search.fill('epoustouflant');
    await expect(page).toHaveURL(/q=epoustouflant/);
    await page.getByRole('button', { name: 'Save search', exact: true }).click();
    const saveDialog = page.getByRole('dialog', { name: 'Save search' });
    await saveDialog.getByLabel('Search name').fill('Scenery');
    await saveDialog.getByRole('button', { name: 'Save search' }).click();
    await expect(saveDialog).toBeHidden();

    await page.goto('/srs/decks/21');
    await page.getByLabel('Saved searches').selectOption({ label: 'Scenery' });
    await page.getByRole('button', { name: 'Run search' }).click();
    await expect(page).toHaveURL(/q=epoustouflant/);
    await expect(search).toHaveValue('epoustouflant');
    await expect(page.getByText(/of 1 cards/)).toBeVisible();
    const refetch = page.waitForRequest(request => {
      const url = new URL(request.url());
      return url.pathname === '/api/srs/decks/21/cards' && url.searchParams.get('search') === 'epoustouflant';
    });
    await page.getByRole('button', { name: 'Run search' }).click();
    await refetch;
    harness.resetWriteCount();
    await page.getByRole('button', { name: 'Practice these cards' }).click();
    const practice = page.getByRole('dialog', { name: 'Practice these cards' });
    await expect(practice.getByText('époustouflant', { exact: true })).toBeVisible();
    await practice.getByRole('button', { name: 'Show answer' }).click();
    await expect(practice.getByText('breathtaking', { exact: true })).toBeVisible();
    await practice.getByRole('button', { name: 'Remembered', exact: true }).click();
    await expect(practice.getByRole('status')).toContainText('You remembered 1 of 1 cards');
    expect(harness.getWriteCount()).toBe(0);
  });

  test('hides the previous deck’s rows and clears bulk selection while a named deck loads', async ({ page, harness }) => {
    await page.route(url => url.pathname === '/api/srs/decks/21/named', route => route.fulfill({ json: [
      { deckId: 0, name: 'Default', totalCards: 4 }, { deckId: 73, name: 'Travel', totalCards: 0 },
    ] }));
    let releaseResponse = () => {};
    const heldResponse = new Promise<void>(resolve => { releaseResponse = resolve; });
    await page.route(url => url.pathname === '/api/srs/decks/21/cards' && url.searchParams.get('deckId') === '73', async route => {
      await heldResponse;
      await route.fulfill({ json: { languageId: 21, languageName: 'Français', deckTotalCards: 0, totalCount: 0, items: [] } });
    });

    try {
      await page.goto('/srs/decks/21');
      const selectAll = page.getByRole('checkbox', { name: 'Select all cards on this page' });
      await selectAll.check();
      await expect(page.getByTestId('srs-bulk-action-bar')).toBeVisible();

      await page.getByLabel('Card deck').selectOption('73');
      await expect(page.getByRole('heading', { name: 'Travel · Français' })).toBeVisible();
      await expect(page.getByRole('status').filter({ hasText: 'Loading cards...' })).toBeVisible();
      await expect(selectAll).toHaveCount(0);
      await expect(page.getByTestId('srs-bulk-action-bar')).toHaveCount(0);
    } finally {
      releaseResponse();
    }
    await expect(page.getByTestId('srs-deck-empty')).toBeVisible();
    expect(harness.getWriteCount()).toBe(0);
  });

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
    for (const theme of ['light', 'dark'] as const) {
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

  test('supports adding cards from saved terms or creating new terms, bulk selection, bulk actions, and bulk Undo with conflict feedback', async ({ page, harness }) => {
    await harness.openHome();

    const navToggle = page.getByRole('button', { name: 'Toggle navigation' });
    if (await navToggle.isVisible()) {
      await navToggle.click();
    }
    await page.locator('#srs-dropdown').click();
    await page.locator('.dropdown-menu.show').getByRole('link', { name: 'Flashcard decks' }).click();
    await expect(page).toHaveURL(/\/srs\/decks$/);

    const francaisCard = page.locator('.srs-deck-summary-card', { hasText: 'Français' });
    await francaisCard.getByRole('link', { name: 'Browse cards' }).click();
    await expect(page).toHaveURL(/\/srs\/decks\/21$/);

    // 1. Add card from saved term ("château")
    await page.getByRole('button', { name: '+ Add card' }).click();
    const addModal = page.getByTestId('srs-add-deck-card-modal');
    await expect(addModal).toBeVisible();
    await addModal.getByLabel(/Search saved Français terms/).fill('chateau');
    const chateauRow = addModal.locator('.list-group-item', { hasText: 'château' });
    await expect(chateauRow).toBeVisible();
    await chateauRow.getByRole('button', { name: 'Add card' }).click();

    await expect(addModal).toBeHidden();
    await expect(page.getByTestId('srs-deck-status-banner')).toContainText('Added card for "château".');
    await expect(page.getByTestId('srs-deck-card-detail')).toContainText('château');

    // Close detail on mobile/desktop before bulk selection
    const isMobile = page.viewportSize()!.width < 992;
    await page.getByTestId('srs-deck-card-detail').getByRole('button', { name: isMobile ? /Back to cards/ : 'Close' }).click();
    await expect(page).not.toHaveURL(/cardId=/);

    // 2. Open existing card from saved terms ("époustouflant")
    await page.getByRole('button', { name: '+ Add card' }).click();
    await expect(addModal).toBeVisible();
    await addModal.getByLabel(/Search saved Français terms/).fill('epoustouflant');
    const existingRow = addModal.locator('.list-group-item', { hasText: 'époustouflant' });
    await existingRow.getByRole('button', { name: 'Open card' }).click();
    await expect(addModal).toBeHidden();
    await expect(page).toHaveURL(/cardId=501/);
    await expect(page.getByTestId('srs-deck-status-banner')).toContainText('already exists — opened it');

    await page.getByTestId('srs-deck-card-detail').getByRole('button', { name: isMobile ? /Back to cards/ : 'Close' }).click();

    // 3. Create new term + card together ("lumière")
    await page.getByRole('button', { name: '+ Add card' }).click();
    await expect(addModal).toBeVisible();
    await addModal.getByRole('tab', { name: 'Create new term' }).click();
    await addModal.getByRole('textbox', { name: 'Term', exact: true }).fill('lumière');
    await addModal.getByLabel('Translation (optional)', { exact: true }).fill('light');
    await addModal.getByLabel('Example sentence (optional)', { exact: true }).fill('La lumière est vive.');
    await addModal.getByRole('button', { name: 'Create term & card' }).click();
    await expect(addModal).toBeHidden();
    await expect(page.getByTestId('srs-deck-status-banner')).toContainText('Created term and card for "lumière".');

    await page.getByTestId('srs-deck-card-detail').getByRole('button', { name: isMobile ? /Back to cards/ : 'Close' }).click();

    // 4. Bulk selection, bulk tagging, and bulk Undo
    const listContainer = isMobile ? page.locator('.d-lg-none') : page.locator('.srs-deck-table');
    await listContainer.getByLabel('Select époustouflant').check();
    await listContainer.getByLabel('Select silence').check();

    const bulkBar = page.getByTestId('srs-bulk-action-bar');
    await expect(bulkBar).toContainText('2 selected');

    for (const theme of ['light', 'dark', 'high-contrast-dark'] as const) {
      await selectTheme(page, theme);
      await expectPageFits(page);
    }
    await selectTheme(page, 'light');

    await bulkBar.getByLabel('Bulk tags').fill('focus');
    await bulkBar.getByRole('button', { name: 'Add tags' }).click();
    const bulkBanner = page.getByTestId('srs-bulk-result-banner');
    await expect(bulkBanner).toContainText('Added tags to 2 cards.');
    await expect(listContainer).toContainText('focus');

    await page.getByTestId('srs-bulk-undo-button').click();
    await expect(page.getByTestId('srs-deck-status-banner')).toContainText('Undid bulk action for 2 cards.');

    // 5. Bulk suspend + conflict notice on Undo
    await bulkBar.getByRole('button', { name: 'Suspend' }).click();
    await expect(bulkBanner).toContainText('Suspended 2 cards.');
    harness.setConflictOnNextUndo(503);
    await page.getByTestId('srs-bulk-undo-button').click();
    await expect(page.getByTestId('srs-deck-status-banner')).toContainText('Skipped 1 card that could not be restored (silence).');
  });
});
