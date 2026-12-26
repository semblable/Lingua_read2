import storage from '../utils/storage';
import { can, isMultiUser, isOfflineAccountSession } from '../utils/accountSession';
import { hasModalKeyboardOwner, isInteractiveKeyboardTarget } from '../utils/keyboard';
import React, { useState, useEffect, useLayoutEffect, useCallback, useMemo, useRef } from 'react';
import { Container, Card, Button, Spinner, Alert, Form, Row, Col, Badge, ProgressBar } from 'react-bootstrap';
import { Modal } from '../components/SessionPortals';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { SettingsContext } from '../contexts/SettingsContext';
import { getAllLanguages, getSrsDeckCards, getSrsDueCards, submitSrsReview, getSrsStats, updateUserSettings, undoSrsReview, cancelQueuedSrsReview, getSrsForecast, suspendSrsCard, unsuspendSrsCard, burySrsCard, updateSrsCard, getSrsHeatmap, getSrsAnalytics, getSrsSuspendedCards } from '../utils/api';
import { ApiError } from '../utils/api/client';
import type { Language } from '../utils/api/languages';
import type { SrsExampleSentenceDisplay } from '../utils/api/settings';
import type { SrsDueCards, SrsStats, SrsForecast, SrsHeatmap, SrsAnalytics, SrsSuspendedCards } from '../utils/api/srs';
import { parseDeckId } from '../utils/srsDeckBrowserQuery';
import {
  createSessionQueue,
  formatInterval,
  nextCard,
  remainingCount,
  requeue,
  takeCard,
  type SessionQueue,
} from '../utils/srsSessionQueue';
import {
  WORD_STATUS_LABELS as STATUS_LABELS,
  WORD_STATUS_VARIANTS as STATUS_VARIANTS,
  type WordStatus
} from '../types/wordStatus';
import SrsCardFace from '../components/srs/SrsCardFace';
import SrsAnswerTools from '../components/srs/SrsAnswerTools';
import SrsCardEditor from '../components/srs/SrsCardEditor';
import SrsCardInfoModal from '../components/srs/SrsCardInfoModal';
import SrsCardDisplaySettings from '../components/srs/SrsCardDisplaySettings';
import SrsDeckOptions from '../components/srs/SrsDeckOptions';
import ChartDataTable from '../components/statistics/ChartDataTable';
import { useCardReviewTimer } from '../hooks/useCardReviewTimer';
import { formatDurationMs } from '../utils/srsStatistics';
import { sentenceContainsTerm } from '../utils/readerText';
import type { SrsCardContent } from '../utils/api/srsCardContent';
import './SrsReview.css';

type DueCard = SrsDueCards[number];
type ForecastEntry = SrsForecast[number];
type HeatmapEntry = SrsHeatmap[number];

// What undo needs to put the session back as it was before the last grade.
type LastGrade = {
  card: DueCard;
  clozePrompt: string | null;
  queue: SessionQueue<DueCard>;
  clientEventId: string;
  logId: number | null; // null while the grade waits in the offline queue
  durationMs: number;
};

