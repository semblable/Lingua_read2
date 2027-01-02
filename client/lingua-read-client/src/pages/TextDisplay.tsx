import { canBulkTranslate } from '../utils/bulkTranslation';
import { accountHeaders, can, checkSessionResponse, isMultiUser, isOfflineAccountSession, withAccountAbort } from '../utils/accountSession';
import React, { useEffect, useState, useCallback, useRef, useMemo, useContext, useId } from 'react';
import { Container, Card, Spinner, Alert, Button, Row, Col, Badge, ProgressBar, Tooltip } from 'react-bootstrap';
import { Modal, OverlayTrigger } from '../components/SessionPortals';
import { useParams, useNavigate } from 'react-router-dom';
import type { ListImperativeAPI } from 'react-window';
import {
  getText, getTextSrt, getWordLinkingStatus, createWord, updateWord, deleteWord, updateLastRead, completeLesson, getBook,
  translateText, translateSentence, translateFullText, translateSelectionWithContext,
  explainSentence,
  batchTranslateWords, addTermsBatch, getLanguage, getAllLanguages, summarizeText,
  getSentenceProgress, logSentenceReadActivity,
  API_URL, applySrsReadingCredit
} from '../utils/api';
import TranslationPopup from '../components/TranslationPopup';
import SummaryPopup from '../components/SummaryPopup';
import AudiobookPlayer from '../components/AudiobookPlayer';
import DownloadForOfflineButton from '../components/offline/DownloadForOfflineButton';
import { fetchAccountStudyResponse } from '../utils/offline/accountReads';
import LessonStudyPanel from '../components/reader/LessonStudyPanel';
import './TextDisplay.css';
import { SettingsContext } from '../contexts/SettingsContext';
import { isOfflineQueued } from '../utils/offline/enqueueIfOffline';
import { offlineSessionRevision, subscribeOfflineEvent } from '../utils/offline/events';
import { handleUnauthorized } from '../utils/api/client';
import { useReaderBookmarks } from '../hooks/useReaderBookmarks';
import { useReaderKeyboard, type WordStatus } from '../hooks/useReaderKeyboard';
import { useReaderSelectionMarker } from '../hooks/useReaderSelectionMarker';
import { useSyncedWordIdentities } from '../hooks/useSyncedWordIdentities';
import { useWordStatusMutations, type WordStatusTarget } from '../hooks/useWordStatusMutations';
import { useWordTranslation } from '../hooks/useWordTranslation';
import { useReaderAudioSync } from '../hooks/useReaderAudioSync';
import { useReaderState, type FetchReaderVocabulary, type ReaderText } from '../hooks/useReaderState';
import { useSettingsSaver } from '../hooks/useSettingsSaver';
import { useReaderReflow } from '../hooks/useReaderReflow';
import { extractTranslatedTextFromPairedTags } from '../utils/translationTags';
import { cancelSpeech, isSpeechSynthesisSupported, speakText } from '../utils/browserTts';
import { parseSrtContent, findSrtLineIndex } from '../utils/srtParser';
import { libraryPath } from '../utils/helpers';
import {
  styles,
  splitTextIntoSentenceSegments,
  prepareLanguageContext,
  consumeWordAt,
  extractWords,
  lowercaseLookupTerm,
  foldLookupTerm,
  isPureNumericToken,
  resolveLookupTerm,
  getOverlappedWordSpans,
  buildPhraseSelectionFromSpans,
  buildPhraseSelectionFromText,
  pickSentenceForTerm,
  buildPhraseSelectionText,
  snapPhraseCompoundBounds
} from '../utils/readerText';
import type { SentenceSegment, PhraseSelectionState } from '../utils/readerText';
import { analyzeKoreanCandidates, composeKoreanLookupText, createKoreanLookup, findKoreanLookupMatches, isKoreanLanguageCode, resolveKoreanLookup } from '../utils/koreanLookup';
import PrimaryControls, { ReaderNavigation } from '../components/reader/PrimaryControls';
import SecondaryControls from '../components/reader/SecondaryControls';
import ReaderPaneDivider from '../components/reader/ReaderPaneDivider';
import ReaderLessonActions from '../components/reader/ReaderLessonActions';
import MobileLessonHeader from '../components/reader/MobileLessonHeader';
import LessonHeader from '../components/reader/LessonHeader';
import WordInfoPanel from '../components/reader/WordInfoPanel';
import WordLookupSheet from '../components/reader/WordLookupSheet';
import AudioTranscriptView from '../components/reader/AudioTranscriptView';
import StandardTextView from '../components/reader/StandardTextView';
import SentenceModeView from '../components/reader/SentenceModeView';
import ErrorBoundary from '../components/ErrorBoundary';
// Imported from the module itself: tests mock '../utils/api' with a fixed list of calls.
import { mergeSavedWords, type AddTermsBatchResult, type Word } from '../utils/api/words';
import {
  clearLanguageVocabularyCache,
  getCachedLanguageVocabulary,
  invalidateLanguageVocabularyCache,
  setCachedLanguageVocabulary,
  vocabularyCacheGeneration,
} from '../utils/readerLanguageVocabularyCache';
import type { Language } from '../utils/api/languages';
import type { DisplayedWord } from '../types/displayedWord';
import { isChineseSegmentationReady } from '../utils/chineseRuntime';
import { isThaiSegmentationReady } from '../utils/thaiRuntime';
import { getScrollBehavior } from '../utils/motion';
import {
  DEFAULT_READER_APPEARANCE, MAX_READER_TEXT_SIZE, MIN_READER_TEXT_SIZE, readerContentMaxWidth, readerFontFamily, readerFontOption,
} from '../utils/readerAppearance';
import { sentenceAtReaderOccurrence } from '../utils/readerOccurrenceContext';
import { hasSentenceRange, includeSentenceReadRanges, mergeSentenceCoverage, type SentenceReadSegment,
  type SentenceSourceCoverage } from '../utils/sentenceProgress';
import type { SentenceProgress } from '../utils/api/audiobook';

function sentenceRead(segment: SentenceSegment, includeSource: boolean): SentenceReadSegment {
  const read = { segmentIndex: segment.index, segmentText: segment.text };
  return includeSource && segment.type !== 'audio'
    ? { ...read, sourceStart: segment.sourceStart, sourceText: segment.sourceText } : read;
}

