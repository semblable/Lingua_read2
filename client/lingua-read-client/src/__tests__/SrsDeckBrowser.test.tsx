import '@testing-library/jest-dom';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { getInitialSettings, SettingsContext, type Settings } from '../contexts/SettingsContext';
import SrsBulkActionBar from '../components/srs/SrsBulkActionBar';
import SrsDeckBrowser from '../pages/SrsDeckBrowser';
import SrsDecks from '../pages/SrsDecks';
import { computeCardIsDue } from '../utils/srsDeckBrowserQuery';
import { ApiError } from '../utils/api/client';
import { getAllLanguages } from '../utils/api/languages';
import {
  bulkUpdateSrsDeckCards,
  createSrsDeckCard,
  getSrsCardInfo,
  getSrsDeckCards,
  getSrsDecks,
  getSrsDeckSavedTerms,
  getSrsDeckSettings,
  getSrsStats,
  suspendSrsCard,
  undoBulkSrsDeckCards,
  unsuspendSrsCard,
  updateSrsCard,
  updateSrsDeckSettings,
  type SrsBulkCardActionResult,
  type SrsBulkUndoResult,
  type SrsCardInfo,
  type SrsCreateDeckCardResult,
  type SrsDeckCardRow,
  type SrsDeckCardsPage,
  type SrsDeckSavedTermsPage,
} from '../utils/api/srs';
import {
  generateSrsCardExamples,
  generateSrsCardTranslations,
  getSrsCardExamples,
  previewSrsCard,
  saveSrsCardContent,
  type SrsCardPreview,
} from '../utils/api/srsCardContent';
import { clearLanguageVocabularyCache } from '../utils/readerLanguageVocabularyCache';

vi.mock('../utils/api/languages', () => ({
  getAllLanguages: vi.fn(),
}));

vi.mock('../utils/api/srsDeckTools', () => ({
  getSrsNamedDecks: async () => [{ deckId: 0, name: 'Default', totalCards: 0 }],
  getSrsSavedSearches: async () => [],
}));

vi.mock('../utils/api/srs', () => ({
  getSrsDecks: vi.fn(),
  getSrsDeckCards: vi.fn(),
  getSrsDeckSavedTerms: vi.fn(),
  createSrsDeckCard: vi.fn(),
  bulkUpdateSrsDeckCards: vi.fn(),
  undoBulkSrsDeckCards: vi.fn(),
  getSrsCardInfo: vi.fn(),
  updateSrsCard: vi.fn(),
  suspendSrsCard: vi.fn(),
  unsuspendSrsCard: vi.fn(),
  getSrsDeckSettings: vi.fn(),
  updateSrsDeckSettings: vi.fn(),
  getSrsStats: vi.fn(),
}));

vi.mock('../utils/api/srsCardContent', () => ({
  getSrsCardExamples: vi.fn(),
  previewSrsCard: vi.fn(),
  saveSrsCardContent: vi.fn(),
  generateSrsCardExamples: vi.fn(),
  generateSrsCardTranslations: vi.fn(),
}));

vi.mock('../utils/api/client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../utils/api/client')>()),
  fetchApi: vi.fn(),
}));

vi.mock('../utils/readerLanguageVocabularyCache', () => ({
  clearLanguageVocabularyCache: vi.fn(),
}));

const mockedGetAllLanguages = vi.mocked(getAllLanguages);
const mockedGetSrsDecks = vi.mocked(getSrsDecks);
const mockedGetSrsDeckCards = vi.mocked(getSrsDeckCards);
const mockedGetSrsDeckSavedTerms = vi.mocked(getSrsDeckSavedTerms);
const mockedCreateSrsDeckCard = vi.mocked(createSrsDeckCard);
const mockedBulkUpdateSrsDeckCards = vi.mocked(bulkUpdateSrsDeckCards);
const mockedUndoBulkSrsDeckCards = vi.mocked(undoBulkSrsDeckCards);
const mockedGetSrsCardInfo = vi.mocked(getSrsCardInfo);
const mockedUpdateSrsCard = vi.mocked(updateSrsCard);
const mockedSuspendSrsCard = vi.mocked(suspendSrsCard);
const mockedUnsuspendSrsCard = vi.mocked(unsuspendSrsCard);
const mockedGetSrsDeckSettings = vi.mocked(getSrsDeckSettings);
const mockedPreviewSrsCard = vi.mocked(previewSrsCard);
const mockedGetSrsCardExamples = vi.mocked(getSrsCardExamples);
const mockedSaveSrsCardContent = vi.mocked(saveSrsCardContent);
const mockedClearVocabularyCache = vi.mocked(clearLanguageVocabularyCache);
const mockedUpdateSrsDeckSettings = vi.mocked(updateSrsDeckSettings);
const mockedGetSrsStats = vi.mocked(getSrsStats);
const mockedGenerateExamples = vi.mocked(generateSrsCardExamples);
const mockedGenerateTranslations = vi.mocked(generateSrsCardTranslations);

const defaultLanguages = [
  { languageId: 1, name: 'Spanish', code: 'es', dictionaries: [] },
  { languageId: 2, name: 'French', code: 'fr', dictionaries: [] },
];

const sampleRow = (overrides: Partial<SrsDeckCardRow> = {}): SrsDeckCardRow => ({
  srsCardReviewId: 101,
  wordId: 11,
  term: 'sanção',
  translation: 'sanction',
  wordStatus: 2,
  stage: 'review',
  isDue: true,
  isBuried: false,
  isSuspended: false,
  suspendReason: null,
  buriedUntil: null,
  nextReviewAt: '2026-11-16T08:00:00Z',
  createdAt: '2026-10-01T08:00:00Z',
  tags: 'verb,core',
  flag: 2,
  isLeech: false,
  exampleSentenceDisabled: false,
  savedExampleCount: 1,
  ...overrides,
});

const samplePage = (overrides: Partial<SrsDeckCardsPage> = {}): SrsDeckCardsPage => ({
  languageId: 1,
  languageName: 'Spanish',
  languageCode: 'es',
  deckTotalCards: 12,
  dueCount: 4,
  availableTodayCount: 3,
  totalCount: 1,
  page: 1,
  pageSize: 25,
  totalPages: 1,
  availableTags: ['verb', 'core', 'leech'],
  items: [sampleRow()],
  ...overrides,
});

const sampleCardInfo = (overrides: Partial<SrsCardInfo> = {}): SrsCardInfo => ({
  srsCardReviewId: 101,
  wordId: 11,
  term: 'sanção',
  translation: 'sanction',
  languageId: 1,
  languageName: 'Spanish',
  wordStatus: 2,
  state: 'review',
  createdAt: '2026-10-01T08:00:00Z',
  firstReviewedAt: '2026-10-02T08:00:00Z',
  lastReviewedAt: '2026-11-10T08:00:00Z',
  nextReviewAt: '2026-11-16T08:00:00Z',
  interval: 6,
  repetitions: 3,
  lapses: 0,
  stability: 7.2,
  difficulty: 4.5,
  retrievability: 0.91,
  isSuspended: false,
  suspendReason: null,
  buriedUntil: null,
  flag: 2,
  tags: 'verb,core',
  phraseCount: 1,
  totalLogCount: 1,
  history: [],
  ...overrides,
});

const samplePreview = (overrides: Partial<SrsCardPreview> = {}): SrsCardPreview => ({
  srsCardReviewId: 101,
  wordId: 11,
  term: 'sanção',
  translation: 'sanction',
  languageId: 1,
  languageCode: 'es',
  characterSubstitutions: null,
  cardType: 'mixed',
  exampleSentenceDisplay: 'front',
  exampleSentenceDisabled: false,
  selectedExamplePhraseId: 201,
  primaryExamplePhraseId: 201,
  primaryExample: { srsPhraseId: 201, sentence: 'La sanção es clara.', textTitle: 'Story 1' },
  phrases: [{ srsPhraseId: 201, sentence: 'La sanção es clara.', textTitle: 'Story 1' }],
  clozeSentence: 'La ___ es clara.',
  fallsBackToTranslation: false,
  ...overrides,
});

function renderDeckRoutes(initialEntries: string[], settingsOverrides: Partial<Settings> = {}) {
  const router = createMemoryRouter(
    [
      { path: '/srs/decks', element: <SrsDecks /> },
      { path: '/srs/decks/:languageId', element: <SrsDeckBrowser /> },
      { path: '/srs', element: <div>Review page</div> },
    ],
    { initialEntries }
  );

  const utils = render(
    <SettingsContext.Provider
      value={{
        settings: {
          ...getInitialSettings(),
          translationTargetLanguageCode: 'EN',
          wordTranslationProvider: 'deepl',
          srsCardType: 'mixed',
          srsExampleSentenceDisplay: 'front',
          ...settingsOverrides,
        },
        updateSetting: vi.fn(),
        loadingSettings: false,
        errorSettings: null,
        refetchSettings: async () => {},
      }}
    >
      <RouterProvider router={router} />
    </SettingsContext.Provider>
  );

  return { router, ...utils };
}

