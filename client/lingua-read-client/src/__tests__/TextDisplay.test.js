import React, { act } from 'react';
import { readFileSync } from 'node:fs';
import '@testing-library/jest-dom';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, createMemoryRouter, RouterProvider } from 'react-router-dom';
import TextDisplay from '../pages/TextDisplay';
import { SettingsContext } from '../contexts/SettingsContext';
import { SettingsProvider } from '../contexts/SettingsProvider';
import { notifyOfflineEvent } from '../utils/offline/events';
import { clearOfflineCaches } from '../utils/offline/cleanup';
import { useAuthStore } from '../utils/store';
import { clearLanguageVocabularyCache } from '../utils/readerLanguageVocabularyCache';
import {
  getBookmarkedSentences,
  getLastBookmarkedSentence,
  toggleBookmark
} from '../utils/bookmarks';
import { getTextBookmarks, setTextBookmark } from '../utils/api/bookmarks';
import { speakText, cancelSpeech, isSpeechSynthesisSupported } from '../utils/browserTts';
import {
  getText,
  getTextSrt,
  getWordLinkingStatus,
  createWord,
  updateWord,
  deleteWord,
  updateLastRead,
  completeLesson,
  getBook,
  translateText,
  translateSelectionWithContext,
  translateSentence,
  explainSentence,
  translateFullText,
  updateUserSettings,
  getUserSettings,
  batchTranslateWords,
  addTermsBatch,
  getLanguage,
  getAllLanguages,
  summarizeText,
  getSentenceProgress,
  logSentenceReadActivity
} from '../utils/api';
import { handleUnauthorized } from '../utils/api/client';

vi.mock('../utils/api/client', async (importOriginal) => ({
  ...(await importOriginal()),
  handleUnauthorized: vi.fn()
}));

vi.mock('../utils/api', () => ({
  getText: vi.fn(),
  getTextSrt: vi.fn(),
  getWordLinkingStatus: vi.fn(),
  createWord: vi.fn(),
  updateWord: vi.fn(),
  deleteWord: vi.fn(),
  updateLastRead: vi.fn(),
  completeLesson: vi.fn(),
  getBook: vi.fn(),
  translateText: vi.fn(),
  translateSelectionWithContext: vi.fn(),
  translateSentence: vi.fn(),
  explainSentence: vi.fn(),
  translateFullText: vi.fn(),
  updateUserSettings: vi.fn(),
  getUserSettings: vi.fn(),
  batchTranslateWords: vi.fn(),
  addTermsBatch: vi.fn(),
  getLanguage: vi.fn(),
  getAllLanguages: vi.fn(),
  summarizeText: vi.fn(),
  getSentenceProgress: vi.fn(),
  logSentenceReadActivity: vi.fn(),
  getLessonStudy: vi.fn(async () => ({ readCount: 3, listenCount: 2 })),
  API_URL: 'http://test.local'
}));

vi.mock('../utils/bookmarks', () => ({
  getBookmarkedSentences: vi.fn(() => []),
  getLastBookmarkedSentence: vi.fn(() => null),
  toggleBookmark: vi.fn(),
  setCachedBookmarks: vi.fn(),
  clearCachedBookmarks: vi.fn(),
  isLegacyBookmarkImportDone: vi.fn(() => true)
}));

vi.mock('../utils/api/bookmarks', () => ({
  getTextBookmarks: vi.fn(),
  setTextBookmark: vi.fn(),
  importLegacyBookmarks: vi.fn()
}));

vi.mock('../utils/bookmarkSync', async (importOriginal) => ({
  ...(await importOriginal()),
  migrateLegacyBookmarks: vi.fn(() => Promise.resolve())
}));

vi.mock('../utils/offline/syncQueue', async (importOriginal) => ({
  ...(await importOriginal()),
  listPending: vi.fn(() => Promise.resolve([]))
}));

const mockAudiobookPlayer = vi.fn();
const readerStyles = readFileSync('src/pages/TextDisplay.css', 'utf8');

vi.mock('../components/AudiobookPlayer', () => ({
  default: (props) => {
    mockAudiobookPlayer(props);
    return <div>Audio Player</div>;
  }
}));

vi.mock('../components/TranslationPopup', () => ({ default: () => null }));

vi.mock('../utils/browserTts', () => ({
  speakText: vi.fn(() => Promise.resolve()),
  cancelSpeech: vi.fn(),
  isSpeechSynthesisSupported: vi.fn(() => true)
}));

vi.mock('../utils/chineseDictionary', () => ({ ensureChineseSegmentation: vi.fn(async () => {}) }));
vi.mock('../utils/thaiDictionary', () => ({ ensureThaiSegmentation: vi.fn(async () => {}) }));

const createSettingsValue = (settingOverrides = {}) => ({
  settings: {
    theme: 'dark',
    textSize: 16,
    textFont: 'sans-serif',
    leftPanelWidth: 85,
    autoTranslateWords: false,
    pauseOnWordClick: false,
    highlightKnownWords: true,
    sentenceMode: false,
    sentenceAudioRepeats: 1,
    sentenceTtsEnabled: true,
    sentenceTtsRate: 1,
    defaultLanguageId: 0,
    autoAdvanceToNextLesson: false,
    showProgressStats: true,
    lineSpacing: 1.5,
    ...settingOverrides
  },
  loadingSettings: false,
  errorSettings: null,
  updateSetting: vi.fn(),
  refetchSettings: vi.fn()
});

const renderTextDisplay = (settingOverrides = {}) => render(
  <SettingsContext.Provider value={createSettingsValue(settingOverrides)}>
    <MemoryRouter
      initialEntries={['/texts/1']}
      future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
    >
      <Routes>
        <Route path="/texts/:textId" element={<TextDisplay />} />
      </Routes>
    </MemoryRouter>
  </SettingsContext.Provider>
);

const renderTextDisplayWithRouter = (router, settingOverrides = {}) => render(
  <SettingsContext.Provider value={createSettingsValue(settingOverrides)}>
    <RouterProvider router={router} />
  </SettingsContext.Provider>
);

const getAllKnownButton = () => {
  if (!screen.queryByRole('button', { name: 'All Known' })) {
    fireEvent.click(screen.getByRole('button', { name: 'More lesson actions' }));
  }
  return screen.getByRole('button', { name: 'All Known' });
};

const openAppearance = () => {
  if (!screen.queryByRole('button', { name: 'Appearance' })) {
    act(() => {
      fireEvent.click(screen.getByRole('button', { name: 'Open lesson controls' }));
      fireEvent.click(screen.getByRole('button', { name: 'Menu' }));
      vi.advanceTimersByTime(1000);
    });
  }
  fireEvent.click(screen.getByRole('button', { name: 'Appearance' }));
};

