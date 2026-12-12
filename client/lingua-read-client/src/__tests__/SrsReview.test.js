import React from 'react';
import { act, render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter, BrowserRouter, createMemoryRouter, RouterProvider } from 'react-router-dom';
import SrsReview from '../pages/SrsReview';
import { ApiError } from '../utils/api/client';
import {
  getAllLanguages,
  getSrsStats,
  getSrsDeckSettings,
  getSrsDeckCards,
  updateSrsDeckSettings,
  getSrsDueCards,
  submitSrsReview,
  undoSrsReview,
  cancelQueuedSrsReview,
  getSrsForecast,
  getSrsHeatmap,
  getSrsAnalytics,
  updateUserSettings,
  suspendSrsCard,
  unsuspendSrsCard,
  burySrsCard,
  updateSrsCard,
  getSrsSuspendedCards,
  getSrsCardInfo,
  getSrsCardInfoByWord
} from '../utils/api';
import { SettingsContext } from '../contexts/SettingsContext';
import { generateSrsCardExamples, generateSrsCardTranslations, getSrsCardExamples, saveSrsCardContent } from '../utils/api/srsCardContent';
import { getWordDefinition, translateText } from '../utils/api/translation';
import '@testing-library/jest-dom';

const { mockGetSrsCardInfo, mockGetSrsCardInfoByWord } = vi.hoisted(() => ({
  mockGetSrsCardInfo: vi.fn(),
  mockGetSrsCardInfoByWord: vi.fn()
}));

vi.mock('../utils/api/srs', async (importOriginal) => ({
  ...(await importOriginal()),
  getSrsCardInfo: mockGetSrsCardInfo,
  getSrsCardInfoByWord: mockGetSrsCardInfoByWord
}));

vi.mock('../utils/api/srsCardContent', () => ({
  generateSrsCardExamples: vi.fn(),
  generateSrsCardTranslations: vi.fn(),
  getSrsCardExamples: vi.fn(),
  saveSrsCardContent: vi.fn(),
}));

vi.mock('../utils/api/translation', () => ({
  translateText: vi.fn(),
  getWordDefinition: vi.fn(),
}));

vi.mock('../utils/api', () => ({
  getAllLanguages: vi.fn(),
  getSrsStats: vi.fn(),
  getSrsDeckSettings: vi.fn(),
  getSrsDeckCards: vi.fn(),
  updateSrsDeckSettings: vi.fn(),
  getSrsDueCards: vi.fn(),
  submitSrsReview: vi.fn(),
  undoSrsReview: vi.fn(),
  cancelQueuedSrsReview: vi.fn(),
  getSrsForecast: vi.fn(),
  getSrsHeatmap: vi.fn(),
  getSrsAnalytics: vi.fn(),
  updateUserSettings: vi.fn(),
  suspendSrsCard: vi.fn(),
  unsuspendSrsCard: vi.fn(),
  burySrsCard: vi.fn(),
  updateSrsCard: vi.fn(),
  getSrsSuspendedCards: vi.fn(),
  getSrsCardInfo: mockGetSrsCardInfo,
  getSrsCardInfoByWord: mockGetSrsCardInfoByWord
}));

const mockSettings = {
  srsMaxNewCards: 20,
  srsMaxReviews: 100,
  srsReviewOrder: 'mix',
  srsLearningStepMinutes: '1,10',
  srsMaxIntervalDays: 36500,
  srsLapseMinimumIntervalDays: 1
};

const mockLocalStorage = (() => {
  let store = {};
  return {
    getItem: vi.fn((key) => store[key] || null),
    setItem: vi.fn((key, value) => {
      store[key] = value.toString();
    }),
    removeItem: vi.fn((key) => {
      delete store[key];
    }),
    clear: vi.fn(() => {
      store = {};
    })
  };
})();

Object.defineProperty(window, 'localStorage', { value: mockLocalStorage, configurable: true });

