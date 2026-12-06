import { describe, test, expect, vi, beforeEach } from 'vitest';
import { useRef } from 'react';
import { act, renderHook, waitFor } from '@testing-library/react';

vi.mock('../utils/api', () => ({
  getText: vi.fn(),
  getTextSrt: vi.fn(),
  getWordLinkingStatus: vi.fn(),
  getLanguage: vi.fn(),
  getBook: vi.fn(),
  updateLastRead: vi.fn(),
  getSentenceProgress: vi.fn()
}));

import { getText, getTextSrt, getWordLinkingStatus, getLanguage, getSentenceProgress, getBook, updateLastRead } from '../utils/api';
import { useReaderState } from '../hooks/useReaderState';

const renderReaderStateHook = (overrides = {}) => {
  const onSentenceProgressApplied = vi.fn();
  let fetchReaderVocabulary = vi.fn().mockResolvedValue(null);
  return {
    onSentenceProgressApplied,
    fetchReaderVocabulary,
    ...renderHook(
      (props) => {
        const autoTranslateTriggeredRef = useRef(false);
        const autoTranslateTextIdRef = useRef(null);
        const fetchReaderVocabularyRef = useRef(fetchReaderVocabulary);
        return useReaderState({
          fetchReaderVocabularyRef,
          autoTranslateTriggeredRef,
          autoTranslateTextIdRef,
          ...props
        });
      },
      {
        initialProps: {
          textId: undefined,
          onSentenceProgressApplied,
          ...overrides
        }
      }
    )
  };
};