// Local calendar date as YYYY-MM-DD. (toISOString() would give the UTC date,
// which is yesterday for part of every evening east of Greenwich.)
const localDateKey = (d: Date): string =>
  `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

// Parses a server YYYY-MM-DD as a local date, not as UTC midnight.
const parseLocalDate = (key: string): Date => new Date(`${key}T00:00:00`);

const learningDueAt = (card: DueCard): number | null =>
  card.isLearning && card.nextReviewAt ? Date.parse(card.nextReviewAt) : null;

const isUntouchedNewCard = (card: DueCard | null | undefined): boolean =>
  !!card && !card.isLearning && !card.hasEverGraduated && (card.repetitions ?? 0) === 0 && card.retrievability == null;

const FLAG_COLORS = ['', '🟥', '🟧', '🟨', '🟩'];
const FLAG_LABELS = ['None', 'Red', 'Orange', 'Yellow', 'Green'];

// Controls whether cloze and mixed card styles render ClozeReviewCard on the client.
const CLOZE_REVIEW_ENABLED = true;
const SESSION_SIZES = [10, 25, 50, 100, 200];
const SESSION_SIZE_KEY = 'srsSessionSize';

const parseSessionLimit = (value: string | null): number | undefined => {
  const limit = Number(value);
  return Number.isInteger(limit) && limit > 0 ? Math.min(200, limit) : undefined;
};

const nextMixedModeSeed = (): number => Math.floor(Math.random() * 0x100000000);

const GRADE_LABELS = [
  { grade: 0, label: 'Again', variant: 'danger', key: '1' },
  { grade: 1, label: 'Hard', variant: 'warning', key: '2' },
  { grade: 2, label: 'Good', variant: 'success', key: '3' },
  { grade: 3, label: 'Easy', variant: 'info', key: '4' },
];

/**
 * Decide whether a given card should render as a cloze in "mixed" mode.
 * Knuth multiplicative hash of (cardId XOR sessionSeed) — deterministic
 * per (id, seed), so the card type is stable across re-renders within a
 * session, but a fresh seed each session means users can't game the
 * deterministic id-parity pattern the old `cardId % 2` produced.
 *
 * We branch on the high bit, not the low one: 2654435761 is odd, so
 * `(x * 2654435761) & 1 === x & 1` and the multiplication does nothing to
 * the low bit. Knuth's multiplicative hash puts its entropy in the upper
 * bits — `h >>> 31` gives a well-mixed bit that doesn't track input parity.
 */
const shouldRenderClozeForMixedMode = (cardId: number, sessionSeed: number): boolean => {
  const h = Math.imul((cardId ^ sessionSeed) >>> 0, 2654435761) >>> 0;
  return (h >>> 31) === 0;
};

const SrsReview = () => {
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [savedSessionSize, setSavedSessionSize] = useState(() => storage.getItem(SESSION_SIZE_KEY));
  const sessionLimit = parseSessionLimit(searchParams.get('limit')) ?? parseSessionLimit(savedSessionSize) ?? 50;
  const sessionSizes = SESSION_SIZES.includes(sessionLimit)
    ? SESSION_SIZES
    : [...SESSION_SIZES, sessionLimit].sort((a, b) => a - b);

  // Random seed for "mixed" SRS card type — see shouldRenderClozeForMixedMode.
  // Stable for the lifetime of this mounted component (one review session),
  // so card types don't flip mid-card on re-render.
  const [mixedModeSessionSeed, setMixedModeSessionSeed] = useState(nextMixedModeSeed);

  // Setup state
  const urlLanguageId = searchParams.get('languageId');
  const [languages, setLanguages] = useState<Language[]>([]);
  const [languagesLoaded, setLanguagesLoaded] = useState(false);
  const [selectedLanguage, setSelectedLanguage] = useState(() =>
    urlLanguageId ? '' : (storage.getItem('srsSelectedLanguage') || '')
  );
  const reviewDeckId = selectedLanguage === urlLanguageId ? parseDeckId(searchParams.get('deckId')) : null;
  const [syncedUrlLanguageKey, setSyncedUrlLanguageKey] = useState<string | null>(null);
  // Include Known (5): stats count all due SRS cards; excluding 5 hid due "Known" words from sessions.
  const [statusFilter, setStatusFilter] = useState<number[]>([1, 2, 3, 4, 5]);
  const [onlyOneTarget, setOnlyOneTarget] = useState(false);

  // Load languages
  useEffect(() => {
    const fetchLanguages = async () => {
      try {
        const data = await getAllLanguages();
        setLanguages(data);
        setLanguagesLoaded(true);
      } catch (err) {
        console.error('Failed to load languages:', err);
      }
    };
    fetchLanguages();
  }, []);

  useEffect(() => {
    if (languagesLoaded && urlLanguageId && selectedLanguage === urlLanguageId) {
      storage.setItem('srsSelectedLanguage', urlLanguageId);
    }
  }, [languagesLoaded, urlLanguageId, selectedLanguage]);

  // Settings
  const { settings, updateSetting } = React.useContext(SettingsContext);
  const [showSettingsModal, setShowSettingsModal] = useState(false);
  // Form inputs return strings from onChange events; consumers parseInt at
  // read sites. Widen the state shape so the setters compile.
  type SrsLocalSettings = {
    srsMaxNewCards: number | string;
    srsMaxReviews: number | string;
    srsReviewOrder: string;
    srsNewCardOrder: string;
    srsNewCardsIgnoreReviewLimit: boolean;
    srsLearningStepMinutes: string;
    srsMaxIntervalDays: number | string;
    srsLapseMinimumIntervalDays: number | string;
    srsCardType: string;
    srsAutoCaptureExampleSentence: boolean;
    srsExampleSentenceDisplay: SrsExampleSentenceDisplay;
    srsRelearningStepMinutes: string;
    srsDesiredRetention: number | string;
    srsDayStartHour: number | string;
    srsFsrsWeights: string;
    srsAutoCreateCards: string;
    srsStatusSyncMode: string;
    srsStatusLevel3Days: number | string;
    srsStatusLevel4Days: number | string;
    srsAutoKnownDays: number | string;
    srsKnownCardAction: string;
    srsLeechThreshold: number | string;
    srsLeechAction: string;
  };
  const buildLocalSettings = (s: typeof settings): SrsLocalSettings => ({
    srsMaxNewCards: s?.srsMaxNewCards ?? 20,
    srsMaxReviews: s?.srsMaxReviews ?? 200,
    srsReviewOrder: s?.srsReviewOrder ?? 'mix',
    srsNewCardOrder: s?.srsNewCardOrder ?? 'recent_frequent',
    srsNewCardsIgnoreReviewLimit: s?.srsNewCardsIgnoreReviewLimit ?? false,
    srsLearningStepMinutes: s?.srsLearningStepMinutes ?? '1,10',
    srsMaxIntervalDays: s?.srsMaxIntervalDays ?? 36500,
    srsLapseMinimumIntervalDays: s?.srsLapseMinimumIntervalDays ?? 1,
    srsCardType: s?.srsCardType ?? 'translation',
    srsAutoCaptureExampleSentence: s?.srsAutoCaptureExampleSentence ?? true,
    srsExampleSentenceDisplay: s?.srsExampleSentenceDisplay ?? 'front',
    srsRelearningStepMinutes: s?.srsRelearningStepMinutes ?? '10',
    srsDesiredRetention: s?.srsDesiredRetention ?? 0.9,
    srsDayStartHour: s?.srsDayStartHour ?? 4,
    srsFsrsWeights: s?.srsFsrsWeights ?? '',
    srsAutoCreateCards: s?.srsAutoCreateCards ?? 'always',
    srsStatusSyncMode: s?.srsStatusSyncMode ?? 'promote',
    srsStatusLevel3Days: s?.srsStatusLevel3Days ?? 7,
    srsStatusLevel4Days: s?.srsStatusLevel4Days ?? 21,
    srsAutoKnownDays: s?.srsAutoKnownDays ?? 0,
    srsKnownCardAction: s?.srsKnownCardAction ?? 'keep',
    srsLeechThreshold: s?.srsLeechThreshold ?? 8,
    srsLeechAction: s?.srsLeechAction ?? 'tag'
  });

  const [prevSettings, setPrevSettings] = useState(settings);
  const [localSettings, setLocalSettings] = useState<SrsLocalSettings>(() => buildLocalSettings(settings));
  const [settingsError, setSettingsError] = useState<string | null>(null);

  // Session state. The queue holds the cards still to come (including learning
  // cards that come back within the session); currentCard has been taken out of it.
  const [queue, setQueue] = useState<SessionQueue<DueCard>>({ unseen: [], learning: [] });
  const [currentCard, setCurrentCard] = useState<DueCard | null>(null);
  const [lastGrade, setLastGrade] = useState<LastGrade | null>(null);
  // Undefined is the front face. On reveal, keep the prompt the learner answered
  // through grading even if they edit the card's example from the answer.
  const [revealedClozePrompt, setRevealedClozePrompt] = useState<string | null | undefined>(undefined);
  const isFlipped = revealedClozePrompt !== undefined;
  const [sessionStarted, setSessionStarted] = useState(false);
  const [sessionComplete, setSessionComplete] = useState(false);
  const [reviewedCount, setReviewedCount] = useState(0);
  const [inspectedCardId, setInspectedCardId] = useState<number | null>(null);
  const [editingCard, setEditingCard] = useState<{
    id: number;
    mode: 'card' | 'examples' | 'find-example';
  } | null>(null);
  const [retranslateTrayOpen, setRetranslateTrayOpen] = useState(false);
  const [savingAnswerTranslation, setSavingAnswerTranslation] = useState(false);
  const [presentationId, setPresentationId] = useState(0);
  const [sessionDurationMs, setSessionDurationMs] = useState(0);

  // Loading/error
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const sessionIdRef = useRef(0);
  const gradedCardIdsRef = useRef<Set<number>>(new Set());
  const exampleShortcutRef = useRef<HTMLButtonElement | null>(null);
  const restoreExampleFocusRef = useRef(false);
  const cardActionBusy = submitting || savingAnswerTranslation;

  useEffect(() => () => {
    sessionIdRef.current++;
  }, []);

  useEffect(() => {
    if (editingCard || !restoreExampleFocusRef.current) return;
    restoreExampleFocusRef.current = false;
    exampleShortcutRef.current?.focus();
  }, [editingCard]);

  const { readDurationMs } = useCardReviewTimer({
    presentationId,
    isActive: sessionStarted && !sessionComplete && currentCard != null,
    isPaused: inspectedCardId != null || editingCard != null || showSettingsModal || cardActionBusy || retranslateTrayOpen,
  });

  // Stats
  const [stats, setStats] = useState<SrsStats | null>(null);
  const [namedDeckAvailability, setNamedDeckAvailability] = useState<{ language: string; deckId: number; due: number; available: number }>();
  const activeDeckAvailability = namedDeckAvailability?.deckId === reviewDeckId && namedDeckAvailability?.language === selectedLanguage
    ? namedDeckAvailability : undefined;
  const availableToday = reviewDeckId == null ? stats?.reviewableCount ?? stats?.dueCount : activeDeckAvailability?.available;
  const [statsLoading, setStatsLoading] = useState(false);
  const [forecast, setForecast] = useState<ForecastEntry[]>([]);
  const [heatmap, setHeatmap] = useState<HeatmapEntry[]>([]);
  const [analytics, setAnalytics] = useState<SrsAnalytics | null>(null);
  const [suspendedCards, setSuspendedCards] = useState<SrsSuspendedCards>([]);
  const statsRequest = useRef(0);

  // Shown briefly when a review moved the word's reader status (word-status sync)
  const [statusNotice, setStatusNotice] = useState<string | null>(null);

  // Undo state
  const [undoVisible, setUndoVisible] = useState(false);
  const [undoTimer, setUndoTimer] = useState(0);

  if (prevSettings !== settings) {
    setPrevSettings(settings);
    setLocalSettings(buildLocalSettings(settings));
  }

  const resetLanguageSessionState = () => {
    setLoading(false);
    setError(null);
    setStatusNotice(null);
    setStats(null);
    setNamedDeckAvailability(undefined);
    setStatsLoading(false);
    setForecast([]);
    setHeatmap([]);
    setAnalytics(null);
    setSuspendedCards([]);
    setInspectedCardId(null);
    setEditingCard(null);
    setRetranslateTrayOpen(false);
    setSavingAnswerTranslation(false);
    setSubmitting(false);
    setSessionStarted(false);
    setSessionComplete(false);
    setRevealedClozePrompt(undefined);
    setReviewedCount(0);
    setSessionDurationMs(0);
    setQueue({ unseen: [], learning: [] });
    setCurrentCard(null);
    setLastGrade(null);
    setUndoVisible(false);
    setUndoTimer(0);
  };

  const prevLanguageForSessionRef = useRef(selectedLanguage);
  useLayoutEffect(() => {
    if (prevLanguageForSessionRef.current !== selectedLanguage) {
      prevLanguageForSessionRef.current = selectedLanguage;
      sessionIdRef.current++;
      gradedCardIdsRef.current.clear();
    }
  }, [selectedLanguage]);

  const urlSyncKey = languagesLoaded ? (urlLanguageId ?? '') : null;
  if (urlSyncKey !== null && syncedUrlLanguageKey !== urlSyncKey) {
    const wasSynced = syncedUrlLanguageKey !== null;
    setSyncedUrlLanguageKey(urlSyncKey);
    if (urlLanguageId) {
      const isUrlValid = languages.some(lang => String(lang.languageId) === urlLanguageId);
      const nextLanguage = isUrlValid
        ? urlLanguageId
        : (() => {
            const saved = storage.getItem('srsSelectedLanguage') || '';
            return languages.some(lang => String(lang.languageId) === saved) ? saved : '';
          })();
      if (selectedLanguage !== nextLanguage) {
        setSelectedLanguage(nextLanguage);
        if (wasSynced) {
          resetLanguageSessionState();
        }
      }
    }
  }

  // Load stats when language changes
  const loadStats = useCallback(async () => {
    if (!selectedLanguage) return;
    const request = statsRequest.current + 1;
    statsRequest.current = request;
    setStatsLoading(true);
    try {
      const data = await getSrsStats(selectedLanguage);
      if (request !== statsRequest.current) return;
      setStats(data);
      const [forecastData, heatmapData, analyticsData, suspendedData, scopedDeckData] = await Promise.allSettled([
        getSrsForecast(selectedLanguage, 14),
        getSrsHeatmap(365, selectedLanguage),
        getSrsAnalytics(selectedLanguage),
        getSrsSuspendedCards(selectedLanguage),
        reviewDeckId == null ? null : getSrsDeckCards(selectedLanguage, { deckId: reviewDeckId, pageSize: 1 }),
      ]);
      if (request !== statsRequest.current) return;
      if (forecastData.status === 'fulfilled') setForecast(forecastData.value);
      if (heatmapData.status === 'fulfilled') setHeatmap(heatmapData.value);
      if (analyticsData.status === 'fulfilled') setAnalytics(analyticsData.value);
      if (suspendedData.status === 'fulfilled') setSuspendedCards(suspendedData.value ?? []);
      if (reviewDeckId != null && scopedDeckData.status === 'fulfilled' && scopedDeckData.value) {
        setNamedDeckAvailability({ language: selectedLanguage, deckId: reviewDeckId,
          due: scopedDeckData.value.dueCount ?? 0, available: scopedDeckData.value.availableTodayCount ?? 0 });
      }
    } catch (err) {
      console.error('Failed to load stats, forecast, or heatmap:', err);
    } finally {
      if (request === statsRequest.current) setStatsLoading(false);
    }
  }, [selectedLanguage, reviewDeckId]);

  useEffect(() => {
    loadStats();
    return () => { statsRequest.current++; };
  }, [loadStats]);

  const openSettingsModal = () => {
    setLocalSettings(buildLocalSettings(settings));
    setSettingsError(null);
    setShowSettingsModal(true);
  };

  const closeSettingsModal = () => {
    setLocalSettings(buildLocalSettings(settings));
    setSettingsError(null);
    setShowSettingsModal(false);
  };

  const handleSaveSettings = async () => {
    const maxNew = parseInt(String(localSettings.srsMaxNewCards), 10);
    const maxReviews = parseInt(String(localSettings.srsMaxReviews), 10);
    if (isNaN(maxNew) || maxNew < 0 || maxNew > 9999) {
      setSettingsError('Max new cards must be between 0 and 9999.');
      return;
    }
    if (isNaN(maxReviews) || maxReviews < 1 || maxReviews > 9999) {
      setSettingsError('Max reviews must be between 1 and 9999.');
      return;
    }
    const maxInterval = parseInt(String(localSettings.srsMaxIntervalDays), 10);
    const lapseMin = parseInt(String(localSettings.srsLapseMinimumIntervalDays), 10);
    if (isNaN(maxInterval) || maxInterval < 1) {
      setSettingsError('Max interval must be at least 1 day.');
      return;
    }
    if (isNaN(lapseMin) || lapseMin < 1) {
      setSettingsError('Lapse minimum interval must be at least 1 day.');
      return;
    }
    const desiredRetention = parseFloat(String(localSettings.srsDesiredRetention));
    if (isNaN(desiredRetention) || desiredRetention < 0.7 || desiredRetention > 0.97) {
      setSettingsError('Desired retention must be between 0.70 and 0.97.');
      return;
    }
    const dayStartHour = parseInt(String(localSettings.srsDayStartHour), 10);
    if (isNaN(dayStartHour) || dayStartHour < 0 || dayStartHour > 23) {
      setSettingsError('The new day must start at an hour from 0 to 23.');
      return;
    }
    const fsrsWeights = localSettings.srsFsrsWeights.trim();
    const level3Days = parseInt(String(localSettings.srsStatusLevel3Days), 10);
    const level4Days = parseInt(String(localSettings.srsStatusLevel4Days), 10);
    const autoKnownDays = parseInt(String(localSettings.srsAutoKnownDays), 10) || 0;
    if (isNaN(level3Days) || isNaN(level4Days) || level3Days < 1 || level4Days < level3Days
        || (autoKnownDays > 0 && autoKnownDays < level4Days)) {
      setSettingsError('Status thresholds must rise: level 3 <= level 4 <= Known (or Known set to 0 for never).');
      return;
    }
    const leechThreshold = parseInt(String(localSettings.srsLeechThreshold), 10);
    if (isNaN(leechThreshold) || leechThreshold < 0 || leechThreshold > 100) {
      setSettingsError('Leech threshold must be between 0 (off) and 100.');
      return;
    }
    try {
      setSettingsError(null);
      await updateUserSettings({
        srsMaxNewCards: maxNew,
        srsMaxReviews: maxReviews,
        srsReviewOrder: localSettings.srsReviewOrder,
        srsNewCardOrder: localSettings.srsNewCardOrder,
        srsNewCardsIgnoreReviewLimit: localSettings.srsNewCardsIgnoreReviewLimit,
        srsLearningStepMinutes: localSettings.srsLearningStepMinutes,
        srsMaxIntervalDays: maxInterval,
        srsLapseMinimumIntervalDays: lapseMin,
        srsCardType: localSettings.srsCardType,
        srsAutoCaptureExampleSentence: localSettings.srsAutoCaptureExampleSentence,
        srsExampleSentenceDisplay: localSettings.srsExampleSentenceDisplay,
        srsRelearningStepMinutes: localSettings.srsRelearningStepMinutes,
        srsDesiredRetention: desiredRetention,
        srsDayStartHour: dayStartHour,
        srsFsrsWeights: fsrsWeights,
        srsAutoCreateCards: localSettings.srsAutoCreateCards,
        srsStatusSyncMode: localSettings.srsStatusSyncMode,
        srsStatusLevel3Days: level3Days,
        srsStatusLevel4Days: level4Days,
        srsAutoKnownDays: autoKnownDays,
        srsKnownCardAction: localSettings.srsKnownCardAction,
        srsLeechThreshold: leechThreshold,
        srsLeechAction: localSettings.srsLeechAction
      });
      updateSetting('srsMaxNewCards', maxNew);
      updateSetting('srsMaxReviews', maxReviews);
      updateSetting('srsReviewOrder', localSettings.srsReviewOrder);
      updateSetting('srsNewCardOrder', localSettings.srsNewCardOrder);
      updateSetting('srsNewCardsIgnoreReviewLimit', localSettings.srsNewCardsIgnoreReviewLimit);
      updateSetting('srsLearningStepMinutes', localSettings.srsLearningStepMinutes);
      updateSetting('srsMaxIntervalDays', maxInterval);
      updateSetting('srsLapseMinimumIntervalDays', lapseMin);
      updateSetting('srsCardType', localSettings.srsCardType);
      updateSetting('srsAutoCaptureExampleSentence', localSettings.srsAutoCaptureExampleSentence);
      updateSetting('srsExampleSentenceDisplay', localSettings.srsExampleSentenceDisplay);
      updateSetting('srsRelearningStepMinutes', localSettings.srsRelearningStepMinutes);
      updateSetting('srsDesiredRetention', desiredRetention);
      updateSetting('srsDayStartHour', dayStartHour);
      updateSetting('srsFsrsWeights', fsrsWeights || null);
      updateSetting('srsAutoCreateCards', localSettings.srsAutoCreateCards);
      updateSetting('srsStatusSyncMode', localSettings.srsStatusSyncMode);
      updateSetting('srsStatusLevel3Days', level3Days);
      updateSetting('srsStatusLevel4Days', level4Days);
      updateSetting('srsAutoKnownDays', autoKnownDays);
      updateSetting('srsKnownCardAction', localSettings.srsKnownCardAction);
      updateSetting('srsLeechThreshold', leechThreshold);
      updateSetting('srsLeechAction', localSettings.srsLeechAction);
      setShowSettingsModal(false);
      loadStats(); // refresh visual stats
    } catch (err: unknown) {
      setSettingsError(`Failed to save settings: ${(err as Error)?.message}`);
    }
  };

  // Shows the next card from `q`, or ends the session when there is none.
  const advance = useCallback((q: SessionQueue<DueCard>) => {
    const next = nextCard(q, Date.now());
    setQueue(next ? takeCard(q, next) : q);
    setCurrentCard(next);
    setRevealedClozePrompt(undefined);
    setRetranslateTrayOpen(false);
    setSavingAnswerTranslation(false);
    setPresentationId(id => id + 1);
    if (!next) setSessionComplete(true);
    return next;
  }, [setQueue, setCurrentCard, setRetranslateTrayOpen, setSavingAnswerTranslation, setSessionComplete]);

  // Start review session
  const startSession = async () => {
    if (!selectedLanguage || loading) return;
    const activeSessionId = ++sessionIdRef.current;
    setLoading(true);
    setError(null);

    try {
      const data = await getSrsDueCards(selectedLanguage, {
        status: statusFilter,
        onlyOneTarget,
        ...(reviewDeckId == null ? {} : { deckId: reviewDeckId }),
        limit: sessionLimit
      });
      if (sessionIdRef.current !== activeSessionId) return;
      gradedCardIdsRef.current.clear();
      setStatusNotice(null);
      if (sessionComplete) setMixedModeSessionSeed(nextMixedModeSeed());
      setSessionComplete(false);
      setReviewedCount(0);
      setSessionDurationMs(0);
      setInspectedCardId(null);
      setEditingCard(null);
      setRetranslateTrayOpen(false);
      setSavingAnswerTranslation(false);
      setLastGrade(null);
      setUndoVisible(false);
      setSessionStarted(true);
      if (!advance(createSessionQueue(data ?? [], learningDueAt, Date.now()))) {
        loadStats();
      }
    } catch (err: unknown) {
      if (sessionIdRef.current === activeSessionId) {
        setError(`Failed to load cards: ${(err as Error)?.message}`);
      }
    } finally {
      if (sessionIdRef.current === activeSessionId) {
        setLoading(false);
      }
    }
  };

  const exampleSentenceDisplay = currentCard?.exampleSentenceDisplay ?? settings?.srsExampleSentenceDisplay ?? 'front';
  const cardType = settings?.srsCardType ?? 'translation';
  const wantsCloze = cardType === 'cloze' || (cardType === 'mixed' &&
    shouldRenderClozeForMixedMode(currentCard?.srsCardReviewId ?? 0, mixedModeSessionSeed));
  const clozePrompt = CLOZE_REVIEW_ENABLED && wantsCloze ? currentCard?.clozeSentence || null : null;
  const displayedClozePrompt = isFlipped ? revealedClozePrompt : clozePrompt;
  const revealCard = useCallback(() => setRevealedClozePrompt(clozePrompt), [clozePrompt]);

  // The due cards are all in the selected language; its substitutions are part of
  // how terms are keyed, so sentence matching needs them too.
  const selectedDeck = languages.find(lang => String(lang.languageId) === selectedLanguage);
  const matchingLanguageCode = selectedDeck?.code ?? undefined;
  const languageSubstitutions = selectedDeck?.characterSubstitutions ?? null;
  const targetLanguageCode = settings?.translationTargetLanguageCode || 'EN';
  const wordTranslationProvider = settings?.wordTranslationProvider || 'deepl';
  const deckDictionaries = selectedDeck?.dictionaries ?? [];

  const primaryPhrase = useMemo(() => {
    if (!currentCard?.phrases?.length || !currentCard?.term) return null;
    const primaryId = currentCard.primaryExamplePhraseId;
    if (primaryId === null) return null;
    if (primaryId !== undefined) return currentCard.phrases.find(phrase => phrase.srsPhraseId === primaryId) ?? null;
    // Older cached decks do not carry the server's primary example ID.
    if (currentCard.selectedExamplePhraseId != null) {
      const selected = currentCard.phrases.find(phrase => phrase.srsPhraseId === currentCard.selectedExamplePhraseId);
      if (selected) return selected;
    }
    const term = currentCard.term;
    return currentCard.phrases.find(
      (phrase) => typeof phrase?.sentence === 'string'
        && sentenceContainsTerm(phrase.sentence, term, languageSubstitutions, matchingLanguageCode)
    ) || null;
  }, [currentCard, languageSubstitutions, matchingLanguageCode]);

  const otherPhrases = useMemo(() => {
    if (exampleSentenceDisplay === 'hidden' || !currentCard?.phrases?.length) return [];
    if (!primaryPhrase) return currentCard.phrases;
    return currentCard.phrases
      .filter((phrase) => phrase.srsPhraseId !== primaryPhrase.srsPhraseId);
  }, [currentCard, exampleSentenceDisplay, primaryPhrase]);

  const patchCardInSession = (cardId: number, patch: Partial<DueCard>) => {
    const update = (card: DueCard): DueCard => card.srsCardReviewId === cardId ? { ...card, ...patch } : card;
    const updateQueue = (pending: SessionQueue<DueCard>): SessionQueue<DueCard> => ({
      unseen: pending.unseen.map(update),
      learning: pending.learning.map(item => ({ ...item, card: update(item.card) })),
    });
    setCurrentCard(card => card && update(card));
    setQueue(updateQueue);
    setLastGrade(last => last && { ...last, card: update(last.card), queue: updateQueue(last.queue) });
  };

  const applyCardContentUpdate = (cardId: number, content: SrsCardContent) => {
    patchCardInSession(cardId, content);
  };

  const closeCardEditor = () => {
    restoreExampleFocusRef.current = editingCard != null && editingCard.mode !== 'card';
    setEditingCard(null);
  };

  const handleCardSaved = (cardId: number, content: SrsCardContent) => {
    applyCardContentUpdate(cardId, content);
    if (editingCard?.mode !== 'card') setStatusNotice('Examples saved.');
    closeCardEditor();
  };

  // Remove the current card from the session (suspended or buried) and move on
  const removeCardFromSession = useCallback((cardId: number) => {
    if (currentCard?.srsCardReviewId !== cardId) return;
    setEditingCard(null);
    setInspectedCardId(null);
    setLastGrade(null);
    setUndoVisible(false);
    if (!advance(queue)) loadStats();
  }, [currentCard?.srsCardReviewId, advance, queue, loadStats]);

  // Handle grading
  const handleGrade = useCallback(async (grade: number) => {
    if (!currentCard || revealedClozePrompt === undefined || cardActionBusy) return;
    if (currentCard.srsCardReviewId == null) return;
    const activeSessionId = sessionIdRef.current;
    const durationMs = readDurationMs();
    setSubmitting(true);
    setUndoVisible(false); // Hide any existing undo before submitting new

    try {
      const submitted = await submitSrsReview(currentCard.srsCardReviewId, grade, {
        durationMs,
        schedulingRevision: currentCard.schedulingRevision,
      });
      if (sessionIdRef.current !== activeSessionId) return;
      gradedCardIdsRef.current.add(currentCard.srsCardReviewId);
      setReviewedCount(prev => prev + 1);
      setSessionDurationMs(prev => prev + durationMs);

      // A card sent to a (re)learning step comes back later in this session.
      // (A grade queued offline has no server result yet, so its card is done for now.)
      let nextQueue = queue;
      if (!submitted.queued) {
        const result = submitted.result;
        if (result.isLearning && !result.isSuspended && result.nextReviewAt) {
          const updated: DueCard = { ...currentCard, ...result };
          nextQueue = requeue(queue, updated, Date.parse(result.nextReviewAt), Date.now());
        }
      }

      const statusChange = submitted.queued ? null : submitted.result.wordStatusChange;
      if (!submitted.queued && submitted.result.becameLeech) {
        setStatusNotice(
          `${currentCard.term} is a leech (forgotten ${submitted.result.lapses} times)${submitted.result.isSuspended ? ' and was suspended' : ''}. Try a new sentence or mnemonic for it.`
        );
      } else if (statusChange?.from != null && statusChange.to != null) {
        setStatusNotice(
          `Word status: ${currentCard.term}: ${STATUS_LABELS[statusChange.from as WordStatus]} → ${STATUS_LABELS[statusChange.to as WordStatus]}`
        );
      }

      setLastGrade({
        card: currentCard,
        clozePrompt: revealedClozePrompt,
        queue,
        clientEventId: submitted.clientEventId,
        logId: submitted.queued ? null : submitted.result.srsReviewLogId ?? null,
        durationMs,
      });
      setUndoVisible(true);
      setUndoTimer(5);

      if (!advance(nextQueue)) loadStats();
    } catch (err: unknown) {
      if (sessionIdRef.current === activeSessionId) {
        const errorCode = err instanceof ApiError && typeof err.body === 'object' && err.body !== null && 'code' in err.body
          ? (err.body as { code?: unknown }).code
          : undefined;
        if (errorCode === 'card_suspended') {
          const term = currentCard.term;
          removeCardFromSession(currentCard.srsCardReviewId);
          setStatusNotice(`"${term}" was suspended in another session and skipped.`);
        } else if (errorCode === 'card_buried') {
          const term = currentCard.term;
          removeCardFromSession(currentCard.srsCardReviewId);
          setStatusNotice(`"${term}" was buried in another session and skipped.`);
        } else if (errorCode === 'card_schedule_changed') {
          removeCardFromSession(currentCard.srsCardReviewId);
          setStatusNotice(`The schedule for "${currentCard.term}" changed and the card was skipped.`);
        } else if (errorCode === 'card_removed') {
          removeCardFromSession(currentCard.srsCardReviewId);
          setStatusNotice(`"${currentCard.term}" was removed from flashcards and skipped.`);
        } else {
          setError(`Failed to submit review: ${(err as Error)?.message}`);
        }
      }
    } finally {
      if (sessionIdRef.current === activeSessionId) {
        setSubmitting(false);
      }
    }
  }, [currentCard, revealedClozePrompt, queue, cardActionBusy, loadStats, advance, readDurationMs, removeCardFromSession, setStatusNotice, setError]);

  const handleUndo = async () => {
    if (cardActionBusy || !lastGrade) return;
    const activeSessionId = sessionIdRef.current;
    try {
      setSubmitting(true);
      // A grade still waiting offline is simply dropped from the queue; one the
      // server already applied is reverted by its log id, or, if it was queued
      // offline and has synced since, by the clientEventId it was sent with.
      const cancelled = lastGrade.logId == null && await cancelQueuedSrsReview(lastGrade.clientEventId);
      if (!cancelled) {
        await undoSrsReview(lastGrade.logId != null
          ? { srsReviewLogId: lastGrade.logId }
          : { clientEventId: lastGrade.clientEventId });
      }
      if (sessionIdRef.current !== activeSessionId) return;
      if (lastGrade.card.srsCardReviewId != null) {
        gradedCardIdsRef.current.delete(lastGrade.card.srsCardReviewId);
      }
      setUndoVisible(false);
      setReviewedCount(prev => Math.max(0, prev - 1));
      setSessionDurationMs(prev => Math.max(0, prev - lastGrade.durationMs));

      // Put the session back as it was before that grade.
      setQueue(lastGrade.queue);
      setCurrentCard(lastGrade.card);
      setLastGrade(null);
      setSessionComplete(false);
      setRevealedClozePrompt(lastGrade.clozePrompt);
      setRetranslateTrayOpen(false);
      setSavingAnswerTranslation(false);
      setPresentationId(id => id + 1);
      loadStats(); // Refresh limits
    } catch (err: unknown) {
      if (sessionIdRef.current === activeSessionId) {
        setError(`Failed to undo: ${(err as Error)?.message}`);
      }
    } finally {
      if (sessionIdRef.current === activeSessionId) {
        setSubmitting(false);
      }
    }
  };

  useEffect(() => {
    if (!statusNotice) return;
    const timer = setTimeout(() => setStatusNotice(null), 4000);
    return () => clearTimeout(timer);
  }, [statusNotice]);

  useEffect(() => {
    if (!undoVisible || undoTimer <= 0) return;
    const timer = setTimeout(() => {
      setUndoTimer(t => {
        if (t <= 1) {
          setUndoVisible(false);
          return 0;
        }
        return t - 1;
      });
    }, 1000);
    return () => clearTimeout(timer);
  }, [undoTimer, undoVisible]);

  // Keyboard shortcuts
  useEffect(() => {
    if (!sessionStarted || sessionComplete) return;

    const handleKeyDown = (e: KeyboardEvent) => {
      if (
        e.defaultPrevented ||
        e.repeat ||
        e.isComposing ||
        e.altKey ||
        e.ctrlKey ||
        e.metaKey ||
        inspectedCardId != null ||
        editingCard != null ||
        showSettingsModal ||
        retranslateTrayOpen ||
        savingAnswerTranslation ||
        hasModalKeyboardOwner() ||
        isInteractiveKeyboardTarget(e.target)
      ) return;

      if ((e.key === 'i' || e.key === 'I') && !cardActionBusy && currentCard?.srsCardReviewId != null) {
        e.preventDefault();
        setInspectedCardId(currentCard.srsCardReviewId);
        return;
      }

      if ((e.key === 'e' || e.key === 'E') && !cardActionBusy && currentCard?.srsCardReviewId != null) {
        e.preventDefault();
        setEditingCard({ id: currentCard.srsCardReviewId, mode: 'card' });
        return;
      }

      if (e.code === 'Space' || e.code === 'Enter') {
        e.preventDefault();
        if (!isFlipped) {
          revealCard();
        }
      } else if (isFlipped) {
        switch (e.key) {
          case '1': handleGrade(0); break;
          case '2': handleGrade(1); break;
          case '3': handleGrade(2); break;
          case '4': handleGrade(3); break;
          default: break;
        }
      }
    };

    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [sessionStarted, sessionComplete, isFlipped, handleGrade, revealCard, inspectedCardId, editingCard, showSettingsModal, retranslateTrayOpen, savingAnswerTranslation, cardActionBusy, currentCard?.srsCardReviewId]);

  const handleLanguageChange = (e: React.ChangeEvent<HTMLSelectElement>) => {
    const langId = e.target.value;
    if (langId === selectedLanguage) return;
    sessionIdRef.current++;
    prevLanguageForSessionRef.current = langId;
    gradedCardIdsRef.current.clear();
    setSelectedLanguage(langId);
    storage.setItem('srsSelectedLanguage', langId);
    if (searchParams.has('languageId') || langId) {
      const nextParams = new URLSearchParams(searchParams);
      nextParams.delete('deckId');
      if (langId) nextParams.set('languageId', langId);
      else nextParams.delete('languageId');
      setSearchParams(nextParams, { replace: true });
    }
    resetLanguageSessionState();
  };

  const handleStatusFilterChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const { value, checked } = e.target;
    const statusValue = parseInt(value, 10);
    setStatusFilter(prev =>
      checked ? [...prev, statusValue] : prev.filter(s => s !== statusValue)
    );
  };

  // The server previews what each grade would do, so labels always match the scheduler.
  const getIntervalLabel = (grade: number, card: DueCard | null): string =>
    formatInterval(card?.nextIntervals?.[grade]);

  // Suspend card handler
  const handleSuspend = async (cardId: number) => {
    if (cardActionBusy || currentCard?.srsCardReviewId !== cardId) return;
    const activeSessionId = sessionIdRef.current;
    const suspendingCard = currentCard;
    const shouldReplace = isUntouchedNewCard(suspendingCard);
    setSubmitting(true);
    try {
      const result = shouldReplace
        ? await suspendSrsCard(cardId, {
            replaceNew: true,
            ...(reviewDeckId == null ? {} : { deckId: reviewDeckId }),
            status: statusFilter,
            onlyOneTarget,
            excludeCardIds: Array.from(new Set([
              ...queue.unseen.map(c => c.srsCardReviewId),
              ...queue.learning.map(item => item.card.srsCardReviewId),
              ...gradedCardIdsRef.current,
            ].filter((id): id is number => typeof id === 'number' && id !== cardId))),
          })
        : await suspendSrsCard(cardId);

      if (sessionIdRef.current !== activeSessionId) return;

      if (shouldReplace && result?.replacementCard) {
        setLastGrade(null);
        setUndoVisible(false);
        setCurrentCard(result.replacementCard);
        setRevealedClozePrompt(undefined);
        setRetranslateTrayOpen(false);
        setSavingAnswerTranslation(false);
        setPresentationId(id => id + 1);
        setEditingCard(null);
        setInspectedCardId(null);
        setStatusNotice(`Suspended "${suspendingCard.term}" — replaced with "${result.replacementCard.term}".`);
      } else {
        removeCardFromSession(cardId);
        if (shouldReplace) {
          setStatusNotice(`Suspended "${suspendingCard.term}" — no more new cards available.`);
        }
      }
    } catch (err: unknown) {
      if (sessionIdRef.current === activeSessionId) {
        setError(`Failed to suspend: ${(err as Error)?.message}`);
      }
    } finally {
      if (sessionIdRef.current === activeSessionId) {
        setSubmitting(false);
      }
    }
  };

  // Unsuspend handler (suspended and leech lists): the card goes back into review
  const handleUnsuspend = async (cardId: number) => {
    try {
      await unsuspendSrsCard(cardId);
      loadStats();
    } catch (err: unknown) {
      setError(`Failed to unsuspend: ${(err as Error)?.message}`);
    }
  };

  // Bury card handler
  const handleBury = async (cardId: number) => {
    if (cardActionBusy || currentCard?.srsCardReviewId !== cardId) return;
    const activeSessionId = sessionIdRef.current;
    setSubmitting(true);
    try {
      await burySrsCard(cardId);
      if (sessionIdRef.current !== activeSessionId) return;
      removeCardFromSession(cardId);
    } catch (err: unknown) {
      if (sessionIdRef.current === activeSessionId) {
        setError(`Failed to bury: ${(err as Error)?.message}`);
      }
    } finally {
      if (sessionIdRef.current === activeSessionId) {
        setSubmitting(false);
      }
    }
  };

  // Flag card handler
  const handleFlag = async (cardId: number, flagValue: number) => {
    try {
      await updateSrsCard(cardId, { flag: flagValue });
      setCurrentCard(c => (c && c.srsCardReviewId === cardId ? { ...c, flag: flagValue } : c));
    } catch (err: unknown) {
      setError(`Failed to flag: ${(err as Error)?.message}`);
    }
  };

  // Build heatmap grid helper
  const renderHeatmap = () => {
    if (!heatmap || heatmap.length === 0) return null;
    const heatmapMap: Record<string, number> = {};
    heatmap.forEach((h) => { if (h.date) heatmapMap[h.date] = h.reviewCount ?? 0; });
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    const maxCount = Math.max(...heatmap.map((h) => h.reviewCount ?? 0), 1);

    interface HeatmapDay { date: string; count: number; dayOfWeek: number; }
    // Build 365 days of data ending today
    const days: HeatmapDay[] = [];
    for (let i = 364; i >= 0; i--) {
      const d = new Date(today);
      d.setDate(d.getDate() - i);
      const dateStr = localDateKey(d);
      days.push({ date: dateStr, count: heatmapMap[dateStr] || 0, dayOfWeek: d.getDay() });
    }

    // Group into weeks (columns)
    const weeks: (HeatmapDay | null)[][] = [];
    let currentWeek: (HeatmapDay | null)[] = new Array(7).fill(null);
    days.forEach((day: HeatmapDay, idx: number) => {
      currentWeek[day.dayOfWeek] = day;
      if (day.dayOfWeek === 6 || idx === days.length - 1) {
        weeks.push(currentWeek);
        currentWeek = new Array(7).fill(null);
      }
    });

    const getColor = (count: number) => {
      if (count === 0) return '#ebedf0';
      const intensity = Math.min(count / maxCount, 1);
      if (intensity < 0.25) return '#9be9a8';
      if (intensity < 0.5) return '#40c463';
      if (intensity < 0.75) return '#30a14e';
      return '#216e39';
    };

    return (
      <div style={{ display: 'flex', gap: '2px', overflowX: 'auto' }}>
        {weeks.map((week, wi) => (
          <div key={wi} style={{ display: 'flex', flexDirection: 'column', gap: '2px' }}>
            {week.map((day: HeatmapDay | null, di: number) => (
              <div
                key={di}
                className="srs-heatmap-cell"
                title={day ? `${day.date}: ${day.count} reviews` : ''}
                style={{
                  width: '10px',
                  height: '10px',
                  backgroundColor: day ? getColor(day.count) : 'transparent',
                }}
              />
            ))}
          </div>
        ))}
      </div>
    );
  };

  // --- Render ---

  // Setup Screen
  if (!sessionStarted) {
    const estimatedCards = Math.min(sessionLimit, availableToday ?? sessionLimit);
    const recentPace = (stats?.timedReviewsCount30d ?? 0) >= 10 ? stats?.avgReviewDurationMs30d : null;
    const estimatedMinutes = Math.max(1, Math.round(estimatedCards * (recentPace || 15_000) / 60_000));

    return (
      <Container className="mt-4" style={{ maxWidth: '700px' }}>
        <h2 className="mb-3">📚 SRS Review</h2>

        {/* Stats Card */}
        {stats && (
          <Card className="mb-3 shadow-sm srs-stats-card">
            <Card.Body className="py-3">
              <div className="d-flex justify-content-between align-items-center mb-3 flex-wrap gap-2">
                <div className="d-flex align-items-center gap-2 flex-wrap">
                  <Badge bg="danger" className="srs-streak-badge">Streak: {stats.currentStreak}d ({stats.longestStreak} best)</Badge>
                  <Badge bg="success" className="srs-streak-badge" title="Share of graduated cards you remembered when they came due (last 30 days)">True retention: {stats.retentionRate}%</Badge>
                </div>
                <Link
                  to={`/statistics?tab=srs${selectedLanguage ? `&languageId=${selectedLanguage}` : ''}`}
                  className="btn btn-outline-primary btn-sm srs-full-stats-link"
                >
                  Full SRS Statistics →
                </Link>
              </div>
              <Row className="text-center g-2 mb-3">
                <Col>
                  <div className="srs-stat-value srs-stat-due">{availableToday?.toLocaleString() ?? '—'}</div>
                  <div className="srs-stat-label">
                    {reviewDeckId == null ? 'Due' : 'Due in this deck'}
                    {reviewDeckId == null && stats.dueReviewCount != null && stats.reviewableReviewCount != null && stats.dueReviewCount > stats.reviewableReviewCount ? (
                      <small className="text-muted"> (+{(stats.dueReviewCount - stats.reviewableReviewCount).toLocaleString()} queued)</small>
                    ) : ''}
                  </div>
                </Col>
                <Col><div className="srs-stat-value srs-stat-new">{(stats.newCards ?? 0).toLocaleString()}</div><div className="srs-stat-label">New</div></Col>
                <Col><div className="srs-stat-value srs-stat-learning">{(stats.learningCards ?? 0).toLocaleString()}</div><div className="srs-stat-label">Learning</div></Col>
                <Col><div className="srs-stat-value srs-stat-young">{(stats.youngCards ?? 0).toLocaleString()}</div><div className="srs-stat-label">Young</div></Col>
                <Col><div className="srs-stat-value srs-stat-mature">{(stats.matureCards ?? 0).toLocaleString()}</div><div className="srs-stat-label">Mature</div></Col>
                <Col><div className="srs-stat-value">{(stats.reviewedToday ?? 0).toLocaleString()}</div><div className="srs-stat-label">Today</div></Col>
              </Row>
              <div className="border-top pt-2">
                <Row className="text-center g-2">
                  <Col>
                    <ProgressBar
                      now={(stats.maxNewCards ?? 0) > 0
                        ? Math.min(100, ((stats.studiedNewCardsToday ?? 0) / (stats.maxNewCards ?? 1)) * 100)
                        : ((stats.studiedNewCardsToday ?? 0) > 0 ? 100 : 0)}
                      variant="info"
                      style={{ height: '4px' }}
                      className="mb-1"
                    />
                    <small className="text-muted">
                      {stats.studiedNewCardsToday}/{stats.maxNewCards} new{stats.maxNewCards === 0 ? ' (paused)' : ''}
                    </small>
                  </Col>
                  <Col>
                    <ProgressBar
                      now={(stats.maxReviews ?? 0) > 0
                        ? Math.min(100, ((stats.studiedReviewsToday ?? 0) / (stats.maxReviews ?? 1)) * 100)
                        : 0}
                      variant="primary"
                      style={{ height: '4px' }}
                      className="mb-1"
                    />
                    <small className="text-muted">{stats.studiedReviewsToday}/{stats.maxReviews} reviews</small>
                  </Col>
                </Row>
                {stats.newCardsPausedByReviewLimit && (
                  <div className="text-center mt-1">
                    <small className="text-muted" data-testid="srs-review-limit-paused-notice">
                      New cards paused today while scheduled reviews fill your daily limit.
                    </small>
                  </div>
                )}
              </div>
            </Card.Body>
          </Card>
        )}

        {forecast && forecast.length > 0 && !statsLoading && (() => {
          const maxCount = Math.max(...forecast.map(f => f.count ?? 0), 1);
          const overdueToday = forecast[0]?.overdueCount ?? 0;
          const anyBreakdown = forecast.some(
            f => f.learningCount != null || f.youngCount != null || f.matureCount != null
          );
          return (
            <Card className="mb-3 shadow-sm">
              <Card.Body className="py-2">
                <div className="d-flex justify-content-between align-items-center mb-2">
                  <small className="text-muted fw-bold">Upcoming Reviews (14 Days)</small>
                  {overdueToday > 0 && (
                    <Badge bg="warning" text="dark" title="Cards due before today">
                      {overdueToday} overdue
                    </Badge>
                  )}
                </div>
                <div className="srs-forecast-bars" aria-hidden="true">
                  {forecast.map((day, idx) => {
                    const dayCount = day.count ?? 0;
                    const heightPct = dayCount > 0 ? Math.max((dayCount / maxCount) * 100, 6) : 0;
                    const dateObj = day.date ? parseLocalDate(day.date) : null;
                    const dayStr = idx === 0 ? 'Today' : dateObj?.toLocaleDateString(undefined, { weekday: 'short' }) ?? '';
                    const hasBreakdown = day.learningCount != null || day.youngCount != null || day.matureCount != null;
                    const learning = Math.max(0, day.learningCount ?? 0);
                    const young = Math.max(0, day.youngCount ?? 0);
                    const mature = Math.max(0, day.matureCount ?? 0);
                    const breakdownTotal = learning + young + mature;
                    const titleText = hasBreakdown
                      ? `${day.date}: ${dayCount} cards (Learning: ${learning}, Young: ${young}, Mature: ${mature}${idx === 0 && (day.overdueCount ?? 0) > 0 ? `, Overdue: ${day.overdueCount}` : ''})`
                      : `${day.date}: ${dayCount} cards`;
                    return (
                      <div key={day.date ?? idx} className="srs-forecast-col" title={titleText}>
                        <div className="srs-forecast-track">
                          {dayCount <= 0 ? (
                            <div className="srs-forecast-stack srs-forecast-stack-empty" />
                          ) : hasBreakdown && breakdownTotal > 0 ? (
                            <div className="srs-forecast-stack" style={{ height: `${heightPct}%` }}>
                              {mature > 0 && (
                                <div
                                  className="srs-forecast-seg srs-forecast-seg-mature"
                                  style={{ height: `${(mature / breakdownTotal) * 100}%` }}
                                />
                              )}
                              {young > 0 && (
                                <div
                                  className="srs-forecast-seg srs-forecast-seg-young"
                                  style={{ height: `${(young / breakdownTotal) * 100}%` }}
                                />
                              )}
                              {learning > 0 && (
                                <div
                                  className="srs-forecast-seg srs-forecast-seg-learning"
                                  style={{ height: `${(learning / breakdownTotal) * 100}%` }}
                                />
                              )}
                            </div>
                          ) : (
                            <div className="srs-forecast-stack" style={{ height: `${heightPct}%` }}>
                              <div className="srs-forecast-seg srs-forecast-seg-fallback" style={{ height: '100%' }} />
                            </div>
                          )}
                        </div>
                        <small className="srs-forecast-day-label text-muted">
                          <span className={idx === 0 ? undefined : 'srs-forecast-weekday'}>{dayStr}</span>
                          {idx > 0 && <span className="srs-forecast-date">{dateObj?.getDate()}</span>}
                        </small>
                      </div>
                    );
                  })}
                </div>
                {anyBreakdown && (
                  <div className="srs-forecast-legend text-muted">
                    <span><span className="srs-forecast-swatch srs-forecast-seg-learning" />Learning</span>
                    <span><span className="srs-forecast-swatch srs-forecast-seg-young" />Young</span>
                    <span><span className="srs-forecast-swatch srs-forecast-seg-mature" />Mature</span>
                  </div>
                )}
                <div className="small text-start">
                  <ChartDataTable
                    caption="Upcoming reviews"
                    columns={[
                      { key: 'date', label: 'Date' },
                      { key: 'count', label: 'Due' },
                      ...(anyBreakdown ? [
                        { key: 'learningCount', label: 'Learning' },
                        { key: 'youngCount', label: 'Young' },
                        { key: 'matureCount', label: 'Mature' },
                        { key: 'overdueCount', label: 'Overdue' },
                      ] : []),
                    ]}
                    rows={forecast}
                  />
                </div>
              </Card.Body>
            </Card>
          );
        })()}

        {/* Heatmap Calendar */}
        {heatmap && heatmap.length > 0 && !statsLoading && (
          <Card className="mb-3 shadow-sm">
            <Card.Body className="py-2">
              <small className="text-muted fw-bold mb-2 d-block text-center">Review Activity (Past Year)</small>
              {renderHeatmap()}
            </Card.Body>
          </Card>
        )}

        {/* Analytics: Retention by Status & Grade Distribution */}
        {analytics && !statsLoading && (
          <Row className="mb-3 g-3">
            <Col md={6}>
              <Card className="shadow-sm h-100">
                <Card.Body className="py-2">
                  <small className="text-muted fw-bold mb-2 d-block text-center">True Retention by Status (30d)</small>
                  {analytics.retentionByStatus?.map((r) => (
                    <div key={r.status} className="d-flex align-items-center mb-1">
                      <Badge bg={STATUS_VARIANTS[r.status as WordStatus]} className="me-2" style={{ width: '70px', fontSize: '0.7rem' }}>
                        {STATUS_LABELS[r.status as WordStatus]}
                      </Badge>
                      <ProgressBar
                        now={r.retentionRate}
                        variant={(r.retentionRate ?? 0) >= 80 ? 'success' : (r.retentionRate ?? 0) >= 60 ? 'warning' : 'danger'}
                        style={{ height: '8px', flex: 1 }}
                      />
                      <small className="ms-2 text-muted text-end text-nowrap flex-shrink-0" style={{ minWidth: '6ch' }}>{r.retentionRate}%</small>
                    </div>
                  ))}
                  {(analytics.retentionByStatus?.length ?? 0) === 0 && (
                    <small className="text-muted d-block text-center">No review data yet</small>
                  )}
                </Card.Body>
              </Card>
            </Col>
            <Col md={6}>
              <Card className="shadow-sm h-100">
                <Card.Body className="py-2">
                  <small className="text-muted fw-bold mb-2 d-block text-center">Grade Distribution (30d)</small>
                  {[
                    { grade: 0, label: 'Again', variant: 'danger' },
                    { grade: 1, label: 'Hard', variant: 'warning' },
                    { grade: 2, label: 'Good', variant: 'success' },
                    { grade: 3, label: 'Easy', variant: 'info' },
                  ].map(({ grade, label, variant }) => {
                    const item = analytics.gradeDistribution?.find((g) => g.grade === grade);
                    const count = item?.count || 0;
                    const total = analytics.totalReviewsLast30Days || 1;
                    const pct = Math.round((count / total) * 100);
                    return (
                      <div key={grade} className="d-flex align-items-center mb-1">
                        <small className="me-2" style={{ width: '45px', fontSize: '0.75rem' }}>{label}</small>
                        <ProgressBar now={pct} variant={variant} style={{ height: '8px', flex: 1 }} />
                        <small className="ms-2 text-muted text-end text-nowrap flex-shrink-0" style={{ minWidth: '10ch' }}>{count} ({pct}%)</small>
                      </div>
                    );
                  })}
                  <div className="text-center mt-1">
                    <small className="text-muted">{analytics.avgReviewsPerDay} avg/day &middot; {analytics.cardsMaturedThisWeek} matured this week</small>
                  </div>
                </Card.Body>
              </Card>
            </Col>
          </Row>
        )}

        {/* Leech Cards */}
        {analytics && (analytics.leechCards?.length ?? 0) > 0 && !statsLoading && (
          <Card className="mb-3 shadow-sm border-warning">
            <Card.Body className="py-2">
              <small className="text-muted fw-bold mb-2 d-block">
                Struggling cards — forgotten most often{(analytics.leechThreshold ?? 0) > 0 ? ` (leech at ${analytics.leechThreshold})` : ''}
              </small>
              <div className="d-flex flex-wrap gap-2">
                {analytics.leechCards?.map((lc) => (
                  <Badge
                    key={lc.srsCardReviewId}
                    bg="warning"
                    text="dark"
                    className="d-inline-flex align-items-center gap-1"
                    style={{ fontSize: '0.75rem', padding: '0.3rem 0.6rem' }}
                  >
                    {lc.srsCardReviewId != null ? (
                      <button
                        type="button"
                        className="btn btn-link btn-sm p-0 border-0 bg-transparent text-reset text-decoration-none fw-semibold srs-inspectable-badge"
                        style={{ fontSize: 'inherit', lineHeight: 'inherit', minHeight: 'auto' }}
                        title={`${lc.translation} — ${lc.lapseCount} lapses${lc.difficulty != null ? `, difficulty ${lc.difficulty.toFixed(1)}/10` : ''}${lc.isSuspended ? ' (suspended)' : ''}`}
                        onClick={() => setInspectedCardId(lc.srsCardReviewId!)}
                      >
                        {lc.term}{' '}
                        <span className="opacity-75">
                          ({lc.lapseCount}x{lc.isSuspended ? ', suspended' : ''})
                        </span>
                      </button>
                    ) : (
                      <span
                        title={`${lc.translation} — ${lc.lapseCount} lapses${lc.difficulty != null ? `, difficulty ${lc.difficulty.toFixed(1)}/10` : ''}${lc.isSuspended ? ' (suspended)' : ''}`}
                      >
                        {lc.term}{' '}
                        <span className="opacity-75">
                          ({lc.lapseCount}x{lc.isSuspended ? ', suspended' : ''})
                        </span>
                      </span>
                    )}
                    {lc.isSuspended ? (
                      <button
                        type="button"
                        title="Unsuspend: back into review"
                        aria-label={`Unsuspend ${lc.term}`}
                        className="btn btn-link btn-sm p-0 border-0 bg-transparent text-reset text-decoration-none ms-1"
                        style={{ fontSize: '0.75rem', lineHeight: 1, minHeight: 'auto' }}
                        onClick={() => {
                          if (lc.srsCardReviewId != null) handleUnsuspend(lc.srsCardReviewId);
                        }}
                      >
                        ▶
                      </button>
                    ) : (
                      <>
                        <button
                          type="button"
                          title="Bury until tomorrow"
                          aria-label={`Bury ${lc.term}`}
                          className="btn btn-link btn-sm p-0 border-0 bg-transparent text-reset text-decoration-none ms-1"
                          style={{ fontSize: '0.75rem', lineHeight: 1, minHeight: 'auto' }}
                          onClick={async () => {
                            try { if (lc.srsCardReviewId != null) { await burySrsCard(lc.srsCardReviewId); loadStats(); } }
                            catch (err: unknown) { setError(`Failed to bury: ${(err as Error)?.message}`); }
                          }}
                        >
                          ⏸
                        </button>
                        <button
                          type="button"
                          title="Suspend card"
                          aria-label={`Suspend ${lc.term}`}
                          className="btn btn-link btn-sm p-0 border-0 bg-transparent text-reset text-decoration-none"
                          style={{ fontSize: '0.75rem', lineHeight: 1, minHeight: 'auto' }}
                          onClick={async () => {
                            try { if (lc.srsCardReviewId != null) { await suspendSrsCard(lc.srsCardReviewId); loadStats(); } }
                            catch (err: unknown) { setError(`Failed to suspend: ${(err as Error)?.message}`); }
                          }}
                        >
                          ⛔
                        </button>
                      </>
                    )}
                  </Badge>
                ))}
              </div>
            </Card.Body>
          </Card>
        )}

        {/* Suspended cards: out of review until unsuspended. Cards suspended for their
            word's status (Ignored, retired Known) follow the status and aren't listed. */}
        {suspendedCards.length > 0 && !statsLoading && (
          <Card className="mb-3 shadow-sm">
            <Card.Body className="py-2">
              <small className="text-muted fw-bold mb-2 d-block">
                Suspended cards ({suspendedCards.length}) — out of review until unsuspended
              </small>
              <div className="d-flex flex-wrap gap-2" style={{ maxHeight: '9rem', overflowY: 'auto' }}>
                {suspendedCards.map((sc) => (
                  <Badge
                    key={sc.srsCardReviewId}
                    bg="secondary"
                    className="d-inline-flex align-items-center gap-1"
                    style={{ fontSize: '0.75rem', padding: '0.3rem 0.6rem' }}
                  >
                    {sc.srsCardReviewId != null ? (
                      <button
                        type="button"
                        className="btn btn-link btn-sm p-0 border-0 bg-transparent text-reset text-decoration-none fw-semibold srs-inspectable-badge"
                        style={{ fontSize: 'inherit', lineHeight: 'inherit', minHeight: 'auto' }}
                        title={`${sc.translation}${sc.suspendReason === 'leech' ? ` — leech, ${sc.lapses} lapses` : ''}`}
                        onClick={() => setInspectedCardId(sc.srsCardReviewId!)}
                      >
                        {sc.term}
                        {sc.suspendReason === 'leech' && <span className="opacity-75"> (leech)</span>}
                      </button>
                    ) : (
                      <span
                        title={`${sc.translation}${sc.suspendReason === 'leech' ? ` — leech, ${sc.lapses} lapses` : ''}`}
                      >
                        {sc.term}
                        {sc.suspendReason === 'leech' && <span className="opacity-75"> (leech)</span>}
                      </span>
                    )}
                    <button
                      type="button"
                      title="Unsuspend: back into review"
                      aria-label={`Unsuspend ${sc.term}`}
                      className="btn btn-link btn-sm p-0 border-0 bg-transparent text-reset text-decoration-none ms-1"
                      style={{ fontSize: '0.75rem', lineHeight: 1, minHeight: 'auto' }}
                      onClick={() => {
                        if (sc.srsCardReviewId != null) handleUnsuspend(sc.srsCardReviewId);
                      }}
                    >
                      ▶
                    </button>
                  </Badge>
                ))}
              </div>
            </Card.Body>
          </Card>
        )}

        {statsLoading && <div className="text-center mb-3"><Spinner size="sm" /></div>}

        <Card className="shadow-sm srs-setup-card">
          <Card.Body>
            <Form.Group className="mb-3" controlId="srs-review-language">
              <div className="d-flex align-items-center justify-content-between flex-wrap gap-2 mb-1">
                <Form.Label className="mb-0">Language</Form.Label>
                {!isOfflineAccountSession() && (
                  <div className="d-flex align-items-center gap-2">
                    {(!isMultiUser() || can('decks')) && (
                      <Link
                        to={selectedLanguage ? `/srs/decks/${selectedLanguage}${reviewDeckId == null ? '' : `?deckId=${reviewDeckId}`}` : '/srs/decks'}
                        className="btn btn-outline-secondary btn-sm"
                      >
                        Browse cards
                      </Link>
                    )}
                    <SrsDeckOptions language={selectedDeck} onSaved={loadStats} />
                  </div>
                )}
              </div>
              <Form.Select value={selectedLanguage} onChange={handleLanguageChange}>
                <option value="">-- Select Language --</option>
                {languages.map((lang) => (
                  <option key={lang.languageId} value={lang.languageId}>{lang.name}</option>
                ))}
              </Form.Select>
              {reviewDeckId != null && <Form.Text>Review uses the deck selected in Browse cards. Daily limits and card totals cover the whole language.</Form.Text>}
            </Form.Group>

            <Form.Group className="mb-3" controlId="srs-session-size">
              <Form.Label>Session size</Form.Label>
              <Form.Select
                value={sessionLimit}
                aria-describedby="srs-session-size-help"
                onChange={e => {
                  const size = e.currentTarget.value;
                  setSavedSessionSize(size);
                  storage.setItem(SESSION_SIZE_KEY, size);
                  const params = new URLSearchParams(searchParams);
                  params.set('limit', size);
                  setSearchParams(params, { replace: true });
                }}
              >
                {sessionSizes.map(size => (
                  <option key={size} value={size}>{size} {size === 1 ? 'card' : 'cards'}</option>
                ))}
              </Form.Select>
              <Form.Text id="srs-session-size-help">
                Your deck’s daily limits apply across sessions. Learning cards may repeat within a session.
                {estimatedCards > 0 && selectedLanguage && (
                  <> Up to {estimatedCards} {estimatedCards === 1 ? 'card' : 'cards'} this session, about {estimatedMinutes} min{recentPace ? ' at your recent pace' : ''}.</>
                )}
              </Form.Text>
            </Form.Group>

            <Form.Group className="mb-3">
              <Form.Label>Word Status Filter</Form.Label>
              <div>
                {([1, 2, 3, 4, 5] as WordStatus[]).map(s => (
                  <Form.Check
                    key={s}
                    inline
                    type="checkbox"
                    id={`srs-status-${s}`}
                    label={<Badge bg={STATUS_VARIANTS[s]}>{STATUS_LABELS[s]}</Badge>}
                    value={s}
                    checked={statusFilter.includes(s)}
                    disabled={loading}
                    onChange={handleStatusFilterChange}
                  />
                ))}
              </div>
            </Form.Group>

            <Form.Group className="mb-3">
              <Form.Check
                type="switch"
                id="oneTargetSwitch"
                label={<><strong>1T Only</strong> <small className="text-muted">— Show only sentences with exactly 1 unknown word</small></>}
                checked={onlyOneTarget}
                disabled={loading}
                onChange={(e) => setOnlyOneTarget(e.target.checked)}
              />
            </Form.Group>

            <div className="d-flex gap-2 mt-3">
              <Button
                variant="primary"
                size="lg"
                className="flex-grow-1"
                onClick={startSession}
                disabled={!selectedLanguage || loading || (reviewDeckId != null && (statsLoading || availableToday === 0))}
              >
                {loading ? <><Spinner size="sm" className="me-2" />Loading...</> : 'Start Review'}
              </Button>
              {!isOfflineAccountSession() && (!isMultiUser() || can('decks')) && (
                <Button
                  variant="outline-info"
                  size="lg"
                  onClick={() => navigate('/srs/story')}
                  title="Generate a story with your due words"
                >
                  Story Mode
                </Button>
              )}
              {!isOfflineAccountSession() && (
                <Button
                  variant="outline-secondary"
                  size="lg"
                  onClick={openSettingsModal}
                  aria-label="Shared SRS options"
                >
                  ⚙️ Options
                </Button>
              )}
            </div>
          </Card.Body>
        </Card>
        {error && <Alert variant="danger" className="mt-3" dismissible onClose={() => setError(null)}>{error}</Alert>}

        {/* Settings Modal */}
        <Modal show={showSettingsModal} onHide={closeSettingsModal} centered>
          <Modal.Header closeButton>
            <Modal.Title>Shared SRS options</Modal.Title>
          </Modal.Header>
          <Modal.Body>
            {settingsError && (
              <Alert variant="danger" className="mb-3" dismissible onClose={() => setSettingsError(null)}>
                {settingsError}
              </Alert>
            )}
            <p className="text-muted small">Each language uses these daily limits by default. Select a language and open Deck options to customize them.</p>
            <Form.Group className="mb-3" controlId="srs-max-new-cards">
              <Form.Label>Maximum New Cards / Day</Form.Label>
              <Form.Control
                type="number"
                min="0"
                max="9999"
                value={localSettings.srsMaxNewCards}
                onChange={e => setLocalSettings(p => ({ ...p, srsMaxNewCards: e.target.value }))}
              />
              <Form.Text className="text-muted">Set to 0 to pause new cards while catching up on reviews.</Form.Text>
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-max-reviews">
              <Form.Label>Maximum Reviews / Day</Form.Label>
              <Form.Control
                type="number"
                min="1"
                max="9999"
                value={localSettings.srsMaxReviews}
                onChange={e => setLocalSettings(p => ({ ...p, srsMaxReviews: e.target.value }))}
              />
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-new-cards-ignore-review-limit">
              <Form.Check
                type="switch"
                label="New cards ignore review limit"
                checked={localSettings.srsNewCardsIgnoreReviewLimit}
                onChange={e => setLocalSettings(p => ({ ...p, srsNewCardsIgnoreReviewLimit: e.target.checked }))}
              />
              <Form.Text className="text-muted">
                Off by default (like Anki): scheduled reviews have first claim on your daily review limit, reducing or pausing new cards when reviews fill it.
              </Form.Text>
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-review-order">
              <Form.Label>Review Order</Form.Label>
              <Form.Select
                value={localSettings.srsReviewOrder}
                onChange={e => setLocalSettings(p => ({ ...p, srsReviewOrder: e.target.value }))}
              >
                <option value="mix">Mix new cards and reviews</option>
                <option value="new_first">Show new cards before reviews</option>
                <option value="reviews_first">Show reviews before new cards</option>
              </Form.Select>
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-new-card-order">
              <Form.Label>New Card Order</Form.Label>
              <Form.Select
                value={localSettings.srsNewCardOrder}
                onChange={e => setLocalSettings(p => ({ ...p, srsNewCardOrder: e.target.value }))}
              >
                <option value="recent_frequent">Frequent in recent reading (recommended)</option>
                <option value="frequent">Most frequent overall</option>
                <option value="newest">Most recently seen first</option>
                <option value="oldest">Oldest added first</option>
              </Form.Select>
              <Form.Text className="text-muted">
                Chooses which untouched words enter study first when you have a backlog.
              </Form.Text>
            </Form.Group>
            <Form.Group className="mb-3">
              <Form.Label>Learning Steps (minutes, comma-separated)</Form.Label>
              <Form.Control
                type="text"
                placeholder="1, 10"
                value={localSettings.srsLearningStepMinutes}
                onChange={e => setLocalSettings(p => ({ ...p, srsLearningStepMinutes: e.target.value }))}
              />
              <Form.Text className="text-muted">E.g. "1, 10": a new card is shown again after 1 minute, then 10 minutes, before its first day-long interval.</Form.Text>
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-relearning-steps">
              <Form.Label>Relearning Steps (minutes, comma-separated)</Form.Label>
              <Form.Control
                type="text"
                placeholder="10"
                value={localSettings.srsRelearningStepMinutes}
                onChange={e => setLocalSettings(p => ({ ...p, srsRelearningStepMinutes: e.target.value }))}
              />
              <Form.Text className="text-muted">Steps a card you forgot goes through before it returns to review.</Form.Text>
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-desired-retention">
              <Form.Label>Desired Retention</Form.Label>
              <Form.Control
                type="number"
                min={0.7}
                max={0.97}
                step={0.01}
                value={localSettings.srsDesiredRetention}
                onChange={e => setLocalSettings(p => ({ ...p, srsDesiredRetention: e.target.value }))}
              />
              <Form.Text className="text-muted">
                How likely you should be to remember a card when it comes due (0.70-0.97, default 0.90). Higher means more reviews.
                Changing it reschedules your existing cards.
              </Form.Text>
            </Form.Group>
            <Form.Group className="mb-3" controlId="srs-day-start-hour">
              <Form.Label>Next Day Starts At (hour)</Form.Label>
              <Form.Control
                type="number"
                min={0}
                max={23}
                value={localSettings.srsDayStartHour}
                onChange={e => setLocalSettings(p => ({ ...p, srsDayStartHour: e.target.value }))}
              />
              <Form.Text className="text-muted">Daily limits and streaks roll over at this local hour (default 4, so late-night reviews count for the day before). Changing it reschedules your existing cards.</Form.Text>
            </Form.Group>
            <Form.Group className="mb-3">
              <Form.Label>Maximum Interval (days)</Form.Label>
              <Form.Control
                type="number"
                min={1}
                max={36500}
                value={localSettings.srsMaxIntervalDays}
                onChange={e => setLocalSettings(p => ({ ...p, srsMaxIntervalDays: e.target.value }))}
              />
              <Form.Text className="text-muted">Cards won't be scheduled further than this many days into the future. Default: 36500 (~100 years).</Form.Text>
            </Form.Group>
            <Form.Group className="mb-3">
              <Form.Label>Lapse Minimum Interval (days)</Form.Label>
              <Form.Control
                type="number"
                min={1}
                max={365}
                value={localSettings.srsLapseMinimumIntervalDays}
                onChange={e => setLocalSettings(p => ({ ...p, srsLapseMinimumIntervalDays: e.target.value }))}
              />
              <Form.Text className="text-muted">After you forget a card, its next interval won't go below this. Default: 1.</Form.Text>
            </Form.Group>
            <Form.Group className="mb-3" data-testid="srs-card-type-group">
              <Form.Label>Card Style</Form.Label>
              <Form.Select
                value={localSettings.srsCardType}
                onChange={e => setLocalSettings(p => ({ ...p, srsCardType: e.target.value }))}
                data-testid="srs-card-type-select"
              >
                <option value="translation">Translation — see the word in context and recall its meaning</option>
                <option value="cloze">Cloze — fill in the missing word from the sentence</option>
                <option value="mixed">Mixed — alternate between translation and cloze</option>
              </Form.Select>
              <Form.Text className="text-muted">
                Cloze cards require a saved example containing the word; cards without one fall back to translation.
              </Form.Text>
            </Form.Group>
            <SrsCardDisplaySettings
              autoCaptureExampleSentence={localSettings.srsAutoCaptureExampleSentence}
              exampleSentenceDisplay={localSettings.srsExampleSentenceDisplay}
              onAutoCaptureExampleSentenceChange={value => setLocalSettings(p => ({ ...p, srsAutoCaptureExampleSentence: value }))}
              onExampleSentenceDisplayChange={value => setLocalSettings(p => ({ ...p, srsExampleSentenceDisplay: value }))}
            />
            <fieldset className="border-top pt-3 mb-3" data-testid="srs-status-sync-group">
              <legend className="fs-6">Word status sync</legend>
              <Form.Group className="mb-2" controlId="srs-auto-create-cards">
                <Form.Label>Create a card when you save a word</Form.Label>
                <Form.Select
                  value={localSettings.srsAutoCreateCards}
                  onChange={e => setLocalSettings(p => ({ ...p, srsAutoCreateCards: e.target.value }))}
                >
                  <option value="always">Always (statuses 1-4)</option>
                  <option value="with_sentence">Only when a sentence is saved with it</option>
                  <option value="never">Off (save vocabulary without creating cards)</option>
                </Form.Select>
              </Form.Group>
              <Form.Group className="mb-2" controlId="srs-status-sync-mode">
                <Form.Label>Reviews change the word's status</Form.Label>
                <Form.Select
                  value={localSettings.srsStatusSyncMode}
                  onChange={e => setLocalSettings(p => ({ ...p, srsStatusSyncMode: e.target.value }))}
                >
                  <option value="promote">Raise it as the card gets stronger</option>
                  <option value="promote_demote">Raise it, and lower it when you forget the card</option>
                  <option value="off">Never</option>
                </Form.Select>
              </Form.Group>
              <Row className="g-2 mb-2">
                <Col>
                  <Form.Group controlId="srs-status-level3-days">
                    <Form.Label className="small">Status 3 at (days)</Form.Label>
                    <Form.Control
                      type="number"
                      min={1}
                      value={localSettings.srsStatusLevel3Days}
                      onChange={e => setLocalSettings(p => ({ ...p, srsStatusLevel3Days: e.target.value }))}
                    />
                  </Form.Group>
                </Col>
                <Col>
                  <Form.Group controlId="srs-status-level4-days">
                    <Form.Label className="small">Status 4 at (days)</Form.Label>
                    <Form.Control
                      type="number"
                      min={1}
                      value={localSettings.srsStatusLevel4Days}
                      onChange={e => setLocalSettings(p => ({ ...p, srsStatusLevel4Days: e.target.value }))}
                    />
                  </Form.Group>
                </Col>
                <Col>
                  <Form.Group controlId="srs-auto-known-days">
                    <Form.Label className="small">Known at (days, 0 = never)</Form.Label>
                    <Form.Control
                      type="number"
                      min={0}
                      value={localSettings.srsAutoKnownDays}
                      onChange={e => setLocalSettings(p => ({ ...p, srsAutoKnownDays: e.target.value }))}
                    />
                  </Form.Group>
                </Col>
              </Row>
              <Form.Text className="text-muted d-block mb-2">
                Days are the card's memory strength: roughly how long until you have a 90% chance of recalling it.
                A card that leaves the learning steps makes the word at least status 2.
              </Form.Text>
              <Form.Group controlId="srs-known-card-action">
                <Form.Label>When a word becomes Known</Form.Label>
                <Form.Select
                  value={localSettings.srsKnownCardAction}
                  onChange={e => setLocalSettings(p => ({ ...p, srsKnownCardAction: e.target.value }))}
                >
                  <option value="keep">Keep reviewing its card</option>
                  <option value="suspend">Retire (suspend) its card</option>
                </Form.Select>
                <Form.Text className="text-muted">Ignored words always have their card suspended.</Form.Text>
              </Form.Group>
            </fieldset>
            <fieldset className="border-top pt-3 mb-3">
              <legend className="fs-6">Leeches</legend>
              <Row className="g-2">
                <Col xs={5}>
                  <Form.Group controlId="srs-leech-threshold">
                    <Form.Label className="small">Leech after (times forgotten)</Form.Label>
                    <Form.Control
                      type="number"
                      min={0}
                      max={100}
                      value={localSettings.srsLeechThreshold}
                      onChange={e => setLocalSettings(p => ({ ...p, srsLeechThreshold: e.target.value }))}
                    />
                  </Form.Group>
                </Col>
                <Col>
                  <Form.Group controlId="srs-leech-action">
                    <Form.Label className="small">Then</Form.Label>
                    <Form.Select
                      value={localSettings.srsLeechAction}
                      onChange={e => setLocalSettings(p => ({ ...p, srsLeechAction: e.target.value }))}
                    >
                      <option value="tag">Tag it "leech"</option>
                      <option value="suspend">Tag and suspend it</option>
                    </Form.Select>
                  </Form.Group>
                </Col>
              </Row>
              <Form.Text className="text-muted">
                A card forgotten this many times (and every half as many again) wastes review time; 0 turns this off.
              </Form.Text>
            </fieldset>
            <details className="mb-2">
              <summary className="small text-muted">Advanced: FSRS parameters</summary>
              <Form.Group className="mt-2" controlId="srs-fsrs-weights">
                <Form.Control
                  as="textarea"
                  rows={3}
                  placeholder="Leave empty to use the FSRS-6 defaults"
                  value={localSettings.srsFsrsWeights}
                  onChange={e => setLocalSettings(p => ({ ...p, srsFsrsWeights: e.target.value }))}
                />
                <Form.Text className="text-muted">
                  21 comma-separated weights, e.g. from an FSRS optimizer. Changing them reschedules your existing cards.
                </Form.Text>
              </Form.Group>
            </details>
          </Modal.Body>
          <Modal.Footer>
            <Button variant="secondary" onClick={closeSettingsModal}>Cancel</Button>
            <Button variant="primary" onClick={handleSaveSettings}>Save Changes</Button>
          </Modal.Footer>
        </Modal>

        <SrsCardInfoModal
          cardId={inspectedCardId}
          hideAnswer={sessionStarted && !sessionComplete && inspectedCardId === currentCard?.srsCardReviewId && !isFlipped}
          show={inspectedCardId != null}
          onHide={() => setInspectedCardId(null)}
        />
      </Container>
    );
  }

  // Session Complete Screen
  if (sessionComplete) {
    const remainingDueToday = availableToday ?? 0;
    const dueBeforeLimits = reviewDeckId == null ? stats?.dueCount ?? 0 : activeDeckAvailability?.due ?? 0;
    const hasFilterActive = onlyOneTarget || statusFilter.length < 5;
    const hasUntouchedNew = (stats?.dueNewCount ?? stats?.newCards ?? 0) > 0;
    const reviewLimitReached = stats?.dueReviewCount != null && stats?.reviewableReviewCount != null
      ? stats.dueReviewCount > stats.reviewableReviewCount
      : (stats?.dueReviewCount ?? 1) > 0 && (stats?.studiedReviewsToday ?? 0) >= (stats?.maxReviews ?? 0);
    const showNewPaused = stats != null && (stats.maxNewCards ?? 0) === 0 && hasUntouchedNew;
    const showNewPausedByReviewLimit = stats?.newCardsPausedByReviewLimit === true;
    const showNewLimitReached = stats != null && !showNewPaused && !showNewPausedByReviewLimit
      && (stats.maxNewCards ?? 0) > 0 && hasUntouchedNew
      && (stats.studiedNewCardsToday ?? 0) >= (stats.maxNewCards ?? 0);
    const showReviewLimitReached = stats != null && (stats.maxReviews ?? 0) > 0 && reviewLimitReached;

    return (
      <Container className="mt-4" style={{ maxWidth: '600px' }}>
        <Card className="srs-complete-card text-center">
          <Card.Body className="py-5">
            <div className="srs-complete-emoji">🎉</div>
            <h3 className="mb-2">Session Complete</h3>
            <p className="text-muted mb-4">
              You reviewed <strong>{reviewedCount}</strong> card{reviewedCount !== 1 ? 's' : ''}
              {sessionDurationMs > 0 && <> in <strong>{formatDurationMs(sessionDurationMs)}</strong></>}
            </p>
            {statusNotice && (
              <Alert variant="success" className="mb-3 py-1 small" data-testid="srs-status-notice">
                {statusNotice}
              </Alert>
            )}
            {reviewedCount === 0 && hasFilterActive && remainingDueToday > 0 && (
              <Alert variant="secondary" className="mb-3 text-start py-2 small">
                No due cards matched your active session filters ({[onlyOneTarget && '1T Only', statusFilter.length < 5 && 'word status filter'].filter(Boolean).join(', ')}).
              </Alert>
            )}

            {stats && (
              <>
                <Row className="text-center mb-3 g-3">
                  <Col>
                    <div className="srs-stat-value text-danger">{remainingDueToday.toLocaleString()}</div>
                    <div className="srs-stat-label">
                      Still Due
                      {stats.dueReviewCount != null && stats.reviewableReviewCount != null && stats.dueReviewCount > stats.reviewableReviewCount ? (
                        <small className="text-muted"> (+{(stats.dueReviewCount - stats.reviewableReviewCount).toLocaleString()} queued)</small>
                      ) : ''}
                    </div>
                  </Col>
                  <Col><div className="srs-stat-value">{(stats.reviewedToday ?? 0).toLocaleString()}</div><div className="srs-stat-label">Today</div></Col>
                  <Col><div className="srs-stat-value text-success">{(stats.matureCards ?? 0).toLocaleString()}</div><div className="srs-stat-label">Mature</div></Col>
                </Row>
                {dueBeforeLimits > 0 && remainingDueToday === 0 && (showNewPaused || showNewPausedByReviewLimit || showNewLimitReached || showReviewLimitReached) && (
                  <Alert variant="info" className="mb-4 text-start py-2 small" data-testid="srs-limit-reached-alert">
                    {showNewPaused && <div>New cards paused (0/day)</div>}
                    {showNewPausedByReviewLimit && <div>New cards paused today while scheduled reviews fill your daily limit</div>}
                    {showNewLimitReached && <div>New card limit reached ({stats.maxNewCards}/day)</div>}
                    {showReviewLimitReached && <div>Review limit reached ({stats.maxReviews}/day)</div>}
                    <div className="text-muted mt-1">Open Deck options from setup to adjust this language’s limits.</div>
                  </Alert>
                )}
              </>
            )}

            <div className="d-flex gap-2 justify-content-center">
              {undoVisible && (
                <Button variant="warning" onClick={handleUndo} disabled={submitting || loading}>
                  ↩ Undo last ({undoTimer}s)
                </Button>
              )}
              <Button variant="primary" onClick={startSession} disabled={loading || submitting ||
                (reviewDeckId != null && statsLoading) || (stats != null && remainingDueToday === 0)}>
                {loading ? 'Loading…' : 'Review More'}
              </Button>
              <Button variant="outline-secondary" disabled={loading || submitting} onClick={() => {
                gradedCardIdsRef.current.clear();
                setStatusNotice(null);
                setSessionStarted(false);
                setSessionComplete(false);
                loadStats();
              }}>
                Back to Setup
              </Button>
            </div>
            {error && <Alert variant="danger" className="mt-3 mb-0" dismissible onClose={() => setError(null)}>{error}</Alert>}
          </Card.Body>
        </Card>
      </Container>
    );
  }

  // Review Card Screen
  const sessionTotal = reviewedCount + remainingCount(queue) + (currentCard ? 1 : 0);
  return (
    <Container className="mt-3" style={{ maxWidth: '700px' }}>
      {/* Progress Bar */}
      <div className="d-flex align-items-center mb-2 gap-2">
        <small className="text-muted">{reviewedCount}/{sessionTotal}</small>
        <ProgressBar
          now={sessionTotal > 0 ? (reviewedCount / sessionTotal) * 100 : 0}
          className="flex-grow-1 srs-progress-bar"
          variant="success"
        />
        {undoVisible && (
          <Button variant="warning" size="sm" onClick={handleUndo} disabled={cardActionBusy}>
            ↩ Undo ({undoTimer}s)
          </Button>
        )}
        <Button
          variant="outline-secondary"
          size="sm"
          disabled={cardActionBusy}
          onClick={() => {
            sessionIdRef.current++;
            gradedCardIdsRef.current.clear();
            setStatusNotice(null);
            setInspectedCardId(null);
            setEditingCard(null);
            setRetranslateTrayOpen(false);
            setSavingAnswerTranslation(false);
            setSessionStarted(false);
            setSessionComplete(false);
            loadStats();
          }}
        >
          End
        </Button>
      </div>

      {error && <Alert variant="danger" className="mb-2" dismissible onClose={() => setError(null)}>{error}</Alert>}
      {statusNotice && (
        <Alert variant="success" className="mb-2 py-1 small" data-testid="srs-status-notice">
          {statusNotice}
        </Alert>
      )}

      {currentCard && (
        <Card className="srs-review-card" style={{ minHeight: '400px' }}>
          <Card.Body className="d-flex flex-column">
            {/* Card Header */}
            <div className="d-flex flex-wrap justify-content-between align-items-center gap-1 mb-2">
              <div className="d-flex align-items-center gap-1">
                <Badge bg={STATUS_VARIANTS[currentCard.wordStatus as WordStatus]} title="Word status">
                  {STATUS_LABELS[currentCard.wordStatus as WordStatus]}
                </Badge>
                {currentCard.isLearning ? (
                  <Badge bg="warning" text="dark" title="Card currently in learning steps">📖 Learning</Badge>
                ) : isUntouchedNewCard(currentCard) && (
                  <Badge bg="info" text="dark" title="First time reviewing this card">New card</Badge>
                )}
                {(currentCard.flag ?? 0) > 0 && (
                  <span title={`Flag: ${FLAG_LABELS[currentCard.flag!]}`}>{FLAG_COLORS[currentCard.flag!]}</span>
                )}
              </div>
              <div className="d-flex flex-wrap align-items-center gap-1 ms-auto">
                {/* Flag dropdown */}
                <div className="dropdown d-inline-block">
                  <Button variant="outline-secondary" size="sm" className="py-0 px-1" data-bs-toggle="dropdown" title="Set flag">
                    🏳️
                  </Button>
                  <ul className="dropdown-menu dropdown-menu-end">
                    {FLAG_LABELS.map((label, idx) => (
                      <li key={idx}>
                        <button className="dropdown-item" onClick={() => currentCard.srsCardReviewId != null && handleFlag(currentCard.srsCardReviewId, idx)}>
                          {idx === 0 ? '🏳️' : FLAG_COLORS[idx]} {label}
                        </button>
                      </li>
                    ))}
                  </ul>
                </div>
                <Button
                  variant="outline-secondary"
                  size="sm"
                  className="py-0 px-1"
                  disabled={cardActionBusy}
                  onClick={() => currentCard.srsCardReviewId != null && handleSuspend(currentCard.srsCardReviewId)}
                  title={isUntouchedNewCard(currentCard) ? 'Suspend card and replace with next new card' : 'Suspend card'}
                  aria-label={isUntouchedNewCard(currentCard) ? 'Suspend card and replace' : 'Suspend card'}
                >
                  ⏸
                </Button>
                <Button
                  variant="outline-secondary"
                  size="sm"
                  className="py-0 px-1"
                  disabled={cardActionBusy}
                  onClick={() => currentCard.srsCardReviewId != null && handleBury(currentCard.srsCardReviewId)}
                  title="Bury until tomorrow"
                >
                  ⬇
                </Button>
                <Button
                  variant="outline-secondary"
                  size="sm"
                  className="py-0 px-1"
                  onClick={() => currentCard.srsCardReviewId != null && setEditingCard({ id: currentCard.srsCardReviewId, mode: 'card' })}
                  disabled={cardActionBusy || currentCard.srsCardReviewId == null}
                  title="Edit card (E)"
                  aria-label="Edit card"
                >
                  Edit
                </Button>
                <Button
                  variant="outline-secondary"
                  size="sm"
                  className="py-0 px-1"
                  disabled={cardActionBusy}
                  onClick={() => currentCard.srsCardReviewId != null && setInspectedCardId(currentCard.srsCardReviewId)}
                  title="Card info (I)"
                  aria-label="Card info"
                >
                  ℹ️
                </Button>
                <small className="text-muted ms-1">
                  {(currentCard.unknownWordsInPhrase ?? 0) > 0 &&
                    <Badge bg={currentCard.unknownWordsInPhrase === 1 ? 'success' : 'warning'} className="me-1">
                      {currentCard.unknownWordsInPhrase === 1 ? '1T' : `${currentCard.unknownWordsInPhrase}T`}
                    </Badge>
                  }
                  Int: {currentCard.interval}d
                  {currentCard.retrievability != null && (
                    <span title="Estimated chance of remembering this card right now"> | R: {Math.round(currentCard.retrievability * 100)}%</span>
                  )}
                </small>
              </div>
            </div>

            {/* Front: Sentence (translation or cloze) */}
            {(() => {
              const cardId = currentCard.srsCardReviewId;
              const answerTools = isFlipped && cardId != null ? (
                <>
                  <Button
                    ref={exampleShortcutRef}
                    type="button"
                    variant="link"
                    size="sm"
                    className="p-0 mb-2 srs-answer-tool-link"
                    disabled={cardActionBusy}
                    onClick={() => setEditingCard({ id: cardId, mode: primaryPhrase ? 'examples' : 'find-example' })}
                  >
                    {primaryPhrase ? 'Change example' : 'Find an example'}
                  </Button>
                  <SrsAnswerTools
                    key={`${cardId}-${presentationId}`}
                    cardId={cardId}
                    term={currentCard.term ?? ''}
                    currentTranslation={currentCard.translation ?? ''}
                    sourceLanguageCode={matchingLanguageCode}
                    targetLanguageCode={targetLanguageCode}
                    wordTranslationProvider={wordTranslationProvider}
                    sentenceContext={primaryPhrase?.sentence ?? undefined}
                    dictionaries={deckDictionaries}
                    disabled={submitting}
                    onTrayOpenChange={setRetranslateTrayOpen}
                    onSavingChange={setSavingAnswerTranslation}
                    onRefreshTranslation={(latest) => patchCardInSession(cardId, { translation: latest })}
                    onTranslationSaved={(content) => {
                      applyCardContentUpdate(cardId, content);
                      setStatusNotice(`Updated translation for "${currentCard.term}".`);
                    }}
                  />
                </>
              ) : null;

              return (
                <SrsCardFace
                  cardId={currentCard.srsCardReviewId ?? 0}
                  presentationKey={presentationId}
                  term={currentCard.term ?? ''}
                  translation={currentCard.translation ?? ''}
                  languageCode={matchingLanguageCode}
                  characterSubstitutions={languageSubstitutions}
                  exampleSentenceDisplay={exampleSentenceDisplay}
                  primarySentence={primaryPhrase?.sentence}
                  otherPhrases={otherPhrases}
                  clozeSentence={displayedClozePrompt}
                  isFlipped={isFlipped}
                  onReveal={revealCard}
                  answerActions={answerTools}
                />
              );
            })()}

            {/* Grade Buttons */}
            {isFlipped && (
              <div className="mt-3 srs-grade-buttons">
                {GRADE_LABELS.map(({ grade, label, variant, key }) => (
                  <Button
                    key={grade}
                    variant={variant}
                    onClick={() => handleGrade(grade)}
                    disabled={cardActionBusy}
                    className="srs-grade-btn"
                  >
                    <div className="fw-bold">{label}</div>
                    <div className="interval-label">{getIntervalLabel(grade, currentCard)}</div>
                    <kbd>{key}</kbd>
                  </Button>
                ))}
              </div>
            )}
          </Card.Body>
        </Card>
      )}

      {editingCard && editingCard.id === currentCard?.srsCardReviewId && (
        <SrsCardEditor
          key={editingCard.id}
          cardId={editingCard.id}
          mode={editingCard.mode}
          term={currentCard.term ?? ''}
          currentExampleId={primaryPhrase?.srsPhraseId}
          sourceLanguageCode={matchingLanguageCode}
          targetLanguageCode={targetLanguageCode}
          wordTranslationProvider={wordTranslationProvider}
          dictionaries={deckDictionaries}
          sentenceContext={primaryPhrase?.sentence ?? undefined}
          onClose={closeCardEditor}
          onSaved={content => handleCardSaved(editingCard.id, content)}
        />
      )}
      <SrsCardInfoModal
        cardId={inspectedCardId}
        hideAnswer={sessionStarted && !sessionComplete && inspectedCardId === currentCard?.srsCardReviewId && !isFlipped}
        show={inspectedCardId != null}
        onHide={() => setInspectedCardId(null)}
      />
    </Container>
  );
};

export default SrsReview;