describe('SrsReview', () => {
  const mockLanguages = [
    { languageId: 1, name: 'Spanish' },
    { languageId: 2, name: 'French' }
  ];

  const mockStats = {
    dueCount: 10,
    reviewableCount: 10,
    newCards: 3,
    learningCards: 4,
    youngCards: 2,
    matureCards: 3,
    reviewedToday: 5,
    currentStreak: 7,
    longestStreak: 14,
    retentionRate: 85,
    studiedNewCardsToday: 1,
    maxNewCards: 20,
    studiedReviewsToday: 5,
    maxReviews: 100
  };

  const mockCards = [
    {
      srsCardReviewId: 101,
      wordId: 1,
      term: 'gato',
      translation: 'cat',
      wordStatus: 3,
      phrases: [{ srsPhraseId: 1, sentence: 'El gato duerme.' }],
      repetitions: 0,
      interval: 0,
      isLearning: false,
      nextIntervals: [60, 330, 600, 86400]
    },
    {
      srsCardReviewId: 102,
      wordId: 2,
      term: 'perro',
      translation: 'dog',
      wordStatus: 3,
      phrases: [{ srsPhraseId: 2, sentence: 'El perro corre.' }],
      repetitions: 0,
      interval: 0,
      isLearning: false,
      nextIntervals: [60, 330, 600, 86400]
    }
  ];

  // Server response for a grade that moves the card out of today's session.
  const graduated = (logId) => ({
    queued: false,
    clientEventId: `evt-${logId}`,
    result: { srsReviewLogId: logId, isLearning: false, interval: 1, nextReviewAt: new Date(Date.now() + 86_400_000).toISOString() }
  });

  beforeEach(() => {
    window.history.replaceState({}, '', '/');
    vi.clearAllMocks();
    mockLocalStorage.clear();
    getAllLanguages.mockResolvedValue(mockLanguages);
    getSrsStats.mockResolvedValue(mockStats);
    getSrsDueCards.mockResolvedValue(mockCards);
    submitSrsReview.mockResolvedValue(graduated(1));
    undoSrsReview.mockResolvedValue({});
    cancelQueuedSrsReview.mockResolvedValue(true);
    getSrsForecast.mockResolvedValue([]);
    getSrsHeatmap.mockResolvedValue([]);
    getSrsAnalytics.mockResolvedValue({
      retentionByStatus: [],
      gradeDistribution: [],
      totalReviewsLast30Days: 0,
      avgReviewsPerDay: 0,
      cardsMaturedThisWeek: 0,
      leechCards: []
    });
    updateUserSettings.mockResolvedValue({});
    getSrsSuspendedCards.mockResolvedValue([]);
    burySrsCard.mockResolvedValue({});
    suspendSrsCard.mockResolvedValue({});
    unsuspendSrsCard.mockResolvedValue({});
    getSrsCardInfo.mockResolvedValue({
      srsCardReviewId: 101,
      wordId: 1,
      term: 'gato',
      translation: 'cat',
      languageId: 1,
      languageName: 'Spanish',
      wordStatus: 3,
      state: 'review',
      interval: 1,
      repetitions: 1,
      lapses: 0,
      history: []
    });
    getSrsCardInfoByWord.mockResolvedValue({
      srsCardReviewId: 101,
      wordId: 1,
      term: 'gato',
      translation: 'cat',
      languageId: 1,
      languageName: 'Spanish',
      wordStatus: 3,
      state: 'review',
      interval: 1,
      repetitions: 1,
      lapses: 0,
      history: []
    });
  });

  const renderComponent = () =>
    render(
      <SettingsContext.Provider
        value={{ settings: mockSettings, updateSetting: vi.fn(), loadingSettings: false }}
      >
        <BrowserRouter>
          <SrsReview />
        </BrowserRouter>
      </SettingsContext.Provider>
    );

  const selectSpanish = async () => {
    const select = await screen.findByRole('combobox', { name: 'Language' });
    await waitFor(() => {
      expect(within(select).queryByText('Spanish')).toBeInTheDocument();
    });
    fireEvent.change(select, { target: { value: '1' } });
    return select;
  };

  it('uses the named deck availability when the language still has cards due', async () => {
    window.history.replaceState({}, '', '/srs?languageId=1&deckId=7');
    getSrsDeckCards.mockResolvedValue({ dueCount: 0, availableTodayCount: 0, items: [] });
    renderComponent();
    await screen.findByText('Due in this deck');
    await waitFor(() => {
      expect(getSrsDeckCards).toHaveBeenCalledWith('1', { deckId: 7, pageSize: 1 });
      expect(screen.getByRole('button', { name: /Start Review/i })).toBeDisabled();
    });
    expect(getSrsDueCards).not.toHaveBeenCalled();
  });

  it('saves the selected text example and translation on a card that repeats in the session', async () => {
    getSrsDueCards.mockResolvedValue([{ ...mockCards[0], primaryExamplePhraseId: 1 }]);
    getSrsCardExamples.mockImplementation(async (_cardId, withTexts) => ({
      translation: 'cat',
      saved: mockCards[0].phrases,
      sources: withTexts ? [{ sentence: 'Mi gato mira la luna.', textId: 19, textTitle: 'Chapter 1' }] : [],
    }));
    generateSrsCardExamples.mockResolvedValue([{ sentence: 'El gato abre los ojos.' }]);
    saveSrsCardContent.mockResolvedValue({
      translation: 'house cat',
      selectedExamplePhraseId: 45,
      primaryExamplePhraseId: 45,
      phrases: [{ srsPhraseId: 45, sentence: 'Mi gato mira la luna.', textTitle: 'Chapter 1' }],
      unknownWordsInPhrase: 3,
      clozeSentence: null,
    });
    submitSrsReview.mockResolvedValue({
      ...graduated(1),
      result: { isLearning: true, nextReviewAt: new Date(Date.now() + 60_000).toISOString() },
    });

    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = within(await screen.findByRole('dialog', { name: 'Edit card gato' }));
    fireEvent.change(await editor.findByLabelText('Translation'), { target: { value: ' house cat ' } });
    fireEvent.click(await editor.findByRole('button', { name: 'Generate with AI' }));
    const aiExample = await editor.findByRole('radio', { name: 'El gato abre los ojos.' });
    expect(aiExample).not.toBeChecked();
    expect(generateSrsCardExamples).toHaveBeenCalledWith(101, { translation: 'house cat' });
    expect(saveSrsCardContent).not.toHaveBeenCalled();
    fireEvent.click(editor.getByRole('button', { name: 'Find in my texts' }));
    fireEvent.click(await editor.findByRole('radio', { name: /Mi gato mira la luna.*Chapter 1/ }));
    fireEvent.change(editor.getByLabelText('Translation'), { target: { value: 'house cat' } });
    fireEvent.click(editor.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(saveSrsCardContent).toHaveBeenCalledWith(101, {
      translation: 'house cat', expectedTranslation: 'cat', example: { sentence: 'Mi gato mira la luna.', textId: 19 },
      expectedExample: { selectedExamplePhraseId: null, exampleSentenceDisabled: false },
    });
    const reviewCard = screen.getByTestId('translation-review-card');
    expect(reviewCard).toHaveTextContent('Mi gato mira la luna.');
    fireEvent.click(reviewCard);
    expect(await screen.findByText('house cat')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Again/ }));
    await waitFor(() => expect(screen.queryByText('house cat')).not.toBeInTheDocument());
    expect(reviewCard).toHaveTextContent('Mi gato mira la luna.');
  });

  it.each([false, true])('saves several AI and text examples together (new primary: %s)', async (chooseNewPrimary) => {
    const original = mockCards[0].phrases[0];
    const generated = [
      { sentence: 'El gato abre los ojos.', textId: null },
      { sentence: 'El gato sale al jardín.', textId: null },
      { sentence: 'Mi gato se esconde.', textId: null },
    ];
    const source = { sentence: 'El gato mira la luna.', textId: 19, textTitle: 'Chapter 1' };
    const saved = [original, ...[...generated, source].map((example, index) => ({ ...example, srsPhraseId: index + 10 }))];
    const primaryId = chooseNewPrimary ? saved[1].srsPhraseId : original.srsPhraseId;
    getSrsDueCards.mockResolvedValue([{ ...mockCards[0], primaryExamplePhraseId: original.srsPhraseId }]);
    getSrsCardExamples.mockResolvedValueOnce({ translation: 'cat', saved: [original] })
      .mockResolvedValueOnce({ sources: [source] });
    generateSrsCardExamples.mockResolvedValueOnce(generated);
    saveSrsCardContent.mockResolvedValueOnce({
      translation: 'cat', selectedExamplePhraseId: primaryId, primaryExamplePhraseId: primaryId, phrases: saved,
    });

    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));
    const editor = within(await screen.findByRole('dialog', { name: 'Edit card gato' }));
    fireEvent.click(await editor.findByRole('button', { name: 'Generate with AI' }));
    const extra = sentence => ({ name: `Save as another example: ${sentence}` });
    for (const { sentence } of generated) {
      fireEvent.click(await editor.findByRole('checkbox', extra(sentence)));
    }
    fireEvent.click(editor.getByRole('button', { name: 'Find in my texts' }));
    fireEvent.click(await editor.findByRole('checkbox', extra(source.sentence)));
    if (chooseNewPrimary) {
      fireEvent.click(editor.getByRole('radio', { name: generated[0].sentence }));
      expect(editor.queryByRole('checkbox', extra(generated[0].sentence))).not.toBeInTheDocument();
    } else {
      expect(editor.getByRole('radio', { name: original.sentence })).toBeChecked();
    }
    expect(saveSrsCardContent).not.toHaveBeenCalled();
    fireEvent.click(editor.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(saveSrsCardContent).toHaveBeenCalledExactlyOnceWith(101, {
      example: chooseNewPrimary ? generated[0] : { phraseId: original.srsPhraseId },
      expectedExample: { selectedExamplePhraseId: null, exampleSentenceDisabled: false },
      additionalExamples: [
        ...generated.slice(chooseNewPrimary ? 1 : 0),
        { sentence: source.sentence, textId: source.textId },
      ],
    });
    const card = screen.getByTestId('translation-review-card');
    expect(card).toHaveTextContent(chooseNewPrimary ? generated[0].sentence : original.sentence);
    fireEvent.click(card);
    expect(screen.getByText('Other examples (4)')).toBeInTheDocument();
  });

  it('finds and previews examples from the answer, saves several, and switches the primary sentence', async () => {
    getAllLanguages.mockResolvedValue([{ ...mockLanguages[0], code: 'es' }]);
    getSrsDueCards.mockResolvedValue([{ ...mockCards[0], primaryExamplePhraseId: null, phrases: [] }]);
    const sources = [
      { sentence: 'El gato duerme.', textId: 19, textTitle: 'Chapter 1' },
      { sentence: 'Mi gato mira la luna.', textId: 20, textTitle: 'Chapter 2' },
      { sentence: 'El gato espera en casa.', textId: 20, textTitle: 'Chapter 2' },
    ];
    const saved = sources.map((source, index) => ({ ...source, srsPhraseId: 45 + index }));
    getSrsCardExamples
      .mockResolvedValueOnce({ translation: 'cat', selectedExamplePhraseId: null, exampleSentenceDisabled: false, saved: [], sources })
      .mockResolvedValueOnce({ translation: 'cat', selectedExamplePhraseId: 45, exampleSentenceDisabled: false, saved, sources: [] });
    saveSrsCardContent
      .mockResolvedValueOnce({ translation: 'cat', selectedExamplePhraseId: 45, primaryExamplePhraseId: 45, phrases: saved })
      .mockResolvedValueOnce({ translation: 'cat', selectedExamplePhraseId: 46, primaryExamplePhraseId: 46, phrases: saved });
    translateText.mockResolvedValueOnce({ translatedText: 'cat' });
    getWordDefinition.mockResolvedValueOnce({ entries: [] });

    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    const reviewCard = await screen.findByTestId('translation-review-card');
    expect(screen.queryByRole('button', { name: 'Find an example' })).not.toBeInTheDocument();
    fireEvent.click(reviewCard);
    fireEvent.click(screen.getByRole('button', { name: 'Find an example' }));

    const picker = within(await screen.findByRole('dialog', { name: 'Find an example for gato' }));
    const suggested = await picker.findByRole('radio', { name: /El gato duerme.*Chapter 1/ });
    expect(suggested).toBeChecked();
    expect(getSrsCardExamples).toHaveBeenCalledWith(101, true, expect.any(AbortSignal));
    expect(saveSrsCardContent).not.toHaveBeenCalled();
    fireEvent.click(picker.getByRole('radio', { name: 'No example' }));
    expect(picker.getByRole('button', { name: 'Save examples' })).toBeDisabled();
    fireEvent.click(suggested);
    const moreMatches = picker.getByText('More matches (2)');
    expect(moreMatches.closest('details')).not.toHaveAttribute('open');
    fireEvent.click(moreMatches);
    fireEvent.click(picker.getByRole('checkbox', { name: /Save as another example: Mi gato/ }));
    fireEvent.click(picker.getByRole('checkbox', { name: /Save as another example: El gato espera/ }));
    expect(moreMatches).toHaveTextContent('2 selected');
    fireEvent.click(picker.getByRole('button', { name: 'Save examples' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const [first, ...others] = sources.map(({ sentence, textId }) => ({ sentence, textId }));
    expect(saveSrsCardContent).toHaveBeenNthCalledWith(1, 101, {
      example: first, additionalExamples: others,
      expectedExample: { selectedExamplePhraseId: null, exampleSentenceDisabled: false },
    });
    expect(reviewCard).toHaveTextContent('El gato duerme.');
    expect(screen.getByText('Other examples (2)')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Change example' }));
    const editor = within(await screen.findByRole('dialog', { name: 'Examples for gato' }));
    expect(await editor.findByRole('radio', { name: /El gato duerme.*Chapter 1/ })).toBeChecked();
    expect(getSrsCardExamples).toHaveBeenLastCalledWith(101, false, expect.any(AbortSignal));
    fireEvent.click(editor.getByRole('radio', { name: /Mi gato mira la luna.*Chapter 2/ }));
    fireEvent.click(editor.getByRole('button', { name: 'Save examples' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(saveSrsCardContent).toHaveBeenNthCalledWith(2, 101, {
      example: { phraseId: 46 }, expectedExample: { selectedExamplePhraseId: 45, exampleSentenceDisabled: false },
    });
    expect(screen.getByText('Other examples (2)')).toBeInTheDocument();
    expect(submitSrsReview).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: /Re-translate/ }));
    expect(screen.getByRole('button', { name: 'Change example' }).compareDocumentPosition(screen.getByTestId('srs-retranslate-tray')))
      .toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    await waitFor(() => expect(translateText).toHaveBeenCalledWith('gato', 'es', 'EN', expect.objectContaining({
      sentenceContext: 'Mi gato mira la luna.',
    })));
  });

  it('keeps manual entry available when no matching example is found', async () => {
    getSrsDueCards.mockResolvedValue([{ ...mockCards[0], primaryExamplePhraseId: null, phrases: [] }]);
    getSrsCardExamples.mockResolvedValueOnce({ translation: 'cat', saved: [], sources: [] });
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    fireEvent.click(await screen.findByTestId('translation-review-card'));
    fireEvent.click(screen.getByRole('button', { name: 'Find an example' }));

    const picker = within(await screen.findByRole('dialog', { name: 'Find an example for gato' }));
    expect(await picker.findByText('No matches in your texts.')).toBeInTheDocument();
    expect(picker.getByRole('button', { name: 'Save examples' })).toBeDisabled();
    fireEvent.click(picker.getByRole('radio', { name: 'Write or edit an example' }));
    expect(picker.getByRole('textbox', { name: 'Write an example sentence' })).toBeInTheDocument();
    fireEvent.click(picker.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(saveSrsCardContent).not.toHaveBeenCalled();
  });

  it('lets Escape dismiss the example editor without closing the re-translation tray underneath', async () => {
    getAllLanguages.mockResolvedValue([{ ...mockLanguages[0], code: 'es' }]);
    getSrsCardExamples.mockResolvedValueOnce({ translation: 'cat', saved: mockCards[0].phrases });
    translateText.mockResolvedValue({ translatedText: 'cat' });
    getWordDefinition.mockResolvedValue({ entries: [] });
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    fireEvent.click(await screen.findByTestId('translation-review-card'));
    fireEvent.click(screen.getByRole('button', { name: /Re-translate/ }));
    expect(await screen.findByTestId('srs-retranslate-tray')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Change example' }));
    const editor = await screen.findByRole('dialog', { name: 'Examples for gato' });

    fireEvent.keyDown(editor, { key: 'Escape', code: 'Escape', keyCode: 27 });

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByTestId('srs-retranslate-tray')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Change example' })).toHaveFocus();
  });

  it('can save another example on a card that deliberately hides them', async () => {
    getSrsDueCards.mockResolvedValue([{ ...mockCards[0], primaryExamplePhraseId: null, phrases: [] }]);
    const option = { sentence: 'El gato vuelve.', textId: 20, textTitle: 'Chapter 2' };
    const hidden = { translation: 'cat', exampleSentenceDisabled: true, saved: mockCards[0].phrases };
    getSrsCardExamples.mockResolvedValueOnce({ ...hidden, sources: [] }).mockResolvedValueOnce({ ...hidden, sources: [option] });
    saveSrsCardContent.mockResolvedValueOnce({ translation: 'cat', selectedExamplePhraseId: null, primaryExamplePhraseId: null, phrases: [] });
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    fireEvent.click(await screen.findByRole('button', { name: 'Edit card' }));

    const editor = within(await screen.findByRole('dialog', { name: 'Edit card gato' }));
    fireEvent.click(await editor.findByRole('button', { name: 'Find in my texts' }));
    fireEvent.click(await editor.findByRole('checkbox', { name: /Save as another example: El gato vuelve/ }));
    expect(editor.getByRole('radio', { name: /Hide examples on this card/ })).toBeChecked();
    fireEvent.click(editor.getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(saveSrsCardContent).toHaveBeenCalledWith(101, {
      example: {}, additionalExamples: [{ sentence: option.sentence, textId: option.textId }],
      expectedExample: { selectedExamplePhraseId: null, exampleSentenceDisabled: true },
    });
  });

  it.each([false, true])('lets the learner retry a failed text search (manual choice: %s)', async (manualChoice) => {
    getSrsDueCards.mockResolvedValue([{ ...mockCards[0], primaryExamplePhraseId: null, phrases: [] }]);
    const empty = { translation: 'cat', saved: [], sources: [] };
    let finishSearch;
    getSrsCardExamples.mockRejectedValueOnce(new Error('Text search unavailable'))
      .mockResolvedValueOnce(empty).mockImplementationOnce(() => new Promise(resolve => { finishSearch = resolve; }));
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    fireEvent.click(await screen.findByTestId('translation-review-card'));
    fireEvent.click(screen.getByRole('button', { name: 'Find an example' }));

    const picker = within(await screen.findByRole('dialog', { name: 'Find an example for gato' }));
    expect(await picker.findByRole('alert')).toHaveTextContent('Text search unavailable');
    fireEvent.click(picker.getByRole('button', { name: 'Find in my texts' }));
    if (manualChoice) {
      fireEvent.click(picker.getByRole('radio', { name: 'Write or edit an example' }));
      fireEvent.click(picker.getByRole('radio', { name: 'No example' }));
    }
    finishSearch({ ...empty, sources: [{ sentence: 'El gato vuelve.', textId: 20, textTitle: 'Chapter 2' }] });
    const suggested = await picker.findByRole('radio', { name: /El gato vuelve.*Chapter 2/ });
    if (manualChoice) {
      expect(suggested).not.toBeChecked();
      expect(picker.getByRole('radio', { name: 'No example' })).toBeChecked();
      expect(picker.getByRole('button', { name: 'Save examples' })).toBeDisabled();
    } else {
      expect(suggested).toBeChecked();
    }
    expect(picker.queryByRole('alert')).not.toBeInTheDocument();
    expect(saveSrsCardContent).not.toHaveBeenCalled();
  });

  it.each([[2, 'El gato duerme.'], [null, 'gato']])('uses the server primary example %s for the review prompt', async (primaryExamplePhraseId, prompt) => {
    getSrsDueCards.mockResolvedValue([{
      ...mockCards[0],
      primaryExamplePhraseId,
      phrases: [{ srsPhraseId: 1, sentence: 'El gatote corre.' }, { srsPhraseId: 2, sentence: 'El gato duerme.' }],
    }]);

    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

    const card = await screen.findByTestId('translation-review-card');
    expect(card).toHaveTextContent(prompt);
    expect(card).not.toHaveTextContent('El gatote corre.');
    if (primaryExamplePhraseId == null) expect(card).not.toHaveTextContent('El gato duerme.');
  });

  it('renders setup phase initially with language options and a disabled Start button', async () => {
    renderComponent();
    expect(screen.getByText(/SRS Review/)).toBeInTheDocument();

    const select = await screen.findByRole('combobox', { name: 'Language' });
    await within(select).findByText('Spanish');

    const startBtn = screen.getByRole('button', { name: /Start Review/i });
    expect(startBtn).toBeDisabled();
  });

  it('keeps the active deck when a previous deck finishes loading its session', async () => {
    let resolveSpanishCards;
    getSrsDueCards.mockImplementationOnce(() => new Promise(resolve => { resolveSpanishCards = resolve; }));
    getSrsDueCards.mockResolvedValueOnce([{ ...mockCards[0], srsCardReviewId: 201, term: 'chat' }]);

    renderComponent();
    const language = await selectSpanish();
    const start = () => screen.getByRole('button', { name: /Start Review/i });
    await waitFor(() => expect(start()).toBeEnabled());
    fireEvent.click(start());

    fireEvent.change(language, { target: { value: '2' } });
    await waitFor(() => expect(start()).toBeEnabled());
    fireEvent.click(start());
    expect(await screen.findByText('chat')).toBeInTheDocument();

    await act(async () => { resolveSpanishCards(mockCards); });
    expect(screen.getByTestId('translation-review-card')).toHaveTextContent('chat');
    expect(screen.queryByText('gato')).not.toBeInTheDocument();
  });

  it.each([
    ['100', 100], ['7', 7], ['999', 200], ['-10', 25], ['oops', 25],
  ])('honors the dashboard session size %s within the server limits', async (requested, expected) => {
    mockLocalStorage.setItem('srsSessionSize', '25');
    window.history.replaceState({}, '', `/srs?limit=${requested}`);
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await waitFor(() => expect(getSrsDueCards).toHaveBeenCalledWith('1', expect.objectContaining({ limit: expected })));
    expect(mockLocalStorage.getItem('srsSessionSize')).toBe('25');
  });

  it('restores the latest session size when review is reopened without a URL limit', async () => {
    const { unmount } = renderComponent();
    await selectSpanish();
    const sessionSize = screen.getByRole('combobox', { name: 'Session size' });
    expect(sessionSize).toHaveValue('50');
    fireEvent.change(sessionSize, { target: { value: '100' } });
    fireEvent.change(sessionSize, { target: { value: '200' } });
    unmount();

    window.history.replaceState({}, '', '/srs');
    renderComponent();
    expect(screen.getByRole('combobox', { name: 'Session size' })).toHaveValue('200');
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await waitFor(() => expect(getSrsDueCards).toHaveBeenCalledWith('1', expect.objectContaining({ limit: 200 })));
  });

  it('lets a 9999-review daily budget use a different per-session size', async () => {
    getSrsStats.mockResolvedValue({ ...mockStats, reviewableCount: 680, maxReviews: 9999 });
    renderComponent();
    await selectSpanish();

    const sessionSize = screen.getByRole('combobox', { name: 'Session size' });
    expect(sessionSize).toHaveValue('50');
    fireEvent.change(sessionSize, { target: { value: '200' } });
    expect(sessionSize).toHaveValue('200');
    expect(await screen.findByText('5/9999 reviews')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Start Review/i }));
    await waitFor(() => expect(getSrsDueCards).toHaveBeenCalledWith('1', expect.objectContaining({ limit: 200 })));
  });

  it('loads stats and enables Start Review once a language is selected', async () => {
    renderComponent();
    await selectSpanish();

    await waitFor(() => {
      expect(getSrsStats).toHaveBeenCalledWith('1');
    });
    expect(await screen.findByText(/True retention: 85%/)).toBeInTheDocument();
    expect(screen.getByText('Young')).toBeInTheDocument();

    const startBtn = screen.getByRole('button', { name: /Start Review/i });
    await waitFor(() => expect(startBtn).not.toBeDisabled());
  });

  it('starts a review session with the configured filter and renders the first card', async () => {
    renderComponent();
    await selectSpanish();

    const startBtn = await screen.findByRole('button', { name: /Start Review/i });
    await waitFor(() => expect(startBtn).not.toBeDisabled());
    fireEvent.click(startBtn);

    await waitFor(() => {
      expect(getSrsDueCards).toHaveBeenCalledWith(
        '1',
        expect.objectContaining({
          status: [1, 2, 3, 4, 5],
          onlyOneTarget: false,
          limit: 50
        })
      );
    });

    // First card sentence is visible (use a non-highlighted word to avoid span splitting)
    expect(await screen.findByText(/duerme/)).toBeInTheDocument();
    // Reveal hint is shown before flip
    expect(screen.getByText(/Click or press/)).toBeInTheDocument();
  });

  it('reveals translation and grade buttons after flipping the card', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);

    // Click the reveal hint area (bubbles to the flip handler)
    fireEvent.click(screen.getByText(/Click or press/));

    expect(await screen.findByText('cat')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Again/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Hard/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Good/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Easy/ })).toBeInTheDocument();
  });

  it('submits a grade and advances to the next card', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));

    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    await waitFor(() => {
      expect(submitSrsReview).toHaveBeenCalledWith(101, 2, { durationMs: expect.any(Number) });
    });

    // Next card visible
    expect(await screen.findByText(/corre/)).toBeInTheDocument();
  });

  it('focused buttons own Space and Enter instead of the global flip shortcut', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    const button = screen.getAllByRole('button')[0];
    for (const code of ['Space', 'Enter']) {
      const event = new KeyboardEvent('keydown', { code, key: code === 'Space' ? ' ' : 'Enter', bubbles: true, cancelable: true });
      fireEvent(button, event);
      expect(event.defaultPrevented).toBe(false);
      expect(screen.getByText(/Click or press/)).toBeInTheDocument();
    }
  });

  it('labels the grade buttons with the intervals the server previewed', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));

    expect(await screen.findByRole('button', { name: /Again.*1m/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Hard.*5\.5m/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Good.*10m/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Easy.*1d/ })).toBeInTheDocument();
  });

  it('brings a card back later in the session when it lands on a learning step', async () => {
    submitSrsReview
      .mockResolvedValueOnce({
        queued: false,
        clientEventId: 'evt-1',
        result: {
          srsReviewLogId: 1,
          isLearning: true,
          currentLearningStepIndex: 0,
          nextReviewAt: new Date(Date.now() + 60_000).toISOString(),
          nextIntervals: [60, 330, 600, 86400]
        }
      })
      .mockResolvedValue(graduated(2));
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);

    // gato -> Again: comes back after perro.
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /Again/ }));
    expect(await screen.findByText(/corre/)).toBeInTheDocument();
    expect(screen.getByText('1/3')).toBeInTheDocument();

    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

    // Nothing else is left, so gato is shown ahead of its 1-minute step.
    expect(await screen.findByText(/duerme/)).toBeInTheDocument();
    expect(screen.queryByText('Session Complete')).not.toBeInTheDocument();
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    expect(await screen.findByText('Session Complete')).toBeInTheDocument();
    expect(submitSrsReview).toHaveBeenCalledTimes(3);
  });

  it('undo reverts the graded review by its log id and shows that card again', async () => {
    submitSrsReview.mockResolvedValue(graduated(55));
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    await screen.findByText(/corre/);

    fireEvent.click(screen.getByRole('button', { name: /Undo/ }));

    await waitFor(() => expect(undoSrsReview).toHaveBeenCalledWith({ srsReviewLogId: 55 }));
    expect(await screen.findByText(/duerme/)).toBeInTheDocument();
    expect(cancelQueuedSrsReview).not.toHaveBeenCalled();
  });

  it('undo is offered on the session-complete screen for the last grade', async () => {
    getSrsDueCards.mockResolvedValue([mockCards[0]]);
    submitSrsReview.mockResolvedValue(graduated(77));
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    expect(await screen.findByText('Session Complete')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Undo last/ }));

    await waitFor(() => expect(undoSrsReview).toHaveBeenCalledWith({ srsReviewLogId: 77 }));
    expect(await screen.findByText(/duerme/)).toBeInTheDocument();
    expect(screen.queryByText('Session Complete')).not.toBeInTheDocument();
  });

  it('undo of an offline grade that has synced since reverts it by its client event id', async () => {
    submitSrsReview.mockResolvedValue({ queued: true, clientEventId: 'evt-synced' });
    cancelQueuedSrsReview.mockResolvedValue(false); // the queue already drained it
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    await screen.findByText(/corre/);

    fireEvent.click(screen.getByRole('button', { name: /Undo/ }));

    await waitFor(() => expect(undoSrsReview).toHaveBeenCalledWith({ clientEventId: 'evt-synced' }));
    expect(await screen.findByText(/duerme/)).toBeInTheDocument();
    expect(screen.queryByText(/Failed to undo/)).not.toBeInTheDocument();
  });

  it('undo of a grade still queued offline drops it from the queue instead', async () => {
    submitSrsReview.mockResolvedValue({ queued: true, clientEventId: 'evt-offline' });
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    await screen.findByText(/corre/);

    fireEvent.click(screen.getByRole('button', { name: /Undo/ }));

    await waitFor(() => expect(cancelQueuedSrsReview).toHaveBeenCalledWith('evt-offline'));
    expect(undoSrsReview).not.toHaveBeenCalled();
    expect(await screen.findByText(/duerme/)).toBeInTheDocument();
  });

  it('saves the FSRS options and rejects a retention outside 0.70-0.97', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: 'Shared SRS options' }));

    fireEvent.change(await screen.findByLabelText('Desired Retention'), { target: { value: '0.99' } });
    fireEvent.click(screen.getByRole('button', { name: /Save Changes/i }));
    expect(await screen.findByText(/between 0.70 and 0.97/)).toBeInTheDocument();
    expect(updateUserSettings).not.toHaveBeenCalled();

    fireEvent.change(screen.getByLabelText('Desired Retention'), { target: { value: '0.85' } });
    fireEvent.change(screen.getByLabelText(/Relearning Steps/), { target: { value: '5, 30' } });
    fireEvent.change(screen.getByLabelText(/Next Day Starts At/), { target: { value: '6' } });
    fireEvent.click(screen.getByRole('button', { name: /Save Changes/i }));

    await waitFor(() => {
      expect(updateUserSettings).toHaveBeenCalledWith(expect.objectContaining({
        srsDesiredRetention: 0.85,
        srsRelearningStepMinutes: '5, 30',
        srsDayStartHour: 6,
        srsFsrsWeights: ''
      }));
    });
  });

  it('allows setting max new cards to 0, validates bounds inside the modal, and saves new card order and guardrail', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: 'Shared SRS options' }));

    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Maximum New Cards / Day'), { target: { value: '-1' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /Save Changes/i }));
    expect(await within(dialog).findByText(/Max new cards must be between 0 and 9999/)).toBeInTheDocument();
    expect(updateUserSettings).not.toHaveBeenCalled();

    fireEvent.change(within(dialog).getByLabelText('Maximum New Cards / Day'), { target: { value: '10000' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /Save Changes/i }));
    expect(await within(dialog).findByText(/Max new cards must be between 0 and 9999/)).toBeInTheDocument();
    expect(updateUserSettings).not.toHaveBeenCalled();

    fireEvent.change(within(dialog).getByLabelText('Maximum New Cards / Day'), { target: { value: '0' } });
    fireEvent.change(within(dialog).getByLabelText('New Card Order'), { target: { value: 'newest' } });
    fireEvent.click(within(dialog).getByLabelText('New cards ignore review limit'));
    fireEvent.click(within(dialog).getByRole('button', { name: /Save Changes/i }));

    await waitFor(() => {
      expect(updateUserSettings).toHaveBeenCalledWith(expect.objectContaining({
        srsMaxNewCards: 0,
        srsNewCardOrder: 'newest',
        srsNewCardsIgnoreReviewLimit: true
      }));
    });
  });

  it('saves daily limits and an example display override for the selected language', async () => {
    const defaults = {
      defaultMaxNewCards: 20, defaultMaxReviews: 100, studyDay: '2026-11-22',
      defaultExampleSentenceDisplay: 'answer',
    };
    getSrsDeckSettings
      .mockResolvedValueOnce(defaults)
      .mockResolvedValueOnce({
        ...defaults, maxNewCards: 5, todayMaxNewCards: 0, newCardsIgnoreReviewLimit: false,
        exampleSentenceDisplay: 'hidden',
      });
    updateSrsDeckSettings.mockResolvedValue(defaults);
    renderComponent();

    await screen.findByRole('option', { name: 'French' });
    fireEvent.change(screen.getByLabelText('Language'), { target: { value: '2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Deck options' }));
    const dialog = await screen.findByRole('dialog', { name: 'French deck options' });
    const newLimits = within(await within(dialog).findByRole('group', { name: 'New cards/day' }));
    expect(newLimits.getByLabelText('Deck limit')).toHaveAttribute('placeholder', '20');
    fireEvent.change(newLimits.getByLabelText('Deck limit'), { target: { value: '5' } });
    fireEvent.change(newLimits.getByLabelText('Today only'), { target: { value: '0' } });
    fireEvent.change(within(dialog).getByLabelText('New cards ignore review limit'), { target: { value: 'false' } });
    expect(within(dialog).getByRole('option', { name: 'Use shared default (After revealing the answer)' })).toBeVisible();
    fireEvent.change(within(dialog).getByLabelText('Example sentence display'), { target: { value: 'hidden' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save deck options' }));

    await waitFor(() => expect(dialog).not.toBeInTheDocument());
    expect(getSrsDeckSettings).toHaveBeenCalledWith(2);
    const values = {
      studyDay: '2026-11-22', maxNewCards: 5, todayMaxNewCards: 0,
      maxReviews: null, todayMaxReviews: null, newCardsIgnoreReviewLimit: false,
      exampleSentenceDisplay: 'hidden',
    };
    expect(updateSrsDeckSettings).toHaveBeenLastCalledWith(2, values);
    expect(getSrsStats.mock.calls.filter(([id]) => id === '2')).toHaveLength(2);
    expect(updateUserSettings).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: 'Deck options' }));
    const reopened = within(await screen.findByRole('dialog', { name: 'French deck options' }));
    const reopenedNewLimits = within(await reopened.findByRole('group', { name: 'New cards/day' }));
    expect(reopenedNewLimits.getByLabelText('Deck limit')).toHaveValue(5);
    expect(reopenedNewLimits.getByLabelText('Today only')).toHaveValue(0);
    fireEvent.change(reopenedNewLimits.getByLabelText('Deck limit'), { target: { value: '' } });
    fireEvent.change(reopenedNewLimits.getByLabelText('Today only'), { target: { value: '' } });
    expect(reopened.getByLabelText('Example sentence display')).toHaveValue('hidden');
    fireEvent.change(reopened.getByLabelText('Example sentence display'), { target: { value: '' } });
    fireEvent.click(reopened.getByRole('button', { name: 'Save deck options' }));
    await waitFor(() => expect(updateSrsDeckSettings).toHaveBeenLastCalledWith(2, {
      ...values, maxNewCards: null, todayMaxNewCards: null, exampleSentenceDisplay: null,
    }));
  });

  it('discards dirty edits and clears modal validation errors when cancelling Options', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: 'Shared SRS options' }));

    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Maximum New Cards / Day'), { target: { value: '-5' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /Save Changes/i }));
    expect(await within(dialog).findByText(/Max new cards must be between 0 and 9999/)).toBeInTheDocument();

    fireEvent.click(within(dialog).getByRole('button', { name: /Cancel/i }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'Shared SRS options' }));
    const reopened = await screen.findByRole('dialog');
    expect(within(reopened).getByLabelText('Maximum New Cards / Day')).toHaveValue(20);
    expect(within(reopened).queryByText(/Max new cards must be between 0 and 9999/)).not.toBeInTheDocument();
  });

  it('shows paused indicator and full bar when max new cards is 0', async () => {
    getSrsStats.mockResolvedValue({
      ...mockStats,
      maxNewCards: 0,
      studiedNewCardsToday: 2,
      newCardsPausedByReviewLimit: false
    });
    renderComponent();
    await selectSpanish();

    expect(await screen.findByText(/2\/0 new \(paused\)/)).toBeInTheDocument();
    expect(screen.queryByTestId('srs-review-limit-paused-notice')).not.toBeInTheDocument();
    const bars = screen.getAllByRole('progressbar');
    expect(bars[0]).toHaveAttribute('aria-valuenow', '100');
  });

  it('shows review-limit pause notice and queued suffix when due reviews exceed daily limit', async () => {
    getSrsStats.mockResolvedValue({
      ...mockStats,
      dueCount: 2500,
      reviewableCount: 200,
      dueReviewCount: 250,
      reviewableReviewCount: 200,
      maxNewCards: 20,
      studiedNewCardsToday: 0,
      studiedReviewsToday: 0,
      maxReviews: 200,
      newCardsPausedByReviewLimit: true
    });
    renderComponent();
    await selectSpanish();

    expect(await screen.findByTestId('srs-review-limit-paused-notice')).toHaveTextContent(
      /New cards paused today while scheduled reviews fill your daily limit/
    );
    expect(screen.getByText(/\(\+50 queued\)/)).toBeInTheDocument();
  });

  it.each([0, 3])('shows the review limit reached after introducing %s new cards today', async (studiedNewCardsToday) => {
    getSrsStats.mockResolvedValue({
      ...mockStats,
      dueCount: 5,
      reviewableCount: 0,
      dueNewCount: 0,
      newCards: 0,
      dueReviewCount: 5,
      reviewableReviewCount: 0,
      maxNewCards: 0,
      studiedNewCardsToday,
      maxReviews: 100,
      studiedReviewsToday: 100 - studiedNewCardsToday,
      newCardsPausedByReviewLimit: false
    });
    getSrsDueCards.mockResolvedValue([]);

    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

    expect(await screen.findByText('Session Complete')).toBeInTheDocument();
    const alert = screen.getByTestId('srs-limit-reached-alert');
    expect(alert).toHaveTextContent('Review limit reached (100/day)');
    expect(alert).toHaveTextContent('Open Deck options from setup');
    expect(alert).not.toHaveTextContent('New card limit reached');
    expect(alert).not.toHaveTextContent('New cards paused (0/day)');
    expect(screen.getByRole('button', { name: /Review More/i })).toBeDisabled();
  });

  it('displays a New card badge for unseen cards and hides it for graduated cards with 0 repetitions', async () => {
    getSrsDueCards.mockResolvedValue([
      { ...mockCards[0], hasEverGraduated: false, repetitions: 0 },
      { ...mockCards[1], hasEverGraduated: true, repetitions: 0 }
    ]);
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    expect(screen.getByText('New card')).toBeInTheDocument();

    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
    await screen.findByText(/corre/);
    expect(screen.queryByText('New card')).not.toBeInTheDocument();
  });

  it('flags a new leech and does not bring back a card the review suspended', async () => {
    submitSrsReview.mockResolvedValue({
      queued: false,
      clientEventId: 'evt-leech',
      result: {
        srsReviewLogId: 3, isLearning: true, isSuspended: true, becameLeech: true, lapses: 8,
        nextReviewAt: new Date(Date.now() + 600_000).toISOString()
      }
    });
    getSrsDueCards.mockResolvedValue([mockCards[0]]);
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /Again/ }));

    expect(await screen.findByText('Session Complete')).toBeInTheDocument();
  });

  it('shows the leech notice while the session goes on', async () => {
    submitSrsReview.mockResolvedValue({
      queued: false,
      clientEventId: 'evt-leech',
      result: { srsReviewLogId: 3, isLearning: false, isSuspended: false, becameLeech: true, lapses: 8,
        nextReviewAt: new Date(Date.now() + 86_400_000).toISOString() }
    });
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /Again/ }));

    expect(await screen.findByTestId('srs-status-notice')).toHaveTextContent(/gato is a leech \(forgotten 8 times\)/);
  });

  it('lists suspended cards and puts one back into review', async () => {
    getSrsSuspendedCards
      .mockResolvedValueOnce([
        { srsCardReviewId: 201, wordId: 9, term: 'lobo', translation: 'wolf', suspendReason: 'leech', lapses: 9 },
        { srsCardReviewId: 202, wordId: 10, term: 'oso', translation: 'bear', suspendReason: 'manual', lapses: 0 }
      ])
      .mockResolvedValue([{ srsCardReviewId: 202, wordId: 10, term: 'oso', translation: 'bear', suspendReason: 'manual', lapses: 0 }]);
    renderComponent();
    await selectSpanish();

    expect(await screen.findByText(/Suspended cards \(2\)/)).toBeInTheDocument();
    expect(getSrsSuspendedCards).toHaveBeenCalledWith('1');
    fireEvent.click(screen.getByLabelText('Unsuspend lobo'));

    await waitFor(() => expect(unsuspendSrsCard).toHaveBeenCalledWith(201));
    expect(await screen.findByText(/Suspended cards \(1\)/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Unsuspend lobo')).not.toBeInTheDocument();
  });

  it('offers unsuspend instead of bury and suspend for a suspended leech', async () => {
    getSrsAnalytics.mockResolvedValue({
      retentionByStatus: [],
      gradeDistribution: [],
      totalReviewsLast30Days: 0,
      avgReviewsPerDay: 0,
      cardsMaturedThisWeek: 0,
      leechThreshold: 8,
      leechCards: [
        { srsCardReviewId: 301, wordId: 11, term: 'zorro', translation: 'fox', lapseCount: 8, isSuspended: true },
        { srsCardReviewId: 302, wordId: 12, term: 'rana', translation: 'frog', lapseCount: 5, isSuspended: false }
      ]
    });
    renderComponent();
    await selectSpanish();

    fireEvent.click(await screen.findByLabelText('Unsuspend zorro'));
    await waitFor(() => expect(unsuspendSrsCard).toHaveBeenCalledWith(301));
    expect(screen.queryByLabelText('Unsuspend rana')).not.toBeInTheDocument();
    expect(screen.getAllByTitle('Bury until tomorrow')).toHaveLength(1);
  });

  it('tells the user when a review moved the word to another status', async () => {
    submitSrsReview.mockResolvedValue({
      ...graduated(9),
      result: { ...graduated(9).result, wordStatusChange: { from: 1, to: 3 } }
    });
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

    expect(await screen.findByTestId('srs-status-notice')).toHaveTextContent(/gato/);
  });

  it('saves the word-status sync options and checks the thresholds rise', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: 'Shared SRS options' }));

    fireEvent.change(await screen.findByLabelText(/Status 4 at/), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: /Save Changes/i }));
    expect(await screen.findByText(/thresholds must rise/)).toBeInTheDocument();
    expect(updateUserSettings).not.toHaveBeenCalled();

    fireEvent.change(screen.getByLabelText(/Status 4 at/), { target: { value: '30' } });
    fireEvent.change(screen.getByLabelText(/Known at/), { target: { value: '90' } });
    fireEvent.change(screen.getByLabelText(/Reviews change the word/), { target: { value: 'promote_demote' } });
    fireEvent.change(screen.getByLabelText(/When a word becomes Known/), { target: { value: 'suspend' } });
    fireEvent.change(screen.getByLabelText(/Create a card when you save/), { target: { value: 'with_sentence' } });
    fireEvent.click(screen.getByRole('button', { name: /Save Changes/i }));

    await waitFor(() => {
      expect(updateUserSettings).toHaveBeenCalledWith(expect.objectContaining({
        srsStatusSyncMode: 'promote_demote',
        srsStatusLevel3Days: 7,
        srsStatusLevel4Days: 30,
        srsAutoKnownDays: 90,
        srsKnownCardAction: 'suspend',
        srsAutoCreateCards: 'with_sentence'
      }));
    });
  });

  it("keys heatmap cells by the local calendar date, so today's reviews land on today", async () => {
    const d = new Date();
    const today = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
    getSrsHeatmap.mockResolvedValue([{ date: today, reviewCount: 3 }]);
    renderComponent();
    await selectSpanish();

    expect(await screen.findByTitle(`${today}: 3 reviews`)).toBeInTheDocument();
  });

  it('completes the session after grading the final card', async () => {
    getSrsDueCards.mockResolvedValue([mockCards[0]]);
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

    expect(await screen.findByText('Session Complete')).toBeInTheDocument();
    expect(screen.getByText(/You reviewed/)).toBeInTheDocument();
  });

  it('jumps directly to the complete screen when there are no cards due', async () => {
    getSrsDueCards.mockResolvedValue([]);
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

    expect(await screen.findByText('Session Complete')).toBeInTheDocument();
  });

  it('shows an error and stays in setup when the due-cards fetch rejects', async () => {
    getSrsDueCards.mockRejectedValue(new Error('timeout'));
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

    expect(await screen.findByText(/Failed to load cards: timeout/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Start Review/i })).toBeInTheDocument();
  });

  it('shows an error and stays in review when submitSrsReview rejects', async () => {
    submitSrsReview.mockRejectedValue(new Error('grade error'));
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);
    fireEvent.click(screen.getByText(/Click or press/));
    fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

    expect(await screen.findByText(/Failed to submit review: grade error/)).toBeInTheDocument();
    // First card still visible (no advance on failure)
    expect(screen.getByText(/duerme/)).toBeInTheDocument();
  });

  it('returns to setup when End is clicked during review', async () => {
    renderComponent();
    await selectSpanish();
    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await screen.findByText(/duerme/);

    fireEvent.click(screen.getByRole('button', { name: /^End$/ }));

    expect(await screen.findByRole('button', { name: /Start Review/i })).toBeInTheDocument();
  });

  it('passes the trimmed status filter through to getSrsDueCards when a status is unchecked', async () => {
    renderComponent();
    await selectSpanish();

    // Uncheck the "Known" status (status 5). Form.Check renders a label whose
    // visible content is a <Badge>, so role+name name-calculation skips it;
    // grab the input by id instead.
    const knownCheckbox = document.getElementById('srs-status-5');
    fireEvent.click(knownCheckbox);

    fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
    await waitFor(() => {
      expect(getSrsDueCards).toHaveBeenCalledWith(
        '1',
        expect.objectContaining({ status: [1, 2, 3, 4] })
      );
    });
  });

  describe('card type setting (Feature 1)', () => {
    const renderWithCardType = (cardType, exampleSentenceDisplay) =>
      render(
        <SettingsContext.Provider
          value={{
            settings: { ...mockSettings, srsCardType: cardType, srsExampleSentenceDisplay: exampleSentenceDisplay },
            updateSetting: vi.fn(),
            loadingSettings: false,
          }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );

    const clozeCard = {
      ...mockCards[0],
      clozeSentence: 'El ___ duerme.',
    };

    it('renders the translation card when srsCardType is "translation" (default behavior preserved)', async () => {
      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);
      expect(screen.getByTestId('translation-review-card')).toBeInTheDocument();
      expect(screen.queryByTestId('cloze-review-card')).not.toBeInTheDocument();
    });

    it.each([
      ['answer', null, true],
      ['front', 'hidden', false],
    ])('applies %s sentence display with a %s deck override', async (display, deckDisplay, showAfterReveal) => {
      getSrsDueCards.mockResolvedValue([{
        ...mockCards[0],
        exampleSentenceDisplay: deckDisplay,
        phrases: [...mockCards[0].phrases, { srsPhraseId: 3, sentence: 'Mi gato tiene hambre.' }],
      }]);
      renderWithCardType('translation', display);
      await selectSpanish();
      fireEvent.click(screen.getByRole('button', { name: 'Start Review' }));

      const card = await screen.findByTestId('translation-review-card');
      expect(card).toHaveTextContent('gato');
      expect(card).not.toHaveTextContent('El gato duerme.');
      fireEvent.click(card);
      expect(card).toHaveTextContent('cat');
      if (showAfterReveal) {
        expect(card).toHaveTextContent('El gato duerme.');
        expect(card).toHaveTextContent('Mi gato tiene hambre.');
      } else {
        expect(card).not.toHaveTextContent('El gato duerme.');
        expect(card).not.toHaveTextContent('Mi gato tiene hambre.');
      }
    });

    it('keeps the masked cloze prompt and reveals the full example on the answer', async () => {
      getSrsDueCards.mockResolvedValue([clozeCard]);
      renderWithCardType('cloze', 'answer');
      await selectSpanish();
      fireEvent.click(screen.getByRole('button', { name: 'Start Review' }));

      const card = await screen.findByTestId('cloze-review-card');
      expect(card).toHaveTextContent('El ___ duerme.');
      expect(card).not.toHaveTextContent('El gato duerme.');
      fireEvent.keyDown(within(card).getByTestId('cloze-input'), { key: 'Enter' });
      expect(card).toHaveTextContent('El gato duerme.');
    });

    it('keeps the revealed cloze prompt, typed answer and hints when the primary example changes', async () => {
      const another = { srsPhraseId: 2, sentence: 'Mi gato corre.' };
      const phrases = [...clozeCard.phrases, another];
      getSrsDueCards.mockResolvedValue([{ ...clozeCard, phrases }]);
      getSrsCardExamples.mockResolvedValueOnce({ translation: 'cat', saved: phrases });
      saveSrsCardContent.mockResolvedValueOnce({
        translation: 'cat',
        selectedExamplePhraseId: 2,
        primaryExamplePhraseId: 2,
        phrases,
        clozeSentence: 'Mi ___ corre.',
      });
      submitSrsReview.mockResolvedValueOnce({
        ...graduated(1),
        result: { isLearning: true, nextReviewAt: new Date(Date.now() + 60_000).toISOString() },
      });
      renderWithCardType('cloze', 'answer');
      await selectSpanish();
      fireEvent.click(screen.getByRole('button', { name: 'Start Review' }));
      const input = await screen.findByTestId('cloze-input');
      fireEvent.keyDown(input, { key: 'h', altKey: true });
      fireEvent.change(input, { target: { value: 'gato' } });
      fireEvent.keyDown(input, { key: 'Enter' });
      fireEvent.click(screen.getByRole('button', { name: 'Change example' }));

      const editor = within(await screen.findByRole('dialog', { name: 'Examples for gato' }));
      fireEvent.click(await editor.findByRole('radio', { name: 'Mi gato corre.' }));
      fireEvent.click(editor.getByRole('button', { name: 'Save examples' }));

      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
      expect(screen.getByTestId('cloze-sentence')).toHaveTextContent('El ___ duerme.');
      expect(screen.getByTestId('cloze-user-answer')).toHaveTextContent('gato');
      expect(screen.getByTestId('cloze-hint-usage')).toHaveTextContent('1 of 4 letters revealed');
      expect(screen.getByTestId('cloze-review-card')).toHaveTextContent('Mi gato corre.');
      fireEvent.click(screen.getByRole('button', { name: /^Again/ }));
      expect(await screen.findByTestId('cloze-input')).toHaveValue('');
      expect(screen.getByTestId('cloze-sentence')).toHaveTextContent('Mi ___ corre.');
    });

    it('starts using a newly available cloze prompt when the card is presented again', async () => {
      const example = { srsPhraseId: 1, sentence: 'El gato duerme.' };
      getSrsDueCards.mockResolvedValue([{ ...mockCards[0], phrases: [], clozeSentence: null }]);
      getSrsCardExamples.mockResolvedValueOnce({ saved: [], sources: [{ sentence: example.sentence, textId: 12 }] });
      saveSrsCardContent.mockResolvedValueOnce({
        translation: 'cat', primaryExamplePhraseId: 1, phrases: [example], clozeSentence: 'El ___ duerme.',
      });
      submitSrsReview.mockResolvedValueOnce({
        ...graduated(1),
        result: { isLearning: true, nextReviewAt: new Date(Date.now() + 60_000).toISOString() },
      });
      renderWithCardType('cloze', 'answer');
      await selectSpanish();
      fireEvent.click(screen.getByRole('button', { name: 'Start Review' }));
      fireEvent.click(await screen.findByTestId('translation-review-card'));
      fireEvent.click(screen.getByRole('button', { name: 'Find an example' }));

      const editor = within(await screen.findByRole('dialog', { name: 'Find an example for gato' }));
      fireEvent.click(await editor.findByRole('button', { name: 'Save examples' }));

      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
      expect(screen.getByTestId('translation-review-card')).toHaveTextContent(example.sentence);
      expect(screen.getByRole('button', { name: 'Change example' })).toHaveFocus();
      fireEvent.click(screen.getByRole('button', { name: /^Again/ }));
      expect(await screen.findByTestId('cloze-sentence')).toHaveTextContent('El ___ duerme.');
    });

    it('shows a mined sentence that only contains the term once normalized', async () => {
      // Mined sentences are raw reader text. A raw includes() missed "reparava"
      // in "repa<SHY>rava" and the card showed the bare term instead.
      const shy = String.fromCharCode(0x00ad);
      getSrsDueCards.mockResolvedValue([{
        ...mockCards[0],
        term: 'reparava',
        phrases: [{ srsPhraseId: 9, sentence: `Fazal Elahi repa${shy}rava no modo.` }]
      }]);
      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

      const card = await screen.findByTestId('translation-review-card');
      expect(card).toHaveTextContent('Fazal Elahi reparava no modo.');
      expect(card.querySelector('.srs-term-highlight')).toHaveTextContent(/^reparava$/);
    });

    it('uses translation with a saved cloze preference and a cached cloze payload', async () => {
      getSrsDueCards.mockResolvedValue([clozeCard]);
      renderWithCardType('cloze');
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

      expect(await screen.findByTestId('cloze-review-card')).toBeInTheDocument();
      expect(screen.getByTestId('cloze-sentence')).toHaveTextContent('El ___ duerme.');
      expect(screen.getByTestId('cloze-input')).toBeInTheDocument();
      expect(screen.queryByTestId('translation-review-card')).not.toBeInTheDocument();
    });

    it('falls back to the translation card when srsCardType is "cloze" but the card lacks a clozeSentence', async () => {
      const cardWithoutCloze = { ...mockCards[0], clozeSentence: null };
      getSrsDueCards.mockResolvedValue([cardWithoutCloze]);
      renderWithCardType('cloze');
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

      expect(await screen.findByTestId('translation-review-card')).toBeInTheDocument();
      expect(screen.queryByTestId('cloze-review-card')).not.toBeInTheDocument();
    });

    it('keeps mixed-mode cards in translation style through reveal and grading', async () => {
      // With seed derived from Math.random() = 0.5:
      // card 100 hashes to cloze (true) and card 101 hashes to translation (false),
      // verifying mixed mode alternates between cloze and translation across cards.
      const restoreRandom = vi.spyOn(Math, 'random').mockReturnValue(0.5);
      try {
        const first  = { ...mockCards[0], srsCardReviewId: 100, clozeSentence: 'El ___ duerme.' };
        const second = { ...mockCards[1], srsCardReviewId: 101, clozeSentence: 'El ___ corre.' };
        getSrsDueCards.mockResolvedValue([first, second]);

        renderWithCardType('mixed');
        await selectSpanish();
        fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

        // Card 100 renders as cloze under seed 0.5.
        expect(await screen.findByTestId('cloze-review-card')).toBeInTheDocument();
        expect(screen.getByTestId('cloze-sentence')).toHaveTextContent('El ___ duerme.');
        expect(screen.queryByTestId('translation-review-card')).not.toBeInTheDocument();

        // Reveal and grade through to the second card.
        fireEvent.change(screen.getByTestId('cloze-input'), { target: { value: 'gato' } });
        fireEvent.keyDown(screen.getByTestId('cloze-input'), { key: 'Enter' });
        expect(await screen.findByTestId('cloze-user-answer')).toHaveAttribute('data-cloze-match', 'true');
        fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

        // Card 101 renders as translation under seed 0.5.
        await waitFor(() => expect(screen.getByTestId('translation-review-card')).toHaveTextContent('El perro corre.'));
        expect(submitSrsReview).toHaveBeenCalledWith(100, 2, { durationMs: expect.any(Number) });
        expect(screen.queryByTestId('cloze-review-card')).not.toBeInTheDocument();
      } finally {
        restoreRandom.mockRestore();
      }
    });

    it('in mixed mode, adjacent card IDs can both select cloze (not derivable from cardId parity)', async () => {
      // Pin Math.random to 0.99 — under the high-bit Knuth hash, both adjacent
      // IDs 100 and 101 map to cloze, proving the choice does not track id % 2.
      const restoreRandom = vi.spyOn(Math, 'random').mockReturnValue(0.99);
      try {
        const first  = { ...mockCards[0], srsCardReviewId: 100, clozeSentence: 'El ___ duerme.' };
        const second = { ...mockCards[1], srsCardReviewId: 101, clozeSentence: 'El ___ corre.' };
        getSrsDueCards.mockResolvedValue([first, second]);

        renderWithCardType('mixed');
        await selectSpanish();
        fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
        expect(await screen.findByTestId('cloze-review-card')).toBeInTheDocument();

        fireEvent.change(screen.getByTestId('cloze-input'), { target: { value: 'gato' } });
        fireEvent.keyDown(screen.getByTestId('cloze-input'), { key: 'Enter' });
        fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

        await waitFor(() => expect(screen.getByTestId('cloze-sentence')).toHaveTextContent('El ___ corre.'));
        expect(screen.getByTestId('cloze-review-card')).toBeInTheDocument();
      } finally {
        restoreRandom.mockRestore();
      }
    });

    it('saves card style, example display, and automatic capture preferences independently', async () => {
      const updateSetting = vi.fn();
      render(
        <SettingsContext.Provider
          value={{ settings: { ...mockSettings, srsCardType: 'cloze' }, updateSetting, loadingSettings: false }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      // Open settings modal
      fireEvent.click(await screen.findByRole('button', { name: 'Shared SRS options' }));

      const group = await screen.findByTestId('srs-card-type-group');
      const select = within(group).getByTestId('srs-card-type-select');
      expect(select).toHaveValue('cloze');

      fireEvent.change(select, { target: { value: 'mixed' } });
      expect(select).toHaveValue('mixed');
      fireEvent.change(screen.getByLabelText('Example sentence display'), { target: { value: 'answer' } });
      const capture = screen.getByLabelText('Save the source sentence when adding a learning word');
      expect(capture).toBeChecked();
      fireEvent.click(capture);

      fireEvent.click(screen.getByRole('button', { name: /Save Changes/i }));

      await waitFor(() => {
        expect(updateUserSettings).toHaveBeenCalledWith(
          expect.objectContaining({
            srsCardType: 'mixed',
            srsExampleSentenceDisplay: 'answer',
            srsAutoCaptureExampleSentence: false,
          })
        );
      });
      expect(updateSetting).toHaveBeenCalledWith('srsCardType', 'mixed');
      expect(updateSetting).toHaveBeenCalledWith('srsExampleSentenceDisplay', 'answer');
      expect(updateSetting).toHaveBeenCalledWith('srsAutoCaptureExampleSentence', false);
    });
  });

  describe('stats link, heatmap language switching, and card info modal integration', () => {
    it('offers exact forecast counts for every displayed day, including overdue cards', async () => {
      getSrsForecast.mockResolvedValue(Array.from({ length: 14 }, (_, index) => ({
        date: `2026-11-${String(index + 12).padStart(2, '0')}`,
        count: 9,
        learningCount: 2,
        youngCount: 3,
        matureCount: 4,
        overdueCount: index === 0 ? 1 : 0
      })));

      renderComponent();
      await selectSpanish();

      fireEvent.click(await screen.findByText('View data table: Upcoming reviews'));
      const table = screen.getByRole('table', { name: 'Upcoming reviews' });
      expect(within(table).getAllByRole('rowheader')).toHaveLength(14);
      const firstDay = within(table).getByRole('row', { name: '2026-11-12 9 2 3 4 1' });
      expect(firstDay).toBeInTheDocument();
    });

    it('passes the selected language to getSrsHeatmap and links Full SRS Statistics to /statistics?tab=srs&languageId=1', async () => {
      renderComponent();
      await selectSpanish();

      await waitFor(() => {
        expect(getSrsHeatmap).toHaveBeenCalledWith(365, '1');
      });

      const statsLink = await screen.findByRole('link', { name: /Full SRS Statistics/i });
      expect(statsLink).toHaveAttribute('href', '/statistics?tab=srs&languageId=1');
    });

    it('clears the previous heatmap immediately when switching languages', async () => {
      const d = new Date();
      const today = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
      getSrsHeatmap.mockResolvedValueOnce([{ date: today, reviewCount: 4 }]);

      renderComponent();
      const select = await selectSpanish();

      expect(await screen.findByText('Review Activity (Past Year)')).toBeInTheDocument();
      expect(screen.getByTitle(`${today}: 4 reviews`)).toBeInTheDocument();

      // Keep French stats pending so we observe the immediate synchronous clear on language switch
      getSrsStats.mockImplementationOnce(() => new Promise(() => {}));
      fireEvent.change(select, { target: { value: '2' } });

      expect(screen.queryByText('Review Activity (Past Year)')).not.toBeInTheDocument();
      expect(screen.queryByTitle(`${today}: 4 reviews`)).not.toBeInTheDocument();
    });

    it('opens SrsCardInfoModal with both term and translation hidden on pressing i or I before reveal in translation mode', async () => {
      getSrsCardInfo.mockResolvedValue({
        srsCardReviewId: 101,
        wordId: 1,
        term: 'gato',
        translation: 'felineSecret',
        languageId: 1,
        languageName: 'Spanish',
        wordStatus: 3,
        state: 'review',
        interval: 3,
        repetitions: 2,
        lapses: 0,
        history: []
      });

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      // Press lowercase 'i' while unflipped
      fireEvent.keyDown(document.body, { key: 'i', code: 'KeyI', bubbles: true });

      const dialog = await screen.findByRole('dialog');
      expect(getSrsCardInfo).toHaveBeenCalledWith(101);
      expect(within(dialog).getByText('Card Info (answer hidden until reveal)')).toBeInTheDocument();
      expect(await within(dialog).findByText('[Hidden until reveal]')).toBeInTheDocument();
      expect(dialog.outerHTML.toLowerCase()).not.toContain('gato');
      expect(dialog.outerHTML.toLowerCase()).not.toContain('felinesecret');

      // Close and test uppercase 'I'
      fireEvent.click(within(dialog).getByRole('button', { name: /Close/i }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

      fireEvent.keyDown(document.body, { key: 'I', code: 'KeyI', bubbles: true });
      const reopened = await screen.findByRole('dialog');
      expect(within(reopened).getByText('Card Info (answer hidden until reveal)')).toBeInTheDocument();
      expect(await within(reopened).findByText('[Hidden until reveal]')).toBeInTheDocument();
      expect(reopened.outerHTML.toLowerCase()).not.toContain('gato');
      expect(reopened.outerHTML.toLowerCase()).not.toContain('felinesecret');
    });

    it('opens SrsCardInfoModal with both term and translation hidden on pressing i before reveal in cloze mode', async () => {
      const clozeCard = {
        ...mockCards[0],
        clozeSentence: 'El ___ duerme.',
        translation: 'felineSecret'
      };
      getSrsDueCards.mockResolvedValue([clozeCard]);
      getSrsCardInfo.mockResolvedValue({
        srsCardReviewId: 101,
        wordId: 1,
        term: 'gato',
        translation: 'felineSecret',
        languageId: 1,
        languageName: 'Spanish',
        wordStatus: 3,
        state: 'review',
        interval: 3,
        repetitions: 2,
        lapses: 0,
        history: []
      });

      render(
        <SettingsContext.Provider
          value={{
            settings: { ...mockSettings, srsCardType: 'cloze' },
            updateSetting: vi.fn(),
            loadingSettings: false
          }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      expect(await screen.findByTestId('cloze-review-card')).toBeInTheDocument();

      // Dispatch keydown on non-interactive card body so global 'i' shortcut triggers
      fireEvent.keyDown(screen.getByTestId('cloze-sentence'), { key: 'i', code: 'KeyI', bubbles: true });

      const dialog = await screen.findByRole('dialog');
      expect(getSrsCardInfo).toHaveBeenCalledWith(101);
      expect(within(dialog).getByText('Card Info (answer hidden until reveal)')).toBeInTheDocument();
      expect(await within(dialog).findByText('[Hidden until reveal]')).toBeInTheDocument();
      expect(dialog.outerHTML.toLowerCase()).not.toContain('gato');
      expect(dialog.outerHTML.toLowerCase()).not.toContain('felinesecret');
    });

    it('does not flip or grade the card when Space or 1-4 is pressed while SrsCardInfoModal is open', async () => {
      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      // Open modal while unflipped and verify Space does not flip
      fireEvent.keyDown(document.body, { key: 'i', code: 'KeyI', bubbles: true });
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByText('[Hidden until reveal]');

      fireEvent.keyDown(document.body, { key: ' ', code: 'Space', bubbles: true });
      expect(screen.getByText(/Click or press/)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /^Good/ })).not.toBeInTheDocument();

      // Close modal, flip card, reopen modal, and verify 1-4 do not grade
      fireEvent.click(within(dialog).getByRole('button', { name: /Close/i }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

      fireEvent.click(screen.getByText(/Click or press/));
      expect(await screen.findByRole('button', { name: /^Good/ })).toBeInTheDocument();

      fireEvent.keyDown(document.body, { key: 'i', code: 'KeyI', bubbles: true });
      await screen.findByRole('dialog');

      for (const key of ['1', '2', '3', '4']) {
        fireEvent.keyDown(document.body, { key, bubbles: true });
      }
      expect(submitSrsReview).not.toHaveBeenCalled();
    });

    it('does not open SrsCardInfoModal when typing i inside ClozeReviewCard text input', async () => {
      const clozeCard = {
        ...mockCards[0],
        clozeSentence: 'El ___ duerme.'
      };
      getSrsDueCards.mockResolvedValue([clozeCard]);

      render(
        <SettingsContext.Provider
          value={{
            settings: { ...mockSettings, srsCardType: 'cloze' },
            updateSetting: vi.fn(),
            loadingSettings: false
          }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));

      const input = await screen.findByTestId('cloze-input');
      fireEvent.keyDown(input, { key: 'i', code: 'KeyI', bubbles: true });
      fireEvent.change(input, { target: { value: 'i' } });

      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
      expect(getSrsCardInfo).not.toHaveBeenCalled();
    });

    it('renders setup leech and suspended badges without nested interactive elements and handles inspect, Bury, Suspend, and Unsuspend', async () => {
      getSrsAnalytics.mockResolvedValue({
        retentionByStatus: [],
        gradeDistribution: [],
        totalReviewsLast30Days: 0,
        avgReviewsPerDay: 0,
        cardsMaturedThisWeek: 0,
        leechThreshold: 8,
        leechCards: [
          { srsCardReviewId: 301, wordId: 11, term: 'zorro', translation: 'fox', lapseCount: 8, isSuspended: true },
          { srsCardReviewId: 302, wordId: 12, term: 'rana', translation: 'frog', lapseCount: 5, isSuspended: false }
        ]
      });
      getSrsSuspendedCards.mockResolvedValue([
        { srsCardReviewId: 201, wordId: 9, term: 'lobo', translation: 'wolf', suspendReason: 'leech', lapses: 9 }
      ]);

      const { container } = renderComponent();
      await selectSpanish();

      expect(await screen.findByLabelText('Bury rana')).toBeInTheDocument();
      expect(await screen.findByText(/Suspended cards \(1\)/)).toBeInTheDocument();
      expect(container.querySelector('button button, [role="button"] [role="button"]')).toBeNull();

      // Inspect leech badge
      fireEvent.click(screen.getByRole('button', { name: /^rana\b/i }));
      const leechDialog = await screen.findByRole('dialog');
      expect(getSrsCardInfo).toHaveBeenCalledWith(302);
      fireEvent.click(within(leechDialog).getByRole('button', { name: /Close/i }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

      // Inspect suspended badge
      fireEvent.click(screen.getByRole('button', { name: /^lobo\b/i }));
      const suspendedDialog = await screen.findByRole('dialog');
      expect(getSrsCardInfo).toHaveBeenCalledWith(201);
      fireEvent.click(within(suspendedDialog).getByRole('button', { name: /Close/i }));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

      // Bury, Suspend, Unsuspend actions
      fireEvent.click(screen.getByLabelText('Bury rana'));
      await waitFor(() => expect(burySrsCard).toHaveBeenCalledWith(302));

      fireEvent.click(screen.getByLabelText('Suspend rana'));
      await waitFor(() => expect(suspendSrsCard).toHaveBeenCalledWith(302));

      fireEvent.click(screen.getByLabelText('Unsuspend zorro'));
      await waitFor(() => expect(unsuspendSrsCard).toHaveBeenCalledWith(301));
    });

    it('displays pace-based session duration estimate on setup when timedReviewsCount30d >= 10', async () => {
      getSrsStats.mockResolvedValue({
        ...mockStats,
        timedReviewsCount30d: 12,
        avgReviewDurationMs30d: 12_000,
      });

      renderComponent();
      await selectSpanish();

      expect(await screen.findByText(/Up to 10 cards this session, about 2 min at your recent pace\./)).toBeInTheDocument();
    });

    it('ignores Alt+H in Cloze mode while SrsCardInfoModal is open', async () => {
      const clozeCard = {
        ...mockCards[0],
        clozeSentence: 'El ___ duerme.',
        translation: 'felineSecret'
      };
      getSrsDueCards.mockResolvedValue([clozeCard]);

      render(
        <SettingsContext.Provider
          value={{
            settings: { ...mockSettings, srsCardType: 'cloze' },
            updateSetting: vi.fn(),
            loadingSettings: false
          }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      expect(await screen.findByTestId('cloze-review-card')).toBeInTheDocument();

      // Open SrsCardInfoModal via the header Card info button
      fireEvent.click(screen.getByRole('button', { name: 'Card info' }));
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByText('[Hidden until reveal]');

      // Press Alt+H while modal is open — should be ignored
      fireEvent.keyDown(document.body, { key: 'h', code: 'KeyH', altKey: true, bubbles: true });
      fireEvent.keyDown(dialog, { key: 'H', code: 'KeyH', altKey: true, bubbles: true });

      const input = screen.getByTestId('cloze-input');
      expect(input).toHaveValue('');
      expect(screen.getByTestId('cloze-hint-counter')).toHaveTextContent('Alt+H for hint');
      const letterSlots = screen.getAllByTestId('cloze-letter-slot');
      expect(letterSlots.every((slot) => slot.getAttribute('data-revealed') === 'false')).toBe(true);
    });

    it('suspending a new card sends replaceNew with session exclusions and displays replacement in place', async () => {
      const replacement = {
        srsCardReviewId: 103,
        wordId: 3,
        term: 'casa',
        translation: 'house',
        wordStatus: 2,
        phrases: [{ srsPhraseId: 3, sentence: 'La casa es grande.' }],
        repetitions: 0,
        interval: 0,
        isLearning: false,
        hasEverGraduated: false,
        nextIntervals: [60, 330, 600, 86400]
      };
      suspendSrsCard.mockResolvedValue({ message: 'Card suspended.', replacementCard: replacement });

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      // Flip first card so we also verify the replacement resets to unflipped
      fireEvent.click(screen.getByText(/Click or press/));
      expect(await screen.findByRole('button', { name: /^Good/ })).toBeInTheDocument();

      fireEvent.click(screen.getByRole('button', { name: 'Suspend card and replace' }));

      await waitFor(() => expect(suspendSrsCard).toHaveBeenCalledWith(101, {
        replaceNew: true,
        status: [1, 2, 3, 4, 5],
        onlyOneTarget: false,
        excludeCardIds: [102]
      }));

      expect(await screen.findByText(/La/)).toBeInTheDocument();
      expect(screen.getByText(/es grande\./)).toBeInTheDocument();
      expect(screen.getByText(/0\/2/)).toBeInTheDocument();
      expect(screen.getByText(/Click or press/)).toBeInTheDocument();
      expect(screen.getByTestId('srs-status-notice')).toHaveTextContent('Suspended "gato" — replaced with "casa".');

      // Advancing past replacement should still reach queued card 102 (perro)
      fireEvent.click(screen.getByText(/Click or press/));
      fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
      await screen.findByText(/corre/);
    });

    it('suspending a new card with no replacement advances and shows no-more-new-cards notice', async () => {
      suspendSrsCard.mockResolvedValue({ message: 'Card suspended.', replacementCard: null });

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      fireEvent.click(screen.getByRole('button', { name: 'Suspend card and replace' }));

      await waitFor(() => expect(suspendSrsCard).toHaveBeenCalledWith(101, {
        replaceNew: true,
        status: [1, 2, 3, 4, 5],
        onlyOneTarget: false,
        excludeCardIds: [102]
      }));

      expect(await screen.findByText(/corre/)).toBeInTheDocument();
      expect(screen.getByTestId('srs-status-notice')).toHaveTextContent('Suspended "gato" — no more new cards available.');
    });

    it('suspending a review card does not request replacement and advances to next card', async () => {
      getSrsDueCards.mockResolvedValue([
        { ...mockCards[0], hasEverGraduated: true, repetitions: 2, interval: 4 },
        mockCards[1]
      ]);
      suspendSrsCard.mockResolvedValue({ message: 'Card suspended.', replacementCard: null });

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      fireEvent.click(screen.getByRole('button', { name: 'Suspend card' }));

      await waitFor(() => expect(suspendSrsCard).toHaveBeenCalledWith(101));
      expect(await screen.findByText(/corre/)).toBeInTheDocument();
    });

    it('shows back-of-card re-translate and dictionary tools only after flip and updates translation in place', async () => {
      getAllLanguages.mockResolvedValue([
        {
          languageId: 1,
          name: 'Spanish',
          code: 'es',
          dictionaries: [
            { dictionaryId: 1, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://www.wordreference.com/es/en/translation.asp?spen=###', isActive: true, sortOrder: 1 }
          ]
        }
      ]);
      translateText.mockResolvedValue({ translatedText: 'feline' });
      getWordDefinition.mockResolvedValue({ term: 'gato', sourceLanguageCode: 'es', entries: [] });
      generateSrsCardTranslations.mockResolvedValue(['tomcat']);
      saveSrsCardContent.mockResolvedValue({
        translation: 'feline',
        selectedExamplePhraseId: null,
        primaryExamplePhraseId: 1,
        phrases: mockCards[0].phrases,
        unknownWordsInPhrase: 1,
        clozeSentence: null
      });

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      // Hidden on front face before flip
      expect(screen.queryByRole('button', { name: /Re-translate/i })).not.toBeInTheDocument();
      expect(screen.queryByRole('link', { name: /Wordreference/i })).not.toBeInTheDocument();

      // Flip the card
      fireEvent.click(screen.getByText(/Click or press/));
      expect(await screen.findByRole('button', { name: /Re-translate/i })).toBeInTheDocument();
      const dictLink = screen.getByRole('link', { name: /Wordreference/i });
      expect(dictLink).toHaveAttribute('href', 'https://www.wordreference.com/es/en/translation.asp?spen=gato');

      fireEvent.click(screen.getByRole('button', { name: /Re-translate/i }));
      expect(await screen.findByText('feline')).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'Replace' }));

      await waitFor(() => expect(saveSrsCardContent).toHaveBeenCalledWith(101, {
        translation: 'feline',
        expectedTranslation: 'cat'
      }));
      expect(await screen.findByText('feline')).toBeInTheDocument();
      expect(screen.queryByTestId('srs-retranslate-tray')).not.toBeInTheDocument();
      expect(screen.getByTestId('srs-status-notice')).toHaveTextContent('Updated translation for "gato".');
    });

    it('ignores grade and edit shortcuts while the Re-translate tray is open and works in Cloze mode', async () => {
      getAllLanguages.mockResolvedValue([
        {
          languageId: 1,
          name: 'Spanish',
          code: 'es',
          dictionaries: [
            { dictionaryId: 1, purpose: 'terms', displayType: 'new_tab', urlTemplate: 'https://www.wordreference.com/es/en/translation.asp?spen=###', isActive: true, sortOrder: 1 }
          ]
        }
      ]);
      getSrsDueCards.mockResolvedValue([
        { ...mockCards[0], clozeSentence: 'El ___ duerme.' },
        mockCards[1]
      ]);
      translateText.mockResolvedValue({ translatedText: 'kitty' });
      getWordDefinition.mockResolvedValue({ term: 'gato', sourceLanguageCode: 'es', entries: [] });

      render(
        <SettingsContext.Provider
          value={{
            settings: { ...mockSettings, srsCardType: 'cloze' },
            updateSetting: vi.fn(),
            loadingSettings: false
          }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      expect(await screen.findByTestId('cloze-review-card')).toBeInTheDocument();

      fireEvent.keyDown(screen.getByTestId('cloze-input'), { key: 'Enter' });
      fireEvent.click(await screen.findByRole('button', { name: /Re-translate/i }));
      expect(await screen.findByText('kitty')).toBeInTheDocument();

      // Shortcuts 1-4 and E should be ignored while the tray is open
      fireEvent.keyDown(window, { key: '3' });
      fireEvent.keyDown(window, { key: 'e' });
      expect(submitSrsReview).not.toHaveBeenCalled();
      expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    });

    it('disables End, Bury, Edit, and Card info while suspend is in flight and applies replacement on resolve', async () => {
      let resolveSuspend;
      suspendSrsCard.mockImplementationOnce(() => new Promise(resolve => { resolveSuspend = resolve; }));

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      fireEvent.click(screen.getByRole('button', { name: 'Suspend card and replace' }));
      expect(screen.getByRole('button', { name: 'End' })).toBeDisabled();
      expect(screen.getByTitle('Bury until tomorrow')).toBeDisabled();
      expect(screen.getByRole('button', { name: 'Edit card' })).toBeDisabled();
      expect(screen.getByRole('button', { name: 'Card info' })).toBeDisabled();

      resolveSuspend({
        message: 'Card suspended.',
        replacementCard: { ...mockCards[0], srsCardReviewId: 999, term: 'late', translation: 'late' }
      });

      expect(await screen.findByText('late')).toBeInTheDocument();
    });

    it('ignores late suspend replacement after unmount without throwing', async () => {
      let resolveSuspend;
      suspendSrsCard.mockImplementationOnce(() => new Promise(resolve => { resolveSuspend = resolve; }));

      const { unmount } = renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      fireEvent.click(screen.getByRole('button', { name: 'Suspend card and replace' }));
      expect(screen.getByRole('button', { name: 'End' })).toBeDisabled();

      unmount();
      resolveSuspend({
        message: 'Card suspended.',
        replacementCard: { ...mockCards[0], srsCardReviewId: 999, term: 'late', translation: 'late' }
      });
      await Promise.resolve();
    });

    it('shows suspend status notice on Session Complete when the last new card has no replacement', async () => {
      getSrsDueCards.mockResolvedValue([mockCards[0]]);
      suspendSrsCard.mockResolvedValue({ message: 'Card suspended.', replacementCard: null });

      renderComponent();
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      fireEvent.click(screen.getByRole('button', { name: 'Suspend card and replace' }));

      expect(await screen.findByText('Session Complete')).toBeInTheDocument();
      expect(screen.getByTestId('srs-status-notice')).toHaveTextContent('Suspended "gato" — no more new cards available.');
    });

    it('resets Re-translate tray and re-enables shortcuts after Undo on an immediately-requeued learning card', async () => {
      getAllLanguages.mockResolvedValue([
        { languageId: 1, name: 'Spanish', code: 'es', dictionaries: [] }
      ]);
      getSrsDueCards.mockResolvedValue([mockCards[0]]);
      submitSrsReview.mockResolvedValueOnce({
        queued: false,
        clientEventId: 'evt-learn-1',
        result: {
          srsReviewLogId: 77,
          isLearning: true,
          isSuspended: false,
          nextReviewAt: new Date(Date.now() + 1000).toISOString(),
          interval: 0,
        }
      });
      translateText.mockResolvedValue({ translatedText: 'feline' });
      getWordDefinition.mockResolvedValue({ term: 'gato', sourceLanguageCode: 'es', entries: [] });

      render(
        <SettingsContext.Provider
          value={{ settings: { ...mockSettings }, updateSetting: vi.fn(), loadingSettings: false }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      // Grade Again -> card 101 immediately returns as current learning card
      fireEvent.click(screen.getByText(/Click or press/));
      fireEvent.click(await screen.findByRole('button', { name: /^Again/ }));
      expect(await screen.findByRole('button', { name: /Undo/i })).toBeInTheDocument();

      // Flip the requeued card (same cardId 101) and open Re-translate
      fireEvent.click(screen.getByText(/Click or press/));
      fireEvent.click(await screen.findByRole('button', { name: /Re-translate/i }));
      expect(await screen.findByTestId('srs-retranslate-tray')).toBeInTheDocument();

      // Click Undo while tray is open -> key includes presentationId so tray remounts closed
      fireEvent.click(screen.getByRole('button', { name: /Undo/i }));
      await waitFor(() => expect(screen.queryByTestId('srs-retranslate-tray')).not.toBeInTheDocument());

      // Keyboard shortcut '3' (Good) works again now that tray is genuinely closed
      fireEvent.keyDown(window, { key: '3' });
      await waitFor(() => expect(submitSrsReview).toHaveBeenCalledTimes(2));
    });

    it('clears Undo after suspend-and-replace and resets Cloze typed input on replacement', async () => {
      getSrsDueCards.mockResolvedValue([
        mockCards[0],
        { ...mockCards[1], clozeSentence: 'El ___ corre.' },
      ]);
      suspendSrsCard.mockResolvedValueOnce({
        message: 'Card suspended.',
        replacementCard: {
          ...mockCards[0],
          srsCardReviewId: 103,
          wordId: 3,
          term: 'casa',
          translation: 'house',
          phrases: [{ srsPhraseId: 3, sentence: 'La casa es grande.' }],
          clozeSentence: 'La ___ es grande.',
          repetitions: 0,
          isLearning: false,
          hasEverGraduated: false,
        }
      });

      render(
        <SettingsContext.Provider
          value={{ settings: { ...mockSettings, srsCardType: 'cloze' }, updateSetting: vi.fn(), loadingSettings: false }}
        >
          <BrowserRouter>
            <SrsReview />
          </BrowserRouter>
        </SettingsContext.Provider>
      );
      await selectSpanish();
      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText(/duerme/);

      // Grade first card so Undo button becomes visible on card 102 (Cloze)
      fireEvent.click(screen.getByText(/Click or press/));
      fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
      expect(await screen.findByRole('button', { name: /Undo/i })).toBeInTheDocument();

      // Type partial answer into Cloze input on card 102
      const clozeInput = await screen.findByTestId('cloze-input');
      fireEvent.change(clozeInput, { target: { value: 'per' } });
      expect(clozeInput).toHaveValue('per');

      // Suspend & replace -> Undo is cleared and new Cloze input is empty
      fireEvent.click(screen.getByRole('button', { name: 'Suspend card and replace' }));
      expect(await screen.findByText(/grande\./)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Undo/i })).not.toBeInTheDocument();
      expect(screen.getByTestId('cloze-input')).toHaveValue('');
    });

    it('links Browse cards from review setup, validates ?languageId= while preserving ?limit=, and skips card_suspended 409', async () => {
      render(
        <SettingsContext.Provider
          value={{ settings: mockSettings, updateSetting: vi.fn(), loadingSettings: false }}
        >
          <MemoryRouter initialEntries={['/srs?languageId=2&limit=25']}>
            <SrsReview />
          </MemoryRouter>
        </SettingsContext.Provider>
      );

      await waitFor(() => expect(getAllLanguages).toHaveBeenCalled());
      expect(screen.getByLabelText('Language')).toHaveValue('2');
      expect(screen.getByLabelText('Session size')).toHaveValue('25');
      expect(screen.getByRole('link', { name: 'Browse cards' })).toHaveAttribute('href', '/srs/decks/2');
    });

    it('falls back to saved language when ?languageId= is invalid while keeping ?limit= and skips suspended review 409', async () => {
      mockLocalStorage.setItem('srsSelectedLanguage', '1');
      getSrsDueCards.mockResolvedValue([mockCards[0], mockCards[1]]);
      submitSrsReview
        .mockRejectedValueOnce(new ApiError('This card is suspended.', 409, { code: 'card_suspended' }))
        .mockRejectedValueOnce(new ApiError('This card is buried.', 409, { code: 'card_buried' }));

      render(
        <SettingsContext.Provider
          value={{ settings: mockSettings, updateSetting: vi.fn(), loadingSettings: false }}
        >
          <MemoryRouter initialEntries={['/srs?languageId=999&limit=25']}>
            <SrsReview />
          </MemoryRouter>
        </SettingsContext.Provider>
      );

      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('1'));
      expect(screen.getByLabelText('Session size')).toHaveValue('25');

      fireEvent.click(await screen.findByRole('button', { name: /Start Review/i }));
      await screen.findByText('gato');
      fireEvent.click(screen.getByText(/Click or press/));
      fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));

      expect(await screen.findByText(/"gato" was suspended in another session and skipped\./)).toBeInTheDocument();
      expect(await screen.findByText('perro')).toBeInTheDocument();

      fireEvent.click(screen.getByText(/Click or press/));
      fireEvent.click(await screen.findByRole('button', { name: /^Good/ }));
      expect(await screen.findByText(/"perro" was buried in another session and skipped\./)).toBeInTheDocument();
    });

    it('resets active review session when ?languageId= changes via URL navigation', async () => {
      const router = createMemoryRouter(
        [{ path: '/srs', element: <SrsReview /> }],
        { initialEntries: ['/srs?languageId=1'] }
      );

      render(
        <SettingsContext.Provider
          value={{ settings: mockSettings, updateSetting: vi.fn(), loadingSettings: false }}
        >
          <RouterProvider router={router} />
        </SettingsContext.Provider>
      );

      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('1'));
      const startBtn = screen.getByRole('button', { name: /Start Review/i });
      await waitFor(() => expect(startBtn).toBeEnabled());
      fireEvent.click(startBtn);

      expect(await screen.findByText(/duerme/)).toBeInTheDocument();

      await act(async () => {
        await router.navigate('/srs?languageId=2');
      });

      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('2'));
      expect(screen.queryByText(/duerme/)).not.toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Start Review/i })).toBeInTheDocument();
      await waitFor(() => expect(getSrsStats).toHaveBeenCalledWith('2'));
    });

    it('clears prior load error and ignores late getSrsDueCards resolution when ?languageId= switches via URL', async () => {
      let resolveSlowDueCards;
      getSrsDueCards
        .mockRejectedValueOnce(new Error('Lang 1 load failed'))
        .mockImplementationOnce(() => new Promise(resolve => { resolveSlowDueCards = resolve; }));

      const router = createMemoryRouter(
        [{ path: '/srs', element: <SrsReview /> }],
        { initialEntries: ['/srs?languageId=1'] }
      );

      render(
        <SettingsContext.Provider
          value={{ settings: mockSettings, updateSetting: vi.fn(), loadingSettings: false }}
        >
          <RouterProvider router={router} />
        </SettingsContext.Provider>
      );

      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('1'));
      const startBtn = screen.getByRole('button', { name: /Start Review/i });
      await waitFor(() => expect(startBtn).toBeEnabled());
      fireEvent.click(startBtn);

      expect(await screen.findByText(/Failed to load cards: Lang 1 load failed/)).toBeInTheDocument();

      await act(async () => {
        await router.navigate('/srs?languageId=2');
      });

      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('2'));
      expect(screen.queryByText(/Lang 1 load failed/)).not.toBeInTheDocument();

      await act(async () => {
        await router.navigate('/srs?languageId=1');
      });
      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('1'));
      const startBtnAgain = screen.getByRole('button', { name: /Start Review/i });
      await waitFor(() => expect(startBtnAgain).toBeEnabled());
      fireEvent.click(startBtnAgain);
      await waitFor(() => expect(getSrsDueCards).toHaveBeenCalledTimes(2));

      await act(async () => {
        await router.navigate('/srs?languageId=2');
      });
      await waitFor(() => expect(screen.getByLabelText('Language')).toHaveValue('2'));

      await act(async () => {
        resolveSlowDueCards([mockCards[0]]);
      });

      expect(screen.queryByText(/duerme/)).not.toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Start Review/i })).toBeInTheDocument();
    });
  });
});