describe('useReaderState', () => {
  beforeEach(() => {
    getText.mockReset();
    getLanguage.mockReset();
    getSentenceProgress.mockReset();
  });

  test('no fetch when textId is undefined', async () => {
    renderReaderStateHook();
    await Promise.resolve();
    expect(getText).not.toHaveBeenCalled();
  });

  test('loads text data when textId is provided', async () => {
    getText.mockResolvedValue({
      textId: 7,
      languageId: 5,
      languageCode: 'es',
      content: 'hola',
      words: [{ wordId: 1, term: 'hola' }],
      isAudioLesson: false
    });
    getLanguage.mockResolvedValue({ languageId: 5, name: 'Spanish' });
    getSentenceProgress.mockResolvedValue({ lastSegmentIndex: 2, creditedSegmentIndices: [0, 1] });

    const { result, onSentenceProgressApplied } = renderReaderStateHook({ textId: '7' });

    await waitFor(() => {
      expect(result.current.text?.textId).toBe(7);
    });
    expect(result.current.words).toEqual([{ wordId: 1, term: 'hola' }]);
    expect(result.current.languageConfig).toEqual({ languageId: 5, name: 'Spanish' });
    expect(onSentenceProgressApplied).toHaveBeenCalledWith(2, [0, 1], true);
  });

  test('falls back to showing the first sentence without saving its cursor on rejection', async () => {
    getText.mockResolvedValue({
      textId: 8,
      languageId: 5,
      content: 'hola',
      isAudioLesson: false
    });
    getLanguage.mockResolvedValue(null);
    getSentenceProgress.mockRejectedValue(new Error('no progress'));

    const { result, onSentenceProgressApplied } = renderReaderStateHook({ textId: '8' });

    await waitFor(() => {
      expect(result.current.sentenceProgressLoaded).toBe(true);
    });
    expect(onSentenceProgressApplied).toHaveBeenCalledWith(0, [], true);
  });

  test('sets error when getText fails', async () => {
    getText.mockRejectedValue(new Error('boom'));

    const { result } = renderReaderStateHook({ textId: '9' });

    await waitFor(() => {
      expect(result.current.error).toBe('boom');
    });
    expect(result.current.loading).toBe(false);
  });

  test.each([403, 404])('does not start logging after a definitive %i for a cached lesson', async status => {
    getText.mockResolvedValue({ textId: 9, content: 'hola' });
    getSentenceProgress.mockRejectedValue(Object.assign(new Error('Unavailable'), { status }));
    const { result, onSentenceProgressApplied } = renderReaderStateHook({ textId: '9' });
    await waitFor(() => expect(result.current.error).toBe('This text is no longer available.'));
    expect(onSentenceProgressApplied).not.toHaveBeenCalled();
  });

  test('configures audio mode for an audio lesson with SRT', async () => {
    getText.mockResolvedValue({
      textId: 10,
      languageId: 5,
      content: 'hola',
      isAudioLesson: true,
      audioFilePath: 'media/foo.mp3',
      hasSrtContent: true
    });
    getLanguage.mockResolvedValue(null);
    getSentenceProgress.mockResolvedValue(null);

    const { result } = renderReaderStateHook({ textId: '10' });

    await waitFor(() => {
      expect(result.current.isAudioLesson).toBe(true);
    });
    expect(result.current.audioSrc).toBe('/media/foo.mp3');
    expect(result.current.displayMode).toBe('audio');
  });

  test('opens an audio lesson without SRT in text mode without flagging subtitles unavailable', async () => {
    getTextSrt.mockClear();
    getText.mockResolvedValue({
      textId: 11,
      languageId: 5,
      content: 'Primera frase. Segunda frase.',
      isAudioLesson: true,
      audioFilePath: 'media/no-srt.mp3',
      hasSrtContent: false
    });
    getLanguage.mockResolvedValue(null);
    getSentenceProgress.mockResolvedValue(null);

    const { result } = renderReaderStateHook({ textId: '11' });

    await waitFor(() => {
      expect(result.current.sentenceProgressLoaded).toBe(true);
    });
    expect(result.current.isAudioLesson).toBe(true);
    expect(result.current.audioSrc).toBe('/media/no-srt.mp3');
    expect(result.current.displayMode).toBe('text');
    expect(result.current.subtitlesUnavailable).toBe(false);
    expect(result.current.srtLines).toEqual([]);
    expect(getTextSrt).not.toHaveBeenCalled();
  });

  test('after word linking, adds the words the linker created to the language list without replacing it', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const lesson = {
        textId: 30, languageId: 5, content: 'hola mundo', isAudioLesson: true,
        audioFilePath: 'media/foo.mp3', hasSrtContent: true, wordLinkingStatus: 'processing',
        words: [{ wordId: 1, term: 'hola', status: 0 }],
      };
      getText.mockResolvedValueOnce(lesson);
      getTextSrt.mockResolvedValue('');
      getLanguage.mockResolvedValue(null);
      getSentenceProgress.mockResolvedValue(null);
      getWordLinkingStatus.mockResolvedValue({ wordLinkingStatus: 'completed' });

      const { result } = renderReaderStateHook({ textId: '30' });
      await waitFor(() => expect(result.current.sentenceProgressLoaded).toBe(true));

      // The language's list, with a save of "hola" merged in after the refresh below read it.
      const languageWords = [
        { wordId: 1, term: 'hola', status: 2 },
        { wordId: 2, term: 'buenos dias', status: 3 },
        { wordId: 3, term: 'casa', status: 5 },
      ];
      act(() => { result.current.setWords(languageWords); });
      getText.mockResolvedValueOnce({
        ...lesson,
        wordLinkingStatus: 'completed',
        words: [{ wordId: 1, term: 'hola', status: 0 }, { wordId: 4, term: 'mundo', status: 0 }],
      });

      await act(async () => { await vi.advanceTimersByTimeAsync(5000); });

      await waitFor(() => expect(getText).toHaveBeenCalledTimes(2));
      await waitFor(() => expect(result.current.words).toHaveLength(4));
      expect(result.current.words.map((w) => [w.wordId, w.status])).toEqual([[1, 2], [2, 3], [3, 5], [4, 0]]);
    } finally {
      vi.useRealTimers();
    }
  });

  describe('book navigation', () => {
    const bookText = { textId: 20, bookId: 3, languageId: 5, content: 'hola', isAudioLesson: false };
    const bookWithParts = (...ids) => ({ bookId: 3, parts: ids.map((textId, i) => ({ textId, partNumber: i + 1 })) });
    // The language vocabulary is the slowest request; book navigation must not wait for it.
    const pendingVocabulary = () => ({ current: vi.fn(() => new Promise(() => {})) });

    beforeEach(() => {
      getBook.mockReset();
      updateLastRead.mockReset();
      updateLastRead.mockResolvedValue(undefined);
      getLanguage.mockResolvedValue(null);
      getSentenceProgress.mockResolvedValue(null);
    });

    test('is not treated as the last part while the book is still loading', async () => {
      getText.mockResolvedValue(bookText);
      let resolveBook;
      getBook.mockReturnValue(new Promise(resolve => { resolveBook = resolve; }));

      const { result } = renderReaderStateHook({ textId: '20', fetchReaderVocabularyRef: pendingVocabulary() });

      await waitFor(() => expect(result.current.text?.textId).toBe(20));
      await waitFor(() => expect(getBook).toHaveBeenCalledWith(3));
      expect(result.current.nextTextId).toBeNull();
      expect(result.current.isLastBookPart).toBe(false);

      await act(async () => { resolveBook(bookWithParts(19, 20, 21)); });

      expect(result.current.previousTextId).toBe(19);
      expect(result.current.nextTextId).toBe(21);
      expect(result.current.isLastBookPart).toBe(false);
      // Both the part list and the resume position are independent of vocabulary.
      expect(result.current.sentenceProgressLoaded).toBe(true);
    });

    test('flags the last part once the book has loaded', async () => {
      getText.mockResolvedValue(bookText);
      getBook.mockResolvedValue(bookWithParts(18, 19, 20));

      const { result } = renderReaderStateHook({ textId: '20', fetchReaderVocabularyRef: pendingVocabulary() });

      await waitFor(() => expect(result.current.isLastBookPart).toBe(true));
      expect(result.current.previousTextId).toBe(19);
      expect(result.current.nextTextId).toBeNull();
    });

    test('does not claim the last part when the book fails to load', async () => {
      getText.mockResolvedValue(bookText);
      getBook.mockRejectedValue(new Error('offline'));
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});

      const { result } = renderReaderStateHook({ textId: '20' });

      await waitFor(() => expect(result.current.sentenceProgressLoaded).toBe(true));
      expect(result.current.nextTextId).toBeNull();
      expect(result.current.isLastBookPart).toBe(false);
      expect(consoleError).toHaveBeenCalledWith('Failed to get book data:', expect.any(Error));
      consoleError.mockRestore();
    });

    test('a standalone text is never the last book part', async () => {
      getText.mockResolvedValue({ ...bookText, bookId: null });

      const { result } = renderReaderStateHook({ textId: '20' });

      await waitFor(() => expect(result.current.sentenceProgressLoaded).toBe(true));
      expect(getBook).not.toHaveBeenCalled();
      expect(result.current.isLastBookPart).toBe(false);
    });
  });

  test('refreshes linked words with cache no-store once background linking completes', async () => {
    vi.useFakeTimers();
    try {
      getText
        .mockResolvedValueOnce({
          textId: 1, title: 'T', content: 'hello', languageId: 5, languageCode: 'ES',
          isAudioLesson: false, wordLinkingStatus: 'processing', words: [],
        })
        .mockResolvedValueOnce({
          textId: 1, title: 'T', content: 'hello', languageId: 5, languageCode: 'ES',
          isAudioLesson: false, wordLinkingStatus: 'completed',
          words: [{ wordId: 10, term: 'hello', status: 0 }],
        });
      getLanguage.mockResolvedValue({ languageId: 5, name: 'Spanish', code: 'ES' });
      getWordLinkingStatus.mockResolvedValueOnce({ wordLinkingStatus: 'completed' });

      const { result } = renderReaderStateHook({ textId: '1' });
      await act(async () => { await Promise.resolve(); });
      expect(result.current.text?.textId).toBe(1);

      await act(async () => { await vi.advanceTimersByTimeAsync(5000); });
      expect(getWordLinkingStatus).toHaveBeenCalledWith('1');
      expect(getText).toHaveBeenLastCalledWith('1', { cache: 'no-store' });
      expect(result.current.words).toEqual([{ wordId: 10, term: 'hello', status: 0 }]);
    } finally {
      vi.useRealTimers();
    }
  });
});
