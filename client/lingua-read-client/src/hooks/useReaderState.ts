import { ensureChineseSegmentation } from '../utils/chineseDictionary';
import { ensureThaiSegmentation } from '../utils/thaiDictionary';
import { can, isMultiUser, isOfflineAccountSession } from '../utils/accountSession';
import { accountAudioSrc } from '../audio/mediaSrc';
import { useEffect, useRef, useState } from 'react';
import {
  getText,
  getTextSrt,
  getWordLinkingStatus,
  getLanguage,
  getBook,
  updateLastRead,
  getSentenceProgress
} from '../utils/api';
import { parseSrtContent } from '../utils/srtParser';
import type { SrtEntry } from '../utils/srtParser';
import type { LanguageConfig } from '../utils/readerText';
import type { Text as TextDto } from '../utils/api/texts';
import type { Book as BookDto } from '../utils/api/books';
import { addMissingWords, type Word } from '../utils/api/words';
import type { SentenceSourceCoverage } from '../utils/sentenceProgress';

// Page state often overlays extra fields the OpenAPI spec omits. Keep the
// types loose enough for the augmented runtime shape used by the reader.
export type ReaderText = TextDto & Record<string, unknown>;
export type ReaderBook = BookDto & Record<string, unknown>;

export type FetchReaderVocabulary = (
  text: ReaderText,
  isCurrentRequest: () => boolean,
  signal?: AbortSignal
) => Promise<unknown>;

export type UseReaderStateArgs = {
  textId: string | undefined;
  fetchReaderVocabularyRef: React.MutableRefObject<FetchReaderVocabulary | null>;
  onSentenceProgressApplied: (
    initialSegmentIndex: number,
    creditedIndices: number[],
    preserveInitialCursor: boolean,
    coverage?: SentenceSourceCoverage
  ) => void;
  autoTranslateTriggeredRef: React.MutableRefObject<boolean>;
  autoTranslateTextIdRef: React.MutableRefObject<number | string | null>;
};

export type UseReaderStateResult = {
  loading: boolean;
  setLoading: React.Dispatch<React.SetStateAction<boolean>>;
  error: string;
  setError: React.Dispatch<React.SetStateAction<string>>;
  text: ReaderText | null;
  setText: React.Dispatch<React.SetStateAction<ReaderText | null>>;
  book: ReaderBook | null;
  setBook: React.Dispatch<React.SetStateAction<ReaderBook | null>>;
  words: Word[];
  setWords: React.Dispatch<React.SetStateAction<Word[]>>;
  languageWordsLoaded: boolean;
  setLanguageWordsLoaded: React.Dispatch<React.SetStateAction<boolean>>;
  vocabularyLoaded: boolean;
  setVocabularyLoaded: React.Dispatch<React.SetStateAction<boolean>>;
  languageConfig: LanguageConfig | null;
  setLanguageConfig: React.Dispatch<React.SetStateAction<LanguageConfig | null>>;
  languageConfigLoaded: boolean;
  previousTextId: number | null;
  setPreviousTextId: React.Dispatch<React.SetStateAction<number | null>>;
  nextTextId: number | null;
  setNextTextId: React.Dispatch<React.SetStateAction<number | null>>;
  /**
   * True only once this text's book has loaded and the text is its last part. `nextTextId` is
   * also null while the book is still loading (or if it failed to load), so it can't tell
   * "last part" from "not known yet" on its own.
   */
  isLastBookPart: boolean;
  isAudioLesson: boolean;
  setIsAudioLesson: React.Dispatch<React.SetStateAction<boolean>>;
  displayMode: string;
  setDisplayMode: React.Dispatch<React.SetStateAction<string>>;
  audioSrc: string | null;
  setAudioSrc: React.Dispatch<React.SetStateAction<string | null>>;
  srtLines: SrtEntry[];
  subtitlesUnavailable: boolean;
  retrySubtitles: () => void;
  sentenceSourceReady: boolean;
  sentenceProgressLoaded: boolean;
};