describe('SrsDeckBrowser & SrsDecks', () => {
  beforeEach(() => {
    vi.resetAllMocks();
    mockedGetAllLanguages.mockResolvedValue(defaultLanguages as never);
    mockedGetSrsDecks.mockResolvedValue([
      { languageId: 1, languageName: 'Spanish', languageCode: 'es', totalCards: 12, dueCount: 4, availableTodayCount: 3 },
      { languageId: 2, languageName: 'French', languageCode: 'fr', totalCards: 5, dueCount: 0, availableTodayCount: 0 },
    ]);
    mockedGetSrsDeckCards.mockResolvedValue(samplePage());
    mockedGetSrsDeckSavedTerms.mockResolvedValue({
      languageId: 1,
      totalCount: 0,
      page: 1,
      pageSize: 20,
      totalPages: 0,
      items: [],
    });
    mockedCreateSrsDeckCard.mockResolvedValue({
      created: true,
      alreadyExisted: false,
      wordCreated: false,
      card: sampleRow(),
    });
    mockedBulkUpdateSrsDeckCards.mockResolvedValue({
      operationId: 'op-default',
      action: 'add_tags',
      requestedCount: 1,
      affectedCount: 1,
      skippedCount: 0,
      affectedCardIds: [101],
      skipped: [],
      canUndo: true,
      replayed: false,
    });
    mockedUndoBulkSrsDeckCards.mockResolvedValue({
      operationId: 'op-default',
      action: 'add_tags',
      undoneCount: 1,
      conflictCount: 0,
      undoneCardIds: [101],
      conflicts: [],
      alreadyUndone: false,
    });
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo());
    mockedPreviewSrsCard.mockResolvedValue(samplePreview());
    mockedGetSrsCardExamples.mockResolvedValue({
      translation: 'sanction',
      selectedExamplePhraseId: 201,
      exampleSentenceDisabled: false,
      saved: [{ srsPhraseId: 201, sentence: 'La sanção es clara.', textTitle: 'Story 1' }],
      sources: [],
    });
    mockedGetSrsDeckSettings.mockResolvedValue({} as never);
    mockedUpdateSrsDeckSettings.mockResolvedValue({} as never);
    mockedGetSrsStats.mockResolvedValue({} as never);
    mockedGenerateExamples.mockResolvedValue([]);
    mockedGenerateTranslations.mockResolvedValue([] as never);
  });

  afterEach(() => {
    cleanup();
  });

  it('lists decks with separate total, due, and available-today counts and opens a 0-due deck', async () => {
    const { router } = renderDeckRoutes(['/srs/decks']);

    expect(await screen.findByText('Spanish')).toBeInTheDocument();
    expect(screen.getByText('French')).toBeInTheDocument();
    const frenchCard = screen.getByText('French').closest('.srs-deck-summary-card') as HTMLElement;
    expect(within(frenchCard).getByText('Total cards')).toBeInTheDocument();
    expect(within(frenchCard).getByText('Due')).toBeInTheDocument();
    expect(within(frenchCard).getByText('Available to study today')).toBeInTheDocument();
    expect(within(frenchCard).getAllByText('0')).toHaveLength(2);

    const spanishCard = screen.getByText('Spanish').closest('.srs-deck-summary-card') as HTMLElement;
    expect(within(spanishCard).getByText('3')).toBeInTheDocument();

    const browseLinks = screen.getAllByRole('link', { name: 'Browse cards' });
    expect(browseLinks[1]).toHaveAttribute('href', '/srs/decks/2');
    fireEvent.click(browseLinks[1]);

    await waitFor(() => expect(router.state.location.pathname).toBe('/srs/decks/2'));
    expect(mockedGetSrsDeckCards).toHaveBeenCalledWith(2, expect.any(Object), expect.any(AbortSignal));
  });

  it('shows empty-collection message on /srs/decks when no decks exist', async () => {
    mockedGetSrsDecks.mockResolvedValueOnce([]);
    renderDeckRoutes(['/srs/decks']);

    expect(await screen.findByText('No flashcard decks yet')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Go to Library' })).toHaveAttribute('href', '/library');
  });

  it('restores filters, search, sort, page, and selected card from URL query params', async () => {
    renderDeckRoutes([
      '/srs/decks/1?q=san%C3%A7%C3%A3o&stage=review,learning&availability=buried&tags=verb,core&flag=2&leech=1&missingTranslation=1&example=none&sort=term_asc&page=2&cardId=101',
    ]);

    await waitFor(() => {
      expect(mockedGetSrsDeckCards).toHaveBeenCalledWith(
        1,
        {
          search: 'sanção',
          stage: ['review', 'learning'],
          availability: 'buried',
          tags: ['verb', 'core'],
          flag: '2',
          leech: true,
          missingTranslation: true,
          exampleState: 'none',
          sortBy: 'term_asc',
          page: 2,
          pageSize: 50,
        },
        expect.any(AbortSignal)
      );
    });

    expect(screen.getByLabelText('Search term or translation')).toHaveValue('sanção');
    expect(screen.getByLabelText('Sort by')).toHaveValue('term_asc');
    expect(await screen.findByTestId('srs-deck-card-detail')).toBeInTheDocument();
  });

  it('renders distinct empty deck, no matches, deck 404, card 404, and wrong-language states', async () => {
    mockedGetSrsDeckCards.mockResolvedValueOnce(
      samplePage({ deckTotalCards: 0, dueCount: 0, availableTodayCount: 0, totalCount: 0, items: [] })
    );
    const { unmount } = renderDeckRoutes(['/srs/decks/1']);
    expect(await screen.findByText('This deck is empty')).toBeInTheDocument();
    unmount();

    mockedGetSrsDeckCards.mockResolvedValueOnce(samplePage({ totalCount: 0, items: [] }));
    const r2 = renderDeckRoutes(['/srs/decks/1?q=zz']);
    expect(await screen.findByText('No matching cards')).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'Clear filters' }).length).toBeGreaterThan(0);
    r2.unmount();

    mockedGetSrsDeckCards.mockRejectedValueOnce(new ApiError('Not found', 404));
    const r3 = renderDeckRoutes(['/srs/decks/999']);
    expect(await screen.findByText(/This language deck could not be found/)).toBeInTheDocument();
    r3.unmount();

    mockedGetSrsCardInfo.mockRejectedValueOnce(new ApiError('Not found', 404));
    const r4 = renderDeckRoutes(['/srs/decks/1?cardId=999']);
    expect(await screen.findByTestId('srs-deck-card-unavailable')).toBeInTheDocument();
    r4.unmount();

    mockedPreviewSrsCard.mockClear();
    mockedGetSrsCardInfo.mockResolvedValueOnce(sampleCardInfo({ languageId: 2, languageName: 'French', term: 'bonjour' }));
    renderDeckRoutes(['/srs/decks/1?cardId=555']);
    const wrongLang = await screen.findByTestId('srs-deck-card-wrong-language');
    expect(wrongLang).toHaveTextContent('French deck');
    expect(within(wrongLang).getByRole('link', { name: 'Open in French deck' })).toHaveAttribute('href', '/srs/decks/2?cardId=555');
    expect(mockedPreviewSrsCard).not.toHaveBeenCalled();
  });

  it('recovers when current page exceeds totalPages', async () => {
    mockedGetSrsDeckCards
      .mockResolvedValueOnce(samplePage({ page: 3, totalPages: 2, totalCount: 30 }))
      .mockResolvedValueOnce(samplePage({ page: 2, totalPages: 2, totalCount: 30 }));

    const { router } = renderDeckRoutes(['/srs/decks/1?page=3']);

    await waitFor(() => expect(router.state.location.search).toContain('page=2'));

    // Also resets page>1 back to page=1 when results drop to 0 pages
    mockedGetSrsDeckCards
      .mockResolvedValueOnce(samplePage({ page: 2, totalPages: 0, totalCount: 0, items: [] }))
      .mockResolvedValueOnce(samplePage({ page: 1, totalPages: 0, totalCount: 0, items: [] }));
    const rEmpty = renderDeckRoutes(['/srs/decks/1?q=none&page=2']);
    await waitFor(() => expect(rEmpty.router.state.location.search).not.toContain('page=2'));
    rEmpty.unmount();
  });

  it('previews Mixed Cloze/Translation, Examples turned off, and Falls back to translation without writing', async () => {
    mockedPreviewSrsCard.mockResolvedValueOnce(samplePreview({ cardType: 'mixed', clozeSentence: 'La ___ es clara.' }));
    const r1 = renderDeckRoutes(['/srs/decks/1?cardId=101']);

    const preview = await screen.findByTestId('srs-card-preview');
    expect(within(preview).getByText(/La ___ es clara\./)).toBeInTheDocument();
    fireEvent.click(within(preview).getByRole('button', { name: 'Show answer' }));
    expect(within(preview).getByText('sanction')).toBeInTheDocument();

    fireEvent.click(within(preview).getByRole('button', { name: 'Translation' }));
    expect(within(preview).getByRole('button', { name: 'Show answer' })).toBeInTheDocument();
    expect(within(preview).queryByText(/La ___ es clara\./)).not.toBeInTheDocument();

    expect(mockedSaveSrsCardContent).not.toHaveBeenCalled();
    expect(mockedUpdateSrsCard).not.toHaveBeenCalled();
    r1.unmount();

    mockedPreviewSrsCard.mockResolvedValueOnce(
      samplePreview({ exampleSentenceDisabled: true, fallsBackToTranslation: false, clozeSentence: null, primaryExample: undefined })
    );
    const r2 = renderDeckRoutes(['/srs/decks/1?cardId=101']);
    expect(await screen.findByTestId('srs-preview-examples-off')).toBeInTheDocument();
    expect(screen.queryByTestId('srs-preview-fallback')).not.toBeInTheDocument();
    r2.unmount();

    mockedPreviewSrsCard.mockResolvedValueOnce(
      samplePreview({ exampleSentenceDisabled: false, fallsBackToTranslation: true, clozeSentence: null, primaryExample: undefined, phrases: [] })
    );
    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    expect(await screen.findByTestId('srs-preview-fallback')).toBeInTheDocument();
    expect(screen.queryByTestId('srs-preview-examples-off')).not.toBeInTheDocument();
  });

  it('shows reader-sync note, toggles read-only editor preview, invalidates reader cache on save, and recovers page focus', async () => {
    mockedSaveSrsCardContent.mockResolvedValueOnce({
      translation: 'penalty',
      selectedExamplePhraseId: 201,
      primaryExamplePhraseId: 201,
      phrases: [{ srsPhraseId: 201, sentence: 'La sanção es clara.', textTitle: 'Story 1' }],
    });

    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));

    const editor = await screen.findByTestId('srs-inline-card-editor');
    expect(within(editor).getByText('Saving a translation also updates this term in the reader.')).toBeInTheDocument();

    const translationBox = within(editor).getByLabelText('Translation');
    fireEvent.change(translationBox, { target: { value: 'penalty' } });

    mockedPreviewSrsCard.mockClear();
    fireEvent.click(within(editor).getByRole('button', { name: 'Preview' }));
    const editorPreview = await within(editor).findByTestId('srs-card-preview');
    await waitFor(() => expect(mockedPreviewSrsCard).toHaveBeenCalledWith(101, {}, expect.any(AbortSignal)));
    fireEvent.click(within(editorPreview).getByRole('button', { name: 'Show answer' }));
    expect(within(editorPreview).getByText('penalty')).toBeInTheDocument();
    expect(mockedSaveSrsCardContent).not.toHaveBeenCalled();

    fireEvent.click(within(editor).getByRole('button', { name: 'Save changes' }));

    await waitFor(() =>
      expect(mockedSaveSrsCardContent).toHaveBeenCalledWith(
        101,
        expect.objectContaining({ translation: 'penalty', expectedTranslation: 'sanction' })
      )
    );
    await waitFor(() => expect(screen.queryByTestId('srs-inline-card-editor')).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'Edit card' })).toHaveFocus();
  });

  it('invalidates the reader vocabulary cache when saving a card translation through srsCardContent', async () => {
    const { fetchApi } = await import('../utils/api/client');
    vi.mocked(fetchApi).mockResolvedValueOnce({
      translation: 'penalty',
      selectedExamplePhraseId: 201,
      primaryExamplePhraseId: 201,
      phrases: [],
    });
    const actualCardContent = await vi.importActual<typeof import('../utils/api/srsCardContent')>('../utils/api/srsCardContent');
    await actualCardContent.saveSrsCardContent(101, { translation: 'penalty', expectedTranslation: 'sanction' });
    expect(mockedClearVocabularyCache).toHaveBeenCalledTimes(1);
  });

  it('handles 409 conflicts (compare, reload, keep draft & retry) and failed saves without losing the draft', async () => {
    const latestOnServer = {
      translation: 'server edit',
      selectedExamplePhraseId: 201,
      exampleSentenceDisabled: false,
      saved: [{ srsPhraseId: 201, sentence: 'La sanção es clara.', textTitle: 'Story 1' }],
      sources: [],
    };
    mockedGetSrsCardExamples
      .mockResolvedValueOnce({
        translation: 'sanction',
        selectedExamplePhraseId: 201,
        exampleSentenceDisabled: false,
        saved: [{ srsPhraseId: 201, sentence: 'La sanção es clara.', textTitle: 'Story 1' }],
        sources: [],
      })
      .mockResolvedValueOnce(latestOnServer)
      .mockResolvedValueOnce(latestOnServer);
    mockedSaveSrsCardContent
      .mockRejectedValueOnce(new ApiError('Conflict', 409, { message: 'Another edit changed the translation.' }))
      .mockRejectedValueOnce(new ApiError('Conflict', 409, { message: 'Another edit changed the translation.' }))
      .mockResolvedValueOnce({
        translation: 'my new edit',
        selectedExamplePhraseId: 201,
        primaryExamplePhraseId: 201,
        phrases: [{ srsPhraseId: 201, sentence: 'La sanção es clara.' }],
      });

    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');

    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'my new edit' } });
    fireEvent.click(within(editor).getByRole('button', { name: 'Save changes' }));

    const conflictAlert = await within(editor).findByTestId('srs-editor-conflict-alert');
    expect(conflictAlert).toHaveTextContent('server edit');
    expect(conflictAlert).toHaveTextContent('my new edit');

    // Reload current values clears conflict and adopts server value
    fireEvent.click(within(conflictAlert).getByRole('button', { name: 'Reload current values' }));
    expect(within(editor).getByLabelText('Translation')).toHaveValue('server edit');

    // Trigger another conflict to exercise Keep my draft & retry
    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'my new edit' } });
    fireEvent.click(within(editor).getByRole('button', { name: 'Save changes' }));
    const conflictAlert2 = await within(editor).findByTestId('srs-editor-conflict-alert');

    fireEvent.click(within(conflictAlert2).getByRole('button', { name: 'Keep my draft & retry' }));
    expect(within(editor).getByLabelText('Translation')).toHaveValue('my new edit');

    fireEvent.click(within(editor).getByRole('button', { name: 'Save changes' }));
    await waitFor(() =>
      expect(mockedSaveSrsCardContent).toHaveBeenLastCalledWith(
        101,
        expect.objectContaining({ translation: 'my new edit', expectedTranslation: 'server edit' })
      )
    );

    // Offline / failed save keeps draft visible
    const onlineDescriptor = Object.getOwnPropertyDescriptor(window.navigator, 'onLine');
    Object.defineProperty(window.navigator, 'onLine', { configurable: true, get: () => false });
    try {
      mockedSaveSrsCardContent.mockRejectedValueOnce(new Error('Failed to fetch'));
      fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
      const editor2 = await screen.findByTestId('srs-inline-card-editor');
      fireEvent.change(within(editor2).getByLabelText('Translation'), { target: { value: 'offline draft' } });
      fireEvent.click(within(editor2).getByRole('button', { name: 'Save changes' }));

      expect(await within(editor2).findByText(/your draft has been kept/i)).toBeInTheDocument();
      expect(within(editor2).getByLabelText('Translation')).toHaveValue('offline draft');
    } finally {
      if (onlineDescriptor) {
        Object.defineProperty(window.navigator, 'onLine', onlineDescriptor);
      } else {
        delete (window.navigator as { onLine?: boolean }).onLine;
      }
    }
  });

  it('explains when a saved edit removes the card from active filters without clearing filters', async () => {
    mockedGetSrsDeckCards
      .mockResolvedValueOnce(samplePage({ items: [sampleRow({ translation: '' })] }))
      .mockResolvedValueOnce(samplePage({ totalCount: 0, items: [] }));
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo({ translation: '' }));
    mockedGetSrsCardExamples.mockResolvedValue({
      translation: '',
      selectedExamplePhraseId: 201,
      exampleSentenceDisabled: false,
      saved: [{ srsPhraseId: 201, sentence: 'La sanção es clara.' }],
      sources: [],
    });
    mockedSaveSrsCardContent.mockResolvedValueOnce({
      translation: 'now translated',
      selectedExamplePhraseId: 201,
      primaryExamplePhraseId: 201,
      phrases: [{ srsPhraseId: 201, sentence: 'La sanção es clara.' }],
    });

    const { router } = renderDeckRoutes(['/srs/decks/1?missingTranslation=1&cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));

    const editor = await screen.findByTestId('srs-inline-card-editor');
    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'now translated' } });
    fireEvent.click(within(editor).getByRole('button', { name: 'Save changes' }));

    const banner = await screen.findByTestId('srs-deck-status-banner');
    expect(banner).toHaveTextContent('it now has a translation');
    expect(router.state.location.search).toContain('missingTranslation=1');
  });

  it('applies guarded tag add/remove, flag change, manual suspend/resume, and hides Resume for status-driven suspension', async () => {
    mockedUpdateSrsCard.mockResolvedValue({ flag: 4, tags: 'verb,core,literary', isLeech: false });
    mockedSuspendSrsCard.mockResolvedValue({ message: 'Card suspended.' });
    mockedUnsuspendSrsCard.mockResolvedValue({ message: 'Card unsuspended.' });

    const r1 = renderDeckRoutes(['/srs/decks/1?cardId=101']);
    const detail = await screen.findByTestId('srs-deck-card-detail');

    fireEvent.change(within(detail).getByLabelText('Flag'), { target: { value: '4' } });
    await waitFor(() => expect(mockedUpdateSrsCard).toHaveBeenCalledWith(101, { flag: 4 }));
    await screen.findByText(/Updated flag on "sanção"/);

    fireEvent.change(within(detail).getByLabelText('Add tag'), { target: { value: 'literary' } });
    fireEvent.click(within(detail).getByRole('button', { name: 'Add tag' }));
    await waitFor(() => expect(mockedUpdateSrsCard).toHaveBeenCalledWith(101, { addTags: ['literary'] }));
    await screen.findByText(/Added tag "literary"/);

    fireEvent.click(within(detail).getByRole('button', { name: 'Remove tag core' }));
    await waitFor(() => expect(mockedUpdateSrsCard).toHaveBeenCalledWith(101, { removeTags: ['core'] }));
    await screen.findByText(/Removed tag "core"/);

    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo({ isSuspended: true, suspendReason: 'manual' }));
    fireEvent.click(within(detail).getByRole('button', { name: 'Suspend' }));
    await waitFor(() => expect(mockedSuspendSrsCard).toHaveBeenCalledWith(101));
    await screen.findByText(/Suspended "sanção"/);

    const resumeBtn = await within(detail).findByRole('button', { name: 'Resume card' });
    await waitFor(() => expect(resumeBtn).toBeEnabled());
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo({ isSuspended: false, suspendReason: null }));
    fireEvent.click(resumeBtn);
    await waitFor(() => expect(mockedUnsuspendSrsCard).toHaveBeenCalledWith(101));
    await screen.findByText(/Resumed "sanção"/);
    r1.unmount();

    mockedGetSrsCardInfo.mockResolvedValueOnce(
      sampleCardInfo({ isSuspended: true, suspendReason: 'ignored', wordStatus: 6 })
    );
    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    expect(await screen.findByTestId('srs-status-suspension-notice')).toHaveTextContent('Change the word’s status in the reader');
    expect(screen.queryByRole('button', { name: 'Resume card' })).not.toBeInTheDocument();
  });

  it('guards unsaved drafts on Cancel, card switch, deck link, Back, and beforeunload, with Keep editing focus return', async () => {
    mockedGetSrsDeckCards.mockResolvedValue(
      samplePage({
        totalCount: 2,
        items: [
          sampleRow({ srsCardReviewId: 101, term: 'sanção' }),
          sampleRow({ srsCardReviewId: 102, wordId: 12, term: 'livro', translation: 'book' }),
        ],
      })
    );

    const { router } = renderDeckRoutes(['/srs/decks', '/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');
    const translationInput = within(editor).getByLabelText('Translation');
    fireEvent.change(translationInput, { target: { value: 'unsaved draft' } });

    // 1. beforeunload prevents unload while dirty
    const unloadEvent = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(unloadEvent);
    expect(unloadEvent.defaultPrevented).toBe(true);

    // 2. Cancel opens confirm modal; Keep editing restores draft & focus
    fireEvent.click(within(editor).getByRole('button', { name: 'Cancel' }));
    const modal = await screen.findByRole('dialog');
    expect(within(modal).getByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(within(modal).getByRole('button', { name: 'Keep editing' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(within(editor).getByLabelText('Translation')).toHaveValue('unsaved draft');
    await waitFor(() => expect(within(editor).getByLabelText('Translation')).toHaveFocus());

    // 3. Selecting another card prompts guard
    const desktopTable = screen.getByRole('table');
    fireEvent.click(within(desktopTable).getByRole('button', { name: 'livro' }));
    const switchModal = await screen.findByRole('dialog');
    fireEvent.click(within(switchModal).getByRole('button', { name: 'Keep editing' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(router.state.location.search).toContain('cardId=101');

    // 3b. Deck link ("← Flashcard decks") prompts guard; Keep editing keeps draft & card
    fireEvent.click(screen.getByRole('link', { name: '← Flashcard decks' }));
    const deckModal = await screen.findByRole('dialog');
    fireEvent.click(within(deckModal).getByRole('button', { name: 'Keep editing' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(router.state.location.pathname).toBe('/srs/decks/1');

    // 4. Router Back triggers blocker; Discard changes completes Back navigation
    await act(async () => {
      void router.navigate(-1);
    });
    const backModal = await screen.findByRole('dialog');
    fireEvent.click(within(backModal).getByRole('button', { name: 'Discard changes' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/srs/decks'));
  });

  it('keeps unsaved manual-example edits dirty when toggling away and back, and handles empty manual preview', async () => {
    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');

    // Switch to manual, edit it, switch back to saved radio, then back to manual -> still dirty!
    fireEvent.click(within(editor).getByRole('radio', { name: 'Write or edit an example' }));
    const manualBox = within(editor).getByLabelText('Write an example sentence');
    fireEvent.change(manualBox, { target: { value: 'Mi sanção nueva.' } });
    fireEvent.click(within(editor).getByRole('radio', { name: /La sanção es clara/ }));
    fireEvent.click(within(editor).getByRole('radio', { name: 'Write or edit an example' }));

    fireEvent.click(within(editor).getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Keep editing' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    // Clearing manual input while previewing shows empty-draft hint instead of old saved example
    fireEvent.change(within(editor).getByLabelText('Write an example sentence'), { target: { value: '   ' } });
    fireEvent.click(within(editor).getByRole('button', { name: 'Preview' }));
    expect(within(editor).getByText('Type an example sentence above to preview it.')).toBeInTheDocument();
  });

  it('reverts unapplied search input when Keep editing cancels a debounced search while dirty', async () => {
    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');
    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'dirty translation' } });

    const searchBox = screen.getByLabelText('Search term or translation');
    fireEvent.change(searchBox, { target: { value: 'pending search' } });

    const modal = await screen.findByRole('dialog', {}, { timeout: 2000 });
    fireEvent.click(within(modal).getByRole('button', { name: 'Keep editing' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(searchBox).toHaveValue('');
  });

  it('preserves trailing spaces in Search and trailing commas/spaces in Tags across debounced URL sync', async () => {
    renderDeckRoutes(['/srs/decks/1']);
    await screen.findByRole('table');

    const searchBox = screen.getByLabelText('Search term or translation');
    fireEvent.change(searchBox, { target: { value: 'el ' } });
    await waitFor(() => {
      expect(mockedGetSrsDeckCards).toHaveBeenCalledWith(
        1,
        expect.objectContaining({ search: 'el' }),
        expect.any(AbortSignal)
      );
    });
    expect(searchBox).toHaveValue('el ');

    fireEvent.change(searchBox, { target: { value: 'el gato' } });
    await waitFor(() => {
      expect(mockedGetSrsDeckCards).toHaveBeenCalledWith(
        1,
        expect.objectContaining({ search: 'el gato' }),
        expect.any(AbortSignal)
      );
    });
    expect(searchBox).toHaveValue('el gato');

    fireEvent.click(screen.getByRole('button', { name: 'Filters' }));
    const tagBox = screen.getByLabelText('Tag (exact, comma-separated)');
    fireEvent.change(tagBox, { target: { value: 'leech, ' } });
    await waitFor(() => {
      expect(mockedGetSrsDeckCards).toHaveBeenCalledWith(
        1,
        expect.objectContaining({ tags: ['leech'] }),
        expect.any(AbortSignal)
      );
    });
    expect(tagBox).toHaveValue('leech, ');

    fireEvent.change(tagBox, { target: { value: 'leech, verb' } });
    await waitFor(() => {
      expect(mockedGetSrsDeckCards).toHaveBeenCalledWith(
        1,
        expect.objectContaining({ tags: ['leech', 'verb'] }),
        expect.any(AbortSignal)
      );
    });
    expect(tagBox).toHaveValue('leech, verb');
  });

  it('prevents dirty search debounce from clobbering an active card-switch pendingAction', async () => {
    mockedGetSrsDeckCards.mockResolvedValue(
      samplePage({
        totalCount: 2,
        items: [
          sampleRow({ srsCardReviewId: 101, term: 'sanção' }),
          sampleRow({ srsCardReviewId: 102, wordId: 12, term: 'livro', translation: 'book' }),
        ],
      })
    );

    const { router } = renderDeckRoutes(['/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');
    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'unsaved draft' } });

    const searchBox = screen.getByLabelText('Search term or translation');
    fireEvent.change(searchBox, { target: { value: 'pending search' } });

    const desktopTable = screen.getByRole('table');
    fireEvent.click(within(desktopTable).getByRole('button', { name: 'livro' }));
    const modal = await screen.findByRole('dialog');

    // Wait past the 300ms debounce timer so it fires while the modal is already open
    await new Promise(resolve => setTimeout(resolve, 400));

    fireEvent.click(within(modal).getByRole('button', { name: 'Discard changes' }));
    await waitFor(() => expect(router.state.location.search).toContain('cardId=102'));
    expect(router.state.location.search).not.toContain('q=pending');
    expect(searchBox).toHaveValue('');
  });

  it('resets tagInput when switching cards and isolates stale async mutation errors', async () => {
    let rejectFlagUpdate!: (err: Error) => void;
    mockedUpdateSrsCard.mockImplementationOnce(
      () => new Promise((_, reject) => { rejectFlagUpdate = reject; })
    );
    mockedGetSrsDeckCards.mockResolvedValue(
      samplePage({
        totalCount: 2,
        items: [
          sampleRow({ srsCardReviewId: 101, term: 'sanção' }),
          sampleRow({ srsCardReviewId: 102, wordId: 12, term: 'livro', translation: 'book' }),
        ],
      })
    );
    mockedGetSrsCardInfo.mockImplementation(async (id) =>
      id === 102
        ? sampleCardInfo({ srsCardReviewId: 102, wordId: 12, term: 'livro', translation: 'book' })
        : sampleCardInfo()
    );

    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    const detail = await screen.findByTestId('srs-deck-card-detail');
    fireEvent.change(within(detail).getByLabelText('Add tag'), { target: { value: 'unsent-tag' } });

    // Start async flag mutation on card 101
    fireEvent.change(within(detail).getByLabelText('Flag'), { target: { value: '4' } });

    // Switch to card 102 before card 101 mutation settles
    const desktopTable = screen.getByRole('table');
    fireEvent.click(within(desktopTable).getByRole('button', { name: 'livro' }));

    const nextDetail = await screen.findByTestId('srs-deck-card-detail');
    await waitFor(() => expect(within(nextDetail).getByRole('heading', { name: 'livro' })).toBeInTheDocument());
    expect(within(nextDetail).getByLabelText('Add tag')).toHaveValue('');

    // Reject late card 101 mutation
    await act(async () => {
      rejectFlagUpdate(new Error('Card 101 flag failed'));
    });
    expect(screen.queryByText('Card 101 flag failed')).not.toBeInTheDocument();
  });

  it('shows exclusion banner when suspending a buried card under availability=buried and never renders Due + Suspended together', async () => {
    const buriedRow = sampleRow({
      srsCardReviewId: 101,
      isBuried: true,
      isDue: false,
      isSuspended: false,
      buriedUntil: '2099-01-01T00:00:00Z',
      nextReviewAt: '2020-01-01T00:00:00Z',
    });
    mockedGetSrsDeckCards
      .mockResolvedValueOnce(samplePage({ items: [buriedRow] }))
      .mockResolvedValueOnce(samplePage({ totalCount: 0, items: [] }));
    mockedGetSrsCardInfo
      .mockResolvedValueOnce(
        sampleCardInfo({
          isSuspended: false,
          buriedUntil: '2099-01-01T00:00:00Z',
          nextReviewAt: '2020-01-01T00:00:00Z',
        })
      )
      .mockResolvedValueOnce(
        sampleCardInfo({
          isSuspended: true,
          suspendReason: 'manual',
          buriedUntil: '2099-01-01T00:00:00Z',
          nextReviewAt: '2020-01-01T00:00:00Z',
        })
      );
    mockedSuspendSrsCard.mockResolvedValue({ message: 'Card suspended.' });

    renderDeckRoutes(['/srs/decks/1?availability=buried&cardId=101']);
    const detail = await screen.findByTestId('srs-deck-card-detail');
    fireEvent.click(within(detail).getByRole('button', { name: 'Suspend' }));

    const banner = await screen.findByTestId('srs-deck-status-banner');
    expect(banner).toHaveTextContent('it is not buried');

    await waitFor(() => expect(within(detail).getByText(/Suspended \(manual\)/)).toBeInTheDocument());
    expect(within(detail).queryByText('Due')).not.toBeInTheDocument();
    expect(within(detail).queryByText('Buried')).not.toBeInTheDocument();
  });

  it('preserves card details and renders preview errors inside SrsCardPreview', async () => {
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo());
    mockedPreviewSrsCard
      .mockRejectedValueOnce(new Error('Preview service down'))
      .mockResolvedValueOnce(samplePreview());

    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    const detail = await screen.findByTestId('srs-deck-card-detail');
    expect(within(detail).getByRole('heading', { name: 'sanção' })).toBeInTheDocument();
    expect(within(detail).getByRole('button', { name: 'Edit card' })).toBeInTheDocument();

    const preview = within(detail).getByTestId('srs-card-preview');
    expect(within(preview).getByText('Preview service down')).toBeInTheDocument();

    fireEvent.click(within(preview).getByRole('button', { name: 'Retry' }));
    expect(await within(preview).findByText(/La ___ es clara\./)).toBeInTheDocument();
  });

  it('shows Resume button for known-suspended cards when srsKnownCardAction is keep and hides it when suspend', async () => {
    mockedGetSrsCardInfo.mockResolvedValue(
      sampleCardInfo({ wordStatus: 5, isSuspended: true, suspendReason: 'known' })
    );

    const rKeep = renderDeckRoutes(['/srs/decks/1?cardId=101'], { srsKnownCardAction: 'keep' });
    const detailKeep = await screen.findByTestId('srs-deck-card-detail');
    expect(within(detailKeep).getByRole('button', { name: 'Resume card' })).toBeInTheDocument();
    expect(within(detailKeep).queryByTestId('srs-status-suspension-notice')).not.toBeInTheDocument();
    rKeep.unmount();

    renderDeckRoutes(['/srs/decks/1?cardId=101'], { srsKnownCardAction: 'suspend' });
    const detailSuspend = await screen.findByTestId('srs-deck-card-detail');
    expect(within(detailSuspend).queryByRole('button', { name: 'Resume card' })).not.toBeInTheDocument();
    expect(within(detailSuspend).getByTestId('srs-status-suspension-notice')).toBeInTheDocument();
  });

  it('does not reopen the inline editor across clean Back/Forward navigation', async () => {
    const { router } = renderDeckRoutes(['/srs/decks/1', '/srs/decks/1?cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    expect(await screen.findByTestId('srs-inline-card-editor')).toBeInTheDocument();

    await act(async () => {
      void router.navigate(-1);
    });
    await waitFor(() => expect(router.state.location.search).not.toContain('cardId='));
    expect(screen.queryByTestId('srs-inline-card-editor')).not.toBeInTheDocument();

    await act(async () => {
      void router.navigate(1);
    });
    await waitFor(() => expect(router.state.location.search).toContain('cardId=101'));
    expect(await screen.findByTestId('srs-deck-card-detail')).toBeInTheDocument();
    expect(screen.queryByTestId('srs-inline-card-editor')).not.toBeInTheDocument();
  });

  it('clears clozeSentence immediately and preserves phraseCount when disabling examples on a cloze card', async () => {
    mockedGetSrsDeckCards
      .mockResolvedValueOnce(samplePage({ items: [sampleRow({ savedExampleCount: 1 })] }))
      .mockResolvedValueOnce(samplePage({ totalCount: 0, items: [] }));
    mockedGetSrsCardInfo
      .mockResolvedValueOnce(sampleCardInfo({ phraseCount: 1 }))
      .mockImplementationOnce(() => new Promise(() => {}));
    mockedPreviewSrsCard
      .mockResolvedValueOnce(
        samplePreview({
          cardType: 'cloze',
          clozeSentence: 'La ___ es clara.',
          fallsBackToTranslation: false,
        })
      )
      .mockImplementationOnce(() => new Promise(() => {}));
    mockedSaveSrsCardContent.mockResolvedValueOnce({
      translation: 'sanction',
      selectedExamplePhraseId: null,
      primaryExamplePhraseId: null,
      phrases: [],
      clozeSentence: null,
    });

    renderDeckRoutes(['/srs/decks/1?example=has_saved&cardId=101']);
    const preview = await screen.findByTestId('srs-card-preview');
    expect(within(preview).getByText(/La ___ es clara\./)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');
    fireEvent.click(within(editor).getByRole('radio', { name: /Hide examples on this card/ }));
    fireEvent.click(within(editor).getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(screen.queryByTestId('srs-inline-card-editor')).not.toBeInTheDocument());

    // Optimistic preview update clears clozeSentence immediately before refetch settles
    const updatedPreview = screen.getByTestId('srs-card-preview');
    expect(within(updatedPreview).getByTestId('srs-preview-examples-off')).toBeInTheDocument();
    expect(within(updatedPreview).queryByText(/La ___ es clara\./)).not.toBeInTheDocument();
    expect(within(updatedPreview).queryByTestId('cloze-input')).not.toBeInTheDocument();
    expect(within(updatedPreview).queryByTestId('srs-preview-fallback')).not.toBeInTheDocument();

    // Preserved phraseCount=1 (alongside disabled=true) drives accurate exclusion feedback
    expect(screen.getByTestId('srs-deck-status-banner')).toHaveTextContent('examples are turned off on this card');

    // Subsequent action before refetch settles still preserves phraseCount=1 in summary
    mockedUpdateSrsCard.mockResolvedValueOnce({ flag: 3, tags: 'verb,core', isLeech: false });
    const detailAfterSave = screen.getByTestId('srs-deck-card-detail');
    fireEvent.change(within(detailAfterSave).getByLabelText('Flag'), { target: { value: '3' } });
    await waitFor(() => expect(mockedUpdateSrsCard).toHaveBeenCalledWith(101, { flag: 3 }));
    expect(screen.getByTestId('srs-deck-status-banner')).toHaveTextContent('examples are turned off on this card');
  });

  it('shows Loading preview spinner while preview retry is in flight and renders preview once resolved', async () => {
    let resolveRetry!: (value: SrsCardPreview) => void;
    mockedGetSrsCardInfo.mockResolvedValue(sampleCardInfo());
    mockedPreviewSrsCard
      .mockRejectedValueOnce(new Error('Preview service down'))
      .mockImplementationOnce(() => new Promise(resolve => { resolveRetry = resolve; }));

    renderDeckRoutes(['/srs/decks/1?cardId=101']);
    const detail = await screen.findByTestId('srs-deck-card-detail');
    const preview = within(detail).getByTestId('srs-card-preview');
    expect(within(preview).getByText('Preview service down')).toBeInTheDocument();

    fireEvent.click(within(preview).getByRole('button', { name: 'Retry' }));
    expect(within(preview).getByLabelText('Loading preview')).toBeInTheDocument();
    expect(within(preview).queryByText('Preview service down')).not.toBeInTheDocument();

    await waitFor(() => expect(mockedPreviewSrsCard).toHaveBeenCalledTimes(2));
    expect(within(preview).getByLabelText('Loading preview')).toBeInTheDocument();

    await act(async () => {
      resolveRetry(samplePreview());
    });
    expect(await within(preview).findByText(/La ___ es clara\./)).toBeInTheDocument();
    expect(within(preview).queryByLabelText('Loading preview')).not.toBeInTheDocument();
  });

  it('clamps an out-of-range page back to page 1 after discarding an inline edit', async () => {
    let resolvePage2!: (value: SrsDeckCardsPage) => void;
    mockedGetSrsDeckCards
      .mockImplementationOnce(() => new Promise(resolve => { resolvePage2 = resolve; }))
      .mockResolvedValue(samplePage({ page: 1, totalPages: 1 }));

    const { router } = renderDeckRoutes(['/srs/decks/1?page=2&cardId=101']);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');
    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'dirty draft' } });

    await waitFor(() => expect(mockedGetSrsDeckCards).toHaveBeenCalledTimes(1));
    await act(async () => {
      resolvePage2(samplePage({ page: 2, totalPages: 1, totalCount: 1, items: [] }));
    });
    expect(router.state.location.search).toContain('page=2');

    fireEvent.click(within(editor).getByRole('button', { name: 'Cancel' }));
    const discardModal = await screen.findByTestId('unsaved-changes-modal');
    fireEvent.click(within(discardModal).getByRole('button', { name: 'Discard changes' }));

    await waitFor(() => expect(router.state.location.search).not.toContain('page=2'));
    await waitFor(() =>
      expect(mockedGetSrsDeckCards).toHaveBeenLastCalledWith(
        1,
        expect.objectContaining({ page: 1 }),
        expect.any(AbortSignal)
      )
    );
  });

  it('computes computeCardIsDue consistently with fixed timezoneOffsetMinutes and dayStartHour', () => {
    // UTC+2 (+120m), dayStartHour=4 -> 2026-11-15 02:30 UTC is 04:30 local (after rollover).
    // Tomorrow rollover is 2026-11-16 04:00 local = 2026-11-16 02:00 UTC.
    const nowUtc = Date.parse('2026-11-15T02:30:00Z');
    expect(computeCardIsDue('review', '2026-11-16T01:59:00Z', false, false, nowUtc, 4, 120)).toBe(true);
    expect(computeCardIsDue('review', '2026-11-16T02:00:00Z', false, false, nowUtc, 4, 120)).toBe(false);

    // UTC-5 (-300m), dayStartHour=4 -> 2026-11-15 08:30 UTC is 03:30 local (before 04:00 rollover).
    // Current study day rollover is 2026-11-15 04:00 local = 2026-11-15 09:00 UTC.
    const nowNeg = Date.parse('2026-11-15T08:30:00Z');
    expect(computeCardIsDue('review', '2026-11-15T08:59:00Z', false, false, nowNeg, 4, -300)).toBe(true);
    expect(computeCardIsDue('review', '2026-11-15T09:00:00Z', false, false, nowNeg, 4, -300)).toBe(false);
  });

  it('adds a card from saved terms, opens an existing card, and creates a new term with filter-exclusion feedback', async () => {
    const termsPage: SrsDeckSavedTermsPage = {
      languageId: 1,
      totalCount: 3,
      page: 1,
      pageSize: 20,
      totalPages: 1,
      items: [
        { wordId: 201, term: 'puente', translation: 'bridge', wordStatus: 2, srsCardReviewId: null, isIgnored: false },
        { wordId: 202, term: 'sanção', translation: 'sanction', wordStatus: 2, srsCardReviewId: 101, isIgnored: false },
        { wordId: 203, term: 'ignorado', translation: '', wordStatus: 6, srsCardReviewId: null, isIgnored: true },
      ],
    };
    mockedGetSrsDeckSavedTerms.mockResolvedValue(termsPage);

    const addedResult: SrsCreateDeckCardResult = {
      created: true,
      alreadyExisted: false,
      wordCreated: false,
      card: sampleRow({ srsCardReviewId: 2010, wordId: 201, term: 'puente', translation: 'bridge', stage: 'new', isDue: true }),
    };
    const createdNewResult: SrsCreateDeckCardResult = {
      created: true,
      alreadyExisted: false,
      wordCreated: true,
      card: sampleRow({ srsCardReviewId: 2011, wordId: 204, term: 'montaña', translation: 'mountain', stage: 'new', isDue: true }),
    };
    mockedCreateSrsDeckCard
      .mockResolvedValueOnce(addedResult)
      .mockRejectedValueOnce(new Error('Sentence must contain the term.'))
      .mockResolvedValueOnce(createdNewResult);

    const { router } = renderDeckRoutes(['/srs/decks/1?stage=review']);
    await screen.findByRole('table');

    fireEvent.click(screen.getByRole('button', { name: '+ Add card' }));
    const modal = await screen.findByTestId('srs-add-deck-card-modal');

    expect(await within(modal).findByText('puente')).toBeInTheDocument();
    expect(within(modal).getByText('Ignored in reader')).toBeInTheDocument();

    // Open existing card directly
    fireEvent.click(within(modal).getByRole('button', { name: 'Open card' }));
    await waitFor(() => expect(router.state.location.search).toContain('cardId=101'));
    expect(screen.getByTestId('srs-deck-status-banner')).toHaveTextContent('already exists — opened it');

    // Reopen modal and add card from saved term
    fireEvent.click(screen.getByRole('button', { name: '+ Add card' }));
    const modal2 = await screen.findByTestId('srs-add-deck-card-modal');
    expect(await within(modal2).findByText('puente')).toBeInTheDocument();
    fireEvent.click(within(modal2).getByRole('button', { name: 'Add card' }));

    await waitFor(() => expect(mockedCreateSrsDeckCard).toHaveBeenCalledWith(1, { wordId: 201 }));
    await waitFor(() => expect(router.state.location.search).toContain('cardId=2010'));
    // Because stage=review filter is active and the new card's stage is "new", exclusion reason is shown!
    expect(screen.getByTestId('srs-deck-status-banner')).toHaveTextContent('Added card for "puente".');
    expect(screen.getByTestId('srs-deck-status-banner')).toHaveTextContent('its stage is new');

    // Reopen modal -> switch to Create new term tab -> test error retention then success
    fireEvent.click(screen.getByRole('button', { name: '+ Add card' }));
    const modal3 = await screen.findByTestId('srs-add-deck-card-modal');
    fireEvent.click(within(modal3).getByRole('tab', { name: 'Create new term' }));

    fireEvent.change(within(modal3).getByLabelText('Term'), { target: { value: 'montaña' } });
    fireEvent.change(within(modal3).getByLabelText('Translation (optional)'), { target: { value: 'mountain' } });
    fireEvent.change(within(modal3).getByLabelText('Example sentence (optional)'), { target: { value: 'Bad sentence.' } });
    fireEvent.click(within(modal3).getByRole('button', { name: 'Create term & card' }));

    expect(await within(modal3).findByText('Sentence must contain the term.')).toBeInTheDocument();
    expect(within(modal3).getByLabelText('Term')).toHaveValue('montaña');

    fireEvent.change(within(modal3).getByLabelText('Example sentence (optional)'), { target: { value: 'La montaña es alta.' } });
    fireEvent.click(within(modal3).getByRole('button', { name: 'Create term & card' }));

    await waitFor(() => expect(mockedCreateSrsDeckCard).toHaveBeenLastCalledWith(1, {
      term: 'montaña',
      translation: 'mountain',
      wordStatus: 1,
      exampleSentence: 'La montaña es alta.',
      tags: undefined,
    }));
    expect(screen.getByTestId('srs-deck-status-banner')).toHaveTextContent('Created term and card for "montaña".');
  });

  it('supports cross-page bulk selection, bulk actions, Undo, conflict warnings, and unsaved draft guard', async () => {
    const page1 = samplePage({
      totalCount: 3,
      page: 1,
      totalPages: 2,
      items: [
        sampleRow({ srsCardReviewId: 101, term: 'uno' }),
        sampleRow({ srsCardReviewId: 102, wordId: 12, term: 'dos' }),
      ],
    });
    const page2 = samplePage({
      totalCount: 3,
      page: 2,
      totalPages: 2,
      items: [
        sampleRow({ srsCardReviewId: 103, wordId: 13, term: 'tres' }),
      ],
    });

    mockedGetSrsDeckCards.mockImplementation(async (_langId, filters) =>
      filters?.page === 2 ? page2 : page1
    );

    const bulkTagResult: SrsBulkCardActionResult = {
      operationId: 'op-tags',
      action: 'add_tags',
      requestedCount: 3,
      affectedCount: 3,
      skippedCount: 0,
      affectedCardIds: [101, 102, 103],
      skipped: [],
      canUndo: true,
      replayed: false,
    };
    const undoConflictResult: SrsBulkUndoResult = {
      operationId: 'op-tags',
      action: 'add_tags',
      undoneCount: 2,
      conflictCount: 1,
      undoneCardIds: [101, 103],
      conflicts: [{ srsCardReviewId: 102, term: 'dos', reason: 'card_modified', message: 'Modified afterwards.' }],
      alreadyUndone: false,
    };
    mockedBulkUpdateSrsDeckCards.mockResolvedValueOnce(bulkTagResult);
    mockedUndoBulkSrsDeckCards.mockResolvedValueOnce(undoConflictResult);

    renderDeckRoutes(['/srs/decks/1']);
    const table1 = await screen.findByRole('table');

    // Select single card then select all on page 1
    fireEvent.click(within(table1).getByLabelText('Select uno'));
    const bar = await screen.findByTestId('srs-bulk-action-bar');
    expect(bar).toHaveTextContent('1 selected');
    const selectAllP1 = within(table1).getByLabelText('Select all cards on this page') as HTMLInputElement;
    expect(selectAllP1.indeterminate).toBe(true);

    fireEvent.click(selectAllP1);
    expect(bar).toHaveTextContent('2 selected');

    // Navigate to page 2 -> selection persists and shows off-page breakdown -> select tres
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    const table2 = await screen.findByRole('table');
    await within(table2).findByRole('button', { name: 'tres' });
    expect(screen.getByTestId('srs-bulk-action-bar')).toHaveTextContent('2 selected');
    expect(screen.getByTestId('srs-bulk-action-bar')).toHaveTextContent('(0 on this page; 2 on other pages or hidden by filters)');

    fireEvent.click(within(table2).getByLabelText('Select tres'));
    expect(screen.getByTestId('srs-bulk-action-bar')).toHaveTextContent('3 selected');
    expect(screen.getByTestId('srs-bulk-action-bar')).toHaveTextContent('(1 on this page; 2 on other pages or hidden by filters)');

    // Apply bulk add tags
    fireEvent.change(screen.getByLabelText('Bulk tags'), { target: { value: 'batch1, batch2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add tags' }));

    await waitFor(() =>
      expect(mockedBulkUpdateSrsDeckCards).toHaveBeenCalledWith(1, expect.objectContaining({
        action: 'add_tags',
        cardIds: [101, 102, 103],
        tags: ['batch1', 'batch2'],
      }))
    );
    expect(screen.getByLabelText('Bulk tags')).toHaveValue('');

    const undoBanner = await screen.findByTestId('srs-bulk-result-banner');
    expect(undoBanner).toHaveTextContent('Added tags to 3 cards.');

    // Make an unsaved inline draft before clicking Undo -> UnsavedChangesModal guards Undo!
    fireEvent.click(within(table2).getByRole('button', { name: 'tres' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = await screen.findByTestId('srs-inline-card-editor');
    fireEvent.change(within(editor).getByLabelText('Translation'), { target: { value: 'dirty' } });

    fireEvent.click(screen.getByTestId('srs-bulk-undo-button'));
    const guardModal = await screen.findByTestId('unsaved-changes-modal');
    fireEvent.click(within(guardModal).getByRole('button', { name: 'Discard changes' }));

    await waitFor(() => expect(mockedUndoBulkSrsDeckCards).toHaveBeenCalledWith(1, 'op-tags'));
    const statusBanner = await screen.findByTestId('srs-deck-status-banner');
    expect(statusBanner).toHaveTextContent('Undid 2 cards. Skipped 1 card that could not be restored (dos).');
    expect(statusBanner).toHaveClass('alert-warning');
  });

  it('shows created-mode filter exclusion, Known-retired notice, alreadyUndone notice, 500-card limit, and cancels stale deck bulk responses', async () => {
    // 1. Known-retired creation notice + created-mode filter-exclusion copy
    mockedGetSrsDeckSavedTerms.mockResolvedValue({
      languageId: 1,
      totalCount: 1,
      page: 1,
      pageSize: 20,
      totalPages: 1,
      items: [
        { wordId: 301, term: 'viejo', translation: 'old', wordStatus: 5, srsCardReviewId: null, isIgnored: false },
      ],
    });
    mockedCreateSrsDeckCard.mockResolvedValueOnce({
      created: true,
      alreadyExisted: false,
      wordCreated: false,
      card: sampleRow({
        srsCardReviewId: 3010,
        wordId: 301,
        term: 'viejo',
        translation: 'old',
        wordStatus: 5,
        stage: 'new',
        isDue: false,
        isSuspended: true,
        suspendReason: 'known',
      }),
    });

    const { router } = renderDeckRoutes(['/srs/decks/1?q=nomatch'], { srsKnownCardAction: 'suspend' });
    await screen.findByRole('table');

    fireEvent.click(screen.getByRole('button', { name: '+ Add card' }));
    const modal = await screen.findByTestId('srs-add-deck-card-modal');
    expect(await within(modal).findByText('Will be added suspended (Known cards retired)')).toBeInTheDocument();
    fireEvent.click(within(modal).getByRole('button', { name: 'Add card' }));

    const createdBanner = await screen.findByTestId('srs-deck-status-banner');
    expect(createdBanner).toHaveTextContent('Created suspended because Known cards are retired.');
    expect(createdBanner).toHaveTextContent('it does not match "nomatch"');

    // 2. All-skipped bulk action (canUndo: false) hides Undo button, and alreadyUndone shows clear message
    mockedBulkUpdateSrsDeckCards
      .mockResolvedValueOnce({
        operationId: 'op-all-skipped',
        action: 'suspend',
        requestedCount: 1,
        affectedCount: 0,
        skippedCount: 1,
        affectedCardIds: [],
        skipped: [{ srsCardReviewId: 101, term: 'sanção', reason: 'already_suspended' }],
        canUndo: false,
        replayed: false,
      })
      .mockResolvedValueOnce({
        operationId: 'op-already-undone',
        action: 'add_tags',
        requestedCount: 1,
        affectedCount: 1,
        skippedCount: 0,
        affectedCardIds: [101],
        skipped: [],
        canUndo: true,
        replayed: false,
      });
    mockedUndoBulkSrsDeckCards.mockResolvedValueOnce({
      operationId: 'op-already-undone',
      action: 'add_tags',
      undoneCount: 1,
      conflictCount: 0,
      undoneCardIds: [101],
      conflicts: [],
      alreadyUndone: true,
    });

    const table = screen.getByRole('table');
    fireEvent.click(within(table).getByLabelText('Select sanção'));
    const bar = await screen.findByTestId('srs-bulk-action-bar');
    fireEvent.click(within(bar).getByRole('button', { name: 'Suspend' }));

    const skippedBanner = await screen.findByTestId('srs-bulk-result-banner');
    expect(skippedBanner).toHaveTextContent('No cards were changed.');
    expect(screen.queryByTestId('srs-bulk-undo-button')).not.toBeInTheDocument();

    fireEvent.change(within(bar).getByLabelText('Bulk tags'), { target: { value: 'tag1' } });
    fireEvent.click(within(bar).getByRole('button', { name: 'Add tags' }));
    const undoBtn = await screen.findByTestId('srs-bulk-undo-button');
    fireEvent.click(undoBtn);

    expect(await screen.findByTestId('srs-deck-status-banner')).toHaveTextContent('That bulk action was already undone.');

    // 3. Switching decks mid-flight resets busy state immediately, and Deck 1's late settlement
    // neither drops Deck 2's active request nor unlocks Deck 2 early.
    let resolveDeck1Bulk!: (value: SrsBulkCardActionResult) => void;
    mockedBulkUpdateSrsDeckCards.mockImplementationOnce(
      () => new Promise(resolve => { resolveDeck1Bulk = resolve; })
    );
    fireEvent.click(within(bar).getByRole('button', { name: 'Suspend' }));

    mockedGetSrsDeckCards.mockResolvedValueOnce(samplePage({
      languageId: 2,
      languageName: 'French',
      languageCode: 'fr',
      items: [sampleRow({ srsCardReviewId: 202, wordId: 22, term: 'lune', translation: 'moon' })],
    }));
    await act(async () => {
      await router.navigate('/srs/decks/2');
    });
    await screen.findByRole('heading', { level: 1, name: 'French deck' });

    // Select Deck 2 card and confirm bulk bar actions are enabled (not wedged busy by Deck 1).
    const deck2Table = await screen.findByRole('table');
    fireEvent.click(within(deck2Table).getByLabelText('Select lune'));
    const deck2Bar = await screen.findByTestId('srs-bulk-action-bar');
    const deck2SuspendBtn = within(deck2Bar).getByRole('button', { name: 'Suspend' });
    const deck2ClearBtn = within(deck2Bar).getByRole('button', { name: 'Clear selection' });
    expect(deck2SuspendBtn).toBeEnabled();
    expect(deck2ClearBtn).toBeEnabled();

    // Start a Deck 2 bulk action BEFORE Deck 1's stale request settles.
    let resolveDeck2Bulk!: (value: SrsBulkCardActionResult) => void;
    mockedBulkUpdateSrsDeckCards.mockImplementationOnce(
      () => new Promise(resolve => { resolveDeck2Bulk = resolve; })
    );
    fireEvent.click(deck2SuspendBtn);
    expect(deck2SuspendBtn).toBeDisabled();

    // Resolving Deck 1's stale promise must neither show Deck 1's banner nor unlock Deck 2 early.
    await act(async () => {
      resolveDeck1Bulk({
        operationId: 'op-stale-deck1',
        action: 'suspend',
        requestedCount: 1,
        affectedCount: 1,
        skippedCount: 0,
        affectedCardIds: [101],
        skipped: [],
        canUndo: true,
        replayed: false,
      });
    });
    expect(screen.queryByTestId('srs-bulk-result-banner')).not.toBeInTheDocument();
    expect(deck2SuspendBtn).toBeDisabled();

    // Resolving Deck 2's request updates Deck 2 cleanly and unlocks the bulk bar.
    await act(async () => {
      resolveDeck2Bulk({
        operationId: 'op-deck2',
        action: 'suspend',
        requestedCount: 1,
        affectedCount: 1,
        skippedCount: 0,
        affectedCardIds: [202],
        skipped: [],
        canUndo: true,
        replayed: false,
      });
    });
    expect(await screen.findByTestId('srs-bulk-result-banner')).toHaveTextContent('Suspended 1 card.');
    expect(deck2SuspendBtn).toBeEnabled();

    // Starting a second bulk action on Deck 2 after the first finishes also works.
    mockedBulkUpdateSrsDeckCards.mockResolvedValueOnce({
      operationId: 'op-deck2-second',
      action: 'resume',
      requestedCount: 1,
      affectedCount: 1,
      skippedCount: 0,
      affectedCardIds: [202],
      skipped: [],
      canUndo: true,
      replayed: false,
    });
    fireEvent.click(within(deck2Bar).getByRole('button', { name: 'Resume' }));
    expect(await screen.findByTestId('srs-bulk-result-banner')).toHaveTextContent('Resumed 1 card.');
  });

  it('disables SrsBulkActionBar actions and warns when more than 500 cards are selected', () => {
    render(
      <SrsBulkActionBar
        destinations={[]}
        onMove={vi.fn()}
        removedOnly={false}
        onChangeRemoved={vi.fn()}
        selectedCount={501}
        selectedOnPageCount={50}
        availableTags={['verb']}
        busy={false}
        onAddTags={vi.fn()}
        onRemoveTags={vi.fn()}
        onSuspend={vi.fn()}
        onResume={vi.fn()}
        onClearSelection={vi.fn()}
      />
    );

    const bar = screen.getByTestId('srs-bulk-action-bar');
    expect(bar).toHaveTextContent('Select at most 500 cards at once');
    expect(within(bar).getByRole('button', { name: 'Suspend' })).toBeDisabled();
    expect(within(bar).getByRole('button', { name: 'Resume' })).toBeDisabled();
    expect(within(bar).getByRole('button', { name: 'Add tags' })).toBeDisabled();
    expect(within(bar).getByRole('button', { name: 'Remove tags' })).toBeDisabled();
    expect(within(bar).getByRole('button', { name: 'Remove from flashcards' })).toBeDisabled();
    expect(within(bar).getByRole('button', { name: 'Clear selection' })).toBeEnabled();
  });

  it('supports saved-terms retry and disables pagination while reloading, plus distinguishes Known notice and parses zone-less buriedUntil on resume', async () => {
    // 1. Saved-terms Retry button + disabled pagination while reload is in flight
    let resolveReload!: (page: SrsDeckSavedTermsPage) => void;
    mockedGetSrsDeckSavedTerms
      .mockRejectedValueOnce(new Error('Saved terms service unavailable.'))
      .mockResolvedValueOnce({
        languageId: 1,
        totalCount: 40,
        page: 1,
        pageSize: 20,
        totalPages: 2,
        items: [
          { wordId: 401, term: 'puente', translation: 'bridge', wordStatus: 2, srsCardReviewId: null, isIgnored: false },
        ],
      })
      .mockImplementationOnce(() => new Promise(resolve => { resolveReload = resolve; }));

    const r1 = renderDeckRoutes(['/srs/decks/1']);
    await screen.findByRole('table');

    fireEvent.click(screen.getByRole('button', { name: '+ Add card' }));
    const modal = await screen.findByTestId('srs-add-deck-card-modal');
    expect(await within(modal).findByText('Saved terms service unavailable.')).toBeInTheDocument();

    fireEvent.click(within(modal).getByRole('button', { name: 'Retry' }));
    expect(await within(modal).findByText('puente')).toBeInTheDocument();

    const nextLi = within(modal).getByRole('button', { name: 'Next' }).closest('li');
    expect(nextLi).not.toHaveClass('disabled');

    // Trigger page 1 reload via checkbox and verify Next is disabled while reload is pending
    fireEvent.click(within(modal).getByLabelText('Only terms without a flashcard'));
    await waitFor(() => {
      const nextDisabledSpan = within(modal).getByText('Next').closest('li');
      expect(nextDisabledSpan).toHaveClass('disabled');
    });

    await act(async () => {
      resolveReload({
        languageId: 1,
        totalCount: 1,
        page: 1,
        pageSize: 20,
        totalPages: 1,
        items: [
          { wordId: 401, term: 'puente', translation: 'bridge', wordStatus: 2, srsCardReviewId: null, isIgnored: false },
        ],
      });
    });
    r1.unmount();

    // 2. SrsDeckCardDetail differentiates suspendReason 'manual' vs 'known' on Known cards when retired
    mockedGetSrsCardInfo.mockResolvedValueOnce(
      sampleCardInfo({ isSuspended: true, suspendReason: 'manual', wordStatus: 5 })
    );
    const rManualKnown = renderDeckRoutes(['/srs/decks/1?cardId=101'], { srsKnownCardAction: 'suspend' });
    const noticeManual = await screen.findByTestId('srs-status-suspension-notice');
    expect(noticeManual).toHaveTextContent('Suspended while this term is Known and Known cards are retired.');
    rManualKnown.unmount();

    mockedGetSrsCardInfo.mockResolvedValueOnce(
      sampleCardInfo({ isSuspended: true, suspendReason: 'known', wordStatus: 5 })
    );
    const rAutoKnown = renderDeckRoutes(['/srs/decks/1?cardId=101'], { srsKnownCardAction: 'suspend' });
    const noticeAuto = await screen.findByTestId('srs-status-suspension-notice');
    expect(noticeAuto).toHaveTextContent('Suspended automatically because this term is Known and Known cards are retired.');
    rAutoKnown.unmount();

    // 3. handleResume parses zone-less UTC buriedUntil using parseUtcMs (not local Date.parse)
    const nowSpy = vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2026-11-15T12:00:00Z'));
    try {
      mockedGetSrsCardInfo.mockResolvedValueOnce(
        sampleCardInfo({
          isSuspended: true,
          suspendReason: 'manual',
          wordStatus: 2,
          buriedUntil: '2026-11-15T12:30:00', // zone-less UTC 30m in future
        })
      );
      mockedUnsuspendSrsCard.mockResolvedValueOnce({ message: 'Card unsuspended.' });

      renderDeckRoutes(['/srs/decks/1?cardId=101&availability=due']);
      const detail = await screen.findByTestId('srs-deck-card-detail');
      fireEvent.click(within(detail).getByRole('button', { name: 'Resume card' }));

      const banner = await screen.findByTestId('srs-deck-status-banner');
      expect(banner).toHaveTextContent('Resumed "sanção".');
      expect(banner).toHaveTextContent('it is not currently due');
    } finally {
      nowSpy.mockRestore();
    }
  });
});