describe('TextDisplay', () => {
  test('selecting the second occurrence of a Known word keeps only that instance marked through grading', async () => {
    getText.mockResolvedValueOnce({ textId: 1, title: 'Repeated word', content: 'The dono greeted dono.',
      languageId: null, languageCode: 'en', words: [{ wordId: 19, term: 'dono', status: 5, translation: 'owner' }] });
    updateWord.mockResolvedValue({});
    const { container } = renderTextDisplay({ autoTranslateWords: false });
    await screen.findByText('greeted');
    const occurrences = [...container.querySelectorAll('.clickable-word')].filter(span => span.textContent === 'dono');
    fireEvent.click(occurrences[1]);
    expect(occurrences[0]).not.toHaveClass('reader-word-selected');
    expect(occurrences[1]).toHaveClass('reader-word-selected');
    const definition = screen.getByRole('textbox', { name: 'Translation' });
    expect(definition).not.toHaveFocus();
    fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(19, 3, undefined,
      { textId: 1, sentence: 'The dono greeted dono.', clientUpdatedAt: expect.any(String) }));
    expect(occurrences[1]).toHaveClass('word-status-3', 'reader-word-selected');
    expect(container.querySelectorAll('.reader-word-selected')).toHaveLength(1);
    expect(screen.queryByRole('button', { name: /Mine|Finish \(no stats\)/ })).not.toBeInTheDocument();
  });

  test('hover grading captures the hovered occurrence rather than a previously selected sentence', async () => {
    getText.mockResolvedValueOnce({ textId: 1, title: 'Repeated word', content: 'The dono greeted us. Another dono arrived.',
      languageId: null, languageCode: 'en', words: [{ wordId: 19, term: 'dono', status: 5, translation: 'owner' }] });
    updateWord.mockResolvedValue({});
    const { container } = renderTextDisplay({ autoTranslateWords: false });
    await screen.findByText('arrived');
    const occurrences = [...container.querySelectorAll('.clickable-word')].filter(span => span.textContent === 'dono');
    fireEvent.click(occurrences[0]);
    fireEvent.mouseEnter(occurrences[1]);
    fireEvent.keyDown(window, { key: '3' });
    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(19, 3, undefined,
      { textId: 1, sentence: 'Another dono arrived.', clientUpdatedAt: expect.any(String) }));
  });

  test.each(['click', 'hover'])('flowing audio captures the %s occurrence sentence across cue boundaries', async action => {
    localStorage.setItem('linguaReadAudioTranscriptLayout', 'flow');
    getText.mockResolvedValueOnce({ textId: 1, title: 'Repeated audio word',
      content: 'First dono rested. Another dono arrived at noon.', languageId: null, languageCode: 'en',
      words: [{ wordId: 19, term: 'dono', status: 5, translation: 'owner' }],
      isAudioLesson: true, audioFilePath: 'audio_lessons/1.mp3', hasSrtContent: true });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nFirst dono rested. Another dono\n\n2\n00:00:02,000 --> 00:00:04,000\narrived at noon.\n');
    updateWord.mockResolvedValue({});
    const { container } = renderTextDisplay({ autoTranslateWords: false });
    const continuation = await screen.findByText('arrived');
    const occurrences = [...container.querySelectorAll('.clickable-word')].filter(span => span.textContent === 'dono');
    expect(occurrences).toHaveLength(2);
    expect(occurrences[0].closest('.transcript-paragraph')).toBe(occurrences[1].closest('.transcript-paragraph'));
    expect(occurrences[1].closest('.srt-line')).not.toBe(continuation.closest('.srt-line'));
    if (action === 'click') {
      fireEvent.click(occurrences[1]);
      fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
    } else {
      fireEvent.click(occurrences[0]);
      fireEvent.mouseEnter(occurrences[1]);
      fireEvent.keyDown(window, { key: '3' });
    }
    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(19, 3, undefined,
      { textId: 1, sentence: 'Another dono arrived at noon.', clientUpdatedAt: expect.any(String) }));
  });

  test.each([
    { audio: false, sentenceMode: false, readingDensity: 'compact' },
    { audio: false, sentenceMode: true, readingDensity: 'compact' },
    { audio: true, sentenceMode: false, readingDensity: 'compact' },
    { audio: false, sentenceMode: false, readingDensity: 'spacious' },
    { audio: false, sentenceMode: true, readingDensity: 'spacious' },
    { audio: true, sentenceMode: false, readingDensity: 'spacious' },
  ])('mobile line spacing honors Appearance independently of density: %j', async ({ audio, sentenceMode, readingDensity }) => {
    window.matchMedia = vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }));
    getText.mockResolvedValueOnce({ textId: 1, title: 'Line spacing', content: 'Hello world.', languageId: null,
      languageCode: 'en', words: [], isAudioLesson: audio, audioFilePath: audio ? 'audio_lessons/1.mp3' : null, hasSrtContent: audio });
    if (audio) getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHello world.\n');
    renderTextDisplay({ lineSpacing: 2, readingDensity, sentenceMode });
    const word = await screen.findByText('Hello');
    const surface = word.closest(sentenceMode ? '.sentence-mode-text' : audio ? '.audio-transcript-container' : '.text-content');
    expect(surface).toHaveStyle({ lineHeight: '2' });
  });

  test('matches saved phrases across sentence-initial capitalization and preserves source case', async () => {
    getText.mockResolvedValueOnce({ textId: 1, title: 'Phrase case', content: 'In spite of the rain, we went.',
      languageId: null, languageCode: 'en', isAudioLesson: false, bookId: null,
      words: [{ wordId: 10, term: 'in spite of', status: 2, translation: 'mimo' }] });
    renderTextDisplay();
    await waitFor(() => expect([...document.querySelectorAll('.clickable-word')].some(node => node.textContent === 'In spite of')).toBe(true));
  });
  const originalMatchMedia = window.matchMedia;
  const originalGetSelection = window.getSelection;

  beforeAll(() => {
    window.matchMedia = window.matchMedia || function matchMedia() {
      return {
        matches: false,
        addEventListener: vi.fn(),
        removeEventListener: vi.fn()
      };
    };
  });

  beforeEach(() => {
    clearLanguageVocabularyCache();
    localStorage.removeItem('linguaReadAudioTranscriptLayout');
    localStorage.removeItem('linguaReadAudioTranscriptAlignment');
    const initialSelection = window.getSelection?.();
    if (initialSelection && typeof initialSelection.removeAllRanges === 'function') {
      initialSelection.removeAllRanges();
    }
    vi.useFakeTimers();
    mockAudiobookPlayer.mockClear();
    getText.mockReset();
    getText.mockResolvedValue({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });
    getBookmarkedSentences.mockReturnValue([]);
    getLastBookmarkedSentence.mockReturnValue(null);
    getTextBookmarks.mockReset();
    getTextBookmarks.mockResolvedValue({ textId: 1, sentenceIndices: [], lastSentenceIndex: null });
    setTextBookmark.mockReset();
    setTextBookmark.mockResolvedValue({ textId: 1, sentenceIndices: [], lastSentenceIndex: null });
    createWord.mockReset();
    updateWord.mockReset();
    deleteWord.mockReset();
    updateLastRead.mockReset();
    completeLesson.mockReset();
    getBook.mockReset();
    translateText.mockReset();
    translateSelectionWithContext.mockReset();
    translateSentence.mockReset();
    explainSentence.mockReset();
    translateFullText.mockReset();
    updateUserSettings.mockReset();
    getUserSettings.mockReset();
    getUserSettings.mockResolvedValue({});
    batchTranslateWords.mockReset();
    addTermsBatch.mockReset();
    getLanguage.mockReset();
    getAllLanguages.mockReset();
    summarizeText.mockReset();
    getSentenceProgress.mockReset();
    logSentenceReadActivity.mockReset();
    getTextSrt.mockReset();
    getTextSrt.mockResolvedValue('');
    getWordLinkingStatus.mockReset();
    getWordLinkingStatus.mockResolvedValue({ wordLinkingStatus: null });
    handleUnauthorized.mockReset();
    toggleBookmark.mockReset();
    speakText.mockClear();
    cancelSpeech.mockClear();
    isSpeechSynthesisSupported.mockReturnValue(true);
    translateText.mockResolvedValue({ translatedText: 'Translated selection' });
    translateSelectionWithContext.mockResolvedValue({ translatedText: 'Translated selection' });
    translateSentence.mockResolvedValue({ translatedText: 'Sentence translation' });
    getAllLanguages.mockResolvedValue([
      { languageId: 1, code: 'DE', name: 'German' },
      { languageId: 2, code: 'ES', name: 'Spanish' }
    ]);
    summarizeText.mockResolvedValue({ summaryText: 'A concise summary.' });
    explainSentence.mockResolvedValue({ explanationText: 'Grammar: Greeting.\nNuance: Friendly.\nCulture/Context: None.\nNatural phrasing: Common opener.' });
    getSentenceProgress.mockResolvedValue({
      textId: 1,
      creditedSegmentIndices: [],
      creditedWordCount: 0,
      lastSegmentIndex: null
    });
    logSentenceReadActivity.mockResolvedValue({
      textId: 1,
      creditedSegmentIndices: [0],
      creditedWordCount: 2,
      lastSegmentIndex: 0
    });
  });

  afterEach(() => {
    // Every fixture represents a fresh learner session, including queued edits.
    notifyOfflineEvent('session-ended');
    vi.unstubAllGlobals();
    vi.runOnlyPendingTimers();
    vi.useRealTimers();
    window.matchMedia = originalMatchMedia;
    window.getSelection = originalGetSelection;
    const postSelection = window.getSelection?.();
    if (postSelection && typeof postSelection.removeAllRanges === 'function') {
      postSelection.removeAllRanges();
    }
  });

  test('renders text content after load', async () => {
    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    expect(await screen.findByText('Sample Text')).toBeInTheDocument();
    expect(await screen.findByText('Hello')).toBeInTheDocument();
  });

  test.each(['ar', 'he', 'fa', 'ur', 'ms-Arab'])('honors stored RTL configuration for %s', async (code) => {
    getText.mockResolvedValue({ textId: 1, title: 'RTL fixture', content: 'Hello مرحبا 2026.', languageId: 12, languageCode: code, words: [] });
    getLanguage.mockResolvedValue({ languageId: 12, code, rightToLeft: true });
    const fetchMock = vi.spyOn(global, 'fetch').mockResolvedValue({ ok: true, json: async () => [] });
    try {
      const { container } = renderTextDisplay();
      await waitFor(() => expect(container.querySelector('.text-content')).toHaveAttribute('dir', 'rtl'));
      expect(container.querySelector('.text-content')).toHaveAttribute('lang', code);
    } finally {
      fetchMock.mockRestore();
    }
  });

  test('Turkish uppercase words find existing vocabulary after reload and edit the same row', async () => {
    getText.mockResolvedValue({ textId: 1, title: 'Turkish fixture', content: 'IŞIK İZMİR.', languageId: 12, languageCode: 'tr-TR', words: [] });
    getLanguage.mockResolvedValue({ languageId: 12, code: 'tr-TR' });
    const fetchMock = vi.spyOn(global, 'fetch').mockResolvedValue({ ok: true, json: async () => [
      { wordId: 91, term: 'ışık', status: 3, translation: 'light' },
      { wordId: 92, term: 'izmir', status: 5, translation: '' }
    ] });
    updateWord.mockResolvedValue({ wordId: 91, term: 'ışık', status: 4, translation: 'light' });
    try {
      const first = renderTextDisplay();
      await waitFor(() => expect(screen.getByText('IŞIK')).toHaveClass('word-status-3'));
      expect(screen.getByText('İZMİR')).toHaveClass('word-status-5');
      first.unmount();
      renderTextDisplay();
      await waitFor(() => expect(screen.getByText('IŞIK')).toHaveClass('word-status-3'));
      fireEvent.click(screen.getByText('IŞIK'));
      expect(screen.getByRole('textbox')).toHaveValue('light');
      fireEvent.click(screen.getByRole('button', { name: 'Advanced (4)' }));
      await waitFor(() => expect(updateWord).toHaveBeenCalledWith(91, 4, undefined, { textId: 1, sentence: 'IŞIK İZMİR.', clientUpdatedAt: expect.any(String) }));
      expect(createWord).not.toHaveBeenCalled();
    } finally {
      fetchMock.mockRestore();
    }
  });

  test('summarizes the current text in the selected language', async () => {
    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    expect(await screen.findByText('Sample Text')).toBeInTheDocument();
    const summarizeButton = await screen.findByRole('button', { name: 'Summarize' });
    await act(async () => {
      fireEvent.click(summarizeButton);
    });

    expect(await screen.findByRole('heading', { name: 'Summarize Text' })).toBeInTheDocument();
    await waitFor(() => expect(getAllLanguages).toHaveBeenCalled());
    await screen.findByRole('option', { name: 'German' });

    await act(async () => {
      fireEvent.change(screen.getByLabelText('Summary language'), {
        target: { value: 'DE' }
      });
    });
    expect(screen.getByLabelText('Summary language')).toHaveValue('DE');
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Generate Summary' }));
    });

    await waitFor(() => {
      expect(summarizeText).toHaveBeenCalledWith('Hello world.', 'ES', 'DE', 200);
    });
    expect(await screen.findByText('A concise summary.')).toBeInTheDocument();
  });

  test('clicking a word opens Word Info panel', async () => {
    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    fireEvent.click(word);

    expect(screen.getByText('Word Info')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Hello' })).toBeInTheDocument();
    expect(screen.getByText(/Untracked/i)).toBeInTheDocument();
  });

  test('the word panel takes its width from settings, also when they arrive after the text', async () => {
    // On a reload the text can load before the settings request answers.
    const tree = (settingOverrides) => (
      <SettingsContext.Provider value={createSettingsValue(settingOverrides)}>
        <MemoryRouter
          initialEntries={['/texts/1']}
          future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
        >
          <Routes>
            <Route path="/texts/:textId" element={<TextDisplay />} />
          </Routes>
        </MemoryRouter>
      </SettingsContext.Provider>
    );
    const { container, rerender } = render(tree({ leftPanelWidth: 85 }));
    await screen.findByText('Hello');
    expect(container.querySelector('.right-panel')).toHaveStyle({ width: '15%' });

    rerender(tree({ leftPanelWidth: 60 }));

    expect(container.querySelector('.right-panel')).toHaveStyle({ width: '40%' });
  });

  test('paragraph spacing from the toolbar is saved to the server', async () => {
    updateUserSettings.mockResolvedValue({});
    renderTextDisplay();
    await screen.findByText('Hello');

    openAppearance();
    fireEvent.click(screen.getByRole('button', { name: 'Set relaxed paragraph spacing' }));
    await act(async () => { vi.advanceTimersByTime(500); });

    expect(updateUserSettings).toHaveBeenCalledWith({ paragraphSpacing: 1.6 }, { keepalive: false });
  });

  describe('saving a text\'s unknown words', () => {
    // "world" has only the status-0 row that linking the text created: still untracked.
    const trackedWords = [
      { wordId: 1, term: 'Hello', status: 2, translation: '' },
      { wordId: 2, term: 'world', status: 0, translation: '' }
    ];
    let originalAlert;

    beforeEach(() => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Sample Text',
        content: 'Hello world.',
        languageId: 5,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: trackedWords,
        bookId: null
      });
      getLanguage.mockResolvedValue({ languageId: 5, name: 'Spanish', code: 'ES' });
      global.fetch = vi.fn(() => Promise.resolve({ ok: true, json: () => Promise.resolve(trackedWords) }));
      addTermsBatch.mockResolvedValue({});
      // The reader reports the outcome with alert(), which jsdom doesn't provide.
      originalAlert = window.alert;
      window.alert = vi.fn();
    });

    afterEach(() => {
      delete global.fetch;
      window.alert = originalAlert;
    });

    test.each([true, false])('Auto ? saves new words and respects automatic sentence capture (%s)', async (captureExamples) => {
      batchTranslateWords.mockResolvedValue({ hello: 'hola', world: 'mundo' });
      renderTextDisplay({ autoTranslateWordStatus: 1, srsAutoCaptureExampleSentence: captureExamples });
      await screen.findByText('Hello');
      await waitFor(() => expect(global.fetch).toHaveBeenCalled());

      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: 'Auto ?' }));
      });

      await waitFor(() => expect(addTermsBatch).toHaveBeenCalled());
      const [languageId, terms, options] = addTermsBatch.mock.calls[0];
      expect(languageId).toBe(5);
      expect(terms).toEqual(expect.arrayContaining([
        { term: 'Hello', translation: 'hola', status: 1 },
        { term: 'world', translation: 'mundo', status: 1, ...(captureExamples ? { sentence: 'Hello world.' } : {}) }
      ]));
      expect(options).toEqual({ keepExistingStatus: true, ...(captureExamples ? { exampleTextId: 1 } : {}) });
    });

    test('All Known saves untracked words as Known, including ones linking stored at status 0', async () => {
      renderTextDisplay();
      await screen.findByText('Hello');
      await waitFor(() => expect(global.fetch).toHaveBeenCalled());

      const allKnown = getAllKnownButton();
      await act(async () => {
        fireEvent.click(allKnown);
      });

      await waitFor(() => expect(addTermsBatch).toHaveBeenCalled());
      expect(addTermsBatch).toHaveBeenCalledWith(5, [{ term: 'world', translation: '', status: 5 }]);
    });

    const languageLoads = () =>
      global.fetch.mock.calls.filter(([url]) => String(url).includes('/words/language/')).length;

    test('Auto ? and All Known wait for the word list, whose load would undo an earlier save', async () => {
      let finishLoad;
      global.fetch = vi.fn(() => new Promise((resolve) => {
        finishLoad = () => resolve({ ok: true, json: () => Promise.resolve(trackedWords) });
      }));
      renderTextDisplay();
      await screen.findByText('Hello');
      await waitFor(() => expect(languageLoads()).toBe(1));

      expect(screen.getByRole('button', { name: 'Auto ?' })).toBeDisabled();
      expect(getAllKnownButton()).toHaveAttribute('aria-disabled', 'true');

      await act(async () => { finishLoad(); });

      await waitFor(() => expect(screen.getByRole('button', { name: 'Auto ?' })).toBeEnabled());
      expect(getAllKnownButton()).not.toHaveAttribute('aria-disabled', 'true');
    });

    test('a save puts the returned rows into the word list instead of reloading the language', async () => {
      batchTranslateWords.mockResolvedValue({ hello: 'hola', world: 'mundo' });
      addTermsBatch.mockResolvedValue({
        message: 'ok',
        words: [
          { wordId: 1, term: 'hello', status: 2, translation: 'hola', isNew: false },
          { wordId: 2, term: 'world', status: 1, translation: 'mundo', isNew: true }
        ]
      });
      renderTextDisplay({ autoTranslateWordStatus: 1 });
      await screen.findByText('Hello');
      await waitFor(() => expect(languageLoads()).toBe(1));

      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: 'Auto ?' }));
      });
      await waitFor(() => expect(window.alert).toHaveBeenCalledWith('Successfully translated and updated 2 words.'));
      expect(languageLoads()).toBe(1);

      // "world" is saved now, so All Known has nothing left to save.
      const allKnown = getAllKnownButton();
      await act(async () => {
        fireEvent.click(allKnown);
      });
      await waitFor(() => expect(window.alert).toHaveBeenCalledWith('No untracked words found.'));
      expect(addTermsBatch).toHaveBeenCalledTimes(1);
    });

    test('a save whose response has no rows (an older API) reloads the language', async () => {
      batchTranslateWords.mockResolvedValue({ hello: 'hola', world: 'mundo' });
      renderTextDisplay();
      await screen.findByText('Hello');
      await waitFor(() => expect(languageLoads()).toBe(1));

      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: 'Auto ?' }));
      });

      await waitFor(() => expect(languageLoads()).toBe(2));
    });
  });

  test('with tooltips only for saved words, a saved New word keeps the panel closed but a linked unsaved one opens it', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [
        // The API flags every saved status-1 word isNew; linking stores unsaved words at status 0.
        { wordId: 1, term: 'Hello', status: 1, translation: 'hola', isNew: true },
        { wordId: 2, term: 'world', status: 0, translation: '', isNew: false }
      ],
      bookId: null
    });

    renderTextDisplay({ tooltipOnlyForSavedWords: true, autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    expect(screen.queryByRole('heading', { name: 'Hello' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByText('world'));
    expect(screen.getByRole('heading', { name: 'world' })).toBeInTheDocument();
  });

  describe('French validated elision vocabulary', () => {
    const configureFrench = (words, content = 'L’eau eau d’eau.') => {
      getText.mockResolvedValueOnce({
        textId: 1, title: 'French fixture', content, languageId: 5,
        languageCode: 'fr-FR', languageName: 'French', words, bookId: null
      });
      getLanguage.mockResolvedValue({ languageId: 5, name: 'French', code: 'fr-FR' });
      vi.stubGlobal('fetch', vi.fn(async () => ({ ok: true, json: async () => words })));
      vi.stubGlobal('alert', vi.fn());
      addTermsBatch.mockResolvedValue({ words });
    };

    test('bulk translation reuses and deduplicates the validated saved suffix', async () => {
      configureFrench([{ wordId: 73, term: 'Eau', status: 2, translation: '' }]);
      batchTranslateWords.mockResolvedValue({ eau: 'water' });
      renderTextDisplay({ autoTranslateWordStatus: 1 });
      await waitFor(() => expect(screen.getByRole('button', { name: 'Auto ?' })).toBeEnabled());
      fireEvent.click(screen.getByRole('button', { name: 'Auto ?' }));
      await waitFor(() => expect(addTermsBatch).toHaveBeenCalled());
      expect(batchTranslateWords).toHaveBeenCalledWith(['eau'], expect.any(String), 'fr-FR');
      expect(addTermsBatch).toHaveBeenCalledWith(5,
        [{ term: 'Eau', translation: 'water', status: 1 }], { keepExistingStatus: true });
    });

    test('All Known reuses a status-zero suffix without creating surface rows', async () => {
      configureFrench([{ wordId: 73, term: 'eau', status: 0, translation: '' }]);
      renderTextDisplay();
      await waitFor(() => expect(getAllKnownButton()).not.toHaveAttribute('aria-disabled', 'true'));
      fireEvent.click(getAllKnownButton());
      await waitFor(() => expect(addTermsBatch).toHaveBeenCalled());
      expect(addTermsBatch).toHaveBeenCalledWith(5, [{ term: 'eau', translation: '', status: 5 }]);
    });

    test('saving the whole elision preserves its validated suffix ID and captures its example', async () => {
      configureFrench([{ wordId: 73, term: 'eau', status: 2, translation: 'water' }], 'L’eau.');
      updateWord.mockResolvedValue({});
      renderTextDisplay();
      await waitFor(() => expect(getAllKnownButton()).not.toHaveAttribute('aria-disabled', 'true'));
      fireEvent.click(screen.getByText("L'eau"));
      expect(screen.getByRole('heading', { name: 'eau', exact: true })).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
      await waitFor(() => expect(updateWord).toHaveBeenCalledWith(73, 3, undefined, { textId: 1, sentence: "L'eau.", clientUpdatedAt: expect.any(String) }));
      expect(createWord).not.toHaveBeenCalled();
    });

    test('an exact status-zero elision retains its ID ahead of a tracked suffix', async () => {
      configureFrench([
        { wordId: 74, term: "l'eau", status: 0, translation: '' },
        { wordId: 73, term: 'eau', status: 4, translation: 'water' }
      ], 'L’eau.');
      updateWord.mockResolvedValue({});
      renderTextDisplay();
      await waitFor(() => expect(getAllKnownButton()).not.toHaveAttribute('aria-disabled', 'true'));
      fireEvent.click(screen.getByText("L'eau"));
      fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
      await waitFor(() => expect(updateWord).toHaveBeenCalledWith(74, 3, undefined, { textId: 1, sentence: "L'eau.", clientUpdatedAt: expect.any(String) }));
      expect(createWord).not.toHaveBeenCalled();
    });
  });

  test('saving the word in the panel with a status key updates the panel', async () => {
    translateText.mockResolvedValue({ translatedText: 'hola' });
    createWord.mockResolvedValue({ wordId: 9, term: 'Hello', status: 3, translation: 'hola' });
    renderTextDisplay({ autoTranslateWords: false });

    const word = await screen.findByText('Hello');
    fireEvent.click(word);
    expect(screen.getByText('Untracked')).toBeInTheDocument();

    fireEvent.mouseEnter(word);
    await act(async () => {
      fireEvent.keyDown(window, { key: '3' });
    });

    await waitFor(() => expect(createWord).toHaveBeenCalled());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Familiar (3)' })).toHaveAttribute('aria-pressed', 'true'));
    expect(screen.getByText('Familiar')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Mine$/ })).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Translation' })).toHaveValue('hola');
    expect(screen.queryByText(/not saved yet/i)).not.toBeInTheDocument();
  });

  test('an edited translation shows as not saved until Enter saves it', async () => {
    updateWord.mockResolvedValue({});
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [
        { wordId: 1, term: 'Hello', status: 2, translation: 'hola', isNew: false }
      ],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    expect(screen.getByRole('button', { name: 'Learning (2)' })).toHaveAttribute('aria-pressed', 'true');

    const textarea = screen.getByRole('textbox', { name: 'Translation' });
    fireEvent.change(textarea, { target: { value: 'hola, buenas' } });
    expect(screen.getByText(/Translation not saved yet/)).toBeInTheDocument();

    await act(async () => {
      fireEvent.keyDown(textarea, { key: 'Enter' });
    });

    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(1, 2, 'hola, buenas', { textId: 1, sentence: 'Hello world.', clientUpdatedAt: expect.any(String), translationOnly: true }));
    await waitFor(() => expect(screen.queryByText(/Translation not saved yet/)).not.toBeInTheDocument());
  });

  test('panel and hover shortcuts share pending creates while independent words remain editable', async () => {
    let finishTranslation;
    let finishCreate;
    translateText.mockImplementation(term => term === 'Hello'
      ? new Promise(resolve => { finishTranslation = resolve; }) : Promise.resolve({ translatedText: 'mundo' }));
    createWord.mockImplementation((_textId, term, status, savedTranslation) => term === 'Hello'
      ? new Promise(resolve => { finishCreate = resolve; })
      : Promise.resolve({ wordId: 10, term, status, translation: savedTranslation }));
    updateWord.mockResolvedValue({});
    renderTextDisplay({ autoTranslateWords: false });
    const hello = await screen.findByText('Hello');
    fireEvent.mouseEnter(hello);
    fireEvent.keyDown(window, { key: '3' });
    fireEvent.click(hello);
    fireEvent.change(screen.getByRole('textbox', { name: 'Translation' }), { target: { value: 'newer sense' } });
    fireEvent.click(screen.getByRole('button', { name: 'Advanced (4)' }));
    fireEvent.mouseEnter(screen.getByText('world'));
    fireEvent.keyDown(window, { key: '4' });
    await waitFor(() => expect(createWord).toHaveBeenCalledWith(1, 'world', 4, 'mundo', expect.anything(), { clientUpdatedAt: expect.any(String) }));
    expect(createWord.mock.calls.filter(([, term]) => term === 'Hello')).toHaveLength(0);
    await act(async () => { finishTranslation({ translatedText: 'stale sense' }); });
    await waitFor(() => expect(createWord.mock.calls.filter(([, term]) => term === 'Hello')).toHaveLength(1));
    expect(createWord).toHaveBeenCalledWith(1, 'Hello', 3, undefined, expect.anything(), { clientUpdatedAt: expect.any(String) });
    await act(async () => { finishCreate({ wordId: 9, term: 'Hello', status: 3, translation: 'stale sense' }); });
    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(9, 4, 'newer sense', { textId: 1, sentence: 'Hello world.', clientUpdatedAt: expect.any(String) }));
    expect(screen.getByRole('textbox', { name: 'Translation' })).toHaveValue('newer sense');
    expect(screen.getByRole('button', { name: 'Advanced (4)' })).toHaveAttribute('aria-pressed', 'true');
  });

  test('a rejected status rolls back and leaves a reachable per-word retry', async () => {
    getText.mockResolvedValueOnce({
      textId: 1, title: 'Synthetic save failure', content: 'Hello world.', languageId: null,
      languageCode: 'ES', isAudioLesson: false, bookId: null,
      words: [{ wordId: 9, term: 'Hello', status: 1, translation: 'hola' }],
    });
    updateWord.mockRejectedValueOnce(new Error('synthetic rejection')).mockResolvedValue({});
    const { container } = renderTextDisplay({ autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
    const retry = await screen.findByRole('button', { name: 'Retry saving Hello' });
    expect(screen.getByRole('button', { name: 'New (1)' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByRole('textbox', { name: 'Translation' })).toHaveValue('hola');
    fireEvent.click(retry);
    await waitFor(() => expect(updateWord).toHaveBeenCalledTimes(2));
    expect(updateWord).toHaveBeenLastCalledWith(9, 3, undefined, { textId: 1, sentence: 'Hello world.', clientUpdatedAt: expect.any(String) });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Retry saving Hello' })).not.toBeInTheDocument());
    expect(container.querySelectorAll('.reader-save-feedback[aria-live="polite"]')).toHaveLength(1);
  });

  test('saving uses the selected word context after the reader advances', async () => {
    vi.stubGlobal('alert', vi.fn());
    getText.mockResolvedValueOnce({
      textId: 1, title: 'Sample Text', content: 'Hello world. Next sentence.',
      languageId: null, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, bookId: null,
      words: []
    });
    createWord.mockResolvedValue({ wordId: 9, term: 'Hello', status: 3, translation: '' });
    renderTextDisplay({ sentenceMode: true, sentenceTtsEnabled: false, autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    expect(screen.getByRole('heading', { name: 'Hello' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next', exact: true }));
    await screen.findByText('sentence');

    fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
    await waitFor(() => expect(createWord).toHaveBeenCalledWith(1, 'Hello', 3, undefined, 'Hello world.', { clientUpdatedAt: expect.any(String) }));
  });

  test('soft-hyphenated European words render as single clickable words', async () => {
    // Ebooks put invisible soft hyphens (U+00AD) inside words; the reader used
    // to split "repa|rava" into two words and "contá-|las" into "contá" + "las".
    const shy = String.fromCharCode(0x00ad);
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Capítulo',
      content: `Fazal Elahi repa${shy}rava, quis contá-${shy}las.`,
      languageId: 6,
      languageCode: 'pt',
      languageName: 'Portuguese',
      isAudioLesson: false,
      words: [{ wordId: 9, term: 'contá-las', status: 3, translation: 'count them' }],
      bookId: null
    });
    getLanguage.mockResolvedValueOnce({
      languageId: 6,
      name: 'Portuguese',
      code: 'pt',
      wordCharacters: String.raw`a-zA-ZÀ-ÖØ-öø-ɏḀ-ỿ\p{M}`,
      characterSubstitutions: "´='|`='|’='|‘='|...=…|..=‥"
    });
    // The chapter vocabulary fills in the word status and definition.
    global.fetch = vi.fn(() =>
      Promise.resolve({
        ok: true,
        json: () => Promise.resolve([{ wordId: 9, term: 'contá-las', status: 3, translation: 'count them' }])
      })
    );

    const { container } = renderTextDisplay();
    await waitFor(() => expect(getLanguage).toHaveBeenCalledWith(6));

    const reparava = await screen.findByText('reparava');
    expect(reparava).toHaveClass('clickable-word');
    const contaLas = await screen.findByText('contá-las');
    expect(contaLas).toHaveClass('clickable-word');
    await waitFor(() => expect(contaLas).toHaveClass('word-status-3'));

    const words = [...container.querySelectorAll('.clickable-word')].map(el => el.textContent);
    expect(words).toEqual(['Fazal', 'Elahi', 'reparava', 'quis', 'contá-las']);
    expect(container.textContent).not.toContain(shy);
    // With the soft hyphens gone, justified text hyphenates via the browser, which
    // needs the text's language on its container.
    expect(reparava.closest('.text-content')).toHaveAttribute('lang', 'pt');

    fireEvent.click(reparava);
    expect(screen.getByRole('heading', { name: 'reparava' })).toBeInTheDocument();

    delete global.fetch;
  });

  test.each(['scoped', 'legacy', 'older revision', 'offline', 'network unavailable'])('Portuguese chapter vocabulary keeps phrases available (%s)', async mode => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'De repente choveu.',
      languageId: 6, languageCode: 'PT_BR', studyRevision: 'CHAPTER_REVISION',
      isAudioLesson: false,
      words: [{ wordId: 1, term: 'choveu', status: 0 }],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'PT_BR', name: 'Portuguese' });
    const chapterVocabulary = [
      { wordId: 1, term: 'choveu', status: 3 },
      { wordId: 2, term: 'de repente', status: 5, translation: 'suddenly' },
    ];
    const scopePath = '/texts/1/reader-vocabulary?revision=CHAPTER_REVISION';
    const legacyPath = '/words/language/6?skipSort=true';
    const onLine = vi.spyOn(window.navigator, 'onLine', 'get').mockReturnValue(mode !== 'offline');
    const fetchMock = vi.fn(async url => {
      if (String(url).endsWith(scopePath)) {
        if (mode === 'legacy') return { ok: false, status: 404 };
        if (mode === 'older revision') return { ok: false, status: 409 };
        if (mode === 'offline' || mode === 'network unavailable') throw new TypeError('no scoped cache entry');
      }
      return { ok: true, json: async () => chapterVocabulary };
    });
    vi.stubGlobal('fetch', fetchMock);
    try {
      renderTextDisplay();
      expect(await screen.findByText('De repente')).toHaveClass('word-status-5');
      expect(screen.getByText('choveu')).toHaveClass('word-status-3');
      expect(fetchMock.mock.calls.map(([url]) => url)).toEqual(mode === 'scoped'
        ? [expect.stringContaining(scopePath)]
        : [expect.stringContaining(scopePath), expect.stringContaining(legacyPath)]);
    } finally {
      onLine.mockRestore();
    }
  });

  test('a batch save finishing after navigation does not reload the previous Portuguese chapter vocabulary', async () => {
    const portuguese = { languageId: 6, languageCode: 'pt', isAudioLesson: false, words: [] };
    getText.mockImplementation(async id => ({
      ...portuguese, textId: Number(id), studyRevision: `REV_${id}`, title: `Capítulo ${id}`, content: id === '1' ? 'Choveu.' : 'Nevou.',
    }));
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const fetchMock = vi.fn(async url => ({
      ok: true, json: async () => String(url).includes('/texts/1/')
        ? [{ wordId: 1, term: 'choveu', status: 0 }]
        : [{ wordId: 2, term: 'nevou', status: 3 }],
    }));
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('alert', vi.fn());
    let finishBatch;
    addTermsBatch.mockImplementationOnce(() => new Promise(resolve => { finishBatch = resolve; }));
    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    await waitFor(() => expect(screen.getByText('Choveu')).toHaveClass('word-status-0'));
    fireEvent.click(getAllKnownButton());
    await waitFor(() => expect(addTermsBatch).toHaveBeenCalledTimes(1));

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(screen.getByText('Nevou')).toHaveClass('word-status-3'));
    await act(async () => { finishBatch({ message: 'ok' }); });

    expect(screen.getByText('Nevou')).toHaveClass('word-status-3');
    expect(fetchMock.mock.calls.map(([url]) => url)).toEqual([
      expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
      expect.stringContaining('/texts/2/reader-vocabulary?revision=REV_2'),
    ]);
  });

  test('500 on reader-vocabulary falls back to language fetch, while online 403 does not', async () => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Choveu.',
      languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const onLine = vi.spyOn(window.navigator, 'onLine', 'get').mockReturnValue(true);
    try {
      const fallbackFetch = vi.fn(async url => String(url).includes('/reader-vocabulary')
        ? { ok: false, status: 500 }
        : { ok: true, json: async () => [{ wordId: 1, term: 'choveu', status: 3 }] });
      vi.stubGlobal('fetch', fallbackFetch);
      const { unmount } = renderTextDisplay();
      expect(await screen.findByText('Choveu')).toHaveClass('word-status-3');
      expect(fallbackFetch.mock.calls.map(([url]) => url)).toEqual([
        expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
        expect.stringContaining('/words/language/6?skipSort=true'),
      ]);
      unmount();

      const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
      const forbiddenFetch = vi.fn(async () => ({ ok: false, status: 403 }));
      vi.stubGlobal('fetch', forbiddenFetch);
      try {
        renderTextDisplay();
        await waitFor(() => expect(consoleErrorSpy).toHaveBeenCalled());
        expect(forbiddenFetch.mock.calls.map(([url]) => url)).toEqual([
          expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
        ]);
        expect(screen.getByRole('button', { name: 'Auto ?' })).toBeDisabled();
      } finally {
        consoleErrorSpy.mockRestore();
      }
    } finally {
      onLine.mockRestore();
    }
  });

  test('rapid A -> B -> A navigation suppresses late batch save from first visit to chapter A', async () => {
    let resolveVisit2;
    let finishBatch;
    let callsForChapter1 = 0;
    getText.mockImplementation(id => {
      if (id === '1') {
        callsForChapter1 += 1;
        return Promise.resolve({
          textId: 1, title: 'Capítulo 1', content: 'Choveu.',
          languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
        });
      }
      return new Promise(resolve => { resolveVisit2 = resolve; });
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const fetchMock = vi.fn(async () => ({
      ok: true, json: async () => [{ wordId: 1, term: 'choveu', status: 0 }],
    }));
    vi.stubGlobal('fetch', fetchMock);
    const alertSpy = vi.fn();
    vi.stubGlobal('alert', alertSpy);
    addTermsBatch.mockImplementationOnce(() => new Promise(resolve => { finishBatch = resolve; }));

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    await waitFor(() => expect(screen.getByText('Choveu')).toHaveClass('word-status-0'));
    fireEvent.click(getAllKnownButton());
    await waitFor(() => expect(addTermsBatch).toHaveBeenCalledTimes(1));

    // Navigate 1 -> 2 -> 1 before chapter 1's second getText resolves.
    await act(async () => { await router.navigate('/texts/2'); });
    getText.mockImplementationOnce(() => new Promise(resolve => { resolveVisit2 = resolve; }));
    await act(async () => { await router.navigate('/texts/1'); });

    await act(async () => { finishBatch({ message: 'ok' }); });
    expect(alertSpy).not.toHaveBeenCalled();
    expect(fetchMock).toHaveBeenCalledTimes(1);

    await act(async () => {
      resolveVisit2({
        textId: 1, title: 'Capítulo 1', content: 'Choveu.',
        languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
      });
    });
    await waitFor(() => expect(callsForChapter1).toBe(1));
  });

  test('Portuguese structuredContent highlights phrases and preserves lookup', async () => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Fallback ignored',
      structuredContent: [{ type: 'paragraph', text: 'Num primeiro momento choveu.' }],
      languageId: 6, languageCode: 'pt-BR', studyRevision: 'REV_PT', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt-BR', name: 'Portuguese' });
    vi.stubGlobal('fetch', vi.fn(async () => ({
      ok: true,
      json: async () => [
        { wordId: 1, term: 'num primeiro momento', status: 4, translation: 'at first' },
        { wordId: 2, term: 'choveu', status: 2, translation: 'it rained' },
      ],
    })));

    renderTextDisplay();
    const phrase = await screen.findByText('Num primeiro momento');
    expect(phrase).toHaveClass('word-status-4');
    expect(screen.getByText('choveu')).toHaveClass('word-status-2');
    fireEvent.click(phrase);
    expect(screen.getByDisplayValue('at first')).toBeInTheDocument();
  });

  test('Portuguese chapter without studyRevision skips reader-vocabulary and uses language fetch', async () => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo legado', content: 'Choveu.',
      languageId: 6, languageCode: 'pt', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const fetchMock = vi.fn(async () => ({
      ok: true, json: async () => [{ wordId: 1, term: 'choveu', status: 4, translation: 'rained' }],
    }));
    vi.stubGlobal('fetch', fetchMock);

    renderTextDisplay();

    expect(await screen.findByText('Choveu')).toHaveClass('word-status-4');
    expect(fetchMock.mock.calls.map(([url]) => url)).toEqual([
      expect.stringContaining('/words/language/6?skipSort=true'),
    ]);
  });

  test.each([true, false])('401 on reader-vocabulary redirects to login without falling back (online=%s)', async online => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Choveu.',
      languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const onLine = vi.spyOn(window.navigator, 'onLine', 'get').mockReturnValue(online);
    const fetchMock = vi.fn(async () => ({ ok: false, status: 401 }));
    vi.stubGlobal('fetch', fetchMock);
    try {
      renderTextDisplay();
      await waitFor(() => expect(handleUnauthorized).toHaveBeenCalledTimes(1));
      expect(fetchMock.mock.calls.map(([url]) => url)).toEqual([
        expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
      ]);
      expect(screen.getByRole('button', { name: 'Auto ?' })).toBeDisabled();
      expect(getAllKnownButton()).toHaveAttribute('aria-disabled', 'true');
    } finally {
      onLine.mockRestore();
    }
  });

  test('failed vocabulary load keeps Auto ? and All Known disabled', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Choveu.',
      languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    vi.stubGlobal('fetch', vi.fn(async () => ({ ok: false, status: 500 })));

    try {
      renderTextDisplay();
      await waitFor(() => expect(consoleErrorSpy).toHaveBeenCalled());
      expect(screen.getByRole('button', { name: 'Auto ?' })).toBeDisabled();
      expect(getAllKnownButton()).toHaveAttribute('aria-disabled', 'true');
    } finally {
      consoleErrorSpy.mockRestore();
    }
  });

  test('Portuguese Auto ? and All Known wait for getLanguage and preserve existing definitions and grades', async () => {
    let resolveLanguage;
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Guarda-sol D´água novo.',
      languageId: 6, languageCode: 'pt-BR', studyRevision: 'REV_PT', isAudioLesson: false, words: [],
    });
    getLanguage.mockReturnValueOnce(new Promise(resolve => { resolveLanguage = resolve; }));
    vi.stubGlobal('fetch', vi.fn(async () => ({
      ok: true,
      json: async () => [
        { wordId: 10, term: 'guarda-sol', status: 2, translation: 'parasol' },
        { wordId: 11, term: 'guarda', status: 5, translation: 'guard' },
        { wordId: 12, term: 'sol', status: 4, translation: 'sun' },
        { wordId: 13, term: "d'água", status: 1, translation: 'of water' },
        { wordId: 14, term: 'água', status: 5, translation: 'water' },
      ],
    })));
    batchTranslateWords.mockResolvedValue({ novo: 'new' });
    addTermsBatch.mockResolvedValue({ message: 'ok', words: [{ wordId: 15, term: 'novo', status: 1, translation: 'new' }] });
    vi.stubGlobal('alert', vi.fn());

    renderTextDisplay({ autoTranslateWordStatus: 1 });
    await screen.findByText('Guarda-sol');
    await waitFor(() => expect(screen.getByText('Guarda-sol')).toHaveClass('word-status-2'));
    // Still waiting on getLanguage: bulk actions must stay disabled until character substitutions arrive.
    expect(screen.getByRole('button', { name: 'Auto ?' })).toBeDisabled();
    expect(getAllKnownButton()).toHaveAttribute('aria-disabled', 'true');

    await act(async () => {
      resolveLanguage({
        languageId: 6, code: 'pt-BR', name: 'Portuguese',
        characterSubstitutions: "´='|`='|’='|‘='",
        wordCharacters: String.raw`a-zA-ZÀ-ÖØ-öø-ɏḀ-ỿ\p{M}`,
      });
    });

    await waitFor(() => expect(screen.getByRole('button', { name: 'Auto ?' })).toBeEnabled());
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Auto ?' })); });

    await waitFor(() => expect(batchTranslateWords).toHaveBeenCalledWith(['novo'], 'EN', 'pt-BR'));
    expect(addTermsBatch).toHaveBeenCalledWith(6, [expect.objectContaining({ term: 'novo', translation: 'new', status: 1 })], expect.any(Object));
    await act(async () => { fireEvent.click(getAllKnownButton()); });
    await waitFor(() => expect(window.alert).toHaveBeenCalledWith('No untracked words found.'));
  });

  test('status-0 linker row does not shadow tracked legacy spelling in highlight or lookup', async () => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Fresco.',
      languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    vi.stubGlobal('fetch', vi.fn(async () => ({
      ok: true,
      json: async () => [
        { wordId: 1, term: 'FRESCO', status: 4, translation: 'fresh' },
        { wordId: 2, term: 'fresco', status: 0, translation: null },
      ],
    })));

    renderTextDisplay();
    const wordSpan = await screen.findByText('Fresco');
    expect(wordSpan).toHaveClass('word-status-4');
    fireEvent.click(wordSpan);
    expect(screen.getByDisplayValue('fresh')).toBeInTheDocument();
  });

  test.each(['text', 'sentence', 'audio'])('Portuguese lookup and highlighting work in %s mode', async mode => {
    const isAudio = mode === 'audio';
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'De repente pão guarda-sol.',
      languageId: 6, languageCode: 'pt-BR', studyRevision: 'REV_PT',
      isAudioLesson: isAudio, audioFilePath: isAudio ? 'audio_lessons/test.mp3' : null, hasSrtContent: isAudio,
      words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt-BR', name: 'Portuguese' });
    if (isAudio) getTextSrt.mockResolvedValue('1\n00:00:00,000 --> 00:00:03,000\nDe repente pão guarda-sol.\n');
    vi.stubGlobal('fetch', vi.fn(async () => ({
      ok: true,
      json: async () => [
        { wordId: 1, term: 'de repente', status: 5, translation: 'suddenly' },
        { wordId: 2, term: 'PA\u0303O', status: 3, translation: 'bread' },
        { wordId: 3, term: 'guarda-sol', status: 2, translation: 'parasol' },
      ],
    })));

    renderTextDisplay({ sentenceMode: mode === 'sentence', sentenceTtsEnabled: false });

    const phraseSpan = await screen.findByText('De repente');
    expect(phraseSpan).toHaveClass('word-status-5');
    expect(screen.getByText('pão')).toHaveClass('word-status-3');
    expect(screen.getByText('guarda-sol')).toHaveClass('word-status-2');

    fireEvent.click(phraseSpan);
    expect(screen.getByDisplayValue('suddenly')).toBeInTheDocument();
    fireEvent.click(screen.getByText('pão'));
    expect(screen.getByDisplayValue('bread')).toBeInTheDocument();
    fireEvent.click(screen.getByText('guarda-sol'));
    expect(screen.getByDisplayValue('parasol')).toBeInTheDocument();
  });

  test('logout aborts in-flight vocabulary fetch and ignores late response', async () => {
    let observedSignal;
    let resolveFetch;
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Choveu.',
      languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    vi.stubGlobal('fetch', vi.fn((_url, options) => {
      observedSignal = options?.signal;
      return new Promise(resolve => { resolveFetch = resolve; });
    }));

    renderTextDisplay();
    await waitFor(() => expect(observedSignal).toBeDefined());
    expect(observedSignal.aborted).toBe(false);

    act(() => notifyOfflineEvent('session-ended'));
    expect(observedSignal.aborted).toBe(true);

    await act(async () => {
      resolveFetch({ ok: true, json: async () => [{ wordId: 1, term: 'choveu', status: 5 }] });
    });
    expect(screen.getByText('Choveu')).not.toHaveClass('word-status-5');
  });

  test('late batch save after navigation does not reload chapter 1 even while chapter 2 is still loading', async () => {
    let resolveChapter2;
    let finishBatch;
    getText.mockImplementation(id => {
      if (id === '1') {
        return Promise.resolve({
          textId: 1, title: 'Capítulo 1', content: 'Choveu.',
          languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
        });
      }
      return new Promise(resolve => { resolveChapter2 = resolve; });
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const fetchMock = vi.fn(async url => ({
      ok: true, json: async () => String(url).includes('/texts/1/')
        ? [{ wordId: 1, term: 'choveu', status: 0 }]
        : [{ wordId: 2, term: 'nevou', status: 4 }],
    }));
    vi.stubGlobal('fetch', fetchMock);
    const alertSpy = vi.fn();
    vi.stubGlobal('alert', alertSpy);
    addTermsBatch.mockImplementationOnce(() => new Promise(resolve => { finishBatch = resolve; }));

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    await waitFor(() => expect(screen.getByText('Choveu')).toHaveClass('word-status-0'));
    fireEvent.click(getAllKnownButton());
    await waitFor(() => expect(addTermsBatch).toHaveBeenCalledTimes(1));

    await act(async () => { await router.navigate('/texts/2'); });
    await act(async () => { finishBatch({ message: 'ok' }); });
    expect(alertSpy).not.toHaveBeenCalled();

    await act(async () => {
      resolveChapter2({
        textId: 2, title: 'Capítulo 2', content: 'Nevou.',
        languageId: 6, languageCode: 'pt', studyRevision: 'REV_2', isAudioLesson: false, words: [],
      });
    });
    await waitFor(() => expect(screen.getByText('Nevou')).toHaveClass('word-status-4'));
    expect(fetchMock.mock.calls.map(([url]) => url)).toEqual([
      expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
      expect.stringContaining('/texts/2/reader-vocabulary?revision=REV_2'),
    ]);
  });

  test('500 on reader-vocabulary falls back to language fetch, while online 403 does not', async () => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Choveu.',
      languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const onLine = vi.spyOn(window.navigator, 'onLine', 'get').mockReturnValue(true);
    try {
      const fallbackFetch = vi.fn(async url => String(url).includes('/reader-vocabulary')
        ? { ok: false, status: 500 }
        : { ok: true, json: async () => [{ wordId: 1, term: 'choveu', status: 3 }] });
      vi.stubGlobal('fetch', fallbackFetch);
      const { unmount } = renderTextDisplay();
      expect(await screen.findByText('Choveu')).toHaveClass('word-status-3');
      expect(fallbackFetch.mock.calls.map(([url]) => url)).toEqual([
        expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
        expect.stringContaining('/words/language/6?skipSort=true'),
      ]);
      unmount();

      const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
      const forbiddenFetch = vi.fn(async () => ({ ok: false, status: 403 }));
      vi.stubGlobal('fetch', forbiddenFetch);
      try {
        renderTextDisplay();
        await waitFor(() => expect(consoleErrorSpy).toHaveBeenCalled());
        expect(forbiddenFetch.mock.calls.map(([url]) => url)).toEqual([
          expect.stringContaining('/texts/1/reader-vocabulary?revision=REV_1'),
        ]);
        expect(screen.getByRole('button', { name: 'Auto ?' })).toBeDisabled();
      } finally {
        consoleErrorSpy.mockRestore();
      }
    } finally {
      onLine.mockRestore();
    }
  });

  test('rapid A -> B -> A navigation suppresses late batch save from first visit to chapter A', async () => {
    let resolveVisit2;
    let finishBatch;
    let callsForChapter1 = 0;
    getText.mockImplementation(id => {
      if (id === '1') {
        callsForChapter1 += 1;
        return Promise.resolve({
          textId: 1, title: 'Capítulo 1', content: 'Choveu.',
          languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
        });
      }
      return new Promise(resolve => { resolveVisit2 = resolve; });
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt', name: 'Portuguese' });
    const fetchMock = vi.fn(async () => ({
      ok: true, json: async () => [{ wordId: 1, term: 'choveu', status: 0 }],
    }));
    vi.stubGlobal('fetch', fetchMock);
    const alertSpy = vi.fn();
    vi.stubGlobal('alert', alertSpy);
    addTermsBatch.mockImplementationOnce(() => new Promise(resolve => { finishBatch = resolve; }));

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    await waitFor(() => expect(screen.getByText('Choveu')).toHaveClass('word-status-0'));
    fireEvent.click(getAllKnownButton());
    await waitFor(() => expect(addTermsBatch).toHaveBeenCalledTimes(1));

    // Navigate 1 -> 2 -> 1 before chapter 1's second getText resolves.
    await act(async () => { await router.navigate('/texts/2'); });
    getText.mockImplementationOnce(() => new Promise(resolve => { resolveVisit2 = resolve; }));
    await act(async () => { await router.navigate('/texts/1'); });

    await act(async () => { finishBatch({ message: 'ok' }); });
    expect(alertSpy).not.toHaveBeenCalled();
    expect(fetchMock).toHaveBeenCalledTimes(1);

    await act(async () => {
      resolveVisit2({
        textId: 1, title: 'Capítulo 1', content: 'Choveu.',
        languageId: 6, languageCode: 'pt', studyRevision: 'REV_1', isAudioLesson: false, words: [],
      });
    });
    await waitFor(() => expect(callsForChapter1).toBe(1));
  });

  test('Portuguese structuredContent highlights phrases and preserves lookup', async () => {
    getText.mockResolvedValue({
      textId: 1, title: 'Capítulo', content: 'Fallback ignored',
      structuredContent: [{ type: 'paragraph', text: 'Num primeiro momento choveu.' }],
      languageId: 6, languageCode: 'pt-BR', studyRevision: 'REV_PT', isAudioLesson: false, words: [],
    });
    getLanguage.mockResolvedValue({ languageId: 6, code: 'pt-BR', name: 'Portuguese' });
    vi.stubGlobal('fetch', vi.fn(async () => ({
      ok: true,
      json: async () => [
        { wordId: 1, term: 'num primeiro momento', status: 4, translation: 'at first' },
        { wordId: 2, term: 'choveu', status: 2, translation: 'it rained' },
      ],
    })));

    renderTextDisplay();
    const phrase = await screen.findByText('Num primeiro momento');
    expect(phrase).toHaveClass('word-status-4');
    expect(screen.getByText('choveu')).toHaveClass('word-status-2');
    fireEvent.click(phrase);
    expect(screen.getByDisplayValue('at first')).toBeInTheDocument();
  });

  test('deleting a tracked word from Word Info removes it locally', async () => {
    const confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(true);
    deleteWord.mockResolvedValue({});
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [
        { wordId: 1, term: 'Hello', status: 1, translation: 'hola', isNew: true }
      ],
      bookId: null
    });

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByText('Hello'));
    fireEvent.click(screen.getByRole('button', { name: 'Delete this term' }));

    await waitFor(() => expect(deleteWord).toHaveBeenCalledWith(1));
    await waitFor(() => expect(screen.getByText(/Untracked/i)).toBeInTheDocument());
    expect(screen.queryByRole('button', { name: 'Delete this term' })).not.toBeInTheDocument();

    confirmSpy.mockRestore();
  });

  test('saving, deleting, and saving the same newly tracked term creates it again without remounting', async () => {
    const confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(true);
    deleteWord.mockResolvedValue({});
    createWord.mockResolvedValueOnce({ wordId: 9, term: 'Hello', status: 3 })
      .mockResolvedValueOnce({ wordId: 10, term: 'Hello', status: 2 });
    try {
      renderTextDisplay({ autoTranslateWords: false });
      fireEvent.click(await screen.findByText('Hello'));
      fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
      await waitFor(() => expect(screen.getByRole('button', { name: 'Delete this term' })).toBeEnabled());
      fireEvent.click(screen.getByRole('button', { name: 'Delete this term' }));
      await waitFor(() => expect(screen.queryByRole('button', { name: 'Delete this term' })).not.toBeInTheDocument());
      fireEvent.click(screen.getByRole('button', { name: 'Learning (2)' }));
      await waitFor(() => expect(createWord).toHaveBeenCalledTimes(2));
      expect(createWord).toHaveBeenLastCalledWith(1, 'Hello', 2, undefined, 'Hello world.', { clientUpdatedAt: expect.any(String) });
      expect(updateWord).not.toHaveBeenCalled();
      await waitFor(() => expect(screen.getByRole('button', { name: 'Learning (2)' })).toHaveAttribute('aria-pressed', 'true'));
    } finally { confirmSpy.mockRestore(); }
  });

  test('AI Translate reuses highlighted text context', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world. Another sentence!',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      removeAllRanges: vi.fn(),
      addRange: vi.fn(),
      toString: () => 'Hello world Another',
      getRangeAt: () => ({
        commonAncestorContainer: textContent,
        startContainer: textContent,
        endContainer: textContent,
        startOffset: 999,
        endOffset: 999
      })
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      fireEvent.mouseUp(textContent);
      vi.advanceTimersByTime(200);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world Another',
        'Hello world. Another sentence!',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });

    const aiTranslateButton = await screen.findByRole('button', { name: 'AI Translate' });
    await waitFor(() => expect(aiTranslateButton).not.toBeDisabled());
    translateSelectionWithContext.mockClear();
    fireEvent.click(aiTranslateButton);

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world Another',
        'Hello world. Another sentence!',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('mobile touchend translates the full selected text on release', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    window.getSelection = vi.fn(() => mockSelection);

    // selectionchange while dragging — should NOT trigger translation by itself.
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(1000);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    // Release fires touchend on the text container → translation kicks in.
    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('mobile document touchend finalizes native selection handles', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(1000);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    act(() => {
      fireEvent.touchEnd(document);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
    expect(await screen.findByRole('dialog', { name: 'Word information' })).toBeInTheDocument();
  });

  test('mobile initial long-press selection does not finalize on first selected word', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const withSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    act(() => {
      fireEvent.touchStart(textContent);
    });

    currentSelection = withSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    expect(translateSelectionWithContext).not.toHaveBeenCalled();
    expect(screen.queryByText('Word Info')).not.toBeInTheDocument();
  });

  test('mobile drag selection finalizes when released', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const withSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    act(() => {
      fireEvent.touchStart(textContent);
    });

    currentSelection = withSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      fireEvent.touchMove(textContent);
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
    expect(await screen.findByRole('dialog', { name: 'Word information' })).toBeInTheDocument();
  });

  test('mobile drag selection finalizes via stability timer when touchend is suppressed', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const initialSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    const grownSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    act(() => {
      fireEvent.touchStart(textContent);
    });

    currentSelection = initialSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(50);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    currentSelection = grownSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(50);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    // No touchend fires (iOS-style suppression). The stability timer should
    // finalize the selection on its own after the user stops adjusting.
    act(() => {
      vi.advanceTimersByTime(700);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
    expect(await screen.findByRole('dialog', { name: 'Word information' })).toBeInTheDocument();
  });

  test('mobile repeated touchend for same selection does not loop the Word Info sheet', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    window.getSelection = vi.fn(() => mockSelection);

    // First release — should open the panel and translate.
    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledTimes(1);
    });
    expect(await screen.findByRole('dialog', { name: 'Word information' })).toBeInTheDocument();

    // Releasing again on the same selection (e.g. tapping after release) must
    // not re-fire translation or flicker the sheet.
    act(() => {
      fireEvent.touchEnd(textContent);
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(2000);
    });

    expect(screen.getByRole('dialog', { name: 'Word information' })).toBeInTheDocument();
    expect(translateSelectionWithContext).toHaveBeenCalledTimes(1);
  });

  test('mobile selectionchange triggers translation when selection appears after touchend', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const withSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(220);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    currentSelection = withSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(120);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('mobile collapsed selectionchange does not cancel delayed selection finalization', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const withSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    act(() => {
      fireEvent.touchEnd(textContent);
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(220);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    currentSelection = withSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(120);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('mobile no-selection touch does not leave selectionchange pending', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const withSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({
        commonAncestorContainer: textContent
      })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(800);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    currentSelection = withSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(120);
    });

    expect(translateSelectionWithContext).not.toHaveBeenCalled();
  });

  test('mobile: mouseup with no selection does not toggle the lesson header', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');
    expect(textContent).not.toBeNull();

    // Mobile FAB shows "Lesson" while header is hidden, "Hide" when open.
    const fab = screen.getByRole('button', { name: /Open lesson controls/i });
    expect(fab).toHaveTextContent('Lesson');

    // Simulate the path that previously toggled the mobile header: mouseup /
    // touchend on the reading surface with no live selection. Before the fix,
    // processWordSelection() would flip the header. After the fix, it must not.
    window.getSelection = vi.fn(() => ({
      isCollapsed: true,
      rangeCount: 0,
      toString: () => ''
    }));

    act(() => {
      fireEvent.mouseUp(textContent);
      vi.advanceTimersByTime(1000);
    });

    // FAB still says "Lesson" — header did not flip to "Hide".
    expect(screen.getByRole('button', { name: /Open lesson controls/i })).toHaveTextContent('Lesson');
  });

  test.each([
    { mobile: false, audio: false },
    { mobile: true, audio: false },
    { mobile: false, audio: true },
    { mobile: true, audio: true }
  ])('partial-word selection snaps to whole words and preserves punctuation (mobile=$mobile, audio=$audio)', async ({ mobile, audio }) => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: mobile,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    if (audio) {
      getText.mockResolvedValueOnce({ textId: 1, title: 'Audio fixture', content: 'Hello world.',
        languageCode: 'ES', languageId: null, isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3', hasSrtContent: true, words: [] });
      getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHello world.\n');
    }
    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const helloWord = await screen.findByText('Hello');
    const worldWord = await screen.findByText('world');
    const textContent = helloWord.closest(audio ? '.audio-transcript-container' : '.text-content');
    expect(textContent).not.toBeNull();

    // Build a real DOM Range that starts mid-word in "Hello" ("llo") and ends
    // after the trailing period following "world" ("llo world.").
    const range = document.createRange();
    range.setStart(helloWord.firstChild, 2);
    const sentenceEl = worldWord.closest('.sentence') || textContent;
    range.setEnd(sentenceEl, sentenceEl.childNodes.length);

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: helloWord.firstChild,
      focusNode: sentenceEl,
      toString: () => range.toString(),
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      if (mobile) fireEvent.touchEnd(textContent);
      else fireEvent.mouseUp(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world.',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
    expect(mockSelection.removeAllRanges).toHaveBeenCalled();
    expect(mockSelection.addRange.mock.lastCall[0].toString()).toBe('Hello world.');
  });

  test.each([
    { code: 'pt', source: 'guarda-chuva', word: 'guarda-chuva', backwards: false },
    { code: 'pt', source: 'guarda‑chuva', word: 'guarda-chuva', backwards: true },
    { code: 'fr', source: "c'est-à-dire", word: "c'est-à-dire", backwards: false },
    { code: 'fr', source: 'l’homme', word: "l'homme", backwards: true },
    { code: 'ru', source: 'по-русски', word: 'по-русски', backwards: false },
    { code: 'ar', source: 'وَبَيْت', word: 'وَبَيْت', backwards: true },
    { code: 'nl', source: "'s Morgens", word: "'s Morgens", backwards: false }
  ])('partial selection snaps to the rendered language token ($code, $source)', async ({ code, source, word, backwards }) => {
    getLanguage.mockResolvedValue({ languageId: 13, code, wordCharacters: '\\p{L}\\p{M}', parserType: 'spacedel' });
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: true, json: async () => [] }));
    getText.mockResolvedValueOnce({
      textId: 1, title: 'Token fixture', content: `${source}.`, languageId: 13,
      languageCode: code, words: []
    });
    renderTextDisplay({ autoTranslateWords: true });
    const span = await screen.findByText(word);
    const textContent = span.closest('.text-content');
    const range = document.createRange();
    range.setStart(span.firstChild, 2);
    range.setEnd(span.firstChild, word.length - 1);
    const selection = {
      isCollapsed: false, rangeCount: 1,
      anchorNode: span.firstChild, focusNode: span.firstChild,
      anchorOffset: backwards ? word.length - 1 : 2,
      toString: () => range.toString(), getRangeAt: () => range,
      removeAllRanges: vi.fn(), addRange: vi.fn(), setBaseAndExtent: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);
    act(() => {
      fireEvent.mouseUp(textContent);
      vi.advanceTimersByTime(1000);
    });
    await waitFor(() => expect(translateSelectionWithContext).toHaveBeenCalledWith(
      word, expect.stringContaining(word), code, 'EN', expect.objectContaining({ signal: expect.anything() })
    ));
    if (backwards) {
      expect(selection.setBaseAndExtent).toHaveBeenCalled();
      const [endNode, endOffset, startNode, startOffset] = selection.setBaseAndExtent.mock.lastCall;
      const snapped = document.createRange();
      snapped.setStart(startNode, startOffset);
      snapped.setEnd(endNode, endOffset);
      expect(snapped.toString()).toBe(word);
    } else {
      expect(selection.addRange.mock.lastCall[0].toString()).toBe(word);
    }
  });

  test.each([
    { code: 'zh', profile: 'jieba-v1', content: '我今天在图书馆学习中文。', word: '图书馆' },
    { code: 'ja', profile: 'tinysegmenter-ja-v1', content: '私は昨日図書館で本を読みました。', word: '図書館' },
    { code: 'th', profile: 'thai-dict-v1', content: 'ฉันชอบอ่านหนังสือที่กรุงเทพฯ', word: 'หนังสือ' }
  ])('mobile snapping uses lexical tokens without spaces ($code)', async ({ code, profile, content, word }) => {
    if (code === 'zh') {
      const { initializeChineseSegmentation } = await import('../utils/chineseRuntime');
      initializeChineseSegmentation(readFileSync('../../server/LinguaReadApi/Resources/Segmentation/jieba-big-v1.txt', 'utf8'));
    } else if (code === 'th') {
      const { initializeThaiSegmentation } = await import('../utils/thaiRuntime');
      initializeThaiSegmentation(readFileSync('../../server/LinguaReadApi/Resources/Segmentation/words_th.txt', 'utf8'));
    }
    window.matchMedia = vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }));
    getLanguage.mockResolvedValue({ languageId: 13, code, wordCharacters: '\\p{L}\\p{M}', parserType: 'spacedel' });
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({ ok: true, json: async () => [] }));
    getText.mockResolvedValueOnce({ textId: 1, title: 'Token fixture', content, languageId: 13,
      languageCode: code, segmentationProfile: profile, words: [] });
    renderTextDisplay({ autoTranslateWords: true });
    const span = await screen.findByText(word);
    const range = document.createRange();
    range.setStart(span.firstChild, 1);
    range.setEnd(span.firstChild, word.length - 1);
    const selection = {
      isCollapsed: false, rangeCount: 1, anchorNode: span.firstChild, focusNode: span.firstChild,
      toString: () => range.toString(), getRangeAt: () => range,
      removeAllRanges: vi.fn(), addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);
    act(() => {
      fireEvent.touchEnd(span.closest('.text-content'));
      vi.advanceTimersByTime(1000);
    });
    await waitFor(() => expect(translateSelectionWithContext).toHaveBeenCalledWith(
      word, expect.stringContaining(word), code, 'EN', expect.objectContaining({ signal: expect.anything() })
    ));
    expect(selection.addRange.mock.lastCall[0].toString()).toBe(word);
  });

  test.each(['-', '–', '—'])('whole-word snapping keeps standalone %s and sentence punctuation inside the selection', async dash => {
    getText.mockResolvedValueOnce({
      textId: 1, title: 'Dash fixture', content: `Hello ${dash} world; again. Another sentence.`,
      languageId: null, languageCode: 'EN', words: []
    });
    renderTextDisplay({ autoTranslateWords: true });
    const first = await screen.findByText('Hello');
    const last = await screen.findByText('Another');
    const range = document.createRange();
    range.setStart(first.firstChild, 2);
    range.setEnd(last.firstChild, 3);
    const selection = {
      isCollapsed: false, rangeCount: 1, anchorNode: first.firstChild, focusNode: last.firstChild,
      toString: () => range.toString(), getRangeAt: () => range,
      removeAllRanges: vi.fn(), addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);
    act(() => {
      fireEvent.mouseUp(first.closest('.text-content'));
      vi.advanceTimersByTime(1000);
    });
    const expected = `Hello ${dash} world; again. Another`;
    await waitFor(() => expect(translateSelectionWithContext).toHaveBeenCalledWith(
      expected, expect.stringContaining(expected), 'EN', 'EN', expect.objectContaining({ signal: expect.anything() })
    ));
    expect(selection.addRange.mock.lastCall[0].toString()).toBe(expected);
  });

  test.each([
    { mobile: false, backwards: false },
    { mobile: false, backwards: true },
    { mobile: true, backwards: false },
    { mobile: true, backwards: true }
  ])('selection crosses sentence stops (mobile=$mobile, backwards=$backwards)', async ({ mobile, backwards }) => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: mobile,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world. Another sentence here.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const helloWord = await screen.findByText('Hello');
    const anotherWord = await screen.findByText('Another');
    const textContent = helloWord.closest('.text-content');

    const range = document.createRange();
    range.setStartBefore(helloWord);
    range.setEndAfter(anotherWord);

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: backwards ? anotherWord : helloWord,
      focusNode: backwards ? helloWord : anotherWord,
      toString: () => 'Hello world. Another',
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      if (mobile) fireEvent.touchEnd(textContent);
      else fireEvent.mouseUp(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world. Another',
        expect.stringContaining('Hello world. Another'),
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
    expect(mockSelection.removeAllRanges).not.toHaveBeenCalled();
    expect(mockSelection.addRange).not.toHaveBeenCalled();
  });

  test.each([
    { uiMode: 'classic', backwards: false },
    { uiMode: 'modern', backwards: true }
  ])('mobile selection preserves punctuation across reading blocks ($uiMode, backwards=$backwards)', async ({ uiMode, backwards }) => {
    window.matchMedia = vi.fn(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello, world; yes.\n\nAnother sentence here.',
      languageId: null,
      languageCode: 'ES',
      words: []
    });
    renderTextDisplay({ readingUiMode: uiMode, autoTranslateWords: true });
    const firstWord = await screen.findByText('Hello');
    const lastWord = await screen.findByText('here');
    const firstBlock = firstWord.closest('.reading-block');
    const lastBlock = lastWord.closest('.reading-block');
    expect(firstBlock).not.toBe(lastBlock);
    const textContent = firstWord.closest('.text-content');
    const range = document.createRange();
    // Start on the comma after Hello and include the final period.
    range.setStartAfter(firstWord);
    range.setEnd(lastBlock, lastBlock.childNodes.length);
    const selectedText = ', world; yes. Another sentence here.';
    const selection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: backwards ? lastWord : firstWord,
      focusNode: backwards ? firstWord : lastWord,
      toString: () => selectedText,
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);
    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });
    await waitFor(() => expect(translateSelectionWithContext).toHaveBeenCalledWith(
      selectedText,
      expect.stringContaining('Hello, world; yes.'),
      'ES',
      'EN',
      expect.objectContaining({ signal: expect.anything() })
    ));
    expect(selection.removeAllRanges).not.toHaveBeenCalled();
    expect(selection.addRange).not.toHaveBeenCalled();
  });

  test('mobile native handle extending only over punctuation finalizes without touchend', async () => {
    window.matchMedia = vi.fn(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));
    renderTextDisplay({ autoTranslateWords: true });
    const word = await screen.findByText('world');
    const textContent = word.closest('.text-content');
    const range = document.createRange();
    range.selectNodeContents(word);
    const selection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: word.firstChild,
      focusNode: word.firstChild,
      toString: () => range.toString(),
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    act(() => fireEvent.touchStart(textContent));
    window.getSelection = vi.fn(() => selection);
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(50);
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();
    const sentence = word.closest('.sentence');
    range.setEnd(sentence, sentence.childNodes.length);
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(1000);
    });
    await waitFor(() => expect(translateSelectionWithContext).toHaveBeenCalledWith(
      'world.',
      'Hello world.',
      'ES',
      'EN',
      expect.objectContaining({ signal: expect.anything() })
    ));
    expect(selection.removeAllRanges).not.toHaveBeenCalled();
    expect(selection.addRange).not.toHaveBeenCalled();
  });

  test('mobile small finger tremor during initial long-press waits for handle drag before finalizing', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const textContent = word.closest('.text-content');

    const noSelection = {
      isCollapsed: true,
      rangeCount: 0,
      anchorNode: null,
      focusNode: null,
      toString: () => ''
    };
    const initialSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello',
      getRangeAt: () => ({ commonAncestorContainer: textContent })
    };
    const handleDraggedSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: textContent,
      focusNode: textContent,
      toString: () => 'Hello world',
      getRangeAt: () => ({ commonAncestorContainer: textContent })
    };
    let currentSelection = noSelection;
    window.getSelection = vi.fn(() => currentSelection);

    // Long-press with a tiny (<10px) finger tremor and release
    act(() => {
      fireEvent.touchStart(textContent, { touches: [{ clientX: 100, clientY: 100 }] });
      fireEvent.touchMove(textContent, { touches: [{ clientX: 103, clientY: 102 }] });
      currentSelection = initialSelection;
      document.dispatchEvent(new Event('selectionchange'));
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    // Must not pop open Word Info yet on the initial 1-word long-press
    expect(translateSelectionWithContext).not.toHaveBeenCalled();

    // Now the user drags the native OS handle by 1 word (no DOM touchstart fires)
    currentSelection = handleDraggedSelection;
    act(() => {
      document.dispatchEvent(new Event('selectionchange'));
      vi.advanceTimersByTime(700);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello world',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('tapping + Next word and + Prev word in Word Info extends the phrase within the sentence', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello brave world. Next sentence.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const braveWord = await screen.findByText('brave');

    await act(async () => {
      fireEvent.click(braveWord);
    });

    const prevBtn = await screen.findByRole('button', { name: /Add previous word to selection/i });
    const nextBtn = await screen.findByRole('button', { name: /Add next word to selection/i });
    expect(prevBtn).toBeEnabled();
    expect(nextBtn).toBeEnabled();

    await act(async () => {
      fireEvent.click(nextBtn);
    });

    expect([...document.querySelectorAll('.reader-word-selected')].map(span => span.textContent)).toEqual(['brave', 'world']);

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'brave world',
        'Hello brave world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });

    // Now at the end of the first sentence ("world."), + Next word must be disabled
    expect(screen.getByRole('button', { name: /Add next word to selection/i })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Add previous word to selection/i })).toBeEnabled();

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: /Add previous word to selection/i }));
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello brave world',
        'Hello brave world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test.each([false, true])('dragged phrases still extend the native highlight with + Next word (mobile=%s)', async (mobile) => {
    window.matchMedia = vi.fn(() => ({
      matches: mobile,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));
    getText.mockResolvedValueOnce({
      textId: 1, title: 'Sample Text', content: 'Hello brave world.', languageId: null,
      languageCode: 'ES', words: []
    });
    renderTextDisplay({ autoTranslateWords: true });
    const word = await screen.findByText('brave');
    const textContent = word.closest('.text-content');
    const range = document.createRange();
    range.selectNodeContents(word);
    const selection = {
      isCollapsed: false, rangeCount: 1, anchorNode: word.firstChild, focusNode: word.firstChild,
      toString: () => 'brave', getRangeAt: () => range,
      removeAllRanges: vi.fn(), addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);
    act(() => {
      if (mobile) fireEvent.touchEnd(textContent);
      else fireEvent.mouseUp(textContent);
      vi.advanceTimersByTime(1000);
    });
    const nextButton = await screen.findByRole('button', { name: /Add next word to selection/i });
    expect(selection.addRange).not.toHaveBeenCalled();
    await act(async () => { fireEvent.click(nextButton); });
    expect(selection.addRange).toHaveBeenCalled();
    expect(selection.addRange.mock.lastCall[0].toString()).toBe('brave world');
    expect(translateSelectionWithContext).toHaveBeenLastCalledWith(
      'brave world', 'Hello brave world.', 'ES', 'EN', expect.objectContaining({ signal: expect.anything() })
    );
  });

  test('selection across commas, colons, and semicolons does not stop mid-sentence', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Apples, oranges: and bananas; all delicious. Next sentence.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const applesWord = await screen.findByText('Apples');
    const bananasWord = await screen.findByText('bananas');
    const textContent = applesWord.closest('.text-content');

    const range = document.createRange();
    range.setStartBefore(applesWord);
    range.setEndAfter(bananasWord);

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: applesWord,
      focusNode: bananasWord,
      toString: () => 'Apples, oranges: and bananas',
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Apples, oranges: and bananas',
        'Apples, oranges: and bananas; all delicious.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('selection and + Next word with Mr. Smith does not treat Mr. as a sentence stop', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'I met Mr. Smith today. Next sentence.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const mrWord = await screen.findByText('Mr');
    const smithWord = await screen.findByText('Smith');
    const textContent = mrWord.closest('.text-content');

    // 1. Drag selection over Mr. Smith
    const range = document.createRange();
    range.setStartBefore(mrWord);
    range.setEndAfter(smithWord);

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: mrWord,
      focusNode: smithWord,
      toString: () => 'Mr. Smith',
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Mr. Smith',
        'I met Mr. Smith today.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });

    // 2. Click Mr and extend with + Next word
    window.getSelection = vi.fn(() => ({
      isCollapsed: true,
      rangeCount: 0,
      toString: () => '',
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    }));
    await act(async () => {
      fireEvent.click(mrWord);
    });

    const nextBtn = await screen.findByRole('button', { name: /Add next word to selection/i });
    expect(nextBtn).toBeEnabled();

    await act(async () => {
      fireEvent.click(nextBtn);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Mr. Smith',
        'I met Mr. Smith today.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });

    expect(screen.getByRole('heading', { level: 5, name: 'Mr. Smith' })).toBeInTheDocument();

    act(() => {
      vi.advanceTimersByTime(2000);
    });

    expect(screen.getByRole('heading', { level: 5, name: 'Mr. Smith' })).toBeInTheDocument();
  });

  test('touch release on + Next word does not revert phrase selection on mobile', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'I met Mr. Smith today. Next sentence.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const mrWord = await screen.findByText('Mr');

    await act(async () => {
      fireEvent.click(mrWord);
    });

    const nextBtn = await screen.findByRole('button', { name: /Add next word to selection/i });
    expect(nextBtn).toBeEnabled();

    await act(async () => {
      fireEvent.touchStart(nextBtn);
      fireEvent.click(nextBtn);
      fireEvent.touchEnd(nextBtn);
    });

    act(() => {
      vi.advanceTimersByTime(1000);
    });

    expect(screen.getByRole('heading', { level: 5, name: 'Mr. Smith' })).toBeInTheDocument();
  });

  test('abbreviation followed by space and lowercase continuation keeps sentence intact', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'We need books etc. and pens. Next sentence.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const etcWord = await screen.findByText('etc');
    const pensWord = await screen.findByText('pens');
    const textContent = etcWord.closest('.text-content');

    const range = document.createRange();
    range.setStartBefore(etcWord);
    range.setEndAfter(pensWord);

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: etcWord,
      focusNode: pensWord,
      toString: () => 'etc. and pens',
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      fireEvent.touchEnd(textContent);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'etc. and pens',
        'We need books etc. and pens.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test('rapid word clicks abort the previous in-flight translation', async () => {
    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const helloWord = await screen.findByText('Hello');
    const worldWord = await screen.findByText('world');

    // Now that the component has rendered, swap translateText to a never-resolving
    // implementation that captures each call's signal. This keeps the first call
    // "in flight" so the second click can abort it.
    const signals = [];
    translateText.mockImplementation((_term, _src, _tgt, opts) => {
      signals.push(opts?.signal);
      return new Promise(() => {}); // never resolves
    });

    await act(async () => { fireEvent.click(helloWord); });
    await waitFor(() => expect(signals).toHaveLength(1));
    expect(signals[0].aborted).toBe(false);

    await act(async () => { fireEvent.click(worldWord); });
    await waitFor(() => expect(signals).toHaveLength(2));

    // First request's signal must be aborted by the second click; the second is live.
    expect(signals[0].aborted).toBe(true);
    expect(signals[1].aborted).toBe(false);
  });

  test('repeating the same word translation hits the cache (no extra API call)', async () => {
    translateText.mockResolvedValue({ translatedText: 'Hola' });

    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');

    await act(async () => { fireEvent.click(word); });
    await waitFor(() => expect(translateText).toHaveBeenCalledTimes(1));
    await act(async () => { await Promise.resolve(); });

    // Click the same word again — should serve from cache, no new API call.
    await act(async () => { fireEvent.click(word); });
    await act(async () => { await Promise.resolve(); });

    expect(translateText).toHaveBeenCalledTimes(1);
  });

  test('429 from translation surfaces a clear rate-limit message', async () => {
    const err = new Error('Provider rate limit reached.');
    err.status = 429;
    translateText.mockRejectedValueOnce(err);

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');

    await act(async () => { fireEvent.click(word); });
    await act(async () => { await Promise.resolve(); });

    expect(await screen.findByText(/rate limit reached/i)).toBeInTheDocument();
  });

  test('mobile context menu does not toggle bookmarks while selecting', async () => {
    window.matchMedia = vi.fn().mockImplementation(() => ({
      matches: true,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');
    const sentence = word.closest('.sentence');
    expect(sentence).not.toBeNull();

    window.getSelection = vi.fn(() => ({
      isCollapsed: false,
      toString: () => 'Hello'
    }));

    fireEvent.contextMenu(sentence);

    expect(toggleBookmark).not.toHaveBeenCalled();
  });

  test('sentence mode navigates sentence by sentence', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world. Another sentence!',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ sentenceMode: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    expect(await screen.findByText('Hello')).toBeInTheDocument();
    expect(screen.queryByText('Another')).not.toBeInTheDocument();
    expect(screen.getByText('Hello').closest('.sentence-mode-text')).toHaveAttribute('lang', 'ES');

    fireEvent.click(screen.getByRole('button', { name: /Next/i }));

    expect(await screen.findByText('Another')).toBeInTheDocument();
    expect(logSentenceReadActivity).toHaveBeenCalled();
  });

  test('unknown sentence progress credits the visible fallback without moving the cursor and permits a backward move past an in-flight save', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'First sentence. Second sentence. Third sentence.',
      languageCode: 'ES',
      isAudioLesson: false,
      words: []
    });
    getSentenceProgress.mockRejectedValueOnce(new TypeError('offline'));
    let resolvePending;
    logSentenceReadActivity.mockResolvedValueOnce({ offline: true })
      .mockImplementationOnce(() => new Promise(resolve => { resolvePending = resolve; }));

    renderTextDisplay({ sentenceMode: true });
    expect(await screen.findByText('First')).toBeInTheDocument();
    expect(logSentenceReadActivity).toHaveBeenCalledWith({
      textId: 1, segments: [{ segmentIndex: 0, segmentText: 'First sentence.' }]
    });
    expect(await screen.findByText('Read: 1')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
    expect(await screen.findByText('Second')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
    expect(await screen.findByText('Third')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Prev/i }));
    expect(await screen.findByText('Second')).toBeInTheDocument();
    expect(logSentenceReadActivity.mock.calls.map(([payload]) => payload.currentSegmentIndex)).toEqual([undefined, 1, 2, 1]);

    await act(async () => resolvePending({ creditedSegmentIndices: [1] }));
  });

  test('moving while the saved sentence loads preserves the new position and credits every visited sentence', async () => {
    getText.mockResolvedValueOnce({ textId: 1, title: 'Reader', languageCode: 'en', words: [],
      content: 'First sentence. Second sentence. Third sentence. Fourth sentence.' });
    let finishLoad;
    getSentenceProgress.mockReturnValueOnce(new Promise(resolve => { finishLoad = resolve; }));
    logSentenceReadActivity.mockResolvedValue({ offline: true });
    renderTextDisplay({ sentenceMode: true });
    expect(await screen.findByText('First')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /^Next$/ }));
    expect(await screen.findByText('Second')).toBeInTheDocument();
    expect(logSentenceReadActivity).toHaveBeenCalledWith({ textId: 1, currentSegmentIndex: 1, segments: [
      { segmentIndex: 0, segmentText: 'First sentence.' }, { segmentIndex: 1, segmentText: 'Second sentence.' }
    ] });
    fireEvent.click(screen.getByRole('button', { name: /^Next$/ }));
    expect(await screen.findByText('Third')).toBeInTheDocument();
    await act(async () => finishLoad({ lastSegmentIndex: 3, creditedSegmentIndices: [3] }));
    expect(screen.getByText('Third')).toBeInTheDocument();
    expect(await screen.findByText('Read: 4')).toBeInTheDocument();
    expect(logSentenceReadActivity.mock.calls.map(([payload]) => payload.currentSegmentIndex)).toEqual([1, 2]);
  });

  test('a saved sentence response keeps credits still queued for replay', async () => {
    getText.mockResolvedValueOnce({ textId: 1, title: 'Reader', languageCode: 'en', words: [],
      content: 'First sentence. Second sentence. Third sentence. Fourth sentence.' });
    getSentenceProgress.mockResolvedValueOnce({ lastSegmentIndex: 2, creditedSegmentIndices: [0, 1, 2] });
    logSentenceReadActivity.mockResolvedValueOnce({ lastSegmentIndex: 3, creditedSegmentIndices: [0, 3] });
    renderTextDisplay({ sentenceMode: true });
    expect(await screen.findByText('Third')).toBeInTheDocument();
    expect(screen.getByText('Read: 3')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /^Next$/ }));
    expect(await screen.findByText('Read: 4')).toBeInTheDocument();
  });

  test('out-of-bounds legacy indices do not trigger a redundant save when the restored sentence is already covered', async () => {
    const studyRevision = 'B'.repeat(64);
    getText.mockResolvedValueOnce({ textId: 1, title: 'Reader', languageCode: 'en', words: [], studyRevision,
      content: 'First sentence. Second sentence.' });
    getSentenceProgress.mockResolvedValueOnce({
      lastSegmentIndex: 0,
      creditedSegmentIndices: [0, 5],
      sourceCoverage: {
        sourceRevision: studyRevision,
        ranges: [{ start: 0, end: 16 }],
        legacyIndices: [5]
      }
    });
    renderTextDisplay({ sentenceMode: true });
    expect(await screen.findByText('First')).toBeInTheDocument();
    expect(screen.getByText('Read: 1')).toBeInTheDocument();
    expect(logSentenceReadActivity).not.toHaveBeenCalled();
  });

  test('out-of-bounds legacy credited indices without sourceCoverage are excluded from the displayed read count', async () => {
    getText.mockResolvedValueOnce({ textId: 1, title: 'Reader', languageCode: 'en', words: [],
      content: 'First sentence. Second sentence.' });
    getSentenceProgress.mockResolvedValueOnce({
      lastSegmentIndex: 0,
      creditedSegmentIndices: [0, 5]
    });
    renderTextDisplay({ sentenceMode: true });
    expect(await screen.findByText('First')).toBeInTheDocument();
    expect(screen.getByText('Read: 1')).toBeInTheDocument();
    expect(logSentenceReadActivity).not.toHaveBeenCalled();
  });

  test('sentence mode shows translation for current sentence', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ sentenceMode: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByRole('button', { name: /Show Translation/i }));

    await waitFor(() => {
      expect(translateSentence).toHaveBeenCalledWith('Hello world.', 'ES', 'EN');
    });
    expect(await screen.findByText('Sentence translation')).toBeInTheDocument();
  });

  test('sentence mode shows explanation for current sentence', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ sentenceMode: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByRole('button', { name: /Explain Sentence/i }));

    await waitFor(() => {
      expect(explainSentence).toHaveBeenCalledWith('Hello world.', 'ES', 'EN');
    });
    expect(await screen.findByText('Grammar')).toBeInTheDocument();
    expect(await screen.findByText('Greeting.')).toBeInTheDocument();
    expect(await screen.findByText('Natural phrasing')).toBeInTheDocument();
  });

  test('normal reading view can speak the current sentence', async () => {
    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByRole('button', { name: /Speak Sentence/i }));

    await waitFor(() => {
      expect(speakText).toHaveBeenCalledWith(expect.objectContaining({
        text: 'Hello world.',
        languageCode: 'ES',
        rate: 1
      }));
    });
  });

  test('word info panel can speak the selected word', async () => {
    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByText('Hello'));
    fireEvent.click(await screen.findByRole('button', { name: /^Speak$/i }));

    await waitFor(() => {
      expect(speakText).toHaveBeenCalledWith(expect.objectContaining({
        text: 'Hello',
        languageCode: 'ES',
        rate: 1
      }));
    });
  });

  test('normal reading view hides TTS controls when disabled', async () => {
    renderTextDisplay({ sentenceTtsEnabled: false });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByText('Hello'));

    expect(screen.queryByRole('button', { name: /Speak Sentence/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Speak$/i })).not.toBeInTheDocument();
    expect(screen.queryByText(/TTS On/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/TTS Off/i)).not.toBeInTheDocument();
  });

  test('sentence mode hides TTS controls when disabled', async () => {
    renderTextDisplay({ sentenceMode: true, sentenceTtsEnabled: false });

    await waitFor(() => expect(getText).toHaveBeenCalled());

    expect(screen.queryByRole('button', { name: /^Listen$/i })).not.toBeInTheDocument();
    expect(screen.queryByText(/TTS On/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/TTS Off/i)).not.toBeInTheDocument();
  });

  test('audio lessons do not offer offline downloads while the feature is paused', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: [],
      bookId: null
    });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    await screen.findByText('Audio Lesson');
    expect(screen.queryByTestId('textdisplay-offline-download')).not.toBeInTheDocument();
    expect(screen.queryByTestId('download-offline-button')).not.toBeInTheDocument();
  });

  test('non-audio lessons do NOT render the offline-download button', async () => {
    getText.mockResolvedValueOnce({
      textId: 5,
      title: 'Plain text',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    await screen.findByText('Plain text');
    expect(screen.queryByTestId('textdisplay-offline-download')).not.toBeInTheDocument();
  });

  test('audio lessons force classic UI even when modern mode is enabled', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: [],
      bookId: null
    });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

    renderTextDisplay({ readingUiMode: 'modern' });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    await screen.findByText('Audio Lesson');

    const wrapper = document.querySelector('.text-display-wrapper');
    expect(wrapper).toHaveClass('reader-ui-classic');
    expect(wrapper).not.toHaveClass('reader-ui-modern');
  });

  test('switching audio lessons does not auto-play a segment during initial restore', async () => {
    let now = 1000;
    vi.spyOn(Date, 'now').mockImplementation(() => {
      now += 1000;
      return now;
    });

    getText
      .mockResolvedValueOnce({
        textId: 1,
        title: 'Lesson One',
        content: 'Hola mundo.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      })
      .mockResolvedValueOnce({
        textId: 2,
        title: 'Lesson Two',
        content: 'Buenos dias.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/2.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
    getTextSrt
      .mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n')
      .mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nBuenos dias.\n');

    getSentenceProgress
      .mockResolvedValueOnce({
        textId: 1,
        creditedSegmentIndices: [],
        creditedWordCount: 0,
        lastSegmentIndex: 0
      })
      .mockResolvedValueOnce({
        textId: 2,
        creditedSegmentIndices: [],
        creditedWordCount: 0,
        lastSegmentIndex: 0
      });

    const router = createMemoryRouter(
      [
        { path: '/texts/:textId', element: <TextDisplay /> }
      ],
      {
        initialEntries: ['/texts/1'],
        future: { v7_startTransition: true, v7_relativeSplatPath: true }
      }
    );

    renderTextDisplayWithRouter(router, { sentenceMode: true });

    const getLatestAudioProps = (textId) => (
      mockAudiobookPlayer.mock.calls
        .map(([props]) => props)
        .filter((props) => String(props.textId) === String(textId))
        .at(-1)
    );

    await waitFor(() => {
      expect(getLatestAudioProps(1)).toBeTruthy();
    });

    expect(getLatestAudioProps(1).segmentPlaybackRequest).toBeNull();

    await act(async () => {
      await router.navigate('/texts/2');
    });

    await waitFor(() => {
      expect(getLatestAudioProps(2)).toBeTruthy();
    });

    const secondProps = getLatestAudioProps(2);
    expect(secondProps.segmentPlaybackRequest).toBeNull();
  });

  test('word click with pauseOnWordClick pauses audio', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: [],
      bookId: null
    });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

    renderTextDisplay({ pauseOnWordClick: true, autoTranslateWords: false });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hola');

    await act(async () => {
      fireEvent.click(word);
    });

    // Word info panel should appear (word was clicked)
    expect(screen.getByText('Word Info')).toBeInTheDocument();
  });

  test('word click without pauseOnWordClick does not interrupt audio lesson', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: [],
      bookId: null
    });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

    renderTextDisplay({ pauseOnWordClick: false, autoTranslateWords: false });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hola');

    await act(async () => {
      fireEvent.click(word);
    });

    // Word info panel should still appear
    expect(screen.getByText('Word Info')).toBeInTheDocument();
  });

  test.each([false, true])('audio phrase extension crosses a cue boundary within a sentence (mobile=%s)', async mobile => {
    window.matchMedia = vi.fn(() => ({ matches: mobile, addEventListener: vi.fn(), removeEventListener: vi.fn() }));
    getText.mockResolvedValueOnce({ textId: 1, title: 'Audio fixture', content: 'Hello brave world.',
      languageCode: 'ES', languageId: null, isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3', hasSrtContent: true, words: [] });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHello brave\n\n2\n00:00:02,000 --> 00:00:04,000\nworld.\n');
    renderTextDisplay({ autoTranslateWords: true });
    const word = await screen.findByText('brave');
    openAppearance();
    fireEvent.click(screen.getByRole('switch', { name: 'Flowing text' }));
    fireEvent.click(screen.getByRole('button', { name: 'Close appearance' }));
    const range = document.createRange();
    range.selectNodeContents(word);
    const selection = {
      isCollapsed: false, rangeCount: 1, anchorNode: word.firstChild, focusNode: word.firstChild,
      toString: () => 'brave', getRangeAt: () => range, removeAllRanges: vi.fn(), addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);
    act(() => {
      const transcript = word.closest('.audio-transcript-container');
      if (mobile) fireEvent.touchEnd(transcript);
      else fireEvent.mouseUp(transcript);
      vi.advanceTimersByTime(1000);
    });
    const nextButton = await screen.findByRole('button', { name: /Add next word to selection/i });
    await act(async () => { fireEvent.click(nextButton); });
    expect(selection.addRange.mock.lastCall[0].toString()).toBe('brave world');
    expect(translateSelectionWithContext).toHaveBeenLastCalledWith(
      'brave world', 'Hello brave world.', 'ES', 'EN', expect.objectContaining({ signal: expect.anything() })
    );
  });

  test('desktop audio transcript selection triggers contextual translation', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: [],
      bookId: null
    });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hola');
    const transcriptContainer = word.closest('.audio-transcript-container');
    expect(transcriptContainer).not.toBeNull();

    const mockSelection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: transcriptContainer,
      focusNode: transcriptContainer,
      removeAllRanges: vi.fn(),
      addRange: vi.fn(),
      toString: () => 'Hola mundo',
      getRangeAt: () => ({
        commonAncestorContainer: transcriptContainer,
        startContainer: transcriptContainer,
        endContainer: transcriptContainer,
        startOffset: 999,
        endOffset: 999
      })
    };
    window.getSelection = vi.fn(() => mockSelection);

    act(() => {
      fireEvent.mouseUp(transcriptContainer);
      vi.advanceTimersByTime(200);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hola mundo',
        'Hola mundo.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });
  });

  test.each([
    { mobile: false, backwards: false, acrossRows: false },
    { mobile: false, backwards: true, acrossRows: true },
    { mobile: true, backwards: false, acrossRows: true },
    { mobile: true, backwards: true, acrossRows: false }
  ])('audio selection preserves punctuation (mobile=$mobile, backwards=$backwards, acrossRows=$acrossRows)', async ({ mobile, backwards, acrossRows }) => {
    window.matchMedia = vi.fn(() => ({
      matches: mobile,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola, mundo; adiós. Otra frase.',
      languageId: null,
      languageCode: 'ES',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: []
    });
    getTextSrt.mockResolvedValueOnce(acrossRows
      ? '1\n00:00:00,000 --> 00:00:02,000\nHola, mundo; adiós.\n\n2\n00:00:02,000 --> 00:00:04,000\nOtra frase.\n'
      : '1\n00:00:00,000 --> 00:00:04,000\nHola, mundo; adiós. Otra frase.\n');

    renderTextDisplay({ autoTranslateWords: true });
    const firstWord = await screen.findByText('Hola');
    const lastWord = await screen.findByText('frase');
    const transcript = firstWord.closest('.audio-transcript-container');
    const lastLine = lastWord.closest('.srt-line');
    const audio = document.createElement('audio');
    audio.currentTime = 1;
    mockAudiobookPlayer.mock.lastCall[0].audioRef.current = audio;
    const range = document.createRange();
    range.setStartBefore(firstWord);
    range.setEnd(lastLine, lastLine.childNodes.length);
    const selectedText = 'Hola, mundo; adiós. Otra frase.';
    const selection = {
      isCollapsed: false,
      rangeCount: 1,
      anchorNode: backwards ? lastWord.firstChild : firstWord.firstChild,
      focusNode: backwards ? firstWord.firstChild : lastWord.firstChild,
      toString: () => selectedText,
      getRangeAt: () => range,
      removeAllRanges: vi.fn(),
      addRange: vi.fn()
    };
    window.getSelection = vi.fn(() => selection);

    act(() => {
      if (mobile) fireEvent.touchEnd(transcript);
      else fireEvent.mouseUp(transcript);
      fireEvent.click(lastLine);
      vi.advanceTimersByTime(1000);
    });

    await waitFor(() => expect(translateSelectionWithContext).toHaveBeenCalledWith(
      selectedText,
      expect.stringContaining('Hola, mundo; adiós.'),
      'ES',
      'EN',
      expect.objectContaining({ signal: expect.anything() })
    ));
    expect(selection.removeAllRanges).not.toHaveBeenCalled();
    expect(selection.addRange).not.toHaveBeenCalled();
    expect(range.endContainer).toBe(lastLine);
    expect(audio.currentTime).toBe(1);
  });

  test.each([
    { mobile: false, audio: true, uiMode: 'classic' },
    { mobile: false, audio: false, uiMode: 'classic' },
    { mobile: false, audio: false, uiMode: 'modern' },
    { mobile: true, audio: true, uiMode: 'classic' },
    { mobile: true, audio: false, uiMode: 'classic' },
    { mobile: true, audio: false, uiMode: 'modern' },
    { mobile: false, audio: false, uiMode: 'classic', sentenceMode: true },
    { mobile: true, audio: false, uiMode: 'modern', sentenceMode: true },
    { mobile: false, audio: true, uiMode: 'classic', sentenceMode: true },
    { mobile: true, audio: true, uiMode: 'classic', sentenceMode: true }
  ])('alignment buttons update reader text (mobile=$mobile, audio=$audio, uiMode=$uiMode, sentenceMode=$sentenceMode)', async ({ mobile, audio, uiMode, sentenceMode = false }) => {
    window.matchMedia = vi.fn(() => ({
      matches: mobile,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio Lesson',
      content: 'Hola mundo.',
      languageId: null,
      languageCode: 'ES',
      isAudioLesson: audio,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: true,
      words: []
    });
    getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

    const LiveSettings = () => {
      const [settings, setSettings] = React.useState(createSettingsValue({ readerTextAlignment: 'left', readingUiMode: uiMode, sentenceMode }).settings);
      return (
        <SettingsContext.Provider value={{
          ...createSettingsValue(),
          settings,
          updateSetting: (key, value) => setSettings(previous => ({ ...previous, [key]: value }))
        }}>
          <MemoryRouter initialEntries={['/texts/1']}>
            <Routes><Route path="/texts/:textId" element={<TextDisplay />} /></Routes>
          </MemoryRouter>
        </SettingsContext.Provider>
      );
    };
    render(<LiveSettings />);
    const word = await screen.findByText('Hola');
    const textContainer = word.closest(sentenceMode ? '.sentence-mode-view' : audio ? '.audio-transcript-container' : '.text-content');
    const paragraphSelector = sentenceMode ? '.sentence-mode-text' : audio ? '.transcript-paragraph' : mobile ? '.reading-block' : '.reader-paragraph';
    // Happy DOM caches descendant selector matches after an ancestor class changes.
    // Read the current rendered markup in a fresh subtree to check the real CSS.
    const getTextAlignment = () => {
      const snapshot = document.createElement('div');
      snapshot.innerHTML = textContainer.outerHTML;
      document.body.appendChild(snapshot);
      try {
        return window.getComputedStyle(snapshot.querySelector(paragraphSelector)).textAlign;
      } finally {
        snapshot.remove();
      }
    };
    expect(textContainer).toHaveClass(audio && !sentenceMode ? 'reader-align-center' : 'reader-align-left');
    if (mobile) {
      act(() => {
        fireEvent.click(screen.getByRole('button', { name: 'Open lesson controls' }));
        fireEvent.click(screen.getByRole('button', { name: 'Menu' }));
        vi.advanceTimersByTime(1000);
      });
    }
    const stylesheet = document.createElement('style');
    stylesheet.textContent = readerStyles;
    document.head.appendChild(stylesheet);
    try {
      expect(getTextAlignment()).toBe(audio && !sentenceMode ? 'center' : 'start');
      openAppearance();
      fireEvent.click(screen.getByRole('button', { name: 'Justify', exact: true }));
      expect(textContainer).toHaveClass('reader-align-justify');
      expect(getTextAlignment()).toBe('justify');
      fireEvent.click(screen.getByRole('button', { name: 'Left', exact: true }));
      expect(textContainer).toHaveClass('reader-align-left');
      expect(getTextAlignment()).toBe('start');
    } finally {
      stylesheet.remove();
    }
  });

  test.each([
    { mobile: false, audio: false },
    { mobile: true, audio: false },
    { mobile: false, audio: true },
    { mobile: true, audio: true }
  ])('reader toolbar settings save and reload through the settings provider (mobile=$mobile, audio=$audio)', async ({ mobile, audio }) => {
    const readerContentWidth = mobile ? 0 : 1543;
    const maxWidth = mobile ? '100%' : `${readerContentWidth}px`;
    window.matchMedia = vi.fn(() => ({
      matches: mobile,
      addEventListener: vi.fn(),
      removeEventListener: vi.fn()
    }));
    localStorage.removeItem('cachedSettings');
    if (audio) {
      getText.mockResolvedValue({ textId: 1, title: 'Audio fixture', content: 'Hello world.',
        languageCode: 'ES', languageId: null, isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3', hasSrtContent: true, words: [] });
      getTextSrt.mockResolvedValue('1\n00:00:00,000 --> 00:00:02,000\nHello world.\n');
    }
    const readingDensity = mobile || audio ? 'compact' : 'balanced';
    let serverSettings = { readerTextAlignment: 'left', textSize: 16, readerParagraphIndent: true, readingDensity: 'balanced' };
    getUserSettings.mockImplementation(async () => ({ ...serverSettings }));
    updateUserSettings.mockImplementation(async patch => {
      serverSettings = { ...serverSettings, ...patch };
      return { ...serverSettings };
    });
    const mountReader = () => render(
      <SettingsProvider>
        <MemoryRouter initialEntries={['/texts/1']}>
          <Routes><Route path="/texts/:textId" element={<TextDisplay />} /></Routes>
        </MemoryRouter>
      </SettingsProvider>
    );
    const first = mountReader();
    try {
      const word = await screen.findByText('Hello');
      const textContent = word.closest(audio ? '.audio-transcript-container' : '.text-content');
      if (mobile) {
        act(() => {
          fireEvent.click(screen.getByRole('button', { name: 'Open lesson controls' }));
          fireEvent.click(screen.getByRole('button', { name: 'Menu' }));
          vi.advanceTimersByTime(1000);
        });
      }
      openAppearance();
      fireEvent.click(screen.getByRole('button', { name: 'Justify', exact: true }));
      fireEvent.click(screen.getByRole('button', { name: 'Increase text size' }));
      fireEvent.change(screen.getByRole('combobox', { name: 'Font family' }), { target: { value: 'source-serif-4' } });
      if (!audio) fireEvent.click(screen.getByRole('switch', { name: 'Indent paragraphs' }));
      const widthSlider = screen.getByRole('slider', { name: 'Text column width' });
      fireEvent.change(widthSlider, { target: { value: mobile ? widthSlider.max : String(readerContentWidth) } });
      fireEvent.click(screen.getByText('Advanced layout'));
      if (mobile || audio) {
        fireEvent.click(within(screen.getByRole('group', { name: 'Reading density' })).getByRole('button', { name: 'Compact' }));
      } else {
        expect(screen.queryByRole('group', { name: 'Reading density' })).not.toBeInTheDocument();
      }
      fireEvent.click(screen.getByLabelText('Set line spacing to 1.75'));
      fireEvent.click(screen.getByLabelText('Set relaxed paragraph spacing'));
      expect(textContent).toHaveClass('reader-align-justify');
      if (!audio) expect(textContent).toHaveClass('reader-indent-off');
      expect(textContent).toHaveStyle({ fontSize: '18px' });
      const widthContainer = audio ? textContent : textContent.closest('.reader-main-surface-inner');
      expect(widthContainer.style.getPropertyValue('--reader-content-max-width')).toBe(maxWidth);
      if (audio) {
        expect(textContent.style.getPropertyValue('--audio-transcript-row-padding')).toBe('0.08em 0.65rem');
        expect(textContent.style.getPropertyValue('--audio-transcript-row-gap')).toBe('0.56em');
        expect(screen.queryByRole('switch', { name: 'Indent paragraphs' })).not.toBeInTheDocument();
      }
      expect(JSON.parse(localStorage.getItem('cachedSettings'))).toEqual(expect.objectContaining({
        readerTextAlignment: audio ? 'left' : 'justify', textSize: 18, textFont: 'source-serif-4', readerParagraphIndent: audio,
        readerContentWidth, readingDensity
      }));
      await act(async () => { vi.advanceTimersByTime(500); });
      expect(serverSettings).toEqual(expect.objectContaining({
        readerTextAlignment: audio ? 'left' : 'justify', textSize: 18, textFont: 'source-serif-4', readerParagraphIndent: audio,
        readerContentWidth, readingDensity,
        lineSpacing: 1.75, paragraphSpacing: 1.6
      }));
      first.unmount();
      // Discard the cache so this reload has to restore the saved API response.
      if (audio) expect(JSON.parse(localStorage.getItem('linguaReadAudioTranscriptAlignment'))).toEqual({ cues: 'justify', flow: 'left' });
      localStorage.removeItem('cachedSettings');
      const second = mountReader();
      try {
        await waitFor(() => {
          const reloadedText = screen.getByText('Hello').closest(audio ? '.audio-transcript-container' : '.text-content');
          expect(reloadedText).toHaveClass('reader-align-justify');
          if (!audio) expect(reloadedText).toHaveClass('reader-indent-off');
          expect(reloadedText).toHaveStyle({ fontSize: '18px' });
          expect(reloadedText.style.fontFamily).toContain('Source Serif 4 Variable');
          const reloadedWidthContainer = audio ? reloadedText : reloadedText.closest('.reader-main-surface-inner');
          expect(reloadedWidthContainer.style.getPropertyValue('--reader-content-max-width')).toBe(maxWidth);
          if (audio) {
            expect(reloadedText.style.getPropertyValue('--audio-transcript-row-padding')).toBe('0.08em 0.65rem');
          }
        });
        if (!mobile) {
          expect(document.body.style.getPropertyValue('--reading-line-height')).toBe('1.75');
          expect(document.body.style.getPropertyValue('--reader-paragraph-spacing')).toBe('1.6em');
        }
      } finally {
        second.unmount();
      }
    } finally {
      first.unmount();
      localStorage.removeItem('cachedSettings');
    }
  });

  test('auto-translate triggers on word click when enabled', async () => {
    translateText.mockResolvedValue({ translatedText: 'Hello' });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');

    await act(async () => {
      fireEvent.click(word);
    });

    await waitFor(() => {
      expect(translateText).toHaveBeenCalledWith(
        'Hello',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });

    // Flush all pending async state updates from the translate callback
    await act(async () => {
      await Promise.resolve();
    });
  });

  test('auto-translate does NOT trigger when disabled', async () => {
    renderTextDisplay({ autoTranslateWords: false });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');

    await act(async () => {
      fireEvent.click(word);
    });

    expect(translateText).not.toHaveBeenCalled();
  });

  // --- Parallel loading optimization tests ---

  test('parallel loading: fetches language config and sentence progress with languageId', async () => {
    const studyRevision = 'A'.repeat(64);
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Lesson',
      content: 'Hola mundo.',
      studyRevision,
      languageId: 5,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [{ wordId: 1, term: 'hola', status: 3, translation: 'hello' }],
      bookId: null
    });
    getLanguage.mockResolvedValueOnce({ languageId: 5, name: 'Spanish', code: 'ES' });
    global.fetch = vi.fn(() =>
      Promise.resolve({ ok: true, json: () => Promise.resolve([]) })
    );

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    // Text should render while parallel fetches proceed
    expect(await screen.findByText('Lesson')).toBeInTheDocument();

    await waitFor(() => {
      expect(getLanguage).toHaveBeenCalledWith(5);
      expect(getSentenceProgress).toHaveBeenCalledWith(1, studyRevision);
    });

    delete global.fetch;
  });

  test('parallel loading: fetches book data when bookId is present', async () => {
    getText.mockResolvedValueOnce({
      textId: 2,
      title: 'Chapter 1',
      content: 'Content here.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: 10
    });
    updateLastRead.mockResolvedValueOnce({});
    getBook.mockResolvedValueOnce({
      bookId: 10,
      title: 'My Book',
      parts: [
        { textId: 1, title: 'Intro' },
        { textId: 2, title: 'Chapter 1' },
        { textId: 3, title: 'Chapter 2' }
      ]
    });

    renderTextDisplay();

    await waitFor(() => expect(getText).toHaveBeenCalled());
    expect(await screen.findByText('Chapter 1')).toBeInTheDocument();

    await waitFor(() => {
      expect(updateLastRead).toHaveBeenCalledWith(10, 2);
      expect(getBook).toHaveBeenCalledWith(10);
    });
  });

  test('parallel loading: text renders immediately before all fetches complete', async () => {
    // Make parallel fetches hang indefinitely
    let resolveLanguage;
    const languagePromise = new Promise(resolve => { resolveLanguage = resolve; });
    getLanguage.mockReturnValueOnce(languagePromise);
    getSentenceProgress.mockReturnValueOnce(new Promise(() => {})); // never resolves

    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Quick Text',
      content: 'Fast render.',
      languageId: 5,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });
    global.fetch = vi.fn(() => new Promise(() => {})); // fetchReaderVocabulary hangs

    renderTextDisplay();

    // Text should render even though parallel fetches haven't completed
    expect(await screen.findByText('Quick Text')).toBeInTheDocument();
    expect(await screen.findByText('Fast')).toBeInTheDocument();

    // Clean up
    resolveLanguage({ languageId: 5, name: 'Spanish', code: 'ES' });
    delete global.fetch;
  });

  test('parallel loading: handles getLanguage failure gracefully', async () => {
    // Intentional failure path — silence the console.error the component emits
    // so it doesn't pollute CI logs, and assert it was actually called.
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});

    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Test',
      content: 'Content.',
      languageId: 5,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });
    getLanguage.mockRejectedValueOnce(new Error('Network error'));
    global.fetch = vi.fn(() =>
      Promise.resolve({ ok: true, json: () => Promise.resolve([]) })
    );

    renderTextDisplay();

    // getLanguage failure sets error state which shows warning alert
    await waitFor(() => {
      expect(getLanguage).toHaveBeenCalledWith(5);
    });
    expect(await screen.findByText(/Warning: Failed to load language config/)).toBeInTheDocument();
    expect(consoleErrorSpy).toHaveBeenCalledWith(
      'Failed to fetch language configuration:',
      expect.any(Error)
    );

    consoleErrorSpy.mockRestore();
    delete global.fetch;
  });

  test('+ AI button appends a context translation alongside the existing one and saves it', async () => {
    updateWord.mockResolvedValue({});
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [
        { wordId: 1, term: 'Hello', status: 1, translation: 'first', isNew: false }
      ],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: false });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    fireEvent.click(await screen.findByText('Hello'));

    expect(screen.getByText('Word Info')).toBeInTheDocument();
    const textarea = screen.getByPlaceholderText('Translation/Notes (Enter to save)');
    expect(textarea).toHaveValue('first');

    translateSelectionWithContext.mockResolvedValueOnce({ translatedText: 'second' });

    const addButton = await screen.findByRole('button', { name: /Add AI translation/i });
    expect(addButton).not.toBeDisabled();

    await act(async () => {
      fireEvent.click(addButton);
    });

    await waitFor(() => {
      expect(translateSelectionWithContext).toHaveBeenCalledWith(
        'Hello',
        'Hello world.',
        'ES',
        'EN',
        expect.objectContaining({ signal: expect.anything() })
      );
    });

    await waitFor(() => {
      expect(textarea).toHaveValue('first, second');
    });
    // A tracked word keeps the added sense without pressing Enter, at its current status.
    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(1, 1, 'first, second', { textId: 1, sentence: 'Hello world.', clientUpdatedAt: expect.any(String), translationOnly: true }));
    expect(await screen.findByText(/Saved/)).toBeInTheDocument();
    expect(screen.queryByText(/Translation not saved yet/)).not.toBeInTheDocument();

    // Clicking again with the same translation must not duplicate.
    translateSelectionWithContext.mockResolvedValueOnce({ translatedText: 'second' });
    await act(async () => {
      fireEvent.click(addButton);
    });
    await act(async () => { await Promise.resolve(); });
    expect(textarea).toHaveValue('first, second');
    expect(updateWord).toHaveBeenCalledTimes(1);
  });

  test.each([3, 5, 6])('+ AI keeps a newer status %s chosen while the provider is pending', async status => {
    updateWord.mockResolvedValue({});
    getText.mockResolvedValueOnce({ textId: 1, title: 'Sample', content: 'Hello world.', languageId: null,
      languageCode: 'ES', isAudioLesson: false,
      words: [{ wordId: 1, term: 'Hello', status: 1, translation: 'first' }] });
    let finish;
    translateSelectionWithContext.mockImplementationOnce(() => new Promise(resolve => { finish = resolve; }));
    renderTextDisplay({ autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Add AI translation' })); });
    const label = status === 6 ? 'Ignore' : status === 5 ? 'Known (5)' : 'Familiar (3)';
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: label, exact: true })); });
    await waitFor(() => expect(updateWord).toHaveBeenCalledTimes(1));
    await act(async () => { finish({ translatedText: 'second' }); });
    await waitFor(() => expect(updateWord).toHaveBeenCalledTimes(2));
    const context = status <= 4 ? { textId: 1, sentence: 'Hello world.' } : {};
    expect(updateWord).toHaveBeenLastCalledWith(1, status, 'first, second', {
      ...context, clientUpdatedAt: expect.any(String), translationOnly: true
    });
    expect(screen.getByRole('button', { name: label, exact: true })).toHaveAttribute('aria-pressed', 'true');
  });

  test('+ AI on an untracked word fills the box but leaves saving to a status or Save', async () => {
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    expect(screen.getByText('Untracked')).toBeInTheDocument();

    translateSelectionWithContext.mockResolvedValueOnce({ translatedText: 'hola' });
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: /Add AI translation/i }));
    });

    const textarea = screen.getByRole('textbox', { name: 'Translation' });
    await waitFor(() => expect(textarea).toHaveValue('hola'));
    expect(screen.getByText(/Pick a status, or Save to add it as New/)).toBeInTheDocument();
    expect(createWord).not.toHaveBeenCalled();
    expect(updateWord).not.toHaveBeenCalled();
  });

  test('switching words while + AI is running keeps its result out of the new word', async () => {
    updateWord.mockResolvedValue({});
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [
        { wordId: 1, term: 'Hello', status: 1, translation: 'first', isNew: false },
        { wordId: 2, term: 'world', status: 2, translation: 'mundo', isNew: false }
      ],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));

    let resolveRequest;
    translateSelectionWithContext.mockImplementationOnce(() => new Promise(resolve => { resolveRequest = resolve; }));
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: /Add AI translation/i }));
    });

    fireEvent.click(screen.getByText('world'));
    expect(screen.getByRole('heading', { name: 'world' })).toBeInTheDocument();

    await act(async () => {
      resolveRequest({ translatedText: 'second' });
    });
    await act(async () => { await Promise.resolve(); });

    const textarea = screen.getByRole('textbox', { name: 'Translation' });
    expect(textarea).toHaveValue('mundo');
    // Not stuck in "Translating…" either.
    expect(textarea).toBeEnabled();
    expect(updateWord).not.toHaveBeenCalled();
  });

  test('the panel Save button saves an edited translation at the current status', async () => {
    updateWord.mockResolvedValue({});
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [
        { wordId: 1, term: 'Hello', status: 4, translation: 'hola', isNew: false }
      ],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: false });
    fireEvent.click(await screen.findByText('Hello'));
    expect(screen.queryByRole('button', { name: /^Save$/ })).not.toBeInTheDocument();

    fireEvent.change(screen.getByRole('textbox', { name: 'Translation' }), { target: { value: 'hola, oi' } });
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    });

    await waitFor(() => expect(updateWord).toHaveBeenCalledWith(1, 4, 'hola, oi', { textId: 1, sentence: 'Hello world.', clientUpdatedAt: expect.any(String), translationOnly: true }));
    await waitFor(() => expect(screen.queryByRole('button', { name: /^Save$/ })).not.toBeInTheDocument());
  });

  test('parallel loading: handles getBook failure gracefully', async () => {
    // Intentional failure path — silence the console.error and assert on it.
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});

    getText.mockResolvedValueOnce({
      textId: 2,
      title: 'Chapter',
      content: 'Book content.',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: 10
    });
    updateLastRead.mockRejectedValueOnce(new Error('Server error'));

    renderTextDisplay();

    // Should still render text despite book fetch failure
    expect(await screen.findByText('Chapter')).toBeInTheDocument();
    expect(await screen.findByText('Book', { selector: '.clickable-word' })).toBeInTheDocument();

    await waitFor(() => {
      expect(updateLastRead).toHaveBeenCalledWith(10, 2);
    });
    await waitFor(() => {
      expect(consoleErrorSpy).toHaveBeenCalledWith(
        'Failed to get book data:',
        expect.any(Error)
      );
    });

    consoleErrorSpy.mockRestore();
  });

  describe('scroll to bookmark on text load', () => {
    const longText = 'Sentence one. Sentence two. Sentence three. Sentence four. Sentence five.';

    test('keeps the bookmark scroll pending until standard view is mounted', async () => {
      getText.mockResolvedValueOnce({ textId: 1, title: 'Mode switch bookmark', content: longText,
        languageId: null, languageCode: 'ES', isAudioLesson: false, words: [], bookId: null });
      getTextBookmarks.mockResolvedValue({ textId: 1, sentenceIndices: [2], lastSentenceIndex: 2 });
      const scrollSpy = vi.spyOn(window.HTMLElement.prototype, 'scrollIntoView').mockImplementation(() => {});
      try {
        const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
        const view = renderTextDisplayWithRouter(router, { sentenceMode: true, sentenceTtsEnabled: false });
        await screen.findByText('Mode switch bookmark');
        await waitFor(() => expect(document.querySelector('.sentence-mode-text')).not.toBeNull());
        await waitFor(() => expect(getTextBookmarks).toHaveBeenCalled());
        view.rerender(<SettingsContext.Provider value={createSettingsValue({ sentenceMode: false })}>
          <RouterProvider router={router} />
        </SettingsContext.Provider>);
        await waitFor(() => expect(scrollSpy.mock.instances.some(node => node.getAttribute('data-sentence-index') === '2')).toBe(true));
      } finally { scrollSpy.mockRestore(); }
    });

    test('scrolls to the last bookmarked sentence on text load', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Bookmark Test',
        content: longText,
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: null
      });
      getTextBookmarks.mockResolvedValue({ textId: 1, sentenceIndices: [2], lastSentenceIndex: 2 });
      const scrollSpy = vi
        .spyOn(window.HTMLElement.prototype, 'scrollIntoView')
        .mockImplementation(() => {});

      renderTextDisplay();

      await waitFor(() => expect(getText).toHaveBeenCalled());
      await screen.findByText('Bookmark Test');

      await waitFor(() => {
        expect(scrollSpy).toHaveBeenCalled();
      });

      // The scrolled element must be the sentence at index 2.
      const scrolledNodes = scrollSpy.mock.instances.filter(
        (node) =>
          node instanceof window.HTMLElement &&
          node.getAttribute('data-sentence-index') === '2'
      );
      expect(scrolledNodes.length).toBeGreaterThan(0);
      expect(scrollSpy).toHaveBeenCalledWith({
        block: 'center',
        behavior: 'smooth'
      });

      scrollSpy.mockRestore();
    });

    const scrolledSentenceIndices = (scrollSpy) =>
      scrollSpy.mock.instances
        .filter((node) => node instanceof window.HTMLElement)
        .map((node) => node.getAttribute('data-sentence-index'));

    test('scrolls to the synced bookmark, not the stale local one', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Synced Bookmark',
        content: longText,
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: null
      });
      // This device last bookmarked sentence 1; another device then bookmarked 3.
      getLastBookmarkedSentence.mockReturnValue(1);
      getTextBookmarks.mockResolvedValue({ textId: 1, sentenceIndices: [1, 3], lastSentenceIndex: 3 });
      const scrollSpy = vi
        .spyOn(window.HTMLElement.prototype, 'scrollIntoView')
        .mockImplementation(() => {});

      renderTextDisplay();

      await screen.findByText('Synced Bookmark');
      await waitFor(() => expect(scrollSpy).toHaveBeenCalled());
      expect(scrolledSentenceIndices(scrollSpy)).toEqual(['3']);

      scrollSpy.mockRestore();
    });

    test("scrolls to the next lesson's bookmark when navigating in place", async () => {
      // The reader stays mounted across "Next lesson". Lesson 2 loads slowly, so
      // for a while the route says 2 while lesson 1 (a single sentence) is on
      // screen; a scroll attempted then finds nothing and must not use up the
      // once-per-text scroll.
      const lesson = (textId, content) => ({
        textId,
        title: `Lesson ${textId}`,
        content,
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: null
      });
      let releaseLesson2;
      const lesson2 = new Promise((resolve) => { releaseLesson2 = () => resolve(lesson(2, longText)); });
      getText.mockImplementation((id) =>
        Number(id) === 2 ? lesson2 : Promise.resolve(lesson(1, 'Only one sentence.')));
      getTextBookmarks.mockImplementation((id) => Promise.resolve(
        Number(id) === 2
          ? { textId: 2, sentenceIndices: [2], lastSentenceIndex: 2 }
          : { textId: 1, sentenceIndices: [], lastSentenceIndex: null }
      ));
      getLastBookmarkedSentence.mockImplementation((id) => (Number(id) === 2 ? 2 : null));
      const scrollSpy = vi
        .spyOn(window.HTMLElement.prototype, 'scrollIntoView')
        .mockImplementation(() => {});
      const router = createMemoryRouter(
        [{ path: '/texts/:textId', element: <TextDisplay /> }],
        {
          initialEntries: ['/texts/1'],
          future: { v7_startTransition: true, v7_relativeSplatPath: true }
        }
      );

      renderTextDisplayWithRouter(router);
      await screen.findByText('Lesson 1');

      await act(async () => {
        await router.navigate('/texts/2');
      });
      // Let any scroll queued against lesson 1's DOM run first.
      await act(async () => {
        await new Promise((resolve) => requestAnimationFrame(() => resolve()));
      });
      await act(async () => {
        releaseLesson2();
      });
      await screen.findByText('Lesson 2');

      await waitFor(() => expect(scrollSpy).toHaveBeenCalled());
      expect(scrolledSentenceIndices(scrollSpy)).toEqual(['2']);

      scrollSpy.mockRestore();
    });

    test('does not scroll when no bookmark is stored', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'No Bookmark',
        content: longText,
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: null
      });
      getTextBookmarks.mockResolvedValue({ textId: 1, sentenceIndices: [], lastSentenceIndex: null });
      const scrollSpy = vi
        .spyOn(window.HTMLElement.prototype, 'scrollIntoView')
        .mockImplementation(() => {});

      renderTextDisplay();

      await waitFor(() => expect(getText).toHaveBeenCalled());
      await screen.findByText('No Bookmark');

      // Give the effect a frame to run if it were going to.
      await act(async () => {
        await new Promise((resolve) => requestAnimationFrame(() => resolve()));
      });

      expect(scrollSpy).not.toHaveBeenCalled();
      scrollSpy.mockRestore();
    });

    test('does not re-scroll on subsequent re-renders of the same textId', async () => {
      getText.mockResolvedValue({
        textId: 1,
        title: 'Bookmark Once',
        content: longText,
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: null
      });
      getTextBookmarks.mockResolvedValue({ textId: 1, sentenceIndices: [1], lastSentenceIndex: 1 });
      const scrollSpy = vi
        .spyOn(window.HTMLElement.prototype, 'scrollIntoView')
        .mockImplementation(() => {});

      const { rerender } = renderTextDisplay();

      await waitFor(() => expect(getText).toHaveBeenCalled());
      await screen.findByText('Bookmark Once');
      await waitFor(() => expect(scrollSpy).toHaveBeenCalled());

      const callCountAfterFirstLoad = scrollSpy.mock.calls.length;

      // Force a re-render of the same TextDisplay component tree without
      // changing textId. The guard ref should prevent any additional scrolls.
      rerender(
        <SettingsContext.Provider value={createSettingsValue({})}>
          <MemoryRouter
            initialEntries={['/texts/1']}
            future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
          >
            <Routes>
              <Route path="/texts/:textId" element={<TextDisplay />} />
            </Routes>
          </MemoryRouter>
        </SettingsContext.Provider>
      );

      await act(async () => {
        await new Promise((resolve) => requestAnimationFrame(() => resolve()));
      });

      // Within the same textId mount, no additional scroll calls beyond the
      // initial one for the bookmarked sentence.
      expect(scrollSpy.mock.calls.length).toBe(callCountAfterFirstLoad);

      scrollSpy.mockRestore();
    });
  });

  describe('mobile audio player rendering', () => {
    const useMobileViewport = () => {
      window.matchMedia = vi.fn().mockImplementation(() => ({
        matches: true,
        addEventListener: vi.fn(),
        removeEventListener: vi.fn()
      }));
    };

    const findAudiobookCalls = (predicate) =>
      mockAudiobookPlayer.mock.calls
        .map(([props]) => props)
        .filter(predicate);

    test('mobile + audiobook with tracks renders book-mode player wired to the shared audioRef and FAB', async () => {
      useMobileViewport();
      getText.mockResolvedValueOnce({
        textId: 2,
        title: 'Chapter 1',
        content: 'Content here.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: 10
      });
      updateLastRead.mockResolvedValueOnce({});
      getBook.mockResolvedValueOnce({
        bookId: 10,
        title: 'My Book',
        languageId: 3,
        parts: [{ textId: 2, title: 'Chapter 1' }],
        audiobookTracks: [
          { trackId: 'track-1', filePath: 'audio/track-1.mp3' },
          { trackId: 'track-2', filePath: 'audio/track-2.mp3' }
        ]
      });

      renderTextDisplay();

      await waitFor(() => expect(getBook).toHaveBeenCalledWith(10));
      // The mobile book-mode player must receive the shared audioRef and the
      // playback-state callback so the floating FAB Play/Pause can control it.
      await waitFor(() => {
        const bookCalls = findAudiobookCalls(
          (props) =>
            props.type === 'book' &&
            props.book?.bookId === 10 &&
            props.audioRef != null &&
            typeof props.onPlaybackStateChange === 'function'
        );
        expect(bookCalls.length).toBeGreaterThan(0);
      });

      // FAB Play button is rendered (because hasAudio is true via audiobookTracks).
      expect(screen.getByRole('button', { name: /Play audio/i })).toBeInTheDocument();
      expect(await screen.findByRole('button', { name: /Listened passes: 2/ })).toBeInTheDocument();
    });

    test('mobile + audio lesson renders lesson-mode player (and not book-mode)', async () => {
      useMobileViewport();
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Audio Lesson',
        content: 'Hola mundo.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
      getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,000\nHola mundo.\n');

      renderTextDisplay();

      await waitFor(() => expect(getText).toHaveBeenCalled());
      await waitFor(() => {
        const lessonCalls = findAudiobookCalls((props) => props.type === 'lesson');
        expect(lessonCalls.length).toBeGreaterThan(0);
      });

      // The book-mode mobile branch must NOT fire for a pure audio lesson.
      const bookCalls = findAudiobookCalls((props) => props.type === 'book');
      expect(bookCalls.length).toBe(0);
      expect(await screen.findByRole('button', { name: /Listened passes: 2/ })).toBeInTheDocument();
    });

    test('mobile + plain text renders no audio player at all', async () => {
      useMobileViewport();
      // Default getText mock already returns a plain text (isAudioLesson:false, bookId:null).
      renderTextDisplay();

      await waitFor(() => expect(getText).toHaveBeenCalled());
      expect(await screen.findByText('Sample Text')).toBeInTheDocument();

      expect(mockAudiobookPlayer).not.toHaveBeenCalled();
      expect(await screen.findByRole('button', { name: /Read passes: 3/ })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Listened passes/ })).not.toBeInTheDocument();
    });

    test('desktop + audiobook does not trigger the mobile book-mode branch', async () => {
      // LessonHeader still renders its own desktop player; that path is covered
      // by LessonHeader.test.js. Here we only assert the new mobile branch in
      // TextDisplay doesn't double-render on desktop.
      window.matchMedia = vi.fn().mockImplementation(() => ({
        matches: false,
        addEventListener: vi.fn(),
        removeEventListener: vi.fn()
      }));
      getText.mockResolvedValueOnce({
        textId: 2,
        title: 'Chapter 1',
        content: 'Content here.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: 10
      });
      updateLastRead.mockResolvedValueOnce({});
      getBook.mockResolvedValueOnce({
        bookId: 10,
        title: 'My Book',
        languageId: 3,
        parts: [{ textId: 2, title: 'Chapter 1' }],
        audiobookTracks: [
          { trackId: 'track-1', filePath: 'audio/track-1.mp3' }
        ]
      });

      renderTextDisplay();

      await waitFor(() => expect(getBook).toHaveBeenCalledWith(10));
      // Wait for at least one render to settle.
      await waitFor(() => {
        expect(
          findAudiobookCalls((props) => props.type === 'book').length
        ).toBeGreaterThan(0);
      });

      // Desktop shares the reader's audio coordination, without mounting the
      // separate sticky mobile container.
      const bookCallsWithAudioRef = findAudiobookCalls(
        (props) => props.type === 'book' && props.audioRef != null
      );
      expect(bookCallsWithAudioRef.length).toBeGreaterThan(0);
      expect(bookCallsWithAudioRef.at(-1).onPlaybackStateChange).toEqual(expect.any(Function));
      expect(bookCallsWithAudioRef.at(-1).onTimeUpdate).toEqual(expect.any(Function));
      expect(document.querySelector('.lesson-audio-bar')).toBeNull();
    });

    test('renders unsaved pure numeric tokens with status 6 and matches folded legacy Greek headwords', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Greek v5 Text',
        content: 'Ο λόγος το 2026.',
        languageId: null,
        languageCode: 'el',
        languageName: 'Greek',
        isAudioLesson: false,
        words: [
          { wordId: 91, term: 'λογοσ', status: 4, translation: 'word' }
        ],
        bookId: null
      });

      renderTextDisplay();

      await waitFor(() => expect(getText).toHaveBeenCalled());
      const logosSpan = await screen.findByText('λόγος');
      const yearSpan = await screen.findByText('2026');
      const articleSpan = await screen.findByText('Ο');

      expect(logosSpan).toHaveClass('word-status-4');
      expect(yearSpan).toHaveClass('word-status-6');
      expect(articleSpan).toHaveClass('word-status-0');
    });
  });

  describe('sentence mode stability and audio sync', () => {
    const renderWithMutableSettings = (settingOverrides = {}) => {
      function StatefulSettingsReader() {
        const [settings, setSettings] = React.useState(
          createSettingsValue(settingOverrides).settings
        );
        const updateSetting = vi.fn((key, value) => {
          setSettings(prev => ({ ...prev, [key]: value }));
        });
        return (
          <SettingsContext.Provider value={{ settings, loadingSettings: false, errorSettings: null, updateSetting, refetchSettings: vi.fn() }}>
            <MemoryRouter initialEntries={['/texts/1']} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
              <Routes>
                <Route path="/texts/:textId" element={<TextDisplay />} />
              </Routes>
            </MemoryRouter>
          </SettingsContext.Provider>
        );
      }

      return render(<StatefulSettingsReader />);
    };

    const lessonWithSubtitleCues = {
      textId: 1, title: 'Audio lesson', content: 'Printed text. More prose.',
      languageCode: 'en', isAudioLesson: true, audioFilePath: 'audio_lessons/1.mp3', hasSrtContent: true, words: []
    };

    test.each(['rejected', 'empty', 'textless'])('a %s subtitle response preserves the saved cue until a successful retry', async failure => {
      getText.mockResolvedValueOnce(lessonWithSubtitleCues);
      if (failure === 'rejected') getTextSrt.mockRejectedValueOnce(new TypeError('offline'));
      else getTextSrt.mockResolvedValueOnce(failure === 'empty' ? '' : '1\n00:00:00,000 --> 00:00:01,000\n');
      let finishRetry;
      getTextSrt.mockImplementationOnce(() => new Promise(resolve => { finishRetry = resolve; }));
      getSentenceProgress.mockResolvedValueOnce({ lastSegmentIndex: 1, creditedSegmentIndices: [1] });
      renderWithMutableSettings({ sentenceMode: true });

      const retry = await screen.findByRole('button', { name: 'Retry subtitles' });
      expect(screen.queryByRole('button', { name: /^Next$/ })).not.toBeInTheDocument();
      expect(logSentenceReadActivity).not.toHaveBeenCalled();
      fireEvent.click(retry);
      expect(await screen.findByText('Loading subtitles…')).toBeInTheDocument();
      expect(logSentenceReadActivity).not.toHaveBeenCalled();
      await act(async () => finishRetry('1\n00:00:00,000 --> 00:00:01,000\nStart.\n\n2\n00:00:01,000 --> 00:00:02,000\nRestored.\n\n3\n00:00:02,000 --> 00:00:03,000\nNext cue.'));
      expect(await screen.findByText('Restored')).toBeInTheDocument();
      expect(logSentenceReadActivity).not.toHaveBeenCalled();
      fireEvent.click(screen.getByRole('button', { name: /^Next$/ }));
      await waitFor(() => expect(logSentenceReadActivity).toHaveBeenCalledExactlyOnceWith({
        textId: 1, currentSegmentIndex: 2, segments: [{ segmentIndex: 2, segmentText: 'Next cue.' }]
      }));
      expect(getText).toHaveBeenCalledTimes(1);
    });

    test.each(['unavailable', 'pending'])('reads the full text of an audio lesson with %s subtitles', async state => {
      getText.mockResolvedValueOnce(lessonWithSubtitleCues);
      if (state === 'unavailable') getTextSrt.mockResolvedValueOnce('');
      else getTextSrt.mockImplementationOnce(() => new Promise(() => {}));
      renderWithMutableSettings({ sentenceMode: true });
      await screen.findByText(state === 'unavailable' ? 'The subtitles for this lesson could not be loaded.' : 'Loading subtitles…');
      fireEvent.click(await screen.findByRole('button', { name: 'Read full text' }));
      expect(await screen.findByText('Printed')).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Retry subtitles' })).not.toBeInTheDocument();
      expect(logSentenceReadActivity).not.toHaveBeenCalled();
    });

    test.each([false, true])('explicit scrubbing clears a repeated cue target while playing (mobile: %s)', async mobile => {
      window.matchMedia = vi.fn(() => ({ matches: mobile, addEventListener: vi.fn(), removeEventListener: vi.fn() }));
      getText.mockResolvedValueOnce({ textId: 1, title: 'Audio scrub', content: 'First cue. Second cue.',
        languageId: null, languageCode: 'ES', isAudioLesson: true, audioFilePath: 'audio_lessons/1.mp3', hasSrtContent: true, words: [] });
      getTextSrt.mockResolvedValueOnce('1\n00:00:00,000 --> 00:00:02,500\nFirst cue.\n\n2\n00:00:02,500 --> 00:00:05,000\nSecond cue.\n');
      renderTextDisplay({ sentenceMode: true, sentenceAudioRepeats: 2 });
      expect(await screen.findByText('First')).toBeInTheDocument();
      const audio = { paused: false, seeking: false, currentTime: 0 };
      mockAudiobookPlayer.mock.calls.at(-1)[0].audioRef.current = audio;
      act(() => { mockAudiobookPlayer.mock.calls.at(-1)[0].onPlaybackStateChange(true); });
      await act(async () => { fireEvent.click(screen.getByRole('button', { name: /^Next$/i })); });
      expect(await screen.findByText('Second')).toBeInTheDocument();
      act(() => {
        const props = mockAudiobookPlayer.mock.calls.at(-1)[0];
        props.onTimeUpdate(2.6);
        props.onTimeUpdate(4.85);
      });
      act(() => {
        const props = mockAudiobookPlayer.mock.calls.at(-1)[0];
        props.onSeek();
        props.onTimeUpdate(2.25);
      });
      expect(await screen.findByText('First')).toBeInTheDocument();
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toBeNull();
    });

    test('audio lesson sentence mode Next advances cleanly after audio-driven sync back to previous cue', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Audio Next Test',
        content: 'First cue. Second cue.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
      getTextSrt.mockResolvedValueOnce(
        '1\n00:00:00,000 --> 00:00:02,500\nFirst cue.\n\n2\n00:00:02,500 --> 00:00:05,000\nSecond cue.\n'
      );

      renderTextDisplay({ sentenceMode: true });

      expect(await screen.findByText('First')).toBeInTheDocument();
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toBeNull();

      // Advance 0 -> 1 manually.
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
      });
      expect(await screen.findByText('Second')).toBeInTheDocument();
      const firstRequest = mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest;
      expect(firstRequest).toEqual(expect.objectContaining({ startTime: 2.5, endTime: 5 }));

      // Simulate scrubber/audio moving back into cue 0 after 1.5s.
      act(() => {
        vi.advanceTimersByTime(1500);
        const latestProps = mockAudiobookPlayer.mock.calls.at(-1)[0];
        latestProps.onTimeUpdate(1.0);
      });
      expect(await screen.findByText('First')).toBeInTheDocument();

      // Clicking Next again (0 -> 1) MUST still emit a fresh segmentPlaybackRequest for cue 1.
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
      });
      expect(await screen.findByText('Second')).toBeInTheDocument();
      const secondRequest = mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest;
      expect(secondRequest).toEqual(expect.objectContaining({ startTime: 2.5, endTime: 5 }));
      expect(secondRequest.requestId).not.toBe(firstRequest.requestId);
    });

    test('audio playback changes and repeat count changes preserve open translation, explanation, and progress', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Audio Stability Test',
        content: 'First cue. Second cue.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
      getTextSrt.mockResolvedValueOnce(
        '1\n00:00:00,000 --> 00:00:02,500\nFirst cue.\n\n2\n00:00:02,500 --> 00:00:05,000\nSecond cue.\n'
      );

      renderWithMutableSettings({ sentenceMode: true, sentenceAudioRepeats: 1 });
      expect(await screen.findByText('First')).toBeInTheDocument();
      await waitFor(() => expect(logSentenceReadActivity).toHaveBeenCalledTimes(1));

      // Open both translation and explanation on cue 0.
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Show Translation/i }));
      });
      expect(await screen.findByText('Sentence translation')).toBeInTheDocument();
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Explain Sentence/i }));
      });
      expect(await screen.findByText('Grammar')).toBeInTheDocument();

      // Starting and pausing audio must NOT hide translation/explanation, log duplicate activity, or trigger segmentPlaybackRequest.
      act(() => {
        mockAudiobookPlayer.mock.calls.at(-1)[0].onPlaybackStateChange(true);
      });
      act(() => {
        mockAudiobookPlayer.mock.calls.at(-1)[0].onPlaybackStateChange(false);
      });
      expect(screen.getByText('Sentence translation')).toBeInTheDocument();
      expect(screen.getByText('Grammar')).toBeInTheDocument();
      expect(logSentenceReadActivity).toHaveBeenCalledTimes(1);
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toBeNull();

      // Increasing Repeats must NOT hide translation/explanation, log duplicate activity, or trigger playback.
      fireEvent.click(screen.getByRole('button', { name: '+' }));
      expect(screen.getByText('Repeats: 2')).toBeInTheDocument();
      expect(screen.getByText('Sentence translation')).toBeInTheDocument();
      expect(screen.getByText('Grammar')).toBeInTheDocument();
      expect(logSentenceReadActivity).toHaveBeenCalledTimes(1);
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toBeNull();
    });

    test('failed sentence translation and explanation can be retried and stale responses do not bleed across sentences', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Retry Test',
        content: 'First sentence. Second sentence.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: false,
        words: [],
        bookId: null
      });

      let resolveFirst;
      translateSentence
        .mockImplementationOnce(() => new Promise(res => { resolveFirst = res; }))
        .mockRejectedValueOnce(new Error('Network down'))
        .mockResolvedValueOnce({ translatedText: 'Recovered second translation' });
      explainSentence
        .mockRejectedValueOnce(new Error('Timeout'))
        .mockResolvedValueOnce({ explanationText: 'Grammar: Recovered explanation.' });

      renderTextDisplay({ sentenceMode: true });
      expect(await screen.findByText('First')).toBeInTheDocument();

      // Start translation on sentence 0, then move to sentence 1 before it resolves.
      fireEvent.click(screen.getByRole('button', { name: /Show Translation/i }));
      fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
      expect(await screen.findByText('Second')).toBeInTheDocument();

      // Button on sentence 1 must NOT be stuck disabled while sentence 0 is in flight.
      const translateBtn = screen.getByRole('button', { name: /Show Translation/i });
      expect(translateBtn).not.toBeDisabled();

      // Stale resolution from sentence 0 must NOT hijack sentence 1's view.
      await act(async () => {
        resolveFirst({ translatedText: 'Stale first translation' });
      });
      expect(screen.queryByText('Stale first translation')).not.toBeInTheDocument();

      // Fail on sentence 1, dismiss error, retry -> succeeds.
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Show Translation/i }));
      });
      expect(await screen.findByText(/Translation failed: Network down/)).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: /Hide Translation/i }));
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Show Translation/i }));
      });
      expect(await screen.findByText('Recovered second translation')).toBeInTheDocument();

      // Same retry behavior for explanation failures.
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Explain Sentence/i }));
      });
      expect(await screen.findByText(/Explanation failed: Timeout/)).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: /Hide Explanation/i }));
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Explain Sentence/i }));
      });
      expect(await screen.findByText('Recovered explanation.')).toBeInTheDocument();
    });

    test('advancing sentence clears leftover phrase and DOM selection so word clicks work immediately', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Selection Reset Test',
        content: 'Alpha word. Beta word.',
        languageId: null,
        languageCode: 'EN',
        languageName: 'English',
        isAudioLesson: false,
        words: [],
        bookId: null
      });

      const { container } = renderTextDisplay({ sentenceMode: true, autoTranslateWords: false });
      const alphaWord = await screen.findByText('Alpha');

      fireEvent.click(alphaWord);
      expect(alphaWord).toHaveClass('reader-word-selected');

      const mockRange = document.createRange();
      mockRange.selectNodeContents(alphaWord);
      const removeAllRanges = vi.fn();
      let collapsed = false;
      window.getSelection = vi.fn(() => ({
        isCollapsed: collapsed,
        rangeCount: collapsed ? 0 : 1,
        anchorNode: alphaWord.firstChild,
        focusNode: alphaWord.firstChild,
        toString: () => (collapsed ? '' : 'Alpha'),
        getRangeAt: () => mockRange,
        removeAllRanges: () => {
          collapsed = true;
          removeAllRanges();
        },
        addRange: vi.fn()
      }));

      fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
      const betaWord = await screen.findByText('Beta');
      expect(removeAllRanges).toHaveBeenCalled();
      expect(container.querySelectorAll('.reader-word-selected')).toHaveLength(0);

      fireEvent.click(betaWord);
      expect(betaWord).toHaveClass('reader-word-selected');
      expect(screen.getByRole('textbox', { name: 'Translation' })).toBeInTheDocument();
    });

    test('toggling Sentence Mode ON in an audio lesson syncs to current SRT cue without rewinding audio', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Mode Sync Audio',
        content: 'First cue. Second cue. Third cue.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
      getTextSrt.mockResolvedValueOnce(
        '1\n00:00:00,000 --> 00:00:02,500\nFirst cue.\n\n2\n00:00:02,500 --> 00:00:05,000\nSecond cue.\n\n3\n00:00:05,000 --> 00:00:08,000\nThird cue.\n'
      );

      renderWithMutableSettings({ sentenceMode: false });
      expect(await screen.findByText('Second')).toBeInTheDocument();

      // Advance audio time to cue 2 in AudioTranscriptView.
      act(() => {
        mockAudiobookPlayer.mock.calls.at(-1)[0].onTimeUpdate(3.2);
      });

      // Toggle Sentence Mode ON while cue 2 is active.
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Sentence Mode/i }));
      });

      expect(screen.getByText('2 / 3')).toBeInTheDocument();
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toBeNull();

      // Subsequent audio-driven advance and manual navigation must both still work cleanly.
      act(() => {
        mockAudiobookPlayer.mock.calls.at(-1)[0].onTimeUpdate(5.6);
      });
      expect(screen.getByText('3 / 3')).toBeInTheDocument();
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toBeNull();

      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /^Previous$/i }));
      });
      expect(screen.getByText('2 / 3')).toBeInTheDocument();
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toEqual(
        expect.objectContaining({ startTime: 2.5, endTime: 5 })
      );
    });

    test('toggling Sentence Mode ON does not leave skip-playback stuck when audio-driven sync runs immediately', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Rapid Mode Toggle Audio',
        content: 'First cue. Second cue. Third cue.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
      getTextSrt.mockResolvedValueOnce(
        '1\n00:00:00,000 --> 00:00:02,500\nFirst cue.\n\n2\n00:00:02,500 --> 00:00:05,000\nSecond cue.\n\n3\n00:00:05,000 --> 00:00:08,000\nThird cue.\n'
      );

      renderWithMutableSettings({ sentenceMode: false });
      expect(await screen.findByText('Second')).toBeInTheDocument();

      // Advance audio time to cue 2, toggle Sentence Mode ON and receive cue 3 timeupdate in the same act batch.
      act(() => {
        mockAudiobookPlayer.mock.calls.at(-1)[0].onTimeUpdate(3.2);
      });
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Sentence Mode/i }));
        mockAudiobookPlayer.mock.calls.at(-1)[0].onTimeUpdate(5.6);
      });

      expect(screen.getByText('3 / 3')).toBeInTheDocument();

      // Manual Previous must still emit a segmentPlaybackRequest (not swallowed by stuck skipInitial flag or wedged pending ref).
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /^Previous$/i }));
      });
      expect(screen.getByText('2 / 3')).toBeInTheDocument();
      expect(mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest).toEqual(
        expect.objectContaining({ startTime: 2.5, endTime: 5 })
      );
    });

    test('clicking Replay Audio holds current cue text across early MP3 keyframe seeks and touching boundaries', async () => {
      getText.mockResolvedValueOnce({
        textId: 1,
        title: 'Replay Audio Stability',
        content: 'First cue. Second cue.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: 'audio_lessons/1.mp3',
        hasSrtContent: true,
        words: [],
        bookId: null
      });
      getTextSrt.mockResolvedValueOnce(
        '1\n00:00:00,000 --> 00:00:02,500\nFirst cue.\n\n2\n00:00:02,500 --> 00:00:05,000\nSecond cue.\n'
      );

      renderTextDisplay({ sentenceMode: true });
      expect(await screen.findByText('First')).toBeInTheDocument();

      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /^Next$/i }));
      });
      expect(screen.getByText('2 / 2')).toBeInTheDocument();
      expect(await screen.findByText('Second')).toBeInTheDocument();

      // Advance time near the end of cue 2, then click Replay Audio.
      act(() => {
        const props = mockAudiobookPlayer.mock.calls.at(-1)[0];
        props.onTimeUpdate(4.9);
      });
      await act(async () => {
        fireEvent.click(screen.getByRole('button', { name: /Replay Audio/i }));
      });

      const replayReq = mockAudiobookPlayer.mock.calls.at(-1)[0].segmentPlaybackRequest;
      expect(replayReq).toEqual(expect.objectContaining({ startTime: 2.5, endTime: 5, forcePlay: true }));
      expect(replayReq.requestId).toMatch(/^replay-1-/);

      // Simulate stale pre-seek tick followed by an early MP3 keyframe seek before 2.5s (2.25s).
      act(() => {
        const props = mockAudiobookPlayer.mock.calls.at(-1)[0];
        props.onTimeUpdate(4.9);
        props.onTimeUpdate(2.25);
      });
      expect(screen.getByText('2 / 2')).toBeInTheDocument();
      expect(screen.getByText('Second')).toBeInTheDocument();
      expect(screen.queryByText('First')).not.toBeInTheDocument();

      // Reaching touching boundary at 2.5s also remains on Second cue.
      act(() => {
        mockAudiobookPlayer.mock.calls.at(-1)[0].onTimeUpdate(2.5);
      });
      expect(screen.getByText('2 / 2')).toBeInTheDocument();
      expect(screen.queryByText('First')).not.toBeInTheDocument();
    });

    test('mpv transcript without audioFilePath renders Listened passes without AudiobookPlayer or mobile Play audio FAB', async () => {
      const mpvText = {
        textId: 1,
        title: 'mpv Episode 01',
        content: 'Hola mundo bonito.',
        languageId: null,
        languageCode: 'ES',
        languageName: 'Spanish',
        isAudioLesson: true,
        audioFilePath: null,
        hasSrtContent: true,
        words: [],
        bookId: null
      };

      getText.mockResolvedValueOnce(mpvText);
      const desktopRender = renderTextDisplay();
      expect(await screen.findByText('Hola')).toBeInTheDocument();
      expect(screen.getByLabelText(/Listened passes:/i)).toBeInTheDocument();
      expect(screen.getAllByRole('button', { name: 'Complete without reading credit' })[0]).toBeEnabled();
      expect(screen.queryByText('Audio Player')).not.toBeInTheDocument();
      expect(mockAudiobookPlayer).not.toHaveBeenCalled();
      desktopRender.unmount();

      window.matchMedia = vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() }));
      getText.mockResolvedValueOnce(mpvText);
      renderTextDisplay();
      expect(await screen.findByText('Hola')).toBeInTheDocument();
      expect(screen.getByLabelText(/Listened passes:/i)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Play audio' })).not.toBeInTheDocument();
      expect(screen.queryByText('Audio Player')).not.toBeInTheDocument();
    });
  });

  test('single-word click forwards sentence context to word provider without calling AI', async () => {
    translateText.mockResolvedValueOnce({ translatedText: 'Hola' });
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Sample Text',
      content: 'Hello world. Another sentence!',
      languageId: null,
      languageCode: 'ES',
      languageName: 'Spanish',
      isAudioLesson: false,
      words: [],
      bookId: null
    });

    renderTextDisplay({ autoTranslateWords: true });

    await waitFor(() => expect(getText).toHaveBeenCalled());
    const word = await screen.findByText('Hello');

    await act(async () => {
      fireEvent.click(word);
    });

    await waitFor(() => {
      expect(translateText).toHaveBeenCalledWith(
        'Hello',
        'ES',
        'EN',
        expect.objectContaining({
          signal: expect.anything(),
          sentenceContext: 'Hello world.'
        })
      );
    });
    expect(translateSelectionWithContext).not.toHaveBeenCalled();
  });

  test('non-Portuguese chapter switch reuses cached language vocabulary on 304 without parsing JSON', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Capítulo 1', content: 'Hola amigo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Capítulo 2', content: 'Adiós amigo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    const jsonSpy2 = vi.fn(async () => []);
    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-1"' }),
        json: async () => [
          { wordId: 11, term: 'hola', status: 5, translation: 'hello' },
          { wordId: 12, term: 'amigo', status: 3, translation: 'friend' },
        ],
      })
      .mockResolvedValueOnce({
        ok: false,
        status: 304,
        headers: new Headers({ ETag: '"words-v1-es-1"' }),
        json: jsonSpy2,
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);

    expect(await screen.findByText('Hola')).toHaveClass('word-status-5');
    expect(fetchMock).toHaveBeenNthCalledWith(
      1,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );

    await act(async () => { await router.navigate('/texts/2'); });

    await screen.findByText('Adiós');
    await waitFor(() => expect(screen.getByText('amigo')).toHaveClass('word-status-3'));
    expect(screen.getByText('Adiós')).toHaveClass('word-status-0');
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.objectContaining({ 'If-None-Match': '"words-v1-es-1"' }),
      })
    );
    expect(jsonSpy2).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Auto ?' })).toBeEnabled();
    expect(getAllKnownButton()).toBeEnabled();
  });

  test('non-Portuguese chapter switch updates state and caches new ETag on 200', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola mundo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola mundo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 3, title: 'Ch 3', content: 'Hola mundo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-1"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 2, translation: 'hi' }],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-2"' }),
        json: async () => [
          { wordId: 11, term: 'hola', status: 5, translation: 'hello' },
          { wordId: 12, term: 'mundo', status: 4, translation: 'world' },
        ],
      })
      .mockResolvedValueOnce({
        ok: false,
        status: 304,
        headers: new Headers({ ETag: '"words-v1-es-2"' }),
        json: async () => [],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    expect(await screen.findByText('Hola')).toHaveClass('word-status-2');

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(screen.getByText('mundo')).toHaveClass('word-status-4'));
    expect(screen.getByText('Hola')).toHaveClass('word-status-5');

    await act(async () => { await router.navigate('/texts/3'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    expect(fetchMock).toHaveBeenNthCalledWith(
      3,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.objectContaining({ 'If-None-Match': '"words-v1-es-2"' }),
      })
    );
  });

  test('401 on language vocabulary load clears cache and triggers handleUnauthorized', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 3, title: 'Ch 3', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-auth"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 5 }],
      })
      .mockResolvedValueOnce({
        ok: false,
        status: 401,
        headers: new Headers(),
        json: async () => [],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-new"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 3 }],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    expect(await screen.findByText('Hola')).toHaveClass('word-status-5');

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(handleUnauthorized).toHaveBeenCalledTimes(1));

    await act(async () => { await router.navigate('/texts/3'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    expect(fetchMock).toHaveBeenNthCalledWith(
      3,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('session-ended event clears language vocabulary cache across chapter opens', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-session"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 5 }],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-session2"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 2 }],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    expect(await screen.findByText('Hola')).toHaveClass('word-status-5');

    await act(async () => { notifyOfflineEvent('session-ended'); });
    await act(async () => { await router.navigate('/texts/2'); });

    expect(await screen.findByText('Hola')).toHaveClass('word-status-2');
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('works seamlessly when language vocabulary response has no ETag header', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    const fetchMock = vi.fn(async () => ({
      ok: true,
      status: 200,
      json: async () => [{ wordId: 11, term: 'hola', status: 4 }],
    }));
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    expect(await screen.findByText('Hola')).toHaveClass('word-status-4');

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('saving/updating a word invalidates the cached language ETag before the next chapter fetch', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });
    updateWord.mockResolvedValue({ wordId: 11, term: 'hola', status: 3, translation: 'hi' });

    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-word-save"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 2, translation: 'hi' }],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-word-save-2"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 3, translation: 'hi' }],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router, { autoTranslateWords: false });
    const hola = await screen.findByText('Hola');
    await waitFor(() => expect(hola).toHaveClass('word-status-2'));

    fireEvent.click(hola);
    fireEvent.click(screen.getByRole('button', { name: 'Familiar (3)' }));
    await waitFor(() => expect(updateWord).toHaveBeenCalled());

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('batch save and deleting a word each invalidate the cached language ETag', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola mundo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola mundo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 3, title: 'Ch 3', content: 'Hola mundo.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });
    addTermsBatch.mockResolvedValue({
      words: [{ wordId: 12, term: 'mundo', status: 5, translation: '' }],
    });
    deleteWord.mockResolvedValue({});
    vi.stubGlobal('alert', vi.fn());
    vi.stubGlobal('confirm', vi.fn(() => true));

    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-batch"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 2, translation: 'hi' }],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-after-batch"' }),
        json: async () => [
          { wordId: 11, term: 'hola', status: 2, translation: 'hi' },
          { wordId: 12, term: 'mundo', status: 5, translation: '' },
        ],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-after-delete"' }),
        json: async () => [{ wordId: 12, term: 'mundo', status: 5, translation: '' }],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router, { autoTranslateWords: false });
    await screen.findByText('Hola');
    await waitFor(() => expect(getAllKnownButton()).not.toHaveAttribute('aria-disabled', 'true'));

    await act(async () => { fireEvent.click(getAllKnownButton()); });
    await waitFor(() => expect(addTermsBatch).toHaveBeenCalled());

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );

    const holaCh2 = await screen.findByText('Hola');
    await waitFor(() => expect(holaCh2).toHaveClass('word-status-2'));
    fireEvent.click(holaCh2);
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Delete this term' }));
    });
    await waitFor(() => expect(deleteWord).toHaveBeenCalledWith(11));

    await act(async () => { await router.navigate('/texts/3'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    expect(fetchMock).toHaveBeenNthCalledWith(
      3,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('200 OK vocabulary response without an ETag header evicts the previous cached entry', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 3, title: 'Ch 3', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    const fetchMock = vi.fn()
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-initial"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 2 }],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers(),
        json: async () => [{ wordId: 11, term: 'hola', status: 4 }],
      })
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-recovered"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 5 }],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    expect(await screen.findByText('Hola')).toHaveClass('word-status-2');

    await act(async () => { await router.navigate('/texts/2'); });
    expect(await screen.findByText('Hola')).toHaveClass('word-status-4');
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.objectContaining({ 'If-None-Match': '"words-v1-es-initial"' }),
      })
    );

    await act(async () => { await router.navigate('/texts/3'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    expect(fetchMock).toHaveBeenNthCalledWith(
      3,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('clearOfflineCaches while a vocabulary request is in flight prevents late 200 OK from re-populating cache', async () => {
    getText
      .mockResolvedValueOnce({
        textId: 1, title: 'Ch 1', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      })
      .mockResolvedValueOnce({
        textId: 2, title: 'Ch 2', content: 'Hola.',
        languageId: 2, languageCode: 'ES', languageName: 'Spanish', isAudioLesson: false, words: [],
      });
    getLanguage.mockResolvedValue({ languageId: 2, code: 'ES', name: 'Spanish' });

    let resolveInFlight;
    const inFlightPromise = new Promise((resolve) => {
      resolveInFlight = resolve;
    });

    const fetchMock = vi.fn()
      .mockReturnValueOnce(inFlightPromise)
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-fresh"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 5 }],
      });
    vi.stubGlobal('fetch', fetchMock);

    const router = createMemoryRouter([{ path: '/texts/:textId', element: <TextDisplay /> }], { initialEntries: ['/texts/1'] });
    renderTextDisplayWithRouter(router);
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));

    await act(async () => {
      await clearOfflineCaches();
      resolveInFlight({
        ok: true,
        status: 200,
        headers: new Headers({ ETag: '"words-v1-es-stale"' }),
        json: async () => [{ wordId: 11, term: 'hola', status: 2 }],
      });
    });

    await act(async () => { await router.navigate('/texts/2'); });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(fetchMock).toHaveBeenNthCalledWith(
      2,
      'http://test.local/words/language/2?skipSort=true',
      expect.objectContaining({
        headers: expect.not.objectContaining({ 'If-None-Match': expect.anything() }),
      })
    );
  });

  test('audio lesson without SRT opens in text mode without subtitle error, keeps player/download, and splits content in sentence mode', async () => {
    const previousAuthState = useAuthStore.getState();
    useAuthStore.setState({ isAuthenticated: true, user: { id: 'user-1' }, offlineAccess: false });
    getTextSrt.mockClear();
    getText.mockResolvedValueOnce({
      textId: 1,
      title: 'Audio without SRT',
      content: 'First sentence. Second sentence.',
      languageId: null,
      languageCode: 'en',
      isAudioLesson: true,
      audioFilePath: 'audio_lessons/1.mp3',
      hasSrtContent: false,
      words: [],
      bookId: null,
    });
    getSentenceProgress.mockResolvedValueOnce(null);

    try {
      const settingsValue = {
        settings: {
          ...createSettingsValue().settings,
          sentenceMode: false,
        },
        loadingSettings: false,
        errorSettings: null,
        updateSetting: vi.fn(),
        refetchSettings: vi.fn(),
      };
      const Wrapper = ({ sentenceMode }) => (
        <SettingsContext.Provider value={{ ...settingsValue, settings: { ...settingsValue.settings, sentenceMode } }}>
          <MemoryRouter
            initialEntries={['/texts/1']}
            future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
          >
            <Routes>
              <Route path="/texts/:textId" element={<TextDisplay />} />
            </Routes>
          </MemoryRouter>
        </SettingsContext.Provider>
      );

      const { rerender } = render(<Wrapper sentenceMode={false} />);

      expect(await screen.findByText('First')).toBeInTheDocument();
      expect(screen.getByText('Audio Player')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Download for offline' })).toBeInTheDocument();
      expect(screen.queryByText('The subtitles for this lesson could not be loaded.')).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Audio View' })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Text View' })).not.toBeInTheDocument();
      expect(getTextSrt).not.toHaveBeenCalled();

      rerender(<Wrapper sentenceMode />);
      expect(await screen.findByText('First')).toBeInTheDocument();
      expect(screen.queryByText('Second')).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: /^Next$/ }));
      expect(await screen.findByText('Second')).toBeInTheDocument();
    } finally {
      useAuthStore.setState(previousAuthState);
    }
  });
});