const TextDisplay = () => {
  const providerActionsAvailable = !isMultiUser() || can('providers');
  const { textId } = useParams();
  const navigate = useNavigate();
  const textContentRef = useRef<HTMLDivElement | null>(null);
  const readingContainerRef = useRef<HTMLDivElement | null>(null);
  const paneContainerRef = useRef<HTMLDivElement | null>(null);
  const wordPanelRef = useRef<HTMLDivElement | null>(null);
  const readingPaneId = useId();
  const [readingPaneWidthLimit, setReadingPaneWidthLimit] = useState(100);
  const listRef = useRef<ListImperativeAPI | null>(null);
  const autoTranslateTriggeredRef = useRef(false);
  const autoTranslateTextIdRef = useRef<number | string | null>(null);

  // --- State Declarations ---
  const [selectedWord, setSelectedWord] = useState('');
  const hoveredWordTermRef = useRef<{ term: string; generation: object; sentenceContext: string } | null>(null);
  const [processingWord, setProcessingWord] = useState(false);
  const [displayedWord, setDisplayedWord] = useState<DisplayedWord | null>(null);
  const lookupReturnElementRef = useRef<{ element: HTMLElement; generation: object } | null>(null);
  const [lookupOpenGeneration, setLookupOpenGeneration] = useState<object | null>(null);
  const panelWordRef = useRef(displayedWord);
  panelWordRef.current = displayedWord;
  const translationEditRef = useRef<{ term: string; value: string } | null>(null);
  const panelTranslationBaselineRef = useRef<{ term: string; value: string } | null>(null);
  const [selectedWordAiContext, setSelectedWordAiContext] = useState('');
  const [saveSuccess, setSaveSuccess] = useState(false);
  const [translatingUnknown, setTranslatingUnknown] = useState(false);
  const [translateUnknownError, setTranslateUnknownError] = useState('');
  const [isMarkingAll, setIsMarkingAll] = useState(false);
  const [completing, setCompleting] = useState(false);
  // Stats returned from completeLesson; only a subset is shown in the modal.
  type LessonCompletionStats = {
    completionPercentage?: number;
    knownWords?: number;
    learningWords?: number;
    totalWords?: number;
  };
  const [stats, setStats] = useState<LessonCompletionStats | null>(null);
  const [showStatsModal, setShowStatsModal] = useState(false);
  const [showTranslationPopup, setShowTranslationPopup] = useState(false);
  const [fullTextTranslation, setFullTextTranslation] = useState('');
  const [isFullTextTranslating, setIsFullTextTranslating] = useState(false);
  // Use SettingsContext instead of local state for settings that are now global
  const { settings: globalSettings, updateSetting } = useContext(SettingsContext);
  const bulkTranslationAvailable = providerActionsAvailable && canBulkTranslate(globalSettings);
  const translationTargetLanguageCode = (globalSettings.translationTargetLanguageCode || 'EN').toUpperCase();
  const [showSummaryPopup, setShowSummaryPopup] = useState(false);
  const [summaryText, setSummaryText] = useState('');
  const [summaryError, setSummaryError] = useState('');
  const [isSummarizing, setIsSummarizing] = useState(false);
  const [summaryTargetLanguage, setSummaryTargetLanguage] = useState(translationTargetLanguageCode);
  const [summaryLanguages, setSummaryLanguages] = useState<Language[]>([]);
  const [isLoadingSummaryLanguages, setIsLoadingSummaryLanguages] = useState(false);
  // Local state for userSettings specific to TextDisplay (like textSize) if needed, or use globalSettings directly
  // For simplicity, let's assume textSize is also managed globally via context now.
  // If TextDisplay needs its own independent textSize, keep a local state for it.
  // Let's use globalSettings directly for textSize for now.
  // Removed isDragging state
  const [showMoreControls, setShowMoreControls] = useState(false);
  const [isMobile, setIsMobile] = useState(false);
  const [showMobileHeader, setShowMobileHeader] = useState(false);
  const showDesktopLessonControls = globalSettings.showDesktopLessonControls ?? true;
  const [isWordPanelOpen, setIsWordPanelOpen] = useState(false);
  const [currentSegmentIndex, setCurrentSegmentIndex] = useState(0);
  const currentSegmentIndexRef = useRef(currentSegmentIndex);
  currentSegmentIndexRef.current = currentSegmentIndex;
  const translationTargetLanguageCodeRef = useRef(translationTargetLanguageCode);
  translationTargetLanguageCodeRef.current = translationTargetLanguageCode;
  const [segmentTranslations, setSegmentTranslations] = useState<Record<number, string>>({});
  const [segmentExplanations, setSegmentExplanations] = useState<Record<number, string>>({});
  const [translatingSegmentKeys, setTranslatingSegmentKeys] = useState<Record<string, boolean>>({});
  const [explainingSegmentKeys, setExplainingSegmentKeys] = useState<Record<string, boolean>>({});
  const inFlightSegmentTranslationsRef = useRef(new Set<string>());
  const inFlightSegmentExplanationsRef = useRef(new Set<string>());
  const failedSegmentTranslationsRef = useRef(new Set<string>());
  const failedSegmentExplanationsRef = useRef(new Set<string>());
  const [visibleTranslationIndex, setVisibleTranslationIndex] = useState<number | null>(null);
  const [visibleExplanationIndex, setVisibleExplanationIndex] = useState<number | null>(null);
  const [creditedSegmentIndices, setCreditedSegmentIndices] = useState<number[]>([]);
  const [sourceCoverage, setSourceCoverage] = useState<SentenceSourceCoverage | null>(null);
  const sentenceReads = useMemo(() => ({
    textId, firstVisible: null as SentenceReadSegment | null, navigatedBeforeRestore: false,
    restored: null as { index: number; credited: number[] } | null,
    lastRead: null as SentenceReadSegment | null
  }), [textId]);
  const activeSentenceReads = useRef(sentenceReads);
  activeSentenceReads.current = sentenceReads;
  const addSentenceCredits = useCallback((incoming: number[], coverage?: SentenceSourceCoverage | null) => {
    if (incoming.length) setCreditedSegmentIndices(previous => [...new Set([...previous, ...incoming])]);
    if (coverage) setSourceCoverage(previous => mergeSentenceCoverage(previous, coverage));
  }, []);
  const pendingModeEntryFromIndexRef = useRef<number | null>(null);
  const [activePhraseSelection, setActivePhraseSelection] = useState<PhraseSelectionState | null>(null);
  const selectionDebounceRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const mobileSelectionRetryRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const mobileSelectionPendingRef = useRef(false);
  const mobileSelectionObservedRef = useRef(false);
  const mobileSelectionWasActiveAtTouchStartRef = useRef(false);
  const mobileTouchStartedRef = useRef(false);
  const mobileTouchMovedRef = useRef(false);
  const mobileTouchStartPointRef = useRef<{ x: number; y: number } | null>(null);
  const mobileSelectionInitialTextRef = useRef('');
  const mobileSelectionGrewRef = useRef(false);
  const mobileSelectionStabilityRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const isAdjustingSelectionRef = useRef(false);
  const lastHandledSelectionRef = useRef('');
  const suppressWordClickUntilRef = useRef(0);
  const selectableWordTouchStartRef = useRef(0);
  const currentTextIdForSummaryRef = useRef<number | null>(null);
  const fetchReaderVocabularyRef = useRef<FetchReaderVocabulary | null>(null);
  const activeTextIdRef = useRef<string | undefined>(textId);
  const prevTextIdForNavRef = useRef<string | undefined>(textId);
  const chapterNavSeqRef = useRef(0);
  if (prevTextIdForNavRef.current !== textId) {
    prevTextIdForNavRef.current = textId;
    chapterNavSeqRef.current += 1;
  }
  activeTextIdRef.current = textId;
  const activeVocabularyReloadControllerRef = useRef<AbortController | null>(null);
  const translateOpIdRef = useRef(0);
  const markAllOpIdRef = useRef(0);
  const completeOpIdRef = useRef(0);

  useEffect(() => {
    if (typeof window === 'undefined') return;
    const mediaQuery = window.matchMedia('(max-width: 768px)');
    const handleMediaChange = (event: MediaQueryListEvent) => {
      setIsMobile(event.matches);
      if (!event.matches) {
        setShowMobileHeader(false);
        setShowMoreControls(false);
        setIsWordPanelOpen(false);
      }
    };
    setIsMobile(mediaQuery.matches);
    if (!mediaQuery.matches) {
      setShowMobileHeader(false);
      setShowMoreControls(false);
      setIsWordPanelOpen(false);
    }
    mediaQuery.addEventListener('change', handleMediaChange);
    return () => mediaQuery.removeEventListener('change', handleMediaChange);
  }, []);
  const clearPendingSelection = useCallback(() => {
    if (selectionDebounceRef.current) {
      clearTimeout(selectionDebounceRef.current);
      selectionDebounceRef.current = null;
    }
  }, []);

  const clearMobileSelectionRetry = useCallback(() => {
    if (mobileSelectionRetryRef.current) {
      clearTimeout(mobileSelectionRetryRef.current);
      mobileSelectionRetryRef.current = null;
    }
  }, []);

  const clearMobileSelectionStability = useCallback(() => {
    if (mobileSelectionStabilityRef.current) {
      clearTimeout(mobileSelectionStabilityRef.current);
      mobileSelectionStabilityRef.current = null;
    }
  }, []);

  const clearMobileSelectionPending = useCallback(() => {
    mobileSelectionPendingRef.current = false;
    mobileSelectionObservedRef.current = false;
    mobileSelectionWasActiveAtTouchStartRef.current = false;
    mobileTouchMovedRef.current = false;
    mobileSelectionInitialTextRef.current = '';
    mobileSelectionGrewRef.current = false;
    clearMobileSelectionRetry();
    clearMobileSelectionStability();
  }, [clearMobileSelectionRetry, clearMobileSelectionStability]);

  const isSentenceMode = globalSettings.sentenceMode;
  const sentenceAudioRepeats = globalSettings.sentenceAudioRepeats || 1;
  const sentenceTtsEnabled = globalSettings.sentenceTtsEnabled ?? false;
  const sentenceTtsRate = globalSettings.sentenceTtsRate ?? 1;
  const canUseSentenceTts = isSpeechSynthesisSupported();
  const readingDensity = globalSettings.readingDensity || 'balanced';
  const showWordInfoPanel = globalSettings.showWordInfoPanel ?? true;

  const hasActiveTextSelection = useCallback(() => {
    const selection = window.getSelection();
    return Boolean(selection && !selection.isCollapsed && selection.toString().trim());
  }, []);

  const {
    lastBookmarkedIndex,
    bookmarksReady,
    isBookmarked,
    toggleBookmarkForIndex,
    handleSentenceContextMenu
  } = useReaderBookmarks({ textId, isMobile, hasActiveTextSelection });

  const handleSentenceProgressApplied = useCallback(
    (initialSegmentIndex: number, credited: number[], preserveInitialCursor: boolean, coverage?: SentenceSourceCoverage) => {
      if (!sentenceReads.navigatedBeforeRestore) {
        sentenceReads.firstVisible = null;
        sentenceReads.restored = preserveInitialCursor ? { index: initialSegmentIndex, credited } : null;
        setCurrentSegmentIndex(initialSegmentIndex);
      }
      addSentenceCredits(credited, coverage);
    },
    [addSentenceCredits, sentenceReads]
  );

  const {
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
    nextTextId,
    isLastBookPart,
    isAudioLesson,
    setIsAudioLesson,
    displayMode,
    setDisplayMode,
    audioSrc,
    setAudioSrc,
    srtLines,
    subtitlesUnavailable,
    retrySubtitles,
    sentenceSourceReady,
    sentenceProgressLoaded
  } = useReaderState({
    textId,
    fetchReaderVocabularyRef,
    onSentenceProgressApplied: handleSentenceProgressApplied,
    autoTranslateTriggeredRef,
    autoTranslateTextIdRef
  });

  const hasAudioTranscript = isAudioLesson && !!text?.hasSrtContent;

  const readingUiMode = isAudioLesson
    ? 'classic'
    : (globalSettings.readingUiMode === 'modern' ? 'modern' : 'classic');
  const lookupSentenceIndex = isSentenceMode ? currentSegmentIndex : null;
  const lookupGeneration = useMemo(() => ({
    textId, content: text?.content, languageConfig, displayMode, readingUiMode, lookupSentenceIndex,
  }), [textId, text?.content, languageConfig, displayMode, readingUiMode, lookupSentenceIndex]);
  const markReaderSelection = useReaderSelectionMarker(textContentRef, lookupGeneration);
  const isLookupSheetOpen = isMobile && isWordPanelOpen && lookupOpenGeneration === lookupGeneration;
  const getHoveredWordTerm = useCallback(() => {
    const target = hoveredWordTermRef.current;
    return target?.generation === lookupGeneration ? target.term : null;
  }, [lookupGeneration]);

  useEffect(() => {
    currentTextIdForSummaryRef.current = text?.textId ?? null;
    setShowSummaryPopup(false);
    setSummaryText('');
    setSummaryError('');
  }, [text?.textId]);

  // Scroll to the most recently bookmarked sentence once per text load, after
  // the synced bookmarks arrive (a bookmark made on another device counts).
  // bookmarksReady is per text, so after "Next lesson" (the reader stays
  // mounted) it can't fire early against the previous lesson's DOM.
  // The ref guard prevents re-scrolling on re-renders (translations, word state
  // updates) within the same load — only the first ready frame fires a scroll.
  const scrolledForTextIdRef = useRef<string | number | null>(null);
  useEffect(() => {
    if (loading || !text || !textId || !bookmarksReady || isSentenceMode || (hasAudioTranscript && displayMode === 'audio')) return;
    if (scrolledForTextIdRef.current === textId) return;
    const container = textContentRef.current;
    if (!container) return;
    const idx = lastBookmarkedIndex;
    if (idx == null) return;
    const frame = requestAnimationFrame(() => {
      const el = container.querySelector(
        `[data-sentence-index="${idx}"]`
      ) as HTMLElement | null;
      if (el) {
        scrolledForTextIdRef.current = textId;
        el.scrollIntoView({ block: 'center', behavior: getScrollBehavior() });
      }
    });
    return () => cancelAnimationFrame(frame);
  }, [loading, text, textId, bookmarksReady, lastBookmarkedIndex, isSentenceMode, hasAudioTranscript, displayMode]);

  const applyTranslationToDisplayedWord = useCallback(
    (term: string, translationText: string) => {
      setDisplayedWord(prev =>
        prev && prev.term === term ? { ...prev, translation: translationText } : prev
      );
    },
    []
  );

  const {
    translation,
    setTranslation,
    isTranslating,
    setIsTranslating,
    wordTranslationError,
    setWordTranslationError,
    triggerAutoTranslation,
    appendAutoTranslation,
    cancelInflight: cancelInflightTranslation
  } = useWordTranslation({
    text,
    globalSettings,
    targetLanguageCode: translationTargetLanguageCode,
    applyTranslationToDisplayedWord
  });

  const {
    audioRef,
    audioCurrentTimeRef,
    currentSrtLineId,
    setCurrentSrtLineId,
    isAudioPlaying,
    isSpeakingSentence,
    setIsSpeakingSentence,
    isSpeakingWord,
    setIsSpeakingWord,
    segmentPlaybackRequest,
    setSegmentPlaybackRequest,
    audioDrivenSentenceSyncRef,
    lastAutoSegmentPlaybackKeyRef,
    skipInitialAudioLessonSegmentPlaybackRef,
    pauseAudioPlayback,
    resetAudioSyncTargets,
    handleAudioPlaybackStateChange,
    handleAudioSeek,
    handleLineClick,
    handleAudioTimeUpdate
  } = useReaderAudioSync({
    isAudioLesson,
    isSentenceMode,
    isMobile,
    displayMode,
    srtLines,
    currentSegmentIndex,
    setCurrentSegmentIndex,
    listRef
  });

  const togglePlaybackRef = useRef<(() => void) | null>(null);
  const isAudioPlayingRef = useRef(isAudioPlaying);
  isAudioPlayingRef.current = isAudioPlaying;
  const sentenceAudioRepeatsRef = useRef(sentenceAudioRepeats);
  sentenceAudioRepeatsRef.current = sentenceAudioRepeats;

  const previousLoadedTextIdRef = useRef<string | undefined>(textId);
  useEffect(() => {
    if (previousLoadedTextIdRef.current === textId) return;
    previousLoadedTextIdRef.current = textId;
    setCurrentSegmentIndex(0);
    setSegmentTranslations({});
    setSegmentExplanations({});
    setTranslatingSegmentKeys({});
    setExplainingSegmentKeys({});
    failedSegmentTranslationsRef.current.clear();
    failedSegmentExplanationsRef.current.clear();
    setVisibleTranslationIndex(null);
    setVisibleExplanationIndex(null);
    setCreditedSegmentIndices([]);
    setSourceCoverage(null);
    setActivePhraseSelection(null);
    setSegmentPlaybackRequest(null);
    resetAudioSyncTargets();
    lastAutoSegmentPlaybackKeyRef.current = '';
    skipInitialAudioLessonSegmentPlaybackRef.current = true;
    pendingModeEntryFromIndexRef.current = null;
  }, [
    textId,
    resetAudioSyncTargets,
    setSegmentPlaybackRequest,
    lastAutoSegmentPlaybackKeyRef,
    skipInitialAudioLessonSegmentPlaybackRef
  ]);

  const previousTranslationTargetLangRef = useRef(translationTargetLanguageCode);
  useEffect(() => {
    if (previousTranslationTargetLangRef.current === translationTargetLanguageCode) return;
    previousTranslationTargetLangRef.current = translationTargetLanguageCode;
    setSegmentTranslations({});
    setSegmentExplanations({});
    failedSegmentTranslationsRef.current.clear();
    failedSegmentExplanationsRef.current.clear();
    setVisibleTranslationIndex(null);
    setVisibleExplanationIndex(null);
  }, [translationTargetLanguageCode]);

  const focusSentenceIndexFromNode = useCallback((node: Node | null) => {
    const container = textContentRef.current;
    let currentNode: Node | null = node;
    while (currentNode && currentNode !== container) {
      if (currentNode.nodeType === Node.ELEMENT_NODE) {
        const element = currentNode as HTMLElement;
        if (element.classList?.contains('sentence')) {
          if (hasAudioTranscript) return;
          const sentenceIndex = Number(element.getAttribute('data-sentence-index'));
          if (Number.isInteger(sentenceIndex) && sentenceIndex >= 0) {
            setCurrentSegmentIndex(sentenceIndex);
          }
          return;
        }
        if (element.classList?.contains('srt-line')) {
          const lineIdAttr = element.id || '';
          if (lineIdAttr.startsWith('srt-line-')) {
            const lineId = Number(lineIdAttr.slice('srt-line-'.length));
            if (Number.isInteger(lineId) && lineId >= 0) {
              const srtIndex = srtLines.findIndex(line => line.id === lineId);
              if (srtIndex !== -1) {
                setCurrentSegmentIndex(srtIndex);
              }
            }
          }
          return;
        }
      }
      currentNode = currentNode.parentNode;
    }
  }, [hasAudioTranscript, srtLines]);

  /** Max chars sent as sentenceContext to avoid huge payloads; backend may also limit. */
  const MAX_AI_CONTEXT_CHARS = 100000;

  const normalizeReaderText = (s: string | null | undefined): string => (s || '').replace(/\s+/g, ' ').trim();

  const clampContext = (t: string | null | undefined): string => {
    if (!t) return '';
    return t.length > MAX_AI_CONTEXT_CHARS ? t.slice(0, MAX_AI_CONTEXT_CHARS) : t;
  };

  const readSentenceContextFromNode = useCallback((node: Node | null) => {
    const container = textContentRef.current;
    const element = node instanceof Element ? node : node?.parentElement;
    const transcriptParagraph = element?.closest('.transcript-paragraph');
    if (transcriptParagraph && container?.contains(transcriptParagraph)) {
      const occurrence = element?.closest('.clickable-word');
      if (occurrence) {
        const sentence = sentenceAtReaderOccurrence(transcriptParagraph, occurrence, languageConfig,
          languageConfig?.code || languageConfig?.languageCode || text?.languageCode);
        if (sentence) return clampContext(sentence);
      }
      return clampContext(normalizeReaderText(transcriptParagraph.textContent));
    }
    let currentNode: Node | null = node;
    while (currentNode) {
      if (
        currentNode.nodeType === Node.ELEMENT_NODE &&
        (currentNode as HTMLElement).matches?.('.sentence, .sentence-mode-text, .srt-line, .reader-title-line')
      ) {
        const text = normalizeReaderText(currentNode.textContent);
        return text ? clampContext(text) : '';
      }
      if (currentNode === container) break;
      currentNode = currentNode.parentNode;
    }
    return '';
  }, [languageConfig, text?.languageCode]);

  const setHoveredWordTerm = useCallback((term: string | null, node?: HTMLElement) => {
    hoveredWordTermRef.current = term ? {
      term, generation: lookupGeneration, sentenceContext: node ? readSentenceContextFromNode(node) : '',
    } : null;
  }, [lookupGeneration, readSentenceContextFromNode]);

  /**
   * Context for AI selection translation: prefer one .sentence, then a block (paragraph / group),
   * then full reader column, then the selection itself (so large / multi-sentence highlights still use AI).
   */
  const buildAiSelectionContext = useCallback((range: Range | null, container: HTMLElement | null, selectedText: string) => {
    if (!range || !container) {
      return clampContext(normalizeReaderText(selectedText));
    }

    let node: Node | null = range.commonAncestorContainer;
    if (node?.nodeType === Node.TEXT_NODE) {
      node = node.parentNode;
    }

    const transcriptParagraph = node instanceof Element ? node.closest('.transcript-paragraph') : null;
    if (transcriptParagraph && container.contains(transcriptParagraph)) {
      return clampContext(normalizeReaderText(transcriptParagraph.textContent));
    }

    let walk: Node | null = node;
    while (walk && walk !== container) {
      if (walk.nodeType === Node.ELEMENT_NODE && (walk as HTMLElement).classList?.contains('sentence')) {
        const t = normalizeReaderText(walk.textContent);
        if (t) return clampContext(t);
      }
      walk = walk.parentNode;
    }

    const blockClassHints = [
      'reading-block',
      'reader-paragraph',
      'reader-title-block',
      'reading-block-group',
      'text-content',
      'sentence-mode-text',
      'sentence-mode-card',
      'audio-transcript-container',
      'srt-line',
      'reader-title-line'
    ];
    walk = node;
    while (walk && walk !== container) {
      if (walk.nodeType === Node.ELEMENT_NODE && (walk as HTMLElement).classList) {
        for (const cls of blockClassHints) {
          if ((walk as HTMLElement).classList.contains(cls)) {
            const t = normalizeReaderText(walk.textContent);
            if (t) return clampContext(t);
          }
        }
      }
      walk = walk.parentNode;
    }

    const full = normalizeReaderText(container.textContent);
    if (full) return clampContext(full);

    return clampContext(normalizeReaderText(selectedText));
  }, []);


  // --- Helper Functions & Memoized Values (Define BEFORE useEffects that use them) ---

  // Reader toolbar settings apply at once and are saved to the server in the background.
  const saveSettings = useSettingsSaver(updateSetting);
  const saveAppearance = useReaderReflow(textContentRef, globalSettings, saveSettings);

  const handleLineSpacingChange = (newSpacing: number | string) => {
    const numericSpacing = parseFloat(String(newSpacing));
    if (!isNaN(numericSpacing)) {
      document.body.style.setProperty('--reading-line-height', numericSpacing.toString()); // Apply immediately
      saveAppearance({ lineSpacing: numericSpacing });
    }
  };

  const handleParagraphSpacingChange = (newSpacing: number | string) => {
    const numeric = parseFloat(String(newSpacing));
    if (!isNaN(numeric)) {
      document.body.style.setProperty('--reader-paragraph-spacing', numeric + 'em');
      saveAppearance({ paragraphSpacing: numeric });
    }
  };

  const setReadingDensity = useCallback((nextValue: string) => {
    saveAppearance({ readingDensity: nextValue });
  }, [saveAppearance]);

  const setReaderContentWidth = useCallback((nextValue: number) => {
    saveAppearance({ readerContentWidth: nextValue });
  }, [saveAppearance]);

  const setShowWordInfoPanel = useCallback((nextValue: boolean) => {
    saveSettings({ showWordInfoPanel: nextValue });
  }, [saveSettings]);

  const setShowDesktopLessonControls = useCallback((nextValue: boolean | ((prev: boolean) => boolean)) => {
    const val = typeof nextValue === 'function' ? nextValue(globalSettings.showDesktopLessonControls ?? true) : nextValue;
    saveSettings({ showDesktopLessonControls: val });
  }, [saveSettings, globalSettings.showDesktopLessonControls]);

  const setReaderParagraphIndent = useCallback((nextValue: boolean) => {
    saveAppearance({ readerParagraphIndent: nextValue });
  }, [saveAppearance]);

  const setReaderTextAlignment = useCallback((nextValue: string) => {
    saveAppearance({ readerTextAlignment: nextValue });
  }, [saveAppearance]);

  const setSentenceModeEnabled = useCallback((nextValue: boolean) => {
    saveSettings({ sentenceMode: nextValue });
  }, [saveSettings]);

  const setSentenceAudioRepeats = useCallback((updater: number | ((prev: number) => number)) => {
    const nextValue = typeof updater === 'function'
      ? updater(sentenceAudioRepeats)
      : updater;
    saveSettings({ sentenceAudioRepeats: Math.max(1, Math.min(10, nextValue)) });
  }, [sentenceAudioRepeats, saveSettings]);

  const setSentenceTtsEnabled = useCallback((nextValue: boolean) => {
    saveSettings({ sentenceTtsEnabled: nextValue });
    if (!nextValue) {
      cancelSpeech();
      setIsSpeakingSentence(false);
      setIsSpeakingWord(false);
    }
  }, [setIsSpeakingSentence, setIsSpeakingWord, saveSettings]);

  const setSentenceTtsRate = useCallback((updater: number | ((prev: number) => number)) => {
    const nextValue = typeof updater === 'function'
      ? updater(sentenceTtsRate)
      : updater;
    saveSettings({ sentenceTtsRate: Math.max(0.5, Math.min(1.5, Number(nextValue.toFixed(1)))) });
  }, [sentenceTtsRate, saveSettings]);

  const setTextFont = useCallback((textFont: string) => {
    saveAppearance({ textFont });
  }, [saveAppearance]);

  const setTextSize = useCallback((nextValue: number) => {
    saveAppearance({ textSize: Math.max(MIN_READER_TEXT_SIZE, Math.min(MAX_READER_TEXT_SIZE, nextValue)) });
  }, [saveAppearance]);

  const setLeftPanelWidth = useCallback((nextValue: number) => {
    saveAppearance({ leftPanelWidth: nextValue });
  }, [saveAppearance]);

  const resetReadingAppearance = useCallback(() => {
    saveAppearance(DEFAULT_READER_APPEARANCE);
  }, [saveAppearance]);

  const lookupTerm = useCallback((term: string) => lowercaseLookupTerm(
    term, languageConfig?.code || languageConfig?.languageCode || text?.languageCode
  ), [languageConfig?.code, languageConfig?.languageCode, text?.languageCode]);
  const onMutationTranslationSaved = useCallback((target: WordStatusTarget, savedTranslation: string) => {
    const panel = panelWordRef.current;
    if (!panel || (panel.wordId && target.word?.wordId
      ? Number(panel.wordId) !== target.word.wordId
      : lookupTerm(panel.term ?? '') !== lookupTerm(target.term))) return;
    const baseline = panelTranslationBaselineRef.current;
    setTranslation(current => current === (baseline?.value ?? target.word?.translation ?? '') ? savedTranslation : current);
    panelTranslationBaselineRef.current = { term: target.term, value: savedTranslation };
  }, [lookupTerm, setTranslation]);
  const handleTranslationValueChange = useCallback((value: string) => {
    translationEditRef.current = { term: displayedWord?.term || selectedWord, value };
    setTranslation(value);
  }, [displayedWord?.term, selectedWord, setTranslation]);
  const {
    mutate: mutateWordStatus, saveTranslation: saveWordTranslation, retry: retryWordStatus, retire: retireWordStatus, states: wordStatusStates,
    announcement: wordStatusAnnouncement, reconcileWords, reconcileServerWords, version: wordStatusVersion,
  } = useWordStatusMutations({
    generation: `${textId ?? ''}:${text?.content ?? ''}`,
    languageId: text?.languageId ?? text?.languageCode ?? '', lookupTerm,
    setWords, setDisplayedWord, onTranslationSaved: onMutationTranslationSaved,
    create: createWord, update: updateWord,
  });
  const wordStatusReconciliationRef = useRef({ reconcileWords, version: wordStatusVersion });
  wordStatusReconciliationRef.current = { reconcileWords, version: wordStatusVersion };
  const activeVocabularyChapter = useRef<ReaderText | null>(null);
  useEffect(() => {
    activeVocabularyChapter.current = text;
    return () => {
      activeVocabularyChapter.current = null;
      activeVocabularyReloadControllerRef.current?.abort();
      activeVocabularyReloadControllerRef.current = null;
    };
  }, [text]);
  useEffect(() => {
    setTranslatingUnknown(false);
    setIsMarkingAll(false);
    completionIntentBusy.current = false;
    setCompleting(false);
  }, [textId]);

  const fetchReaderVocabulary = useCallback(async (
    chapter: ReaderText,
    shouldApply: () => boolean = () => true,
    externalSignal?: AbortSignal
  ) => {
    if (!chapter.languageId) return;
    const session = offlineSessionRevision();
    const controller = new AbortController();
    const abort = () => controller.abort();
    if (externalSignal?.aborted) {
      controller.abort();
      return;
    }
    externalSignal?.addEventListener('abort', abort, { once: true });
    const stopSession = subscribeOfflineEvent('session-ended', abort);
    const scopedAbort = withAccountAbort(controller.signal);
    const requestSignal = scopedAbort.signal ?? controller.signal;
    const isStillActive = () =>
      shouldApply() && offlineSessionRevision() === session && !requestSignal.aborted;
    const readOwner = wordStatusReconciliationRef.current;
    const readVersion = readOwner.version();
    const request = (path: string, extraHeaders?: Record<string, string>) => fetchAccountStudyResponse(path, noStore => fetch(API_URL + path, {
      credentials: 'include',
      headers: { Accept: 'application/json', 'X-Requested-With': 'XMLHttpRequest', ...extraHeaders, ...accountHeaders() },
      ...(noStore ? { cache: 'no-store' as const } : {}),
      signal: requestSignal
    }));
    let unauthorized = false;
    let loadedSuccessfully = false;
    try {
      const languageUrl = `/words/language/${chapter.languageId}?skipSort=true`;
      const baseCode = chapter.languageCode?.trim().toLowerCase().split(/[-_]/, 1)[0];
      let vocabulary: Word[] | undefined;
      if (baseCode === 'pt' && chapter.textId != null && chapter.studyRevision && !chapter.segmentationProfile) {
        const revision = `?revision=${encodeURIComponent(chapter.studyRevision)}`;
        let response: Response | undefined;
        try {
          response = await request(`/texts/${chapter.textId}/reader-vocabulary${revision}`);
        } catch {
          if (requestSignal.aborted) return;
          /* The legacy URL may still be cached when this request cannot reach the server. */
        }
        if (response && (response.status === 401 || response.status === 409)) {
          const body = response.status === 409 && typeof response.json === 'function'
            ? await response.json().catch(() => undefined)
            : undefined;
          checkSessionResponse(response.status, body);
        }
        if (response?.status === 401) {
          clearLanguageVocabularyCache();
          unauthorized = true;
          if (isStillActive()) handleUnauthorized();
          return;
        }
        if (response?.ok) {
          try {
            const parsed: unknown = await response.json();
            if (Array.isArray(parsed)) vocabulary = parsed as Word[];
          } catch {
            /* Fall back to the full language vocabulary if the scoped payload is unreadable. */
          }
        }
        // Fall back for a pre-upgrade API, a cached revision that differs from the
        // server, a transient 5xx, or an offline chapter with only the old language cache available.
        if (!vocabulary && response && response.status !== 404 && response.status !== 409
          && response.status < 500 && navigator.onLine !== false && !response.ok) {
          throw new Error('Failed to fetch reader vocabulary');
        }
      }
      if (!isStillActive()) return;
      if (!vocabulary) {
        const cached = getCachedLanguageVocabulary(chapter.languageId, session);
        const cacheGen = vocabularyCacheGeneration();
        const response = await request(
          languageUrl,
          cached?.etag ? { 'If-None-Match': cached.etag } : undefined
        );
        if (response.status === 401 || response.status === 409) {
          const body = response.status === 409 && typeof response.json === 'function'
            ? await response.json().catch(() => undefined)
            : undefined;
          checkSessionResponse(response.status, body);
        }
        if (response.status === 401) {
          clearLanguageVocabularyCache();
          unauthorized = true;
          if (isStillActive()) handleUnauthorized();
          return;
        }
        const responseEtag = response.headers?.get?.('etag')?.trim();
        if (response.status === 304 && cached) {
          vocabulary = cached.words;
          if (responseEtag && isStillActive()) {
            setCachedLanguageVocabulary(chapter.languageId, responseEtag, cached.words, session, cacheGen);
          }
        } else {
          if (!response.ok) throw new Error('Failed to fetch reader vocabulary');
          const parsed: unknown = await response.json();
          if (!Array.isArray(parsed)) throw new Error('Invalid reader vocabulary payload');
          vocabulary = parsed as Word[];
          if (responseEtag && isStillActive()) {
            setCachedLanguageVocabulary(chapter.languageId, responseEtag, vocabulary, session, cacheGen);
          } else if (!responseEtag && isStillActive()) {
            invalidateLanguageVocabularyCache(chapter.languageId);
          }
        }
      }
      if (!isStillActive()) return;
      setWords(current => {
        const latest = wordStatusReconciliationRef.current;
        return latest.reconcileWords(vocabulary, current, latest.version === readOwner.version ? readVersion : 0);
      });
      loadedSuccessfully = true;
    } catch (error) {
      if (!requestSignal.aborted && isStillActive()) {
        console.error('Error fetching reader vocabulary:', error);
      }
    } finally {
      scopedAbort.release();
      externalSignal?.removeEventListener('abort', abort);
      stopSession();
      if (!unauthorized && isStillActive()) {
        if (loadedSuccessfully) setVocabularyLoaded(true);
        setLanguageWordsLoaded(true);
      }
    }
  }, [setWords, setLanguageWordsLoaded, setVocabularyLoaded]);
  fetchReaderVocabularyRef.current = fetchReaderVocabulary;
  const bulkWordsReady = vocabularyLoaded && languageConfigLoaded;
  // After a batch save the response carries the saved rows, so only those change in the word
  // list; reloading the whole language (tens of thousands of words) took seconds. An API that
  // doesn't send them yet (mid-deploy) reloads the reader's vocabulary.
  const applySavedWords = useCallback(async (
    saved: AddTermsBatchResult | null | undefined,
    chapter: ReaderText | null = text,
    isCurrentChapter?: () => boolean
  ) => {
    const session = offlineSessionRevision();
    const navSeq = chapterNavSeqRef.current;
    const checkCurrent = isCurrentChapter ?? (() =>
      chapter !== null
      && activeVocabularyChapter.current === chapter
      && String(activeTextIdRef.current ?? '') === String(chapter.textId ?? '')
      && chapterNavSeqRef.current === navSeq
      && offlineSessionRevision() === session);
    if (!checkCurrent() || !chapter) return;
    invalidateLanguageVocabularyCache(chapter.languageId);
    const savedWords = saved?.words;
    if (Array.isArray(savedWords)) {
      setWords(prev => reconcileWords(
        mergeSavedWords(prev, savedWords, languageConfig?.code || languageConfig?.languageCode || chapter.languageCode),
        prev,
        wordStatusVersion()
      ));
    } else {
      activeVocabularyReloadControllerRef.current?.abort();
      const reloadController = new AbortController();
      activeVocabularyReloadControllerRef.current = reloadController;
      await fetchReaderVocabulary(chapter, checkCurrent, reloadController.signal);
      if (activeVocabularyReloadControllerRef.current === reloadController) {
        activeVocabularyReloadControllerRef.current = null;
      }
    }
  }, [setWords, fetchReaderVocabulary, languageConfig?.code, languageConfig?.languageCode, text, reconcileWords, wordStatusVersion]);

  // --- Optimized Data Structures ---
  useSyncedWordIdentities(text?.textId, words, lookupTerm, setWords, setDisplayedWord, {
    reconcileServerWords, hasQueuedStatuses: wordStatusStates.some(state => state.queuedOffline || state.conflictId !== undefined),
  });
  const foldTerm = useCallback((term: string) => foldLookupTerm(
    term, languageConfig?.code || languageConfig?.languageCode || text?.languageCode
  ), [languageConfig?.code, languageConfig?.languageCode, text?.languageCode]);
  // 1. Create a Map for O(1) word lookups
  const wordMap = useMemo<Map<string, Word>>(() => {
    const map = new Map<string, Word>();
    words.forEach(w => {
      if (!w.term) return;
      const key = lookupTerm(w.term);
      const existing = map.get(key);
      const existingTracked = existing ? ((existing.status ?? 0) > 0 || !!existing.translation) : false;
      const candidateTracked = (w.status ?? 0) > 0 || !!w.translation;
      if (!existing || !existingTracked || candidateTracked) {
        map.set(key, w);
      }
    });
    words.forEach(w => {
      if (!w.term) return;
      const folded = foldTerm(w.term);
      const existing = map.get(folded);
      const existingTracked = existing ? ((existing.status ?? 0) > 0 || !!existing.translation) : false;
      const candidateTracked = (w.status ?? 0) > 0 || !!w.translation;
      if (!existing || (!existingTracked && candidateTracked)) {
        map.set(folded, w);
      }
    });
    return map;
  }, [words, lookupTerm, foldTerm]);

  const koreanWordLookup = useMemo(() => isKoreanLanguageCode(
    languageConfig?.code || languageConfig?.languageCode || text?.languageCode
  ) ? createKoreanLookup(words.filter(word => word.term), word => lookupTerm(word.term!)) : null,
  [words, lookupTerm, languageConfig?.code, languageConfig?.languageCode, text?.languageCode]);

  const isFrenchLookupLanguage = ['fr', 'it', 'ca'].includes(
    (languageConfig?.code || languageConfig?.languageCode || text?.languageCode || '')
      .trim().toLowerCase().replace(/_/g, '-').split('-')[0]
  );

  // 2. Pre-calculate and sort phrases once
  const knownPhrases = useMemo(() => {
    // Hook state can publish words/config before the dictionary is available.
    // Keep the loading/error UI renderable without invoking the pinned tokenizer.
    if (loading || error ||
      (languageConfig?.parserType === 'jieba-v1' && !isChineseSegmentationReady()) ||
      (languageConfig?.parserType === 'thai-dict-v1' && !isThaiSegmentationReady())) return [];
    return words
      .filter(w => w.term && (w.term.includes(' ') || ((languageConfig?.parserType === 'jieba-v1' || languageConfig?.parserType === 'tinysegmenter-ja-v1' || languageConfig?.parserType === 'thai-dict-v1') &&
        ((w.status ?? 0) > 0 || !!w.translation) && extractWords(w.term, languageConfig).length > 1)))
      .sort((a, b) => (b.term?.length ?? 0) - (a.term?.length ?? 0));
  }, [words, languageConfig, loading, error]);

  const getWordData = useCallback((word: string | null | undefined) => {
    if (!word) return null;
    const exactKey = lookupTerm(word);
    // A legacy spelling owns its saved row; only an unambiguous Korean alias
    // may answer an exact miss. The rendered word and its offsets stay intact.
    const exact = koreanWordLookup ? resolveKoreanLookup(koreanWordLookup, exactKey)
      : resolveLookupTerm(exactKey, languageConfig?.code || languageConfig?.languageCode || text?.languageCode, wordMap);
    if (exact && (exact.status ?? 0) > 0) return exact;

    if (koreanWordLookup) {
      const matches = analyzeKoreanCandidates(exactKey)
        .map(candidate => resolveKoreanLookup(koreanWordLookup, candidate.lemma)).filter((row): row is Word => row !== null);
      const tracked = matches.find(row => (row.status ?? 0) > 0);
      if (tracked) return tracked;
      if (!exact && matches.length) return matches[0];
    }
    return exact;
  }, [wordMap, lookupTerm, koreanWordLookup, languageConfig?.code, languageConfig?.languageCode, text?.languageCode]);

  const getBulkWordCandidates = useCallback((rawWords: string[]) => {
    const seenSavedRows = new Set<Word>();
    const seenNewKoreanForms = new Set<string>();
    return [...new Set(rawWords.map(lookupTerm))].flatMap(key => {
      const saved = getWordData(key);
      if (!saved && isPureNumericToken(key)) return [];
      if (koreanWordLookup) {
        const analysis = analyzeKoreanCandidates(key)[0];
        const targetTerm = analysis ? saved?.term || analysis.lemma : key;
        const canonical = composeKoreanLookupText(targetTerm);
        if (!saved && (koreanWordLookup.exact.has(targetTerm) || koreanWordLookup.canonical.has(canonical))) {
          throw new Error(`Ambiguous Korean vocabulary for "${targetTerm}". Resolve the conflicting saved entries before using bulk actions.`);
        }
        if (saved) {
          if (seenSavedRows.has(saved)) return [];
          seenSavedRows.add(saved);
        } else {
          if (seenNewKoreanForms.has(canonical)) return [];
          seenNewKoreanForms.add(canonical);
        }
        return [{ key: targetTerm, saved }];
      }
      if (isFrenchLookupLanguage && saved?.term) {
        // Several whole elisions can resolve to one saved suffix. Bulk writes
        // must keep that row's identity rather than recreate each surface form.
        if (seenSavedRows.has(saved)) return [];
        seenSavedRows.add(saved);
        return [{ key: lookupTerm(saved.term), saved }];
      }
      return [{ key, saved }];
    });
  }, [getWordData, koreanWordLookup, lookupTerm, isFrenchLookupLanguage]);

  const getWordStyle = useCallback((wordStatus: number | null | undefined) => {
    const baseStyle = { cursor: 'pointer', padding: 'var(--reader-word-padding, 2px) 0', margin: '0 2px', borderRadius: '3px', transition: 'all 0.2s' };
    // Suppress highlights until full language words have loaded to avoid flash of "new" status
    if (!languageWordsLoaded) return { ...baseStyle, backgroundColor: 'transparent', color: 'inherit' };
    // Use globalSettings from context
    if (!globalSettings?.highlightKnownWords && wordStatus === 5) return { ...baseStyle, backgroundColor: 'transparent', color: 'inherit' };
    if (wordStatus === 5) return { ...baseStyle, backgroundColor: 'transparent', color: 'inherit' };
    // Ignored words render as plain text, like Known
    if (wordStatus === 6) return { ...baseStyle, backgroundColor: 'transparent', color: 'inherit' };
    const statusStyles: Record<number, { backgroundColor: string; color: string }> = {
      0: { backgroundColor: 'var(--status-0-color, #e0e0e0)', color: '#000' },
      1: { backgroundColor: 'var(--status-1-color, #ff6666)', color: '#000' },
      2: { backgroundColor: 'var(--status-2-color, #ff9933)', color: '#000' },
      3: { backgroundColor: 'var(--status-3-color, #ffdd66)', color: '#000' },
      4: { backgroundColor: 'var(--status-4-color, #99dd66)', color: '#000' },
    };
    return { ...baseStyle, ...(statusStyles[wordStatus ?? 0] || statusStyles[0]) };
  }, [languageWordsLoaded, globalSettings?.highlightKnownWords]); // Use globalSettings from context

  const handleWordClick = useCallback((
    word: string,
    options: { skipAutoTranslate?: boolean; preserveLastHandledSelection?: boolean; selectionContext?: string; candidateLemma?: string } = {}
  ) => {
    const { skipAutoTranslate = false, preserveLastHandledSelection = false, selectionContext = '' } = options;
    clearPendingSelection();
    // A request still running for the previous word must not land in (or be saved from) this one.
    cancelInflightTranslation();
    if (!preserveLastHandledSelection) {
      lastHandledSelectionRef.current = '';
    }
    if (isAudioLesson && globalSettings.pauseOnWordClick) {
      pauseAudioPlayback();
      setSegmentPlaybackRequest(null);
    }
    const isKorean = isKoreanLanguageCode(
      languageConfig?.code || languageConfig?.languageCode || text?.languageCode
    );
    const lemmaCandidates = isKorean ? analyzeKoreanCandidates(word) : [];
    const exactWord = options.candidateLemma && koreanWordLookup
      ? resolveKoreanLookup(koreanWordLookup, options.candidateLemma) : getWordData(word);
    const analysis = lemmaCandidates.find(candidate => candidate.lemma === (options.candidateLemma || exactWord?.term)) || lemmaCandidates[0];
    const lemma = options.candidateLemma || ((exactWord?.status ?? 0) > 0 ? exactWord!.term : analysis?.lemma) || word;
    const particleBadge = analysis?.particle ? `+ ${analysis.particle} (${analysis.particleType})` : undefined;
    const existingWord = isKorean && analysis && exactWord?.term !== lemma && (exactWord?.status ?? 0) === 0
      ? koreanWordLookup ? resolveKoreanLookup(koreanWordLookup, lemma) : null
      : exactWord;

    translationEditRef.current = null;
    panelTranslationBaselineRef.current = { term: existingWord?.term || lemma, value: existingWord?.translation || '' };

    setSelectedWord(lemma);
    setSelectedWordAiContext(selectionContext);
    setProcessingWord(false);
    setWordTranslationError('');
    if (isMobile) {
      setLookupOpenGeneration(lookupGeneration);
      setIsWordPanelOpen(true);
      setShowMobileHeader(false);
      setShowMoreControls(false);
    }
    if (existingWord) {
      setDisplayedWord({
        ...existingWord,
        term: existingWord.term ?? lemma,
        surface: word,
        particleBadge,
        lemmaCandidates,
        translation: existingWord.translation ?? undefined
      });
      setTranslation(existingWord.translation || '');
      if (!existingWord.translation && !skipAutoTranslate) triggerAutoTranslation(existingWord.term || lemma, { sentenceContext: selectionContext, mode: 'word' });
    } else {
      const newWord = {
        term: lemma,
        surface: word,
        particleBadge,
        lemmaCandidates,
        status: 0,
        translation: '',
        isNew: true
      };
      setDisplayedWord(newWord);
      setTranslation('');
      if (!skipAutoTranslate) triggerAutoTranslation(lemma, { sentenceContext: selectionContext, mode: 'word' });
    }
  }, [clearPendingSelection, cancelInflightTranslation, getWordData, koreanWordLookup, globalSettings.pauseOnWordClick, isAudioLesson, triggerAutoTranslation, setSelectedWord, setTranslation, setWordTranslationError, setDisplayedWord, isMobile, pauseAudioPlayback, setSegmentPlaybackRequest, languageConfig?.code, languageConfig?.languageCode, text?.languageCode, lookupGeneration]); // Dependencies using globalSettings don't need it listed if context handles updates

  // Removed handleTextSelection as selection is now handled by onMouseUp on the container

  // --- Native Text Selection Logic ---
  const getSelectionDetails = useCallback(() => {
    const selection = window.getSelection();
    if (!selection || selection.isCollapsed || !textContentRef.current || selection.rangeCount === 0) {
      return null;
    }

    let range;
    try {
      range = selection.getRangeAt(0);
    } catch (e) {
      console.warn('Could not get selection range', e);
      return null;
    }

    const container = textContentRef.current;
    const anchorNode = selection.anchorNode;
    const focusNode = selection.focusNode;
    if (!anchorNode || !focusNode) {
      return null;
    }

    if (!container.contains(range.commonAncestorContainer) || !container.contains(anchorNode) || !container.contains(focusNode)) {
      return null;
    }

    const selectedText = selection.toString();
    if (!selectedText.trim()) {
      return null;
    }

    return { selection, range, container, selectedText };
  }, []);

  const handleSelectedText = useCallback((selectedText: string, sentenceContext: string = '') => {
    if (!selectedText) {
      lastHandledSelectionRef.current = '';
      setSelectedWordAiContext('');
      return;
    }

    if (selectedText === lastHandledSelectionRef.current) {
      return;
    }

    lastHandledSelectionRef.current = selectedText;
    suppressWordClickUntilRef.current = Date.now() + 400;
    setTimeout(() => {
      const useAiContext = Boolean(sentenceContext && sentenceContext.trim());
      handleWordClick(selectedText, { skipAutoTranslate: useAiContext, preserveLastHandledSelection: true, selectionContext: sentenceContext });
      if (useAiContext) {
        triggerAutoTranslation(selectedText, { sentenceContext, mode: 'ai' });
      }
    }, 0);
  }, [handleWordClick, triggerAutoTranslation]);

  const handleSelectableWordClick = useCallback((event: React.MouseEvent, word: string, isPhrase: boolean = false) => {
    event.stopPropagation();
    if (Date.now() < suppressWordClickUntilRef.current || hasActiveTextSelection()) {
      return;
    }
    focusSentenceIndexFromNode(event.target as Node);
    const targetSpan = (event.target as HTMLElement | null)?.closest?.('.clickable-word') as HTMLElement | null;
    lookupReturnElementRef.current = targetSpan ? { element: targetSpan, generation: lookupGeneration } : null;
    const sentenceContext =
      readSentenceContextFromNode(event.target as Node) ||
      buildAiSelectionContext(null, targetSpan?.closest('.srt-line, .reader-title-line, .sentence-mode-text') as HTMLElement | null, word);
    if (!isPhrase && globalSettings.tooltipOnlyForSavedWords) {
      const existing = getWordData(word);
      // By status, not `isNew`: the API sets that on every saved word of status 1, and linking
      // stores unsaved words at status 0.
      if (existing && (existing.status ?? 0) > 0) {
        clearPendingSelection();
        return;
      }
    }
    if (targetSpan) {
      const phraseSelection = buildPhraseSelectionFromSpans(targetSpan, targetSpan, textContentRef.current, languageConfig, sentenceContext);
      setActivePhraseSelection(phraseSelection);
      markReaderSelection(phraseSelection?.spans?.slice(phraseSelection.startIndex, phraseSelection.endIndex + 1) ?? [targetSpan]);
    } else {
      setActivePhraseSelection(
        buildPhraseSelectionFromText(word, sentenceContext, languageConfig)
      );
      markReaderSelection([]);
    }
    handleWordClick(word, { selectionContext: sentenceContext });
  }, [clearPendingSelection, focusSentenceIndexFromNode, readSentenceContextFromNode, buildAiSelectionContext, handleWordClick, hasActiveTextSelection, getWordData, globalSettings.tooltipOnlyForSavedWords, languageConfig, lookupGeneration, markReaderSelection]);

  const handleSelectableWordTouchStart = useCallback(() => {
    selectableWordTouchStartRef.current = Date.now();
  }, []);

  const handleSelectableWordTouchEnd = useCallback(() => {
    const touchDuration = Date.now() - selectableWordTouchStartRef.current;
    if (touchDuration >= 250 || hasActiveTextSelection()) {
      suppressWordClickUntilRef.current = Date.now() + 600;
    }
  }, [hasActiveTextSelection]);

  const normalizeSelectedText = useCallback((rawText: string) => rawText.replace(/\s+/g, ' ').trim(), []);

  const processWordSelection = useCallback(() => {
    const selectionDetails = getSelectionDetails();
    if (!selectionDetails) {
      if (!isMobile) {
        lastHandledSelectionRef.current = '';
      }
      return;
    }

    const { selection, container } = selectionDetails;
    let { range, selectedText } = selectionDetails;
    const selectedSpans = getOverlappedWordSpans(range, container);
    const firstWord = selectedSpans[0];
    lookupReturnElementRef.current = firstWord ? { element: firstWord, generation: lookupGeneration } : null;
    const lastWord = selectedSpans[selectedSpans.length - 1];
    let prefix = '';
    let suffix = '';
    if (firstWord?.contains(range.startContainer)) {
      const before = document.createRange();
      before.selectNodeContents(firstWord);
      before.setEnd(range.startContainer, range.startOffset);
      prefix = before.toString();
    }
    if (lastWord?.contains(range.endContainer)) {
      const after = document.createRange();
      after.selectNodeContents(lastWord);
      after.setStart(range.endContainer, range.endOffset);
      suffix = after.toString();
    }
    if (prefix || suffix) {
      const backwards = selection.anchorNode === range.endContainer && selection.anchorOffset === range.endOffset;
      range = range.cloneRange();
      if (prefix) range.setStartBefore(firstWord);
      if (suffix) range.setEndAfter(lastWord);
      selectedText = prefix + selectedText + suffix;
      isAdjustingSelectionRef.current = true;
      try {
        if (backwards && typeof selection.setBaseAndExtent === 'function') {
          selection.setBaseAndExtent(range.endContainer, range.endOffset, range.startContainer, range.startOffset);
        } else {
          selection.removeAllRanges();
          selection.addRange(range);
        }
      } finally {
        Promise.resolve().then(() => { isAdjustingSelectionRef.current = false; });
      }
    }
    if (isMobile) {
      mobileSelectionPendingRef.current = false;
      mobileSelectionObservedRef.current = false;
      mobileSelectionWasActiveAtTouchStartRef.current = false;
      mobileTouchStartedRef.current = false;
      mobileTouchMovedRef.current = false;
      mobileSelectionInitialTextRef.current = '';
      mobileSelectionGrewRef.current = false;
      clearMobileSelectionRetry();
      clearMobileSelectionStability();
    }

    const cleanedRawText = normalizeSelectedText(selectedText);
    if (!cleanedRawText) {
      return;
    }

    // Snap partial words without trimming punctuation or restricting sentence/block boundaries.
    const sentenceContext = buildAiSelectionContext(range, container, cleanedRawText);
    const phraseSelection = selectedSpans.length > 0
      ? buildPhraseSelectionFromSpans(selectedSpans[0], selectedSpans[selectedSpans.length - 1], container, languageConfig, sentenceContext)
      : buildPhraseSelectionFromText(cleanedRawText, sentenceContext, languageConfig);
    setActivePhraseSelection(
      phraseSelection && buildPhraseSelectionText(phraseSelection, languageConfig) === cleanedRawText
        ? phraseSelection
        : null
    );
    markReaderSelection(selectedSpans);
    focusSentenceIndexFromNode(range.startContainer);
    if (isMobile) {
      mobileSelectionInitialTextRef.current = cleanedRawText;
    }
    handleSelectedText(cleanedRawText, sentenceContext);
  }, [focusSentenceIndexFromNode, getSelectionDetails, buildAiSelectionContext, handleSelectedText, isMobile, normalizeSelectedText, clearMobileSelectionRetry, clearMobileSelectionStability, languageConfig, lookupGeneration, markReaderSelection]);

  const scheduleWordSelection = useCallback((delayMs: number) => {
    clearPendingSelection();
    selectionDebounceRef.current = setTimeout(() => {
      selectionDebounceRef.current = null;
      processWordSelection();
    }, delayMs);
  }, [clearPendingSelection, processWordSelection]);

  const isInitialSingleWordMobilePress = useCallback(() => {
    if (
      !mobileTouchStartedRef.current ||
      !mobileSelectionObservedRef.current ||
      mobileSelectionWasActiveAtTouchStartRef.current ||
      mobileSelectionGrewRef.current
    ) {
      return false;
    }
    if (!mobileTouchMovedRef.current) {
      return true;
    }
    const currentRaw = window.getSelection()?.toString() || '';
    return extractWords(currentRaw, languageConfig).length <= 1;
  }, [languageConfig]);

  const handleWordSelection = useCallback(() => {
    if (!isMobile) {
      scheduleWordSelection(120);
      return;
    }

    if (isInitialSingleWordMobilePress()) {
      mobileTouchStartedRef.current = false;
      mobileSelectionPendingRef.current = false;
      clearMobileSelectionRetry();
      clearMobileSelectionStability();
      return;
    }

    mobileTouchStartedRef.current = false;
    mobileSelectionPendingRef.current = true;
    scheduleWordSelection(200);
    clearMobileSelectionRetry();
    mobileSelectionRetryRef.current = setTimeout(() => {
      if (mobileSelectionPendingRef.current) {
        processWordSelection();
      }
      if (mobileSelectionPendingRef.current) {
        mobileSelectionPendingRef.current = false;
      }
      mobileSelectionRetryRef.current = null;
    }, 550);
  }, [isMobile, scheduleWordSelection, isInitialSingleWordMobilePress, clearMobileSelectionRetry, clearMobileSelectionStability, processWordSelection]);

  useEffect(() => {
    return () => {
      clearPendingSelection();
      clearMobileSelectionPending();
      cancelInflightTranslation();
    };
  }, [clearPendingSelection, clearMobileSelectionPending, cancelInflightTranslation]);

  useEffect(() => {
    if (!isMobile) return undefined;

    const scheduleMobileStabilitySelection = () => {
      if (!mobileSelectionGrewRef.current) return;
      clearMobileSelectionStability();
      mobileSelectionStabilityRef.current = setTimeout(() => {
        mobileSelectionStabilityRef.current = null;
        if (!mobileSelectionObservedRef.current) {
          return;
        }
        mobileSelectionPendingRef.current = false;
        processWordSelection();
      }, 650);
    };

    // Clear the dedupe ref when the user collapses the selection, so the same
    // phrase can be re-selected later and re-trigger a translation.
    const handleSelectionChange = () => {
      if (isAdjustingSelectionRef.current) {
        return;
      }

      const selection = window.getSelection();
      if (!selection || selection.isCollapsed) {
        lastHandledSelectionRef.current = '';
        mobileSelectionObservedRef.current = false;
        mobileSelectionInitialTextRef.current = '';
        mobileSelectionGrewRef.current = false;
        clearMobileSelectionStability();
        return;
      }

      if (!textContentRef.current || selection.rangeCount === 0) {
        return;
      }

      let range;
      try {
        range = selection.getRangeAt(0);
      } catch {
        return;
      }

      const container = textContentRef.current;
      const anchorNode = selection.anchorNode;
      const focusNode = selection.focusNode;
      if (!anchorNode || !focusNode) return;
      if (
        !container.contains(range.commonAncestorContainer) ||
        !container.contains(anchorNode) ||
        !container.contains(focusNode)
      ) {
        return;
      }

      mobileSelectionObservedRef.current = true;

      const selectedText = normalizeSelectedText(selection.toString()) || selection.toString().trim();
      if (selectedText && selectedText === lastHandledSelectionRef.current) {
        return;
      }

      if (!mobileSelectionInitialTextRef.current) {
        mobileSelectionInitialTextRef.current = selectedText;
      } else if (selectedText && selectedText !== mobileSelectionInitialTextRef.current) {
        mobileSelectionGrewRef.current = true;
      }

      // iOS often suppresses touchend after the OS takes over native selection.
      // Once we've seen the selection grow past its initial long-press word, run
      // a stability timer that fires shortly after the user stops adjusting.
      if (mobileSelectionGrewRef.current) {
        scheduleMobileStabilitySelection();
      }

      if (!mobileSelectionPendingRef.current) {
        return;
      }

      scheduleWordSelection(60);
    };

    const isInteractiveUiTarget = (target: EventTarget | null): boolean => {
      if (!(target instanceof Element)) return false;
      return Boolean(
        target.closest(
          '.word-info-panel, .word-info-sheet, .modal, button, [role="button"], [role="dialog"], input, textarea, select'
        )
      );
    };

    const handleTouchStart = (event: TouchEvent) => {
      if (isInteractiveUiTarget(event.target)) {
        return;
      }
      const hadReaderSelection = Boolean(getSelectionDetails());
      const rawExisting = hadReaderSelection ? (window.getSelection()?.toString() || '') : '';
      const existingText = hadReaderSelection
        ? (normalizeSelectedText(rawExisting) || rawExisting.trim())
        : '';
      clearMobileSelectionPending();
      const touch = event.touches?.[0];
      mobileTouchStartPointRef.current = touch ? { x: touch.clientX, y: touch.clientY } : null;
      mobileTouchStartedRef.current = true;
      mobileTouchMovedRef.current = false;
      mobileSelectionWasActiveAtTouchStartRef.current = hadReaderSelection;
      mobileSelectionObservedRef.current = hadReaderSelection;
      mobileSelectionInitialTextRef.current = existingText;
      mobileSelectionGrewRef.current = false;
    };

    const handleTouchMove = (event: TouchEvent) => {
      if (isInteractiveUiTarget(event.target)) {
        return;
      }
      const startPoint = mobileTouchStartPointRef.current;
      const touch = event.touches?.[0];
      if (startPoint && touch) {
        const dx = touch.clientX - startPoint.x;
        const dy = touch.clientY - startPoint.y;
        if (Math.hypot(dx, dy) >= 10) {
          mobileTouchMovedRef.current = true;
        }
      } else {
        mobileTouchMovedRef.current = true;
      }
      // Keep the stability timer deferred while the user is actively moving their finger.
      if (mobileSelectionGrewRef.current) {
        scheduleMobileStabilitySelection();
      }
    };

    const handleTouchRelease = (event: TouchEvent) => {
      if (isInteractiveUiTarget(event.target)) {
        return;
      }

      const container = textContentRef.current;
      if (container && event.target instanceof Node && container.contains(event.target)) {
        return;
      }

      if (!mobileSelectionObservedRef.current) {
        return;
      }

      if (isInitialSingleWordMobilePress()) {
        mobileTouchStartedRef.current = false;
        return;
      }

      mobileTouchStartedRef.current = false;
      mobileSelectionPendingRef.current = true;
      scheduleWordSelection(60);
      clearMobileSelectionRetry();
      mobileSelectionRetryRef.current = setTimeout(() => {
        if (mobileSelectionPendingRef.current) {
          processWordSelection();
        }
        mobileSelectionPendingRef.current = false;
        mobileSelectionObservedRef.current = false;
        mobileSelectionRetryRef.current = null;
      }, 550);
    };

    document.addEventListener('selectionchange', handleSelectionChange);
    document.addEventListener('touchstart', handleTouchStart, true);
    document.addEventListener('touchmove', handleTouchMove, true);
    document.addEventListener('touchend', handleTouchRelease, true);
    document.addEventListener('touchcancel', handleTouchRelease, true);
    return () => {
      document.removeEventListener('selectionchange', handleSelectionChange);
      document.removeEventListener('touchstart', handleTouchStart, true);
      document.removeEventListener('touchmove', handleTouchMove, true);
      document.removeEventListener('touchend', handleTouchRelease, true);
      document.removeEventListener('touchcancel', handleTouchRelease, true);
    };
  }, [isMobile, getSelectionDetails, scheduleWordSelection, clearMobileSelectionPending, clearMobileSelectionRetry, clearMobileSelectionStability, processWordSelection, isInitialSingleWordMobilePress, normalizeSelectedText]);
  // --- End Native Text Selection Logic ---


  const processTextContent = useCallback((content: string | null | undefined): React.ReactNode[] => {
    if (!content) return [];

    // Apply language-aware character substitutions, then walk the
    // resulting text. Phrase matching runs at every position before
    // tokenization. Words are accumulated using the language's
    // wordCharacters + universal apostrophe/hyphen connector glue.
    // We re-consume words at each position rather than pre-tokenizing
    // so that a phrase ending mid-word still tokenizes the remainder
    // correctly. See `client/.../utils/readerText.js` for the spec.
    const { processed, coreRegex, wordEnds } = prepareLanguageContext(content, languageConfig);

    // Find Korean phrase aliases once per content. Each candidate keeps the
    // source span; a conflicting saved spelling must resolve to its own row.
    const koreanPhraseMatches = koreanWordLookup
      ? new Map<number, { phrase: Word; surface: string; end: number; exact: boolean }>()
      : null;
    if (koreanPhraseMatches) {
      for (const phrase of knownPhrases) {
        if (!phrase.term) continue;
        for (const span of findKoreanLookupMatches(processed, phrase.term)) {
          const surface = processed.slice(span.start, span.end);
          const exact = surface === phrase.term;
          const resolved = getWordData(surface);
          if (resolved?.wordId == null || resolved.wordId !== phrase.wordId) continue;
          const previous = koreanPhraseMatches.get(span.start);
          if (!previous || span.end > previous.end || (span.end === previous.end && exact && !previous.exact)) {
            koreanPhraseMatches.set(span.start, { phrase, surface, end: span.end, exact });
          }
        }
      }
    }

    const elements = [];
    let currentIndex = 0;
    let currentKeyIndex = 0;

    while (currentIndex < processed.length) {
      let phraseMatched = false;

      // 1. Check for known phrase matches at the current position
      const koreanPhraseMatch = koreanPhraseMatches?.get(currentIndex);
      const candidates = koreanPhraseMatches ? (koreanPhraseMatch ? [koreanPhraseMatch.phrase] : []) : knownPhrases;
      for (const phrase of candidates) {
        const phraseTerm = phrase.term;
        if (!phraseTerm) continue;
        const sourceCandidate = processed.slice(currentIndex, currentIndex + phraseTerm.length);
        if (koreanPhraseMatch || lookupTerm(sourceCandidate) === lookupTerm(phraseTerm)) {
          const sourceSurface = koreanPhraseMatch?.surface ?? sourceCandidate;
          const phraseData = phrase;
          const phraseStatus = phraseData.status;
          const phraseTranslation = phraseData.translation;

          const phraseSpan = (
            <span
              key={`phrase-${currentKeyIndex++}-${phraseTerm.replace(/\s+/g, '-')}`}
              style={{ ...styles.highlightedWord, ...getWordStyle(phraseStatus) }}
              className={`clickable-word${languageWordsLoaded ? ` word-status-${phraseStatus}` : ''}`}
              onTouchStart={handleSelectableWordTouchStart}
              onTouchEnd={handleSelectableWordTouchEnd}
              onClick={(e) => handleSelectableWordClick(e, sourceSurface, true)}
              onMouseEnter={event => setHoveredWordTerm(sourceSurface, event.currentTarget)}
              onMouseLeave={() => setHoveredWordTerm(null)}
            >
              {sourceSurface}
            </span>
          );

          elements.push(
            phraseTranslation ? (
              <OverlayTrigger key={`tooltip-phrase-${currentKeyIndex++}-${phraseTerm.replace(/\s+/g, '-')}`} placement="top" overlay={<Tooltip id={`tooltip-phrase-${currentKeyIndex}-${phraseTerm}`}>{phraseTranslation}</Tooltip>}>
                {phraseSpan}
              </OverlayTrigger>
            ) : phraseSpan
          );

          currentIndex = koreanPhraseMatch?.end ?? currentIndex + phraseTerm.length;
          phraseMatched = true;
          break;
        }
      }

      if (phraseMatched) {
        continue;
      }

      // 2. Try to consume a word at this position.
      const consumed = consumeWordAt(processed, currentIndex, coreRegex, wordEnds);
      if (consumed) {
        const currentWord = consumed.text;
        const wordData = getWordData(currentWord);
        const wordStatus = wordData ? wordData.status : (isPureNumericToken(currentWord) ? 6 : 0);
        const wordTranslation = wordData ? wordData.translation : null;

        const wordSpan = (
          <span
            key={`word-${currentKeyIndex++}-${currentWord}`}
            style={{ ...styles.highlightedWord, ...getWordStyle(wordStatus) }}
            className={`clickable-word${languageWordsLoaded ? ` word-status-${wordStatus}` : ''}`}
            onTouchStart={handleSelectableWordTouchStart}
            onTouchEnd={handleSelectableWordTouchEnd}
            onClick={(e) => handleSelectableWordClick(e, currentWord)}
            onMouseEnter={event => setHoveredWordTerm(currentWord, event.currentTarget)}
            onMouseLeave={() => setHoveredWordTerm(null)}
          >
            {currentWord}
          </span>
        );

        elements.push(
          wordTranslation ? (
            <OverlayTrigger key={`tooltip-${currentKeyIndex++}-${currentWord}`} placement="top" overlay={<Tooltip id={`tooltip-${currentKeyIndex}-${currentWord}`}>{wordTranslation}</Tooltip>}>
              {wordSpan}
            </OverlayTrigger>
          ) : wordSpan
        );

        currentIndex = consumed.end;
      } else {
        // Non-word character (punctuation, whitespace, etc.)
        const width = wordEnds && processed.codePointAt(currentIndex)! > 0xffff ? 2 : 1;
        const ch = processed.slice(currentIndex, currentIndex + width);
        elements.push(<React.Fragment key={`sep-${currentKeyIndex++}`}>{ch}</React.Fragment>);
        currentIndex += width;
      }
    }

    return elements;

  }, [knownPhrases, koreanWordLookup, getWordData, getWordStyle, languageWordsLoaded, handleSelectableWordClick, handleSelectableWordTouchEnd, handleSelectableWordTouchStart, setHoveredWordTerm, languageConfig, lookupTerm]);


  const getFontFamilyForList = useCallback(() => {
    return readerFontFamily(globalSettings.textFont);
  }, [globalSettings.textFont]); // Use globalSettings from context

  // Use globalSettings from context
  const getFontStyling = useCallback((currentLineSpacing: number | string): React.CSSProperties => ({ // Added currentLineSpacing parameter
    fontSize: `${globalSettings.textSize}px`,
    fontFamily: getFontFamilyForList(), // Assuming getFontFamilyForList is stable or memoized
    lineHeight: currentLineSpacing // Use the passed-in value directly
  }), [globalSettings.textSize, getFontFamilyForList]); // getFontFamilyForList already depends on textFont

  const mobileReadingConfig = useMemo(() => {
    const lineSpacing = Number(globalSettings.lineSpacing) || DEFAULT_READER_APPEARANCE.lineSpacing;
    switch (readingDensity) {
      case 'compact':
        return { lineSpacing, chunkSize: 3, blockPadding: '0.5rem 0.65rem' };
      case 'spacious':
        return { lineSpacing, chunkSize: 1, blockPadding: '0.8rem 0.85rem' };
      case 'balanced':
      default:
        return { lineSpacing, chunkSize: 2, blockPadding: '0.65rem 0.75rem' };
    }
  }, [readingDensity, globalSettings.lineSpacing]);

  // sentenceSegments is a discriminated union: SRT-derived segments
  // (type: 'audio') carry startTime/endTime/srtLineId; sentence-split segments
  // (type: 'sentence' | 'title') carry mediaBlocks. Render code narrows on
  // `seg.type === 'audio'`.
  const sentenceSegments = useMemo<SentenceSegment[]>(() => {
    if (hasAudioTranscript) {
      return srtLines.map((line, index) => ({
        index,
        text: line.text,
        startTime: line.startTime,
        endTime: line.endTime,
        srtLineId: line.id,
        type: 'audio'
      }));
    }

    return splitTextIntoSentenceSegments(
      text?.content || '',
      (text?.structuredContent as unknown as Parameters<typeof splitTextIntoSentenceSegments>[1]) || [],
      languageConfig,
      text?.languageCode
    );
  }, [hasAudioTranscript, srtLines, text?.content, text?.structuredContent, languageConfig, text?.languageCode]);

  const currentSentenceSegment = sentenceSegments[currentSegmentIndex] || null;
  const sentenceCreditRevision = isAudioLesson ? null : text?.studyRevision;
  const coverageForSource = sourceCoverage?.sourceRevision === sentenceCreditRevision ? sourceCoverage : null;
  const legacyCredits = useMemo(() => coverageForSource?.legacyIndices ?? creditedSegmentIndices,
    [coverageForSource, creditedSegmentIndices]);
  const creditedSegmentCount = useMemo(() => coverageForSource
    ? sentenceSegments.filter(segment => legacyCredits.includes(segment.index)
      || hasSentenceRange(coverageForSource, sentenceRead(segment, true))).length
    : creditedSegmentIndices.filter(index => index >= 0 && index < sentenceSegments.length).length,
    [coverageForSource, creditedSegmentIndices, legacyCredits, sentenceSegments]);
  const creditContext = useRef({ coverageForSource, legacyCredits, sentenceSegments });
  creditContext.current = { coverageForSource, legacyCredits, sentenceSegments };

  const moveToAdjacentSentence = (step: -1 | 1) => {
    if (!sentenceProgressLoaded && !sentenceReads.navigatedBeforeRestore && currentSentenceSegment) {
      sentenceReads.firstVisible ??= sentenceRead(currentSentenceSegment, !!sentenceCreditRevision);
      sentenceReads.navigatedBeforeRestore = true;
    }
    setCurrentSegmentIndex(previous => Math.max(0, Math.min(sentenceSegments.length - 1, previous + step)));
  };

  const speakCurrentSentence = useCallback(async () => {
    if (!currentSentenceSegment || !sentenceTtsEnabled || !canUseSentenceTts) {
      return;
    }

    cancelSpeech();
    setIsSpeakingSentence(false);
    setIsSpeakingWord(false);
    pauseAudioPlayback();
    setSegmentPlaybackRequest(null);

    try {
      await speakText({
        text: currentSentenceSegment.text,
        languageCode: text?.languageCode,
        rate: sentenceTtsRate,
        onStart: () => setIsSpeakingSentence(true),
        onEnd: () => setIsSpeakingSentence(false),
        onError: () => setIsSpeakingSentence(false)
      });
    } catch (speechErr) {
      console.error('Sentence TTS failed:', speechErr);
      setIsSpeakingSentence(false);
    }
  }, [canUseSentenceTts, currentSentenceSegment, pauseAudioPlayback, sentenceTtsEnabled, sentenceTtsRate, setIsSpeakingSentence, setIsSpeakingWord, setSegmentPlaybackRequest, text?.languageCode]);

  const speakDisplayedWord = useCallback(async () => {
    const wordToSpeak = selectedWord || displayedWord?.term;
    if (!wordToSpeak || !sentenceTtsEnabled || !canUseSentenceTts) {
      return;
    }

    cancelSpeech();
    setIsSpeakingSentence(false);
    setIsSpeakingWord(false);
    pauseAudioPlayback();
    setSegmentPlaybackRequest(null);

    try {
      await speakText({
        text: wordToSpeak,
        languageCode: text?.languageCode,
        rate: sentenceTtsRate,
        onStart: () => setIsSpeakingWord(true),
        onEnd: () => setIsSpeakingWord(false),
        onError: () => setIsSpeakingWord(false)
      });
    } catch (speechErr) {
      console.error('Word TTS failed:', speechErr);
      setIsSpeakingWord(false);
    }
  }, [canUseSentenceTts, displayedWord?.term, pauseAudioPlayback, selectedWord, sentenceTtsEnabled, sentenceTtsRate, setIsSpeakingSentence, setIsSpeakingWord, setSegmentPlaybackRequest, text?.languageCode]);

  const segmentRequestSeqRef = useRef(0);

  const replayCurrentSegmentAudio = useCallback(() => {
    if (!currentSentenceSegment) {
      return;
    }

    if (currentSentenceSegment.type !== 'audio') {
      speakCurrentSentence();
      return;
    }

    cancelSpeech();
    setIsSpeakingSentence(false);

    setSegmentPlaybackRequest({
      requestId: `replay-${currentSentenceSegment.index}-${Date.now()}-${++segmentRequestSeqRef.current}`,
      startTime: currentSentenceSegment.startTime,
      endTime: currentSentenceSegment.endTime,
      repeatCount: sentenceAudioRepeats,
      forcePlay: true
    });
  }, [currentSentenceSegment, sentenceAudioRepeats, setIsSpeakingSentence, setSegmentPlaybackRequest, speakCurrentSentence]);

  const activeSegmentTranslationKey =
    currentSentenceSegment && text?.textId != null
      ? `${text.textId}:${currentSentenceSegment.index}:${translationTargetLanguageCode}`
      : null;
  const isTranslatingSegment = Boolean(
    activeSegmentTranslationKey && translatingSegmentKeys[activeSegmentTranslationKey]
  );
  const isExplainingSegment = Boolean(
    activeSegmentTranslationKey && explainingSegmentKeys[activeSegmentTranslationKey]
  );

  const handleSegmentTranslationToggle = useCallback(async () => {
    if (!currentSentenceSegment || !text?.languageCode || text?.textId == null) return;

    const segmentIndex = currentSentenceSegment.index;
    const requestTextId = text.textId;
    const requestTargetLang = translationTargetLanguageCode;
    const requestKey = `${requestTextId}:${segmentIndex}:${requestTargetLang}`;

    if (inFlightSegmentTranslationsRef.current.has(requestKey) || translatingSegmentKeys[requestKey]) {
      return;
    }

    if (visibleTranslationIndex === segmentIndex) {
      setVisibleTranslationIndex(null);
      return;
    }

    if (segmentTranslations[segmentIndex] && !failedSegmentTranslationsRef.current.has(requestKey)) {
      setVisibleTranslationIndex(segmentIndex);
      return;
    }

    inFlightSegmentTranslationsRef.current.add(requestKey);
    setTranslatingSegmentKeys(prev => ({ ...prev, [requestKey]: true }));
    try {
      const result = await translateSentence(currentSentenceSegment.text, text.languageCode, requestTargetLang);
      if (
        String(previousLoadedTextIdRef.current) !== String(requestTextId) ||
        translationTargetLanguageCodeRef.current !== requestTargetLang
      ) {
        return;
      }
      const rawTranslated = result?.translatedText?.trim() || '';
      const translatedText = rawTranslated
        ? extractTranslatedTextFromPairedTags(rawTranslated).trim() || 'Translation failed.'
        : 'Translation failed.';
      if (!rawTranslated || translatedText === 'Translation failed.') {
        failedSegmentTranslationsRef.current.add(requestKey);
      } else {
        failedSegmentTranslationsRef.current.delete(requestKey);
      }
      setSegmentTranslations(prev => ({
        ...prev,
        [segmentIndex]: translatedText
      }));
      if (currentSegmentIndexRef.current === segmentIndex) {
        setVisibleTranslationIndex(segmentIndex);
      }
    } catch (translationErr: unknown) {
      console.error('Sentence translation failed:', translationErr);
      if (
        String(previousLoadedTextIdRef.current) !== String(requestTextId) ||
        translationTargetLanguageCodeRef.current !== requestTargetLang
      ) {
        return;
      }
      failedSegmentTranslationsRef.current.add(requestKey);
      setSegmentTranslations(prev => ({
        ...prev,
        [segmentIndex]: `Translation failed: ${(translationErr as Error)?.message}`
      }));
      if (currentSegmentIndexRef.current === segmentIndex) {
        setVisibleTranslationIndex(segmentIndex);
      }
    } finally {
      inFlightSegmentTranslationsRef.current.delete(requestKey);
      setTranslatingSegmentKeys(prev => {
        if (!prev[requestKey]) return prev;
        const next = { ...prev };
        delete next[requestKey];
        return next;
      });
    }
  }, [
    currentSentenceSegment,
    segmentTranslations,
    text?.languageCode,
    text?.textId,
    translatingSegmentKeys,
    translationTargetLanguageCode,
    visibleTranslationIndex
  ]);

  const handleSegmentExplanationToggle = useCallback(async () => {
    if (!currentSentenceSegment || !text?.languageCode || text?.textId == null) return;

    const segmentIndex = currentSentenceSegment.index;
    const requestTextId = text.textId;
    const requestTargetLang = translationTargetLanguageCode;
    const requestKey = `${requestTextId}:${segmentIndex}:${requestTargetLang}`;

    if (inFlightSegmentExplanationsRef.current.has(requestKey) || explainingSegmentKeys[requestKey]) {
      return;
    }

    if (visibleExplanationIndex === segmentIndex) {
      setVisibleExplanationIndex(null);
      return;
    }

    if (segmentExplanations[segmentIndex] && !failedSegmentExplanationsRef.current.has(requestKey)) {
      setVisibleExplanationIndex(segmentIndex);
      return;
    }

    inFlightSegmentExplanationsRef.current.add(requestKey);
    setExplainingSegmentKeys(prev => ({ ...prev, [requestKey]: true }));
    try {
      const result = await explainSentence(currentSentenceSegment.text, text.languageCode, requestTargetLang);
      if (
        String(previousLoadedTextIdRef.current) !== String(requestTextId) ||
        translationTargetLanguageCodeRef.current !== requestTargetLang
      ) {
        return;
      }
      const rawExplanation = result?.explanationText?.trim() || '';
      const explanationText = rawExplanation || 'Explanation failed.';
      if (!rawExplanation) {
        failedSegmentExplanationsRef.current.add(requestKey);
      } else {
        failedSegmentExplanationsRef.current.delete(requestKey);
      }
      setSegmentExplanations(prev => ({
        ...prev,
        [segmentIndex]: explanationText
      }));
      if (currentSegmentIndexRef.current === segmentIndex) {
        setVisibleExplanationIndex(segmentIndex);
      }
    } catch (explanationErr: unknown) {
      console.error('Sentence explanation failed:', explanationErr);
      if (
        String(previousLoadedTextIdRef.current) !== String(requestTextId) ||
        translationTargetLanguageCodeRef.current !== requestTargetLang
      ) {
        return;
      }
      failedSegmentExplanationsRef.current.add(requestKey);
      setSegmentExplanations(prev => ({
        ...prev,
        [segmentIndex]: `Explanation failed: ${(explanationErr as Error)?.message}`
      }));
      if (currentSegmentIndexRef.current === segmentIndex) {
        setVisibleExplanationIndex(segmentIndex);
      }
    } finally {
      inFlightSegmentExplanationsRef.current.delete(requestKey);
      setExplainingSegmentKeys(prev => {
        if (!prev[requestKey]) return prev;
        const next = { ...prev };
        delete next[requestKey];
        return next;
      });
    }
  }, [
    currentSentenceSegment,
    explainingSegmentKeys,
    segmentExplanations,
    text?.languageCode,
    text?.textId,
    translationTargetLanguageCode,
    visibleExplanationIndex
  ]);

  const wasSentenceModeRef = useRef(isSentenceMode);
  const prevSelectionResetSegmentRef = useRef(currentSegmentIndex);
  useEffect(() => {
    const wasSentenceMode = wasSentenceModeRef.current;
    wasSentenceModeRef.current = isSentenceMode;
    const segmentChanged = prevSelectionResetSegmentRef.current !== currentSegmentIndex;
    prevSelectionResetSegmentRef.current = currentSegmentIndex;

    if (wasSentenceMode !== isSentenceMode || (isSentenceMode && segmentChanged)) {
      setActivePhraseSelection(null);
      clearPendingSelection();
      clearMobileSelectionPending();
      clearMobileSelectionStability();
      lastHandledSelectionRef.current = '';
      markReaderSelection([]);
      const selection = typeof window !== 'undefined' ? window.getSelection?.() : null;
      if (selection && !selection.isCollapsed) {
        const container = textContentRef.current;
        const anchorInContainer = Boolean(container && selection.anchorNode && container.contains(selection.anchorNode));
        const focusInContainer = Boolean(container && selection.focusNode && container.contains(selection.focusNode));
        const anchorDetached = Boolean(selection.anchorNode && !document.body?.contains(selection.anchorNode));
        if (anchorInContainer || focusInContainer || anchorDetached) {
          selection.removeAllRanges();
        }
      }
    }

    if (!wasSentenceMode && isSentenceMode) {
      skipInitialAudioLessonSegmentPlaybackRef.current = true;
      if (isAudioLesson && srtLines.length > 0) {
        const cueIndex =
          currentSrtLineId != null
            ? srtLines.findIndex(line => line.id === currentSrtLineId)
            : findSrtLineIndex(srtLines, audioCurrentTimeRef.current);
        const resolvedIndex =
          cueIndex !== -1 ? cueIndex : findSrtLineIndex(srtLines, audioCurrentTimeRef.current);
        if (resolvedIndex !== -1 && resolvedIndex !== currentSegmentIndex) {
          pendingModeEntryFromIndexRef.current = currentSegmentIndex;
          setCurrentSegmentIndex(resolvedIndex);
        }
      }
    } else if (!isSentenceMode) {
      pendingModeEntryFromIndexRef.current = null;
    }
  }, [
    audioCurrentTimeRef,
    clearMobileSelectionPending,
    clearMobileSelectionStability,
    clearPendingSelection,
    currentSegmentIndex,
    currentSrtLineId,
    isAudioLesson,
    isSentenceMode,
    markReaderSelection,
    skipInitialAudioLessonSegmentPlaybackRef,
    srtLines
  ]);

  useEffect(() => {
    if (!sentenceProgressLoaded || (hasAudioTranscript && !sentenceSegments.length)) {
      return;
    }

    const lastIndex = Math.max(0, sentenceSegments.length - 1);
    if (currentSegmentIndex > lastIndex) {
      if (sentenceReads.restored?.index === currentSegmentIndex) sentenceReads.restored.index = lastIndex;
      setCurrentSegmentIndex(lastIndex);
    }
  }, [currentSegmentIndex, hasAudioTranscript, sentenceProgressLoaded, sentenceReads, sentenceSegments]);

  useEffect(() => {
    if (!sentenceSourceReady || error || !isSentenceMode || !text?.textId
        || text.textId !== Number(sentenceReads.textId) || !currentSentenceSegment) {
      return;
    }

    if (
      pendingModeEntryFromIndexRef.current !== null &&
      currentSentenceSegment.index === pendingModeEntryFromIndexRef.current
    ) {
      return;
    }
    pendingModeEntryFromIndexRef.current = null;

    const syncSentenceProgress = async () => {
      const { coverageForSource, legacyCredits, sentenceSegments } = creditContext.current;
      const segmentIndex = currentSentenceSegment.index;
      const read = sentenceRead(currentSentenceSegment, !!sentenceCreditRevision);
      const segments = [read];
      if (!sentenceProgressLoaded && !sentenceReads.navigatedBeforeRestore) {
        sentenceReads.firstVisible ??= read;
        if (sentenceReads.firstVisible.segmentIndex === segmentIndex) return;
        sentenceReads.navigatedBeforeRestore = true;
      }
      if (sentenceReads.firstVisible && sentenceReads.navigatedBeforeRestore) {
        // The reader has navigated before the saved position arrived. Record both
        // visible sentences and keep the position the reader just selected.
        if (sentenceReads.firstVisible.segmentIndex !== segmentIndex) segments.unshift(sentenceReads.firstVisible);
        sentenceReads.firstVisible = null;
      }
      if (sentenceReads.lastRead?.segmentIndex === segmentIndex && sentenceReads.lastRead.sourceStart === read.sourceStart
          && sentenceReads.lastRead.sourceText === read.sourceText) return;
      if (sentenceReads.restored?.index !== segmentIndex) sentenceReads.restored = null;
      const legacySegments = sentenceCreditRevision ? legacyCredits.flatMap(index => {
        const segment = sentenceSegments[index];
        return segment ? [sentenceRead(segment, true)] : [];
      }) : [];
      if (sentenceReads.restored && (sentenceCreditRevision
        ? coverageForSource && legacySegments.length === 0 && hasSentenceRange(coverageForSource, read)
        : sentenceReads.restored.credited.includes(segmentIndex))) return;

      const session = offlineSessionRevision();
      sentenceReads.lastRead = read;
      try {
        const response = await logSentenceReadActivity({
          textId: Number(sentenceReads.textId),
          ...(sentenceReads.restored ? {} : { currentSegmentIndex: segmentIndex }),
          ...(sentenceCreditRevision ? { sourceRevision: sentenceCreditRevision } : {}),
          ...(legacySegments.length ? { legacySegments } : {}),
          segments
        });
        if (activeSentenceReads.current !== sentenceReads || offlineSessionRevision() !== session) return;
        if (isOfflineQueued(response)) {
          addSentenceCredits(segments.filter(segment => segment.segmentText.trim()).map(segment => segment.segmentIndex),
            includeSentenceReadRanges(coverageForSource, sentenceCreditRevision, segments, legacyCredits));
        } else {
          const typed = response as SentenceProgress | null;
          addSentenceCredits(typed?.creditedSegmentIndices ?? [], typed?.sourceCoverage);
        }
      } catch (sentenceReadErr) {
        if (sentenceReads.lastRead === read) sentenceReads.lastRead = null;
        console.error('Failed to log sentence progress:', sentenceReadErr);
      }
    };

    void syncSentenceProgress();
    if (!sentenceProgressLoaded) return;
    const isAudioDrivenSync = audioDrivenSentenceSyncRef.current;
    audioDrivenSentenceSyncRef.current = false;
    setVisibleTranslationIndex(null);
    setVisibleExplanationIndex(null);

    if (isAudioLesson && currentSentenceSegment.type === 'audio') {
      setCurrentSrtLineId(currentSentenceSegment.srtLineId || null);
      const playbackKey = [
        text.textId,
        currentSentenceSegment.index,
        currentSentenceSegment.startTime,
        currentSentenceSegment.endTime
      ].join(':');

      if (isAudioDrivenSync) {
        skipInitialAudioLessonSegmentPlaybackRef.current = false;
        lastAutoSegmentPlaybackKeyRef.current = playbackKey;
      } else if (skipInitialAudioLessonSegmentPlaybackRef.current) {
        skipInitialAudioLessonSegmentPlaybackRef.current = false;
        lastAutoSegmentPlaybackKeyRef.current = playbackKey;
      } else if (lastAutoSegmentPlaybackKeyRef.current !== playbackKey) {
        lastAutoSegmentPlaybackKeyRef.current = playbackKey;
        setSegmentPlaybackRequest({
          requestId: `${currentSentenceSegment.index}-${Date.now()}-${++segmentRequestSeqRef.current}`,
          startTime: currentSentenceSegment.startTime,
          endTime: currentSentenceSegment.endTime,
          repeatCount: sentenceAudioRepeatsRef.current,
          forcePlay: isAudioPlayingRef.current
        });
      }
    } else if (!isAudioLesson) {
      skipInitialAudioLessonSegmentPlaybackRef.current = false;
    }

  }, [
    addSentenceCredits,
    audioDrivenSentenceSyncRef,
    currentSentenceSegment,
    error,
    isAudioLesson,
    isSentenceMode,
    lastAutoSegmentPlaybackKeyRef,
    sentenceCreditRevision,
    sentenceProgressLoaded,
    sentenceReads,
    sentenceSourceReady,
    setCurrentSrtLineId,
    setSegmentPlaybackRequest,
    skipInitialAudioLessonSegmentPlaybackRef,
    text?.textId
  ]);

  const handleToggleBookmarkForCurrentSentence = useCallback(() => {
    toggleBookmarkForIndex(currentSegmentIndex);
  }, [toggleBookmarkForIndex, currentSegmentIndex]);

  // --- End Helper Functions & Memoized Values ---


  // --- Effect Hooks ---

  // Text fetch is now owned by useReaderState.

  // Ref to hold the latest handleTranslateUnknownWords (assigned after function definition below)
  const handleTranslateUnknownWordsRef = useRef<((opts?: { silent?: boolean }) => Promise<void>) | null>(null);

  // Auto-translate all unknown words on open (if setting enabled)
  useEffect(() => {
    let cancelled = false;
    if (
      bulkTranslationAvailable && globalSettings.autoTranslateOnOpen &&
      bulkWordsReady &&
      text?.content &&
      text?.languageId &&
      !autoTranslateTriggeredRef.current &&
      handleTranslateUnknownWordsRef.current
    ) {
      // Skip if a previous text's auto-translate is still in-flight
      if (autoTranslateTextIdRef.current && autoTranslateTextIdRef.current !== text?.textId) {
        return;
      }
      autoTranslateTriggeredRef.current = true;
      autoTranslateTextIdRef.current = text?.textId ?? null;
      handleTranslateUnknownWordsRef.current?.({ silent: true }).then(() => {
        if (!cancelled) autoTranslateTextIdRef.current = null;
      });
    }
    return () => { cancelled = true; };
  }, [bulkWordsReady, text, bulkTranslationAvailable, globalSettings.autoTranslateOnOpen]);

  const handleSetWordStatusFromKeyboard = useCallback(
    (term: string, status: WordStatus) => {
      if (text?.textId == null) return;
      const isKorean = isKoreanLanguageCode(languageConfig?.code || languageConfig?.languageCode || text?.languageCode);
      const analysis = isKorean ? analyzeKoreanCandidates(term)[0] : null;
      const targetTerm = getWordData(term)?.term || analysis?.lemma || term;
      const wordData = getWordData(term) || (analysis ? getWordData(targetTerm) : null);
      const hovered = hoveredWordTermRef.current;
      const hoveredContext = hovered?.generation === lookupGeneration && hovered.term === term ? hovered.sentenceContext : null;
      const sentenceToMine = pickSentenceForTerm(targetTerm,
        [hoveredContext, selectedWordAiContext, activePhraseSelection?.sentenceContext, currentSentenceSegment?.text], languageConfig?.characterSubstitutions,
        languageConfig?.code || languageConfig?.languageCode || text.languageCode);
      const sourceLanguage = text.languageCode;
      // Resolve target, sentence, and translation preferences before any await.
      // The provider remains part of this entity's FIFO, never a reader-wide lock.
      void mutateWordStatus({
        target: { textId: text.textId, term: targetTerm, word: wordData, sentence: sentenceToMine }, status,
        fillTranslation: !wordData?.translation && sourceLanguage ? async () => {
          const result = await translateText(
            targetTerm,
            sourceLanguage,
            translationTargetLanguageCode,
            sentenceToMine ? { sentenceContext: sentenceToMine } : undefined
          );
          return result?.translatedText || undefined;
        } : undefined,
      });
    },
    [getWordData, text?.languageCode, text?.textId, translationTargetLanguageCode, currentSentenceSegment?.text, selectedWordAiContext, activePhraseSelection?.sentenceContext, languageConfig?.characterSubstitutions, languageConfig?.code, languageConfig?.languageCode, lookupGeneration, mutateWordStatus]
  );

  useReaderKeyboard({
    enabled: !processingWord,
    characterShortcutsEnabled: globalSettings.readerCharacterShortcutsEnabled ?? true,
    modalOpen: isLookupSheetOpen || showStatsModal || showTranslationPopup || showSummaryPopup,
    hoveredWordTerm: null,
    getShortcutTarget: getHoveredWordTerm,
    onSetWordStatus: handleSetWordStatusFromKeyboard
  });

  // Removed redundant text selection listener useEffect hook
  // Selection is now handled by onMouseUp on the text container div
  // --- End Effect Hooks ---


  // --- Event Handlers ---

  // translationOverride: the text to store when the caller has one newer than this render's
  // `translation` (the + AI auto-save runs after an await).
  const handleSaveWord = useCallback(async (status: number | string, translationOverride?: string, exactTermOverride?: string, translationOnly = false) => {
    // Ensure selectedWord is used here, as displayedWord might be slightly different if selection changed rapidly
    const termToSave = exactTermOverride || selectedWord || displayedWord?.term;
    if (!termToSave || processingWord || text?.textId == null) {
      return;
    }
    const numericStatus = Number(status);
    if (!Number.isInteger(numericStatus) || numericStatus < 1 || numericStatus > 6) return;
    const existingWord = exactTermOverride
        ? (koreanWordLookup ? koreanWordLookup.exact.get(exactTermOverride) : wordMap.get(lookupTerm(exactTermOverride)))
        : displayedWord?.lemmaCandidates?.some(candidate => candidate.lemma === termToSave) && koreanWordLookup
          ? resolveKoreanLookup(koreanWordLookup, termToSave)
          : (getWordData(termToSave) || getWordData(selectedWord));
    const savedTarget = existingWord && (!exactTermOverride || existingWord.term === exactTermOverride) ? existingWord : null;
    const targetTerm = savedTarget?.term || termToSave;
    const edited = translationEditRef.current;
    const baseline = panelTranslationBaselineRef.current;
    const hasEditedTranslation = edited?.term === termToSave && edited.value === translation;
    const hasNewProviderTranslation = !!translation.trim() && baseline?.term === termToSave && baseline.value !== translation;
    // A status-only panel action must not send its older/empty draft over a
    // translation that was saved while the panel remained open.
    const translationToSave = translationOverride ?? (hasEditedTranslation || hasNewProviderTranslation ? translation : undefined);
    const sentenceToMine = pickSentenceForTerm(targetTerm,
          [selectedWordAiContext, activePhraseSelection?.sentenceContext, currentSentenceSegment?.text], languageConfig?.characterSubstitutions,
          languageConfig?.code || languageConfig?.languageCode || text?.languageCode);
    if (exactTermOverride) {
      setSelectedWord(exactTermOverride);
      setDisplayedWord(current => current && current.term === displayedWord?.term ? {
        ...current, term: exactTermOverride, wordId: savedTarget?.wordId,
        surface: exactTermOverride, particleBadge: undefined, lemmaCandidates: undefined,
      } : current);
    }
    await mutateWordStatus({ target: { textId: text.textId, term: targetTerm, word: savedTarget, sentence: sentenceToMine },
      status: numericStatus as WordStatus, translation: translationToSave, ...(translationOnly ? { translationOnly: true } : {}) });
  }, [selectedWord, displayedWord, processingWord, translation, text?.textId, text?.languageCode, currentSentenceSegment?.text, selectedWordAiContext, activePhraseSelection?.sentenceContext, languageConfig?.characterSubstitutions, languageConfig?.code, languageConfig?.languageCode, getWordData, koreanWordLookup, wordMap, lookupTerm, mutateWordStatus]);

  const handleSaveExactForm = useCallback(async () => {
    if (!displayedWord?.surface || typeof displayedWord.surface !== 'string') return;
    const statusToUse = (displayedWord.status ?? 0) > 0 ? displayedWord.status! : 1;
    await handleSaveWord(statusToUse, translation, displayedWord.surface);
  }, [displayedWord, handleSaveWord, translation]);

  const handleDeleteWord = useCallback(async () => {
    const wordToDelete = displayedWord?.wordId ? displayedWord : getWordData(selectedWord);
    if (!wordToDelete?.wordId || processingWord || isTranslating) {
      return;
    }
    if (!window.confirm(`Delete term "${wordToDelete.term}"? This will also remove its SRS data and cannot be undone.`)) {
      return;
    }

    setProcessingWord(true);
    setSaveSuccess(false);
    try {
      await deleteWord(wordToDelete.wordId);
      invalidateLanguageVocabularyCache(text?.languageId);
      await retireWordStatus(wordToDelete);
      setWords(prevWords => prevWords.filter(w => w.wordId !== wordToDelete.wordId));
      setDisplayedWord((prev) => (
        prev?.wordId === wordToDelete.wordId
          ? { term: wordToDelete.term ?? undefined, status: 0, translation: '', isNew: true }
          : prev
      ));
      setTranslation('');
    } catch (error: unknown) {
      console.error('Error deleting word:', error);
      alert(`Failed to delete word: ${(error as Error)?.message}`);
    } finally {
      setProcessingWord(false);
    }
  }, [displayedWord, getWordData, isTranslating, processingWord, retireWordStatus, selectedWord, setTranslation, setWords, text?.languageId]);

  const wordInfoRetranslateContext = selectedWordAiContext || currentSentenceSegment?.text || '';

  const handleExtendPhraseSelection = useCallback((direction: 'prev' | 'next') => {
    if (!activePhraseSelection) return;
    const { startIndex, endIndex, words, separators, sentenceContext, spans } = activePhraseSelection;
    let nextStart = startIndex;
    let nextEnd = endIndex;
    if (direction === 'prev') {
      if (startIndex <= 0) return;
      nextStart = startIndex - 1;
    } else {
      if (endIndex >= words.length - 1) return;
      nextEnd = endIndex + 1;
    }

    const snappedBounds = snapPhraseCompoundBounds(
      words,
      separators,
      nextStart,
      nextEnd,
      languageConfig
    );
    nextStart = snappedBounds.startIndex;
    nextEnd = snappedBounds.endIndex;

    const nextSelection: PhraseSelectionState = {
      ...activePhraseSelection,
      startIndex: nextStart,
      endIndex: nextEnd
    };
    const nextText = buildPhraseSelectionText(nextSelection, languageConfig);
    if (!nextText) return;

    clearPendingSelection();
    clearMobileSelectionPending();
    clearMobileSelectionStability();
    if (mobileSelectionRetryRef.current) {
      clearTimeout(mobileSelectionRetryRef.current);
      mobileSelectionRetryRef.current = null;
    }

    if (isMobile) {
      mobileSelectionInitialTextRef.current = nextText;
      mobileSelectionObservedRef.current = false;
      mobileSelectionPendingRef.current = false;
      mobileSelectionGrewRef.current = false;
    }

    if (spans && spans[nextStart] && spans[nextEnd]) {
      try {
        const selection = window.getSelection();
        if (selection) {
          const range = document.createRange();
          range.setStartBefore(spans[nextStart]);
          range.setEndAfter(spans[nextEnd]);
          isAdjustingSelectionRef.current = true;
          try {
            if (typeof selection.removeAllRanges === 'function' && typeof selection.addRange === 'function') {
              selection.removeAllRanges();
              selection.addRange(range);
            }
          } finally {
            Promise.resolve().then(() => {
              isAdjustingSelectionRef.current = false;
            });
          }
        }
      } catch {
        // ignore in environments without DOM selection
      }
    }

    const effectiveContext = sentenceContext || currentSentenceSegment?.text || '';
    setActivePhraseSelection(nextSelection);
    markReaderSelection(spans?.slice(nextStart, nextEnd + 1) ?? []);
    lastHandledSelectionRef.current = nextText;
    const useAiContext = Boolean(effectiveContext && effectiveContext.trim());
    handleWordClick(nextText, {
      skipAutoTranslate: useAiContext,
      preserveLastHandledSelection: true,
      selectionContext: effectiveContext
    });
    if (useAiContext) {
      triggerAutoTranslation(nextText, { sentenceContext: effectiveContext, mode: 'ai' });
    }
  }, [
    activePhraseSelection,
    languageConfig,
    currentSentenceSegment?.text,
    handleWordClick,
    triggerAutoTranslation,
    clearPendingSelection,
    clearMobileSelectionPending,
    clearMobileSelectionStability,
    markReaderSelection,
    isMobile
  ]);

  const handleExtendPhrasePrev = useCallback(() => {
    handleExtendPhraseSelection('prev');
  }, [handleExtendPhraseSelection]);

  const handleExtendPhraseNext = useCallback(() => {
    handleExtendPhraseSelection('next');
  }, [handleExtendPhraseSelection]);

  // WordInfoPanel handlers — hoisted from inline JSX arrows during Phase E3
  // so the panel's composite props remain referentially stable per render.
  const handleReadingCredit = useCallback(async (wordId: number | string) => {
    try {
      const res = (await applySrsReadingCredit(wordId)) as { applied?: boolean; message?: string } | null;
      if (res?.applied) alert('SRS reading credit applied!');
      else alert(res?.message || 'Credit not applied.');
    } catch (err) {
      console.error('Reading credit failed:', err);
    }
  }, []);

  const handleRetranslateWithContext = useCallback(() => {
    if (!displayedWord?.term) return;
    triggerAutoTranslation(displayedWord.term, {
      sentenceContext: wordInfoRetranslateContext,
      force: true,
      mode: 'ai',
    });
  }, [displayedWord?.term, triggerAutoTranslation, wordInfoRetranslateContext]);

  const handleAddTranslationWithContext = useCallback(async () => {
    if (!displayedWord?.term || text?.textId == null) return;
    const status = displayedWord.status ?? 0;
    const isTracked = status > 0 && !!displayedWord.wordId;
    const target: WordStatusTarget = {
      textId: text.textId, term: displayedWord.term,
      word: { wordId: Number(displayedWord.wordId) || undefined, term: displayedWord.term,
        status, translation: displayedWord.translation },
      sentence: pickSentenceForTerm(displayedWord.term, [wordInfoRetranslateContext],
        languageConfig?.characterSubstitutions, languageConfig?.code || languageConfig?.languageCode || text.languageCode),
    };
    const updated = await appendAutoTranslation(displayedWord.term, {
      sentenceContext: wordInfoRetranslateContext,
    });
    // A tracked word keeps the added sense without an Enter; an untracked one still waits for a status.
    // Switching words cancels the request, so `updated` is null if the panel moved on.
    if (updated !== null && isTracked) void saveWordTranslation(target, updated);
  }, [displayedWord, text?.textId, text?.languageCode, languageConfig, appendAutoTranslation, wordInfoRetranslateContext, saveWordTranslation]);

  // Enter in the translation box and the panel's Save button: keep the status, or save as New.
  const handleSaveTranslation = useCallback(() => {
    if (!displayedWord) return;
    const statusToSave = (displayedWord.status ?? 0) > 0 ? displayedWord.status! : 1;
    void handleSaveWord(statusToSave, undefined, undefined, true);
  }, [displayedWord, handleSaveWord]);

  const handleTranslationKeyDown = useCallback((event: React.KeyboardEvent<HTMLTextAreaElement>) => {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault(); // Prevent newline in textarea
      handleSaveTranslation();
    }
  }, [handleSaveTranslation]);

  const handleFullTextTranslation = async () => {
    if (!text || !text.content) return;
    setShowTranslationPopup(true); setIsFullTextTranslating(true); setFullTextTranslation('');
    try {
      const response = await translateFullText(text.content, text.languageCode || 'auto', translationTargetLanguageCode);
      setFullTextTranslation(response?.translatedText || 'Translation failed.');
    } catch (error: unknown) { setFullTextTranslation(`Translation failed: ${(error as Error)?.message}`); }
    finally { setIsFullTextTranslating(false); }
  };

  const loadSummaryLanguages = useCallback(async () => {
    if (summaryLanguages.length > 0 || isLoadingSummaryLanguages) return;

    setIsLoadingSummaryLanguages(true);
    try {
      const languages = await getAllLanguages();
      setSummaryLanguages(Array.isArray(languages) ? languages : []);
    } catch (languagesError) {
      console.error('Failed to load summary languages:', languagesError);
      setSummaryLanguages([]);
    } finally {
      setIsLoadingSummaryLanguages(false);
    }
  }, [isLoadingSummaryLanguages, summaryLanguages.length]);

  const handleOpenSummaryPopup = useCallback(() => {
    if (!text?.content) return;

    setSummaryTargetLanguage(translationTargetLanguageCode);
    setSummaryText('');
    setSummaryError('');
    setShowSummaryPopup(true);
    loadSummaryLanguages();
  }, [loadSummaryLanguages, text?.content, translationTargetLanguageCode]);

  const handleSummarizeText = useCallback(async () => {
    if (!text?.content) return;

    const requestTextId = text.textId ?? null;
    setIsSummarizing(true);
    setSummaryText('');
    setSummaryError('');

    try {
      const response = await summarizeText(
        text.content,
        text.languageCode || 'auto',
        summaryTargetLanguage,
        200
      );
      if (currentTextIdForSummaryRef.current !== requestTextId) return;
      setSummaryText(response?.summaryText || 'Summary failed.');
    } catch (summaryErr: unknown) {
      if (currentTextIdForSummaryRef.current !== requestTextId) return;
      setSummaryError(`Summary failed: ${(summaryErr as Error)?.message}`);
    } finally {
      setIsSummarizing(false);
    }
  }, [summaryTargetLanguage, text?.content, text?.languageCode, text?.textId]);

  const handleTranslateUnknownWords = async ({ silent = false } = {}) => {
    if (!bulkTranslationAvailable) return;
    // Saved rows are merged into the word list; the list's own load, if still running, would
    // replace them with what it read before the save.
    if (!text || !text.content || !text.languageId || !bulkWordsReady) return;
    const callingChapter = text;
    const callingTextId = text.textId; // Capture which text we're translating for
    const session = offlineSessionRevision();
    const navSeq = chapterNavSeqRef.current;
    const opId = ++translateOpIdRef.current;
    const isCurrentChapter = () =>
      callingChapter !== null
      && activeVocabularyChapter.current === callingChapter
      && String(activeTextIdRef.current ?? '') === String(callingTextId ?? '')
      && chapterNavSeqRef.current === navSeq
      && offlineSessionRevision() === session;
    setTranslatingUnknown(true); setTranslateUnknownError('');
    try {
      // Use the same canonical tokenizer the reader renders with, so apostrophe
      // words (incl. curly ’ normalized to ') are captured whole rather than split.
      // Also extract parts of hyphenated words so they get individual translations
      const extractBulkWords = (content: string): string[] => extractWords(content, languageConfig).flatMap(word =>
        word.includes('-') ? [word, ...word.split('-').filter(Boolean)] : [word]);
      const allWords = extractBulkWords(text.content);
      const unknownCandidates = getBulkWordCandidates(allWords)
        .filter(({ saved }) => !saved || ((saved.status ?? 0) <= 2 && !saved.translation));
      const unknownWords = unknownCandidates.map(({ key }) => key);
      if (unknownWords.length === 0) { if (!silent && isCurrentChapter()) alert("No words found needing translation."); return; } // Exit early
      const translations = (await batchTranslateWords(unknownWords, translationTargetLanguageCode, text.languageCode)) as Record<string, string>;
      // Bail out if user navigated away or logged out during the API call
      if (!isCurrentChapter() || (silent && autoTranslateTextIdRef.current !== callingTextId)) return;
      const originalCaseMap = new Map<string, string>();
      allWords.forEach((w: string) => { const lower = lookupTerm(w); if (!originalCaseMap.has(lower)) { originalCaseMap.set(lower, w); } });
      // New words get the user's chosen status; words already tracked (Learning without a
      // translation) keep theirs and only get the translation.
      const newWordStatus = globalSettings.autoTranslateWordStatus || 5;
      const translatedTerms = unknownCandidates.map(({ key, saved }) => ({
        key,
        newlyTracked: !saved?.status,
        term: (koreanWordLookup || isFrenchLookupLanguage ? saved?.term : null) || originalCaseMap.get(key) || key,
        translation: translations?.[key] || '',
        status: newWordStatus
      })).filter(term => term.translation);

      if (translatedTerms.length === 0) { if (!silent && isCurrentChapter()) alert("No translations received."); return; } // Exit early

      const examplesByKey = new Map<string, string>();
      if (newWordStatus <= 4 && globalSettings.srsAutoCaptureExampleSentence !== false && callingTextId != null) {
        const remaining = new Set(translatedTerms.filter(term => term.newlyTracked).map(term => term.key));
        for (const segment of sentenceSegments) {
          if (remaining.size === 0) break;
          if (segment.type === 'title') continue;
          for (const { key } of getBulkWordCandidates(extractBulkWords(segment.text))) {
            if (remaining.delete(key)) examplesByKey.set(key, segment.text);
          }
        }
      }

      const termsToAdd = translatedTerms.map(({ key, term, translation, status }) => ({
        term, translation, status,
        ...(examplesByKey.has(key) ? { sentence: examplesByKey.get(key) } : {}),
      }));

      // Two-step workflow: first fetch translations, then save terms+translations
      let saved: AddTermsBatchResult;
      try {
        saved = await addTermsBatch(callingChapter.languageId!, termsToAdd, {
          keepExistingStatus: true,
          ...(examplesByKey.size > 0 && callingTextId != null ? { exampleTextId: callingTextId } : {}),
        });
      } catch (saveError: unknown) {
        console.error("Error saving translated terms:", saveError);
        if (!isCurrentChapter()) return;
        setTranslateUnknownError(`Failed to save terms: ${(saveError as Error)?.message}`);
        if (!silent) alert(`Error saving terms: ${(saveError as Error)?.message}`);
        return;
      }
      // Bail out if user navigated away or logged out before refreshing word list
      if (!isCurrentChapter() || (silent && autoTranslateTextIdRef.current !== callingTextId)) return;
      await applySavedWords(saved, callingChapter, isCurrentChapter);
      if (!silent && isCurrentChapter()) alert(`Successfully translated and updated ${termsToAdd.length} words.`);
    } catch (err: unknown) {
      console.error("Error translating unknown words:", err);
      if (!isCurrentChapter()) return;
      setTranslateUnknownError(`Failed: ${(err as Error)?.message}`);
      if (!silent) alert(`Error: ${(err as Error)?.message}`);
    } finally {
      if (translateOpIdRef.current === opId && isCurrentChapter()) setTranslatingUnknown(false);
    }
  };
  handleTranslateUnknownWordsRef.current = handleTranslateUnknownWords;

  const handleMarkAllUnknownAsKnown = async () => {
    if (!text || !text.content || !text.languageId || !text.textId || !bulkWordsReady) return;
    const callingChapter = text;
    const callingTextId = text.textId;
    const session = offlineSessionRevision();
    const navSeq = chapterNavSeqRef.current;
    const opId = ++markAllOpIdRef.current;
    const isCurrentChapter = () =>
      callingChapter !== null
      && activeVocabularyChapter.current === callingChapter
      && String(activeTextIdRef.current ?? '') === String(callingTextId ?? '')
      && chapterNavSeqRef.current === navSeq
      && offlineSessionRevision() === session;
    setIsMarkingAll(true); setError('');
    try {
      // Use the same canonical tokenizer the reader renders with, so apostrophe
      // words (incl. curly ’ normalized to ') are captured whole rather than split.
      const textWords = extractWords(text.content, languageConfig);
      // Also extract parts of hyphenated words
      const allWords: string[] = [];
      textWords.forEach((w: string) => {
        allWords.push(w);
        if (w.includes('-')) {
          w.split('-').forEach((part: string) => { if (part) allWords.push(part); });
        }
      });
      // Linking a text stores its unsaved words at status 0; those are untracked too.
      const unknownCandidates = getBulkWordCandidates(allWords).filter(({ saved }) => (saved?.status ?? 0) === 0);
      if (unknownCandidates.length === 0) { if (isCurrentChapter()) alert("No untracked words found."); return; } // Exit early
      const originalCaseMap = new Map<string, string>();
      allWords.forEach((w: string) => { const lower = lookupTerm(w); if (!originalCaseMap.has(lower)) { originalCaseMap.set(lower, w); } });
      const termsToMark = unknownCandidates.map(({ key, saved }) => ({
        term: (koreanWordLookup || isFrenchLookupLanguage ? saved?.term : null) || originalCaseMap.get(key) || key, translation: '', status: 5
      }));
      const saved = await addTermsBatch(callingChapter.languageId!, termsToMark);
      if (!isCurrentChapter()) return;
      await applySavedWords(saved, callingChapter, isCurrentChapter);
      if (isCurrentChapter()) alert(`Attempted to mark ${unknownCandidates.length} words as Known.`);
    } catch (err: unknown) {
      console.error("Error marking all unknown as known:", err);
      if (!isCurrentChapter()) return;
      setError(`Failed: ${(err as Error)?.message}`);
      alert(`Error: ${(err as Error)?.message}`);
    } finally {
      if (markAllOpIdRef.current === opId && isCurrentChapter()) setIsMarkingAll(false);
    }
  };

  const completionIntentBusy = useRef(false);
  const completeReaderLesson = async (skipStats: boolean) => {
    if (!text?.textId || completionIntentBusy.current) return;
    const callingChapter = text;
    const callingTextId = text.textId;
    const session = offlineSessionRevision();
    const navSeq = chapterNavSeqRef.current;
    const opId = ++completeOpIdRef.current;
    const isCurrentChapter = () =>
      callingChapter !== null
      && activeVocabularyChapter.current === callingChapter
      && String(activeTextIdRef.current ?? '') === String(callingTextId ?? '')
      && chapterNavSeqRef.current === navSeq
      && offlineSessionRevision() === session;
    completionIntentBusy.current = true;
    setCompleting(true);
    try {
      const textStats = await completeLesson(callingChapter.bookId ?? null, callingTextId, skipStats, {
        sourceRevision: callingChapter.studyRevision,
        ...(book?.rereadStartedAt ? { rereadStartedAt: book.rereadStartedAt } : {})
      });
      if (!isCurrentChapter()) return;
      // If standalone text, always go back to its Library folder after completion
      if (!callingChapter.bookId) {
        navigate(libraryPath(callingChapter.folderId));
      } else if (globalSettings.autoAdvanceToNextLesson && nextTextId) {
        navigate(`/texts/${nextTextId}`);
      } else if (globalSettings.showProgressStats) {
        setStats(textStats as LessonCompletionStats | null); // completeLesson returns Promise<unknown>; cast to the narrow stats shape consumed below.
        setShowStatsModal(true);
      } else {
        navigate(`/books/${callingChapter.bookId}`);
      }
    } catch (error: unknown) {
      if (isCurrentChapter()) alert(`Failed to complete lesson: ${(error as Error)?.message}`);
    } finally {
      if (completeOpIdRef.current === opId) {
        completionIntentBusy.current = false;
        setCompleting(false);
      }
    }
  };
  const handleCompleteLesson = () => completeReaderLesson(false);
  const handleCompleteWithoutReading = text?.isAudioLesson && !text.bookId
    ? () => completeReaderLesson(true)
    : undefined;

  // Sentence boundaries come from readerText in both reading modes.
  const renderSentence = useCallback((content: React.ReactNode, sentenceIndex: number) => (
    <span
      key={`sentence-${sentenceIndex}`}
      className="sentence"
      data-sentence-index={sentenceIndex}
      onContextMenu={(e) => handleSentenceContextMenu(e, sentenceIndex)}
      onClickCapture={(e) => focusSentenceIndexFromNode(e.target as Node)}
      onTouchEndCapture={(e) => focusSentenceIndexFromNode(e.target as Node)}
      style={{ display: 'inline' }}
    >
      {isBookmarked(sentenceIndex) && <span className="bookmark-icon" aria-label="bookmark">🔖</span>}
      {content}
    </span>
  ), [focusSentenceIndexFromNode, handleSentenceContextMenu, isBookmarked]);

  // --- Rendering Logic ---
  // --- Loading/Error/NotFound States ---
  const waitingForSubtitles = hasAudioTranscript && !srtLines.length && (isSentenceMode || displayMode === 'audio');
  if (loading || (text && isSentenceMode && !error && !sentenceSourceReady && !waitingForSubtitles)) { return <Container className="py-5 text-center"><Spinner animation="border" role="status"><span className="visually-hidden">Loading text</span></Spinner></Container>; }
  if (error) { return <Container className="py-5"><Alert variant="danger">{error}<Button onClick={() => navigate(-1)}>Back</Button></Alert></Container>; }
  if (!text) { return <Container className="py-5"><Alert variant="warning">Text not found<Button onClick={() => navigate(libraryPath())}>Back</Button></Alert></Container>; }
  // --- End Loading/Error States ---

  const subtitleNotice = (
    <Alert variant={subtitlesUnavailable ? 'warning' : 'secondary'} role={subtitlesUnavailable ? 'alert' : 'status'} className="m-3">
      <p>{subtitlesUnavailable ? 'The subtitles for this lesson could not be loaded.' : 'Loading subtitles…'}</p>
      <div className="d-flex flex-wrap gap-2">
        {subtitlesUnavailable && <Button size="sm" variant="outline-secondary" onClick={retrySubtitles}>Retry subtitles</Button>}
        <Button size="sm" variant="outline-secondary" onClick={() => {
          setDisplayMode('text');
          if (isSentenceMode) setSentenceModeEnabled(false);
        }}>Read full text</Button>
      </div>
    </Alert>
  );

  // DEBUG: Log isAudioLesson state before rendering

  const primaryControls = (
    <PrimaryControls
      isAudioLesson={hasAudioTranscript}
      displayMode={displayMode}
      setDisplayMode={setDisplayMode}
      isSentenceMode={isSentenceMode}
      setSentenceModeEnabled={setSentenceModeEnabled}
    />
  );

  const navigationControls = <ReaderNavigation text={text} navigate={navigate} />;

  const secondaryControls = (
    <SecondaryControls
      isMobile={isMobile}
      isAudioTranscript={hasAudioTranscript && displayMode === 'audio' && !isSentenceMode}
      isSentenceMode={isSentenceMode}
      readingPaneWidthLimit={readingPaneWidthLimit}
      globalSettings={globalSettings}
      setReadingDensity={setReadingDensity}
      setReaderContentWidth={setReaderContentWidth}
      setShowWordInfoPanel={setShowWordInfoPanel}
      setReaderParagraphIndent={setReaderParagraphIndent}
      setReaderTextAlignment={setReaderTextAlignment}
      setTextFont={setTextFont}
      setTextSize={setTextSize}
      setLeftPanelWidth={setLeftPanelWidth}
      handleLineSpacingChange={handleLineSpacingChange}
      handleParagraphSpacingChange={handleParagraphSpacingChange}
      resetReadingAppearance={resetReadingAppearance}
      text={text}
      loading={loading}
      handleFullTextTranslation={handleFullTextTranslation}
      handleOpenSummaryPopup={handleOpenSummaryPopup}
      isSummarizing={isSummarizing}
      handleTranslateUnknownWords={handleTranslateUnknownWords}
      translatingUnknown={translatingUnknown}
      handleMarkAllUnknownAsKnown={handleMarkAllUnknownAsKnown}
      isMarkingAll={isMarkingAll}
      wordsReady={bulkWordsReady}
    />
  );

  const readerLessonActions = (
    <ReaderLessonActions
      text={text}
      isAudioLesson={isAudioLesson}
      previousTextId={previousTextId}
      nextTextId={nextTextId}
      isLastBookPart={isLastBookPart}
      completing={completing}
      navigate={navigate}
      handleCompleteLesson={handleCompleteLesson}
      handleCompleteWithoutReading={handleCompleteWithoutReading}
    />
  );

  // --- Main Return JSX ---
  const hasDesktopWordPanel = !isMobile && showWordInfoPanel;
  const effectiveLeftPanelWidth = hasDesktopWordPanel
    ? globalSettings.leftPanelWidth || DEFAULT_READER_APPEARANCE.leftPanelWidth
    : 100;

  // Composite props built once and reused at both WordInfoPanel callsites
  // (desktop right-panel + mobile bottom-sheet). Phase E3 grouped the
  // pre-existing 25-prop interface into 5 named composites.
  const savedWord = getWordData(selectedWord || displayedWord?.term || '');
  const selectedWordMutation = wordStatusStates.find(state => savedWord?.wordId
    ? state.wordId === savedWord.wordId : lookupTerm(state.term) === lookupTerm(selectedWord || displayedWord?.term || ''));
  const wordInfoProps = {
    characterShortcutsEnabled: globalSettings.readerCharacterShortcutsEnabled ?? true,
    displayedWord,
    selectedWord,
    saveSuccess: saveSuccess || !!(selectedWordMutation?.confirmedSequence && !selectedWordMutation.pending &&
      !selectedWordMutation.queuedOffline && !selectedWordMutation.error),
    translation: {
      value: translation,
      // From the word list, which changes only on save; AI Translate updates displayedWord too.
      saved: savedWord ? (savedWord.translation ?? '') : undefined,
      setValue: handleTranslationValueChange,
      onKeyDown: handleTranslationKeyDown,
      isTranslating,
      error: wordTranslationError,
    },
    speech: {
      sentenceTtsEnabled,
      canUseSentenceTts,
      isSpeakingWord,
      onSpeakWord: speakDisplayedWord,
    },
    actions: {
      onSaveWord: handleSaveWord,
      onSaveTranslation: handleSaveTranslation,
      onSaveExactForm: handleSaveExactForm,
      onSelectLemma: (lemma: string) => handleWordClick(displayedWord?.surface || selectedWord, { candidateLemma: lemma, selectionContext: selectedWordAiContext }),
      processingWord,
      onReadingCredit: globalSettings.srsAutoCreateCards === 'never' ? undefined : handleReadingCredit,
      onRetranslateWithContext: providerActionsAvailable ? handleRetranslateWithContext : undefined,
      canRetranslate: !!displayedWord?.term && !!wordInfoRetranslateContext,
      onAddTranslationWithContext: providerActionsAvailable ? handleAddTranslationWithContext : undefined,
      canAddTranslation: !!displayedWord?.term && !!wordInfoRetranslateContext,
      onDeleteWord: handleDeleteWord,
    },
    bookmark: {
      isSentenceBookmarked: isBookmarked(currentSegmentIndex),
      onToggleBookmark: handleToggleBookmarkForCurrentSentence,
    },
    language: {
      languageConfig,
    },
    definition: {
      enabled:
        providerActionsAvailable && globalSettings.wordTranslationProvider === 'wiktionary' &&
        !!globalSettings.wiktionaryRichDisplay,
      sourceLanguageCode: text?.languageCode ?? '',
    },
    phraseSelection:
      activePhraseSelection && activePhraseSelection.words.length > 1
        ? {
            canExtendPrev: activePhraseSelection.startIndex > 0,
            canExtendNext: activePhraseSelection.endIndex < activePhraseSelection.words.length - 1,
            onExtendPrev: handleExtendPhrasePrev,
            onExtendNext: handleExtendPhraseNext,
          }
        : undefined,
  };
  const canPlayAudio = !isMultiUser() || (can('audio') && !isOfflineAccountSession());
  const offlineDownload = (!isMultiUser() || can('offline-study')) && isAudioLesson && audioSrc && text?.textId ? (
    <DownloadForOfflineButton
      key={text.textId}
      audioSrc={audioSrc}
      hasTranscript={!!text.hasSrtContent}
      lesson={{
        textId: text.textId,
        title: text.title || 'Untitled lesson',
        languageName: text.languageName,
        languageCode: text.languageCode,
        transcript: srtLines,
      }}
    />
  ) : null;
  const studyControls = text?.textId ? (
    <LessonStudyPanel textId={text.textId} bookId={text.bookId} sourceRevision={text.studyRevision}
      rereadStartedAt={book?.rereadStartedAt} hasAudio={canPlayAudio && (!!text.isAudioLesson || !!audioSrc || (book?.audiobookTracks?.length ?? 0) > 0)} />
  ) : null;
  const pendingWordCount = wordStatusStates.filter(state => state.pending).length;
  const queuedWordCount = wordStatusStates.filter(state => state.queuedOffline && !state.pending).length;
  const wordStatusFeedback = <>
      <div className="reader-save-feedback visually-hidden" role="status" aria-live="polite" aria-atomic="true">
        {wordStatusAnnouncement}
      </div>
      <div className="reader-save-pending px-3 small">
        {[
          pendingWordCount > 0 ? `Saving ${pendingWordCount} word${pendingWordCount === 1 ? '' : 's'}.` : '',
          queuedWordCount > 0 ? `${queuedWordCount} word${queuedWordCount === 1 ? '' : 's'} queued offline.` : '',
        ].filter(Boolean).join(' ')}
      </div>
      {wordStatusStates.some(state => state.error) && (
        <section className="reader-save-errors px-3 py-2" aria-label="Word save errors">
          {wordStatusStates.filter(state => state.error).map(state => (
            <div key={state.key} className="d-flex flex-wrap align-items-center gap-2">
              <span>{state.error}</span>
              {state.conflictId === undefined && (
                <Button variant="outline-secondary" size="sm" onClick={() => { void retryWordStatus(state.key); }}
                  aria-label={`Retry saving ${state.term}`}>Retry</Button>
              )}
            </div>
          ))}
        </section>
      )}
  </>;
  return (
    <div className={`text-display-wrapper lesson-page px-0 mx-0 w-100 reader-ui-${readingUiMode}`}>
      {!isLookupSheetOpen && wordStatusFeedback}
      <MobileLessonHeader
        isMobile={isMobile}
        showMobileHeader={showMobileHeader}
        setShowMobileHeader={setShowMobileHeader}
        showMoreControls={showMoreControls}
        setShowMoreControls={setShowMoreControls}
        text={text ? { title: text.title ?? undefined } : text}
        navigationControls={navigationControls}
        primaryControls={primaryControls}
        secondaryControls={secondaryControls}
        readerLessonActions={readerLessonActions}
        studyControls={studyControls}
        hasAudio={canPlayAudio && (isAudioLesson || (book?.audiobookTracks?.length ?? 0) > 0)}
        isAudioPlaying={isAudioPlaying}
        toggleAudioPlayback={() => togglePlaybackRef.current?.()}
      />
      <LessonHeader
        isMobile={isMobile}
        text={text}
        navigationControls={navigationControls}
        words={words}
        isAudioLesson={canPlayAudio && isAudioLesson}
        book={canPlayAudio ? book : null}
        primaryControls={primaryControls}
        secondaryControls={secondaryControls}
        readerLessonActions={readerLessonActions}
        translateUnknownError={translateUnknownError}
        audioSrc={canPlayAudio ? audioSrc : null}
        textId={textId}
        audioRef={audioRef}
        onTimeUpdate={handleAudioTimeUpdate}
        onSeek={handleAudioSeek}
        onPlaybackStateChange={handleAudioPlaybackStateChange}
        segmentPlaybackRequest={segmentPlaybackRequest}
        showDesktopLessonControls={showDesktopLessonControls}
        setShowDesktopLessonControls={setShowDesktopLessonControls}
        offlineDownload={offlineDownload}
        studyControls={studyControls}
      />

      {/* Mobile Audio Player - Show for audio lessons on mobile only */}
      {canPlayAudio && isMobile && isAudioLesson && audioSrc && (
        <div className="audio-player-container p-2 border-bottom theme-aware-audio-player-container lesson-audio-bar">
          <AudiobookPlayer
            key="lesson-audio-player-mobile"
            togglePlaybackRef={togglePlaybackRef}
            type="lesson"
            audioSrc={audioSrc}
            textId={textId}
            sourceRevision={text?.studyRevision}
            languageId={text?.languageId}
            audioRef={audioRef}
            onTimeUpdate={handleAudioTimeUpdate}
            onSeek={handleAudioSeek}
            onPlaybackStateChange={handleAudioPlaybackStateChange}
            segmentPlaybackRequest={segmentPlaybackRequest}
          />
          {offlineDownload && <div className="mt-1">{offlineDownload}</div>}
        </div>
      )}

      {/* Mobile Audiobook Player - book-mode playback for audiobooks on mobile.
          The floating Play/Pause button uses the same player controls as audio lessons. */}
      {canPlayAudio && isMobile && !isAudioLesson && (book?.audiobookTracks?.length ?? 0) > 0 && (
        <div className="audio-player-container p-2 border-bottom theme-aware-audio-player-container lesson-audio-bar">
          <AudiobookPlayer
            key="book-audio-player-mobile"
            togglePlaybackRef={togglePlaybackRef}
            type="book"
            book={book}
            audioRef={audioRef}
            onPlaybackStateChange={handleAudioPlaybackStateChange}
          />
        </div>
      )}

      {/* Main Content Area */}
      <div ref={paneContainerRef} className={`resizable-container resizable-container-${readingUiMode}`}>
        {/* Left Panel (Reading Area) */}
        <div
          id={readingPaneId}
          className={`left-panel left-panel-${readingUiMode}`}
          style={{
            width: `${effectiveLeftPanelWidth}%`,
            minHeight: readingUiMode === 'modern' ? 0 : 'calc(100vh - 130px)',
            height: readingUiMode === 'modern' ? 'calc(100vh - 130px)' : 'auto',
            padding: '0',
            position: 'relative'
          }}
        >
          <div className="d-flex flex-column" style={{ minHeight: '100%', height: '100%' }}>
            <div
              className={`flex-grow-1 reader-main-surface reader-main-surface-${readingUiMode}`}
              ref={readingContainerRef}
            >
              <div
                className={`reader-main-surface-inner reader-main-surface-inner-${readingUiMode}`}
                data-reader-font={readerFontOption(globalSettings.textFont).value}
                style={{
                  '--reader-content-max-width': readerContentMaxWidth(globalSettings.readerContentWidth),
                  '--reading-line-height': globalSettings.lineSpacing,
                  '--reader-paragraph-spacing': `${globalSettings.paragraphSpacing}em`,
                } as React.CSSProperties}
              >
                {waitingForSubtitles ? subtitleNotice : isSentenceMode ? (
                  <SentenceModeView
                    currentSegment={currentSentenceSegment}
                    segmentCount={sentenceSegments.length}
                    currentSegmentIndex={currentSegmentIndex}
                    creditedSegmentCount={creditedSegmentCount}
                    fontStyle={getFontStyling(isMobile ? mobileReadingConfig.lineSpacing : globalSettings.lineSpacing)}
                    textAlignment={globalSettings.readerTextAlignment}
                    processTextContent={processTextContent}
                    handleWordSelection={handleWordSelection}
                    textContentRef={textContentRef}
                    canGoPrev={currentSegmentIndex > 0}
                    canGoNext={currentSegmentIndex < sentenceSegments.length - 1}
                    onPrev={() => moveToAdjacentSentence(-1)}
                    onNext={() => moveToAdjacentSentence(1)}
                    onReplayAudio={replayCurrentSegmentAudio}
                    canUseSentenceTts={canUseSentenceTts}
                    isSpeakingSentence={isSpeakingSentence}
                    sentenceTtsEnabled={sentenceTtsEnabled}
                    setSentenceTtsEnabled={setSentenceTtsEnabled}
                    sentenceTtsRate={sentenceTtsRate}
                    setSentenceTtsRate={setSentenceTtsRate}
                    isAudioLesson={hasAudioTranscript}
                    sentenceAudioRepeats={sentenceAudioRepeats}
                    setSentenceAudioRepeats={setSentenceAudioRepeats}
                    onShowTranslation={providerActionsAvailable ? handleSegmentTranslationToggle : undefined}
                    onShowExplanation={providerActionsAvailable ? handleSegmentExplanationToggle : undefined}
                    isTranslatingSegment={isTranslatingSegment}
                    isExplainingSegment={isExplainingSegment}
                    isTranslationVisible={visibleTranslationIndex === currentSentenceSegment?.index}
                    isExplanationVisible={visibleExplanationIndex === currentSentenceSegment?.index}
                    currentSegmentTranslation={currentSentenceSegment ? segmentTranslations[currentSentenceSegment.index] : ''}
                    currentSegmentExplanation={currentSentenceSegment ? segmentExplanations[currentSentenceSegment.index] : ''}
                    languageCode={text?.languageCode}
                    rightToLeft={languageConfig?.rightToLeft}
                    translationLanguageCode={translationTargetLanguageCode}
                  />
                ) : hasAudioTranscript && displayMode === 'audio' ? (
                  <AudioTranscriptView
                    isMobile={isMobile}
                    srtLines={srtLines}
                    currentSrtLineId={currentSrtLineId}
                    isAudioPlaying={isAudioPlaying}
                    getFontStyling={getFontStyling}
                    handleLineClick={handleLineClick}
                    handleWordSelection={handleWordSelection}
                    processTextContent={processTextContent}
                    globalSettings={globalSettings}
                    mobileReadingConfig={mobileReadingConfig}
                    textContentRef={textContentRef}
                    readingContainerRef={readingContainerRef}
                    listRef={listRef}
                    languageCode={text?.languageCode}
                    rightToLeft={languageConfig?.rightToLeft}
                  />
                ) : (
                  <StandardTextView
                    text={text}
                    globalSettings={globalSettings}
                    readingUiMode={readingUiMode}
                    mobileReadingConfig={mobileReadingConfig}
                    getFontFamilyForList={getFontFamilyForList}
                    handleWordSelection={handleWordSelection}
                    processTextContent={processTextContent}
                    renderSentence={renderSentence}
                    languageConfig={languageConfig}
                    isMobile={isMobile}
                    textContentRef={textContentRef}
                    canUseSentenceTts={canUseSentenceTts}
                    isSpeakingSentence={isSpeakingSentence}
                    sentenceTtsEnabled={sentenceTtsEnabled}
                    setSentenceTtsEnabled={setSentenceTtsEnabled}
                    sentenceTtsRate={sentenceTtsRate}
                    setSentenceTtsRate={setSentenceTtsRate}
                    onSpeakSentence={speakCurrentSentence}
                    handleCompleteLesson={handleCompleteLesson}
                    handleCompleteWithoutReading={handleCompleteWithoutReading}
                    completing={completing}
                    isLastBookPart={isLastBookPart}
                    rightToLeft={languageConfig?.rightToLeft}
                  />
                )}
              </div>
            </div>
          </div>
          {hasDesktopWordPanel && <ReaderPaneDivider
            containerRef={paneContainerRef} wordPanelRef={wordPanelRef} readingPaneId={readingPaneId}
            width={effectiveLeftPanelWidth} widthLimit={readingPaneWidthLimit}
            onWidthChange={setLeftPanelWidth} onWidthLimitChange={setReadingPaneWidthLimit}
          />}
        </div>

        {/* Right Panel (Word Info) - desktop only. No top padding: the header's bottom margin
            already spaces it, so the card gets the same gap on every side. */}
        {hasDesktopWordPanel && (
          <div ref={wordPanelRef} className={`right-panel right-panel-${readingUiMode}`} style={{ width: `${100 - effectiveLeftPanelWidth}%`, height: 'calc(100vh - 130px)', overflowY: 'auto', padding: '0 var(--space-sm) var(--space-sm)', position: 'relative' }}>
            <Card className="border-0 h-100"><Card.Body className="p-2 d-flex flex-column text-start">
              <h5 className="mb-2 flex-shrink-0 word-info-title">Word Info</h5>
              <div className="flex-grow-1" style={{ overflowY: 'auto', paddingBottom: 'var(--space-xs)' }}>
                <WordInfoPanel {...wordInfoProps} />
              </div>

            </Card.Body></Card>
          </div>
        )}
      </div>

      <WordLookupSheet show={isLookupSheetOpen} onClose={() => {
        setIsWordPanelOpen(false);
        lastHandledSelectionRef.current = '';
      }} onRestoreFocus={() => {
        const anchor = lookupReturnElementRef.current;
        const target = anchor?.generation === lookupGeneration && anchor.element.isConnected ? anchor.element : textContentRef.current;
        lookupReturnElementRef.current = null;
        if (!target?.isConnected) return;
        target.tabIndex = -1;
        target.focus({ preventScroll: true });
        target.scrollIntoView?.({ block: 'nearest', behavior: getScrollBehavior() });
      }}>
        {isLookupSheetOpen && wordStatusFeedback}
        <WordInfoPanel {...wordInfoProps} />
      </WordLookupSheet>

      {/* Modals */}
      <Modal show={showStatsModal} onHide={() => setShowStatsModal(false)} centered>
        <Modal.Header closeButton><Modal.Title>Lesson Completed!</Modal.Title></Modal.Header>
        <Modal.Body>
          {stats && (
            <div className="text-center">
              <h5>Book Progress</h5>
              <ProgressBar now={stats.completionPercentage || 0} label={`${(stats.completionPercentage || 0).toFixed(1)}%`} className="mb-3" />
              <Row>
                <Col>Known: <Badge bg="success">{stats.knownWords}</Badge></Col>
                <Col>Learning: <Badge bg="warning">{stats.learningWords}</Badge></Col>
                <Col>Total: <Badge bg="info">{stats.totalWords}</Badge></Col>
              </Row>
            </div>
          )}
        </Modal.Body>
        <Modal.Footer>
          <Button variant="secondary" onClick={() => setShowStatsModal(false)}>Close</Button>
          {nextTextId && <Button variant="success" onClick={() => { setShowStatsModal(false); navigate(`/texts/${nextTextId}`); }}>Next Lesson</Button>}
          {text?.bookId && <Button variant="primary" onClick={() => navigate(`/books/${text.bookId}`)}>Back to Book</Button>}
        </Modal.Footer>
      </Modal>
      <TranslationPopup show={showTranslationPopup} handleClose={() => setShowTranslationPopup(false)} originalText={text?.content || ''} translatedText={fullTextTranslation} isTranslating={isFullTextTranslating} />
      <SummaryPopup
        show={showSummaryPopup}
        handleClose={() => setShowSummaryPopup(false)}
        title={text?.title || 'Current text'}
        sourceLanguage={text?.languageName || text?.languageCode || 'Auto'}
        targetLanguage={summaryTargetLanguage}
        setTargetLanguage={setSummaryTargetLanguage}
        languages={summaryLanguages}
        isLoadingLanguages={isLoadingSummaryLanguages}
        summaryText={summaryText}
        isSummarizing={isSummarizing}
        error={summaryError}
        onSummarize={handleSummarizeText}
      />

    </div>
  );
};

export default function TextDisplayPage() {
  const { textId } = useParams();
  return <ErrorBoundary key={textId} title="Unable to display this text"><TextDisplay /></ErrorBoundary>;
}