export const useReaderState = ({
  textId,
  fetchReaderVocabularyRef,
  onSentenceProgressApplied,
  autoTranslateTriggeredRef,
  autoTranslateTextIdRef
}: UseReaderStateArgs): UseReaderStateResult => {
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [text, setText] = useState<ReaderText | null>(null);
  const [book, setBook] = useState<ReaderBook | null>(null);
  const [words, setWords] = useState<Word[]>([]);
  const [languageWordsLoaded, setLanguageWordsLoaded] = useState(false);
  const [vocabularyLoaded, setVocabularyLoaded] = useState(false);
  const [languageConfig, setLanguageConfig] = useState<LanguageConfig | null>(null);
  const [languageConfigLoaded, setLanguageConfigLoaded] = useState(false);
  const [previousTextId, setPreviousTextId] = useState<number | null>(null);
  const [nextTextId, setNextTextId] = useState<number | null>(null);
  const [isAudioLesson, setIsAudioLesson] = useState(false);
  const [displayMode, setDisplayMode] = useState('audio');
  const [audioSrc, setAudioSrc] = useState<string | null>(null);
  const [srtLines, setSrtLines] = useState<SrtEntry[]>([]);
  const [subtitlesUnavailable, setSubtitlesUnavailable] = useState(false);
  const retrySubtitlesRef = useRef<(() => Promise<void>) | null>(null);
  const [sentenceSourceReady, setSentenceSourceReady] = useState(false);
  const [sentenceProgressLoaded, setSentenceProgressLoaded] = useState(false);

  const textLoadRequestVersionRef = useRef(0);
  const textRef = useRef<ReaderText | null>(null);
  const isAudioLessonRef = useRef(false);
  const displayModeRef = useRef('audio');

  useEffect(() => {
    textRef.current = text;
  }, [text]);
  useEffect(() => {
    isAudioLessonRef.current = isAudioLesson;
  }, [isAudioLesson]);
  useEffect(() => {
    displayModeRef.current = displayMode;
  }, [displayMode]);

  const stableOnSentenceProgressApplied = useRef(onSentenceProgressApplied);
  useEffect(() => { stableOnSentenceProgressApplied.current = onSentenceProgressApplied; }, [onSentenceProgressApplied]);

  useEffect(() => {
    const requestVersion = textLoadRequestVersionRef.current + 1;
    textLoadRequestVersionRef.current = requestVersion;
    let cancelled = false;
    const vocabularyAbortController = new AbortController();
    let subtitleRequest = 0;
    let wordLinkingPollInterval: ReturnType<typeof setInterval> | null = null;
    const isCurrentRequest = (): boolean =>
      !cancelled && textLoadRequestVersionRef.current === requestVersion;
    const clearWordLinkingPoll = () => {
      if (wordLinkingPollInterval) {
        clearInterval(wordLinkingPollInterval);
        wordLinkingPollInterval = null;
      }
    };
    const refreshWordsAfterLinking = async () => {
      if (!textId) return;
      try {
        const refreshed = await getText(textId, { cache: 'no-store' });
        if (isCurrentRequest()) {
          // Only the rows the linker created. The text's own words would replace the whole
          // language (phrases included) and undo a save made while this request ran.
          setWords(prev => addMissingWords(prev, refreshed.words || [], refreshed.languageCode || textRef.current?.languageCode));
        }
      } catch (refreshErr) {
        if (isCurrentRequest()) {
          console.error('Failed to refresh words after linking completed:', refreshErr);
        }
      }
    };
    const checkWordLinkingStatus = async () => {
      if (!isCurrentRequest() || !textId) return;
      try {
        const statusData = await getWordLinkingStatus(textId);
        if (!isCurrentRequest()) return;
        if (statusData?.wordLinkingStatus !== 'processing') {
          clearWordLinkingPoll();
          await refreshWordsAfterLinking();
        }
      } catch (pollErr) {
        if (isCurrentRequest()) {
          console.error('Failed to poll word linking status:', pollErr);
        }
        clearWordLinkingPoll();
      }
    };
    const startWordLinkingPoll = () => {
      clearWordLinkingPoll();
      wordLinkingPollInterval = setInterval(checkWordLinkingStatus, 5000);
    };

    const fetchText = async () => {
      if (!textId) return;
      const previousText = textRef.current;
      const isSameText = previousText && String(previousText.textId) === String(textId);

      if (!isSameText) {
        setLoading(true);
        setLanguageWordsLoaded(false);
        setVocabularyLoaded(false);
        setLanguageConfig(null);
        setLanguageConfigLoaded(false);
        autoTranslateTriggeredRef.current = false;
        autoTranslateTextIdRef.current = null;
        setError('');
        setBook(null);
        setPreviousTextId(null);
        setNextTextId(null);
        setAudioSrc(null);
        setSrtLines([]);
        setSubtitlesUnavailable(false);
        setSentenceSourceReady(false);
        setSentenceProgressLoaded(false);
      }

      try {
        const data = await getText(textId);
        if (!isCurrentRequest()) return;
        if (data.segmentationProfile && data.segmentationProfile !== 'jieba-v1' && data.segmentationProfile !== 'tinysegmenter-ja-v1' && data.segmentationProfile !== 'thai-dict-v1')
          throw new Error('This text uses a newer word segmenter. Update the app before opening it.');
        let profileConfig: NonNullable<LanguageConfig> | null = null;
        if (data.segmentationProfile === 'jieba-v1') {
          if (!data.languageId) throw new Error('Chinese text has no language settings.');
          const [config] = await Promise.all([getLanguage(data.languageId), ensureChineseSegmentation()]);
          if (!isCurrentRequest()) return;
          if (!config) throw new Error('Chinese language settings could not be loaded. Reconnect and reopen this text.');
          profileConfig = { ...config, parserType: 'jieba-v1' };
          setLanguageConfig(profileConfig);
        } else if (data.segmentationProfile === 'tinysegmenter-ja-v1') {
          if (!data.languageId) throw new Error('Japanese text has no language settings.');
          const config = await getLanguage(data.languageId);
          if (!isCurrentRequest()) return;
          if (!config) throw new Error('Japanese language settings could not be loaded. Reconnect and reopen this text.');
          profileConfig = { ...config, parserType: 'tinysegmenter-ja-v1' };
          setLanguageConfig(profileConfig);
        } else if (data.segmentationProfile === 'thai-dict-v1') {
          if (!data.languageId) throw new Error('Thai text has no language settings.');
          const [config] = await Promise.all([getLanguage(data.languageId), ensureThaiSegmentation()]);
          if (!isCurrentRequest()) return;
          if (!config) throw new Error('Thai language settings could not be loaded. Reconnect and reopen this text.');
          profileConfig = { ...config, parserType: 'thai-dict-v1' };
          setLanguageConfig(profileConfig);
        }
        if (profileConfig) {
          setLanguageConfigLoaded(true);
        }
        setText(data);
        setWords(data.words || []);
        if (data.wordLinkingStatus === 'processing') startWordLinkingPoll();
        let srtPromise: Promise<unknown> | null = null;
        if ((!isMultiUser() || (can('audio') && !isOfflineAccountSession())) && data.isAudioLesson && data.audioFilePath) {
          if (!isAudioLessonRef.current) setIsAudioLesson(true);

          const newAudioSrc = isMultiUser() ? accountAudioSrc('audio-lessons', textId) : `/${data.audioFilePath}`;
          setAudioSrc(newAudioSrc);

          const loadSubtitles = async () => {
            const request = ++subtitleRequest;
            setSubtitlesUnavailable(false);
            let lines: SrtEntry[] = [];
            try {
              lines = parseSrtContent(await getTextSrt(textId));
            } catch (err) {
              if (isCurrentRequest()) console.error('Failed to load SRT:', err);
            }
            if (!isCurrentRequest() || request !== subtitleRequest) return;
            // Keep original cue indices, including empty cues within a usable transcript.
            const usable = lines.some(line => line.text.trim());
            setSrtLines(usable ? lines : []);
            setSubtitlesUnavailable(!usable);
          };
          if (data.hasSrtContent) {
            retrySubtitlesRef.current = loadSubtitles;
            srtPromise = loadSubtitles();
            if (displayModeRef.current !== 'audio') setDisplayMode('audio');
          } else {
            retrySubtitlesRef.current = null;
            setSrtLines([]);
            setSubtitlesUnavailable(false);
            if (displayModeRef.current !== 'text') setDisplayMode('text');
          }

          if (data.wordLinkingStatus === 'processing') {
            startWordLinkingPoll();
          }
        } else {
          if (isAudioLessonRef.current) setIsAudioLesson(false);
          setAudioSrc(null);
          setSrtLines([]);
          if (displayModeRef.current !== 'text') setDisplayMode('text');
        }
        setLoading(false);
        if (data.languageId && fetchReaderVocabularyRef.current) {
          void fetchReaderVocabularyRef.current(data, isCurrentRequest, vocabularyAbortController.signal).catch(reason => {
            if (isCurrentRequest()) console.error('Failed to load reader vocabulary:', reason);
          });
        } else if (!data.languageId) {
          setLanguageWordsLoaded(true);
          setVocabularyLoaded(true);
          setLanguageConfigLoaded(true);
        }

        // Book navigation only needs the part list, so apply it as soon as it arrives rather than
        // after the whole batch: the vocabulary above loads independently, and until
        // this runs the reader can't tell whether a next part exists.
        const applyBook = async () => {
          if (!data.bookId || data.textId == null) {
            if (isCurrentRequest()) {
              setPreviousTextId(null);
              setNextTextId(null);
            }
            return;
          }
          try {
            await updateLastRead(data.bookId, data.textId);
            const bookData = (await getBook(data.bookId)) as ReaderBook | null;
            if (!isCurrentRequest()) return;
            if (!bookData) {
              console.error('Failed to get book data:', 'unknown');
              return;
            }
            setBook(bookData);
            if (bookData.parts) {
              const currentPartIndex = bookData.parts.findIndex((part: { textId?: number | null }) => part.textId === parseInt(textId ?? '', 10));
              setPreviousTextId(currentPartIndex > 0 ? (bookData.parts[currentPartIndex - 1].textId ?? null) : null);
              setNextTextId(currentPartIndex >= 0 && currentPartIndex < bookData.parts.length - 1 ? (bookData.parts[currentPartIndex + 1].textId ?? null) : null);
            }
          } catch (bookErr) {
            if (isCurrentRequest()) console.error('Failed to get book data:', bookErr);
          }
        };
        void applyBook();

        const progressResult = Promise.allSettled([data.textId ? getSentenceProgress(data.textId, data.studyRevision) : null]);
        // Sentence indices depend on the language's splitting rules and on subtitle cues.
        // The rest of the vocabulary and book metadata can continue loading in parallel.
        const [language] = await Promise.allSettled([
          profileConfig ?? (data.languageId ? getLanguage(data.languageId) : null),
          srtPromise
        ]);
        if (!isCurrentRequest()) return;

        if (language.status === 'fulfilled' && language.value) {
          const config = language.value as NonNullable<LanguageConfig>;
          const resolvedParserType =
            data.segmentationProfile === 'jieba-v1'
              ? 'jieba-v1'
              : data.segmentationProfile === 'tinysegmenter-ja-v1'
                ? 'tinysegmenter-ja-v1'
                : data.segmentationProfile === 'thai-dict-v1'
                  ? 'thai-dict-v1'
                  : config.parserType === 'jieba-v1'
                    ? 'jieba'
                    : config.parserType === 'tinysegmenter-ja-v1'
                      ? 'mecab'
                      : config.parserType === 'thai-dict-v1'
                        ? 'spacedel'
                        : config.parserType;
          setLanguageConfig({ ...config, parserType: resolvedParserType });
          setLanguageConfigLoaded(true);
        } else {
          if (language.status === 'rejected') {
            console.error('Failed to fetch language configuration:', language.reason);
            setError(prev => `${prev} (Warning: Failed to load language config)`);
          } else {
            setLanguageConfigLoaded(true);
          }
          setLanguageConfig(null);
        }

        setSentenceSourceReady(true);

        const [progress] = await progressResult;
        if (!isCurrentRequest()) return;
        if (progress.status === 'fulfilled') {
          const sentenceProgress = progress.value;
          const initialIndex = Math.max(0, sentenceProgress?.lastSegmentIndex ?? 0);
          const restore = [
            initialIndex,
            sentenceProgress?.creditedSegmentIndices ?? [],
            sentenceProgress?.lastSegmentIndex != null || sentenceProgress?.cursorUnknown === true
          ] as const;
          if (sentenceProgress?.sourceCoverage) stableOnSentenceProgressApplied.current(...restore, sentenceProgress.sourceCoverage);
          else stableOnSentenceProgressApplied.current(...restore);
        } else {
          const status = (progress.reason as { status?: number } | null)?.status;
          if (status === 403 || status === 404) {
            setError('This text is no longer available.');
            return;
          }
          console.error('Failed to fetch sentence progress:', progress.reason);
          stableOnSentenceProgressApplied.current(0, [], true);
        }
        setSentenceProgressLoaded(true);
      } catch (err: unknown) {
        if (isCurrentRequest()) setError((err as Error)?.message || 'Failed to load text');
      } finally {
        if (isCurrentRequest()) setLoading(false);
      }
    };
    fetchText();

    return () => {
      cancelled = true;
      vocabularyAbortController.abort();
      retrySubtitlesRef.current = null;
      clearWordLinkingPoll();
    };
    // Re-fetch only when textId changes. The effect closes over many stable
    // setters/refs that should not be in deps (would re-fetch on every render).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [textId]);

  const bookParts = book?.parts;
  const isLastBookPart =
    !!text?.bookId &&
    !!bookParts?.length &&
    bookParts[bookParts.length - 1].textId === text.textId;

  return {
    loading,
    setLoading,
    error,
    setError,
    text,
    setText,
    book,
    setBook,
    words,
    setWords,
    languageWordsLoaded,
    setLanguageWordsLoaded,
    vocabularyLoaded,
    setVocabularyLoaded,
    languageConfig,
    setLanguageConfig,
    languageConfigLoaded,
    previousTextId,
    setPreviousTextId,
    nextTextId,
    setNextTextId,
    isLastBookPart,
    isAudioLesson,
    setIsAudioLesson,
    displayMode,
    setDisplayMode,
    audioSrc,
    setAudioSrc,
    srtLines,
    subtitlesUnavailable,
    retrySubtitles: () => { void retrySubtitlesRef.current?.(); },
    sentenceSourceReady,
    sentenceProgressLoaded
  };
};
