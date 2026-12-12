import { useCallback, useContext, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { Alert, Badge, Button, Card, Col, Collapse, Container, Form, Pagination, Row, Spinner, Table } from 'react-bootstrap';
import { Link, useParams, useSearchParams, type Blocker } from 'react-router-dom';
import SrsAddDeckCardModal from '../components/srs/SrsAddDeckCardModal';
import SrsBulkActionBar from '../components/srs/SrsBulkActionBar';
import SrsDeckCardDetail, { type CardMutationSummary } from '../components/srs/SrsDeckCardDetail';
import SrsDeckOptions from '../components/srs/SrsDeckOptions';
import SrsDeckPracticeModal from '../components/srs/SrsDeckPracticeModal';
import SrsDeckTransferModal from '../components/srs/SrsDeckTransferModal';
import SrsNamedDeckControl from '../components/srs/SrsNamedDeckControl';
import SrsSavedSearchControl from '../components/srs/SrsSavedSearchControl';
import UnsavedChangesModal from '../components/srs/UnsavedChangesModal';
import UnsavedNavigationBlocker from '../components/srs/UnsavedNavigationBlocker';
import { SettingsContext } from '../contexts/SettingsContext';
import { useBeforeUnloadGuard } from '../hooks/useBeforeUnloadGuard';
import { getAllLanguages, type Language } from '../utils/api/languages';
import { ApiError } from '../utils/api/client';
import {
  bulkUpdateSrsDeckCards,
  getSrsDeckCards,
  undoBulkSrsDeckCards,
  type SrsCreateDeckCardResult,
  type SrsDeckCardRow,
  type SrsDeckCardsPage,
} from '../utils/api/srs';
import { getSrsNamedDecks, type SrsNamedDeck, type SrsPracticeRequest, type SrsSavedDeckSearch } from '../utils/api/srsDeckTools';
import { newClientEventId } from '../utils/offline/clientEventId';
import {
  buildDeckBrowserParams,
  DECK_STAGES,
  explainCardFilterExclusion,
  hasActiveDeckFilters,
  parseDeckBrowserParams,
  restoreSavedDeckSearch,
  savedDeckFilters,
  splitCardTags,
  type DeckAvailability,
  type DeckBrowserState,
  type DeckExampleState,
  type DeckSortBy,
  type DeckStage,
} from '../utils/srsDeckBrowserQuery';
import './SrsDeckBrowser.css';
import './SrsReview.css';

const PAGE_SIZE = 50;

const STAGE_META: Record<string, { label: string; bg: string; text?: 'dark' }> = {
  new: { label: 'New', bg: 'info', text: 'dark' },
  learning: { label: 'Learning', bg: 'warning', text: 'dark' },
  relearning: { label: 'Relearning', bg: 'danger' },
  review: { label: 'Review', bg: 'success' },
};

const FLAG_COLORS = ['', '🟥', '🟧', '🟨', '🟩'];
const FLAG_LABELS = ['', 'Red flag', 'Orange flag', 'Yellow flag', 'Green flag'];

const formatDueShort = (row: SrsDeckCardRow): string => {
  if (row.isRemoved) return '—';
  if (row.stage === 'new' && !row.isSuspended && !row.isBuried) return 'New';
  if (!row.nextReviewAt) return '—';
  const parsed = new Date(row.nextReviewAt);
  return Number.isNaN(parsed.getTime()) ? '—' : parsed.toLocaleDateString();
};

const isNotFound = (err: unknown): boolean =>
  (err instanceof ApiError && err.status === 404) ||
  (typeof err === 'object' && err !== null && 'status' in err && (err as { status?: unknown }).status === 404);

type ListFetchState = {
  key: string;
  deckId: number | null;
  removedOnly: boolean;
  data: SrsDeckCardsPage | null;
  notFound: boolean;
  error: string | null;
} | null;

type StatusBanner = {
  message: string;
  variant: 'success' | 'warning';
};

type BulkUndoState = {
  operationId: string;
  action: string;
  summary: string;
  canUndo: boolean;
};

type BulkAction = 'add_tags' | 'remove_tags' | 'suspend' | 'resume' | 'move' | 'remove' | 'restore';

const BULK_ACTION_LABELS: Record<string, string> = {
  add_tags: 'Added tags to',
  remove_tags: 'Removed tags from',
  suspend: 'Suspended',
  resume: 'Resumed',
  move: 'Moved',
  remove: 'Removed',
  restore: 'Restored',
};

function formatBulkActionSummary(
  action: string,
  affectedCount: number,
  skipped: Array<{ reason?: string | null }>
): string {
  const verb = BULK_ACTION_LABELS[action] ?? 'Updated';
  const base =
    affectedCount > 0
      ? `${verb} ${affectedCount} card${affectedCount === 1 ? '' : 's'}${action === 'remove' ? ' from flashcards' : ''}.`
      : 'No cards were changed.';
  if (skipped.length === 0) return base;

  const statusBlocked = skipped.filter(
    s => s.reason === 'status_suspended' || s.reason === 'ignored_word' || s.reason === 'known_retired'
  ).length;
  const parts: string[] = [];
  if (statusBlocked > 0) {
    parts.push(`${statusBlocked} controlled by reader word status`);
  }
  const other = skipped.length - statusBlocked;
  if (other > 0) {
    parts.push(`${other} already matched or unavailable`);
  }
  return `${base} Skipped ${skipped.length} (${parts.join(', ')}).`;
}

export default function SrsDeckBrowser() {
  const { languageId: rawLanguageId } = useParams<{ languageId: string }>();
  const trimmedLanguageId = rawLanguageId?.trim() ?? '';
  const languageId = /^\d+$/.test(trimmedLanguageId) ? Number.parseInt(trimmedLanguageId, 10) : 0;
  const validLanguageParam = Number.isInteger(languageId) && languageId > 0;
  const [searchParams, setSearchParams] = useSearchParams();
  const urlState = useMemo(() => parseDeckBrowserParams(searchParams), [searchParams]);
  const removedOnly = urlState.availability === 'removed';

  const { settings } = useContext(SettingsContext);
  const [languages, setLanguages] = useState<Language[]>([]);
  const [listFetchState, setListFetchState] = useState<ListFetchState>(null);
  const [statusBanner, setStatusBanner] = useState<StatusBanner | null>(null);
  const [refreshToken, setRefreshToken] = useState(0);
  const [detailRefreshToken, setDetailRefreshToken] = useState(0);
  const [showAddCardModal, setShowAddCardModal] = useState(false);
  const [practiceRequest, setPracticeRequest] = useState<SrsPracticeRequest | null>(null);
  const [transfer, setTransfer] = useState<'import' | 'export' | null>(null);
  const [namedDeckResult, setNamedDeckResult] = useState<{ languageId: number; decks: SrsNamedDeck[]; error?: string }>();
  const [savedSearchRevision, setSavedSearchRevision] = useState(0);
  const namedDecks = namedDeckResult?.languageId === languageId ? namedDeckResult.decks : [];

  // Bulk selection & undo state (persists across page changes; resets on deck change)
  const [selectedBulkIds, setSelectedBulkIds] = useState<Set<number>>(() => new Set());
  const [bulkBusy, setBulkBusy] = useState(false);
  const [bulkError, setBulkError] = useState<string | null>(null);
  const [bulkUndo, setBulkUndo] = useState<BulkUndoState | null>(null);
  const [undoBusy, setUndoBusy] = useState(false);
  const [prevDeckLanguageId, setPrevDeckLanguageId] = useState(languageId);
  const selectionScope = `${urlState.deckId ?? 'all'}:${removedOnly}`;
  const [prevScope, setPrevScope] = useState(selectionScope);
  if (prevScope !== selectionScope) {
    setPrevScope(selectionScope);
    setSelectedBulkIds(new Set());
  }
  if (prevDeckLanguageId !== languageId) {
    setPrevDeckLanguageId(languageId);
    setSelectedBulkIds(new Set());
    setBulkBusy(false);
    setUndoBusy(false);
    setBulkUndo(null);
    setBulkError(null);
    setStatusBanner(null);
    setShowAddCardModal(false);
    setPracticeRequest(null);
    setTransfer(null);
  }
  const mountedRef = useRef(true);
  const activeLanguageIdRef = useRef(languageId);
  const selectedCardIdRef = useRef(urlState.cardId);
  const bulkInFlightTokenRef = useRef<object | null>(null);
  const selectAllDesktopRef = useRef<HTMLInputElement | null>(null);
  const selectAllMobileRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  useLayoutEffect(() => {
    activeLanguageIdRef.current = languageId;
    bulkInFlightTokenRef.current = null;
  }, [languageId]);

  useLayoutEffect(() => {
    selectedCardIdRef.current = urlState.cardId;
  }, [urlState.cardId]);

  // Local search and tag filter inputs synced with URL (render-time sync + debounced writeback)
  const [searchInput, setSearchInput] = useState(urlState.search);
  const [prevUrlSearch, setPrevUrlSearch] = useState(urlState.search);
  if (prevUrlSearch !== urlState.search) {
    setPrevUrlSearch(urlState.search);
    if (searchInput.trim() !== urlState.search.trim()) {
      setSearchInput(urlState.search);
    }
  }

  const urlTagsJoined = urlState.tags.join(', ');
  const [tagFilterInput, setTagFilterInput] = useState(urlTagsJoined);
  const [prevUrlTags, setPrevUrlTags] = useState(urlTagsJoined);
  if (prevUrlTags !== urlTagsJoined) {
    setPrevUrlTags(urlTagsJoined);
    if (splitCardTags(tagFilterInput).join(',').toLowerCase() !== urlState.tags.join(',').toLowerCase()) {
      setTagFilterInput(urlTagsJoined);
    }
  }

  // Inline editor + unsaved draft guard state
  const [editingCardId, setEditingCardId] = useState<number | null>(null);
  const [hasUnsavedDraft, setHasUnsavedDraft] = useState(false);
  const [prevUrlCardId, setPrevUrlCardId] = useState<number | null>(urlState.cardId);
  if (prevUrlCardId !== urlState.cardId) {
    setPrevUrlCardId(urlState.cardId);
    if (!hasUnsavedDraft) {
      setEditingCardId(null);
    }
  }
  const dirtyRef = useRef(false);
  const focusEditorRef = useRef<(() => void) | null>(null);
  const [pendingAction, setPendingAction] = useState<(() => void) | null>(null);
  const [blockedNav, setBlockedNav] = useState<Blocker | null>(null);
  const hasPendingModalRef = useRef(false);
  const pendingActionKindRef = useRef<'search' | 'tags' | 'other' | null>(null);
  const restoreFocusOnModalCloseRef = useRef(false);
  const [filtersOpen, setFiltersOpen] = useState(() => hasActiveDeckFilters(urlState));
  const tagListId = useId();
  const desktopRowButtonRefs = useRef<Map<number, HTMLButtonElement>>(new Map());
  const mobileRowButtonRefs = useRef<Map<number, HTMLButtonElement>>(new Map());
  const prevCardIdRef = useRef<number | null>(urlState.cardId);

  useBeforeUnloadGuard(hasUnsavedDraft);

  useEffect(() => {
    let cancelled = false;
    getAllLanguages()
      .then(data => {
        if (!cancelled) setLanguages(data ?? []);
      })
      .catch(() => {});
    return () => { cancelled = true; };
  }, []);

  const currentLanguage = useMemo(
    () => languages.find(l => l.languageId === languageId),
    [languages, languageId]
  );

  useEffect(() => {
    if (!validLanguageParam) return;
    const controller = new AbortController();
    getSrsNamedDecks(languageId, controller.signal).then(decks => {
      if (!controller.signal.aborted) setNamedDeckResult({ languageId, decks });
    }).catch(problem => {
      if (!controller.signal.aborted) setNamedDeckResult({ languageId, decks: [],
        error: problem instanceof Error ? problem.message : 'Could not load named decks.',
      });
    });
    return () => controller.abort();
  }, [languageId, validLanguageParam, refreshToken]);

  const applyUrlState = useCallback((
    updater: (prev: DeckBrowserState) => DeckBrowserState,
    options?: { replace?: boolean }
  ) => {
    setSearchParams(prevParams => {
      const next = updater(parseDeckBrowserParams(prevParams));
      return buildDeckBrowserParams(next);
    }, options);
  }, [setSearchParams]);

  const requestGuardedAction = useCallback((action: () => void) => {
    if (dirtyRef.current) {
      hasPendingModalRef.current = true;
      pendingActionKindRef.current = 'other';
      setPendingAction(() => action);
      return;
    }
    setEditingCardId(null);
    setHasUnsavedDraft(false);
    action();
  }, []);

  useEffect(() => {
    hasPendingModalRef.current = pendingAction != null || blockedNav?.state === 'blocked';
  }, [pendingAction, blockedNav]);

  // Debounce search query changes into the URL
  useEffect(() => {
    if (searchInput.trim() === urlState.search.trim()) return;
    const timer = setTimeout(() => {
      if (dirtyRef.current) {
        if (hasPendingModalRef.current) return;
        hasPendingModalRef.current = true;
        pendingActionKindRef.current = 'search';
        setPendingAction(() => () => {
          setEditingCardId(null);
          setHasUnsavedDraft(false);
          applyUrlState(prev => ({ ...prev, search: searchInput, page: 1 }), { replace: true });
        });
        return;
      }
      setEditingCardId(null);
      setHasUnsavedDraft(false);
      applyUrlState(prev => ({ ...prev, search: searchInput, page: 1 }), { replace: true });
    }, 300);
    return () => clearTimeout(timer);
  }, [searchInput, urlState.search, applyUrlState]);

  // Debounce tag filter input changes into the URL
  useEffect(() => {
    const parsedInput = splitCardTags(tagFilterInput);
    if (parsedInput.join(',').toLowerCase() === urlState.tags.join(',').toLowerCase()) return;
    const timer = setTimeout(() => {
      if (dirtyRef.current) {
        if (hasPendingModalRef.current) return;
        hasPendingModalRef.current = true;
        pendingActionKindRef.current = 'tags';
        setPendingAction(() => () => {
          setEditingCardId(null);
          setHasUnsavedDraft(false);
          applyUrlState(prev => ({ ...prev, tags: parsedInput, page: 1 }), { replace: true });
        });
        return;
      }
      setEditingCardId(null);
      setHasUnsavedDraft(false);
      applyUrlState(prev => ({ ...prev, tags: parsedInput, page: 1 }), { replace: true });
    }, 300);
    return () => clearTimeout(timer);
  }, [tagFilterInput, urlState.tags, applyUrlState]);

  const listQueryKey = validLanguageParam
    ? JSON.stringify({
        languageId,
        deckId: urlState.deckId,
        search: urlState.search,
        stage: urlState.stage,
        availability: urlState.availability,
        tags: urlState.tags,
        flag: urlState.flag,
        leech: urlState.leech,
        missingTranslation: urlState.missingTranslation,
        exampleState: urlState.exampleState,
        sortBy: urlState.sortBy,
        page: urlState.page,
        refreshToken,
      })
    : null;

  // Fetch deck cards whenever URL filters/sort/page or refreshToken change
  useEffect(() => {
    if (!validLanguageParam || !listQueryKey) return;

    const controller = new AbortController();
    getSrsDeckCards(
      languageId,
      {
        ...(urlState.deckId != null ? { deckId: urlState.deckId } : {}),
        search: urlState.search,
        stage: urlState.stage,
        availability: urlState.availability || undefined,
        tags: urlState.tags,
        flag: urlState.flag || undefined,
        leech: urlState.leech,
        missingTranslation: urlState.missingTranslation,
        exampleState: urlState.exampleState || undefined,
        sortBy: urlState.sortBy,
        page: urlState.page,
        pageSize: PAGE_SIZE,
      },
      controller.signal
    )
      .then(data => {
        if (controller.signal.aborted) return;
        setListFetchState({
          key: listQueryKey,
          deckId: urlState.deckId,
          removedOnly,
          data,
          notFound: false,
          error: null,
        });
      })
      .catch(err => {
        if (controller.signal.aborted) return;
        const missing = isNotFound(err);
        setListFetchState({
          key: listQueryKey,
          deckId: urlState.deckId,
          removedOnly,
          data: null,
          notFound: missing,
          error: missing ? null : (err instanceof Error ? err.message : 'Failed to load deck cards.'),
        });
      });

    return () => controller.abort();
  }, [
    validLanguageParam,
    listQueryKey,
    languageId,
    urlState.deckId,
    removedOnly,
    urlState.search,
    urlState.stage,
    urlState.availability,
    urlState.tags,
    urlState.flag,
    urlState.leech,
    urlState.missingTranslation,
    urlState.exampleState,
    urlState.sortBy,
    urlState.page,
  ]);

  const isCurrentList = listFetchState?.key === listQueryKey;
  const currentPageData = isCurrentList ? listFetchState.data : null;

  useEffect(() => {
    if (hasUnsavedDraft || dirtyRef.current || !currentPageData) return;
    const tp = currentPageData.totalPages ?? 0;
    if ((tp > 0 && urlState.page > tp) || (tp === 0 && urlState.page > 1)) {
      applyUrlState(prev => ({ ...prev, page: Math.max(1, tp) }), { replace: true });
    }
  }, [hasUnsavedDraft, currentPageData, urlState.page, applyUrlState]);

  // Restore focus to row button when closing detail pane
  useEffect(() => {
    const prevId = prevCardIdRef.current;
    prevCardIdRef.current = urlState.cardId;
    if (prevId != null && urlState.cardId == null) {
      const desktopBtn = desktopRowButtonRefs.current.get(prevId);
      const mobileBtn = mobileRowButtonRefs.current.get(prevId);
      const target = (desktopBtn && desktopBtn.offsetParent !== null) ? desktopBtn : (mobileBtn ?? desktopBtn);
      target?.focus();
    }
  }, [urlState.cardId]);

  const handleBlocked = useCallback((blocker: Blocker) => {
    hasPendingModalRef.current = true;
    pendingActionKindRef.current = 'other';
    setBlockedNav(blocker);
  }, []);

  const handleUnblocked = useCallback(() => {
    setBlockedNav(null);
  }, []);

  const handleKeepEditing = () => {
    restoreFocusOnModalCloseRef.current = true;
    hasPendingModalRef.current = false;
    pendingActionKindRef.current = null;
    if (searchInput.trim() !== urlState.search.trim()) {
      setSearchInput(urlState.search);
    }
    if (splitCardTags(tagFilterInput).join(',').toLowerCase() !== urlState.tags.join(',').toLowerCase()) {
      setTagFilterInput(urlTagsJoined);
    }
    const navBlocker = blockedNav;
    setBlockedNav(null);
    setPendingAction(null);
    if (navBlocker && navBlocker.state === 'blocked') {
      navBlocker.reset();
    }
    setTimeout(() => focusEditorRef.current?.(), 0);
  };

  const handleDiscardChanges = () => {
    restoreFocusOnModalCloseRef.current = false;
    hasPendingModalRef.current = false;
    const kind = pendingActionKindRef.current;
    pendingActionKindRef.current = null;
    if (kind !== 'search') {
      setSearchInput(urlState.search);
    }
    if (kind !== 'tags') {
      setTagFilterInput(urlTagsJoined);
    }
    dirtyRef.current = false;
    setHasUnsavedDraft(false);
    setEditingCardId(null);
    const navBlocker = blockedNav;
    const action = pendingAction;
    setBlockedNav(null);
    setPendingAction(null);
    if (navBlocker && navBlocker.state === 'blocked') {
      navBlocker.proceed();
      return;
    }
    action?.();
  };

  const handleCardMutated = (
    summary: CardMutationSummary,
    message: string,
    options?: { keepEditingClosed?: boolean }
  ) => {
    dirtyRef.current = false;
    setHasUnsavedDraft(false);
    setBulkError(null);
    if (options?.keepEditingClosed) {
      setEditingCardId(null);
    }
    const exclusionReasons = explainCardFilterExclusion(summary, urlState);
    if (exclusionReasons.length > 0) {
      setStatusBanner({
        variant: 'success',
        message: `${message} It no longer appears in these filtered results because ${exclusionReasons.join(', ')}.`,
      });
    } else {
      setStatusBanner({ variant: 'success', message });
    }
    setRefreshToken(token => token + 1);
    if (!options?.keepEditingClosed) {
      setDetailRefreshToken(token => token + 1);
    }
  };

  const handleOpenExistingCard = (cardId: number, term: string, isRemoved: boolean) => {
    setShowAddCardModal(false);
    setBulkError(null);
    setStatusBanner({
      variant: 'success',
      message: isRemoved ? `Card for "${term}" is removed. You can restore it here.` : `Card for "${term}" already exists — opened it.`,
    });
    applyUrlState(prev => ({ ...prev, cardId }));
    if (cardId === urlState.cardId) {
      setDetailRefreshToken(token => token + 1);
    }
  };

  const handleCardCreatedOrOpened = (result: SrsCreateDeckCardResult) => {
    setShowAddCardModal(false);
    setBulkError(null);
    const card = result.card;
    const cardId = card?.srsCardReviewId ?? null;
    const term = card?.term ?? '';

    let message = card?.isRemoved
      ? `Card for "${term}" is removed. You can restore it here.`
      : result.alreadyExisted
      ? `Card for "${term}" already exists — opened it.`
      : result.wordCreated
        ? `Created term and card for "${term}".`
        : `Added card for "${term}".`;

    if (!result.alreadyExisted && card?.isSuspended && card.suspendReason === 'known') {
      message += ' Created suspended because Known cards are retired.';
    }

    if (!result.alreadyExisted && card) {
      const reasons = explainCardFilterExclusion(
        {
          term: card.term ?? '',
          translation: card.translation ?? '',
          stage: card.stage ?? 'new',
          isDue: Boolean(card.isDue),
          isBuried: Boolean(card.isBuried),
          isSuspended: Boolean(card.isSuspended),
          tags: card.tags,
          flag: card.flag ?? 0,
          isLeech: Boolean(card.isLeech),
          exampleSentenceDisabled: Boolean(card.exampleSentenceDisabled),
          savedExampleCount: card.savedExampleCount ?? 0,
        },
        urlState,
        'created'
      );
      if (reasons.length > 0) {
        message += ` It does not appear in these filtered results because ${reasons.join(', ')}.`;
      }
    }

    setStatusBanner({ variant: 'success', message });
    setRefreshToken(token => token + 1);
    if (cardId != null) {
      applyUrlState(prev => ({ ...prev, cardId }));
      if (cardId === urlState.cardId) {
        setDetailRefreshToken(token => token + 1);
      }
    }
  };

  const toggleBulkCard = (cardId: number) => {
    setSelectedBulkIds(prev => {
      const next = new Set(prev);
      if (next.has(cardId)) next.delete(cardId);
      else next.add(cardId);
      return next;
    });
  };

  const executeBulkAction = (
    action: BulkAction,
    { tags, onApplied, destinationDeckId, cardIds = Array.from(selectedBulkIds) }: {
      tags?: string[];
      onApplied?: () => void;
      destinationDeckId?: number;
      cardIds?: number[];
    } = {},
  ) => {
    if (cardIds.length === 0 || bulkInFlightTokenRef.current !== null || bulkBusy || undoBusy) return;
    requestGuardedAction(() => {
      if (bulkInFlightTokenRef.current !== null) return;
      const requestToken = {};
      bulkInFlightTokenRef.current = requestToken;
      const requestLanguageId = languageId;
      const operationId = newClientEventId();
      setBulkBusy(true);
      setBulkError(null);
      setStatusBanner(null);

      void (async () => {
        try {
          const result = await bulkUpdateSrsDeckCards(requestLanguageId, {
            operationId,
            action,
            cardIds,
            ...(tags && tags.length > 0 ? { tags } : {}),
            ...(destinationDeckId != null ? { destinationDeckId } : {}),
          });
          if (!mountedRef.current || activeLanguageIdRef.current !== requestLanguageId || bulkInFlightTokenRef.current !== requestToken) return;
          onApplied?.();
          const affectedIds = result.affectedCardIds ?? [];
          if (action === 'remove' || action === 'restore') {
            const affected = new Set(affectedIds);
            setSelectedBulkIds(previous => new Set([...previous].filter(id => !affected.has(id))));
          }
          const summary = formatBulkActionSummary(
            result.action ?? action,
            result.affectedCount ?? affectedIds.length,
            result.skipped ?? []
          );
          setBulkUndo({
            operationId: result.operationId ?? operationId,
            action: result.action ?? action,
            summary,
            canUndo: Boolean(result.canUndo),
          });
          setRefreshToken(token => token + 1);
          const currentSelectedCardId = selectedCardIdRef.current;
          if (currentSelectedCardId != null && affectedIds.includes(currentSelectedCardId)) {
            setDetailRefreshToken(token => token + 1);
          }
        } catch (err) {
          if (!mountedRef.current || activeLanguageIdRef.current !== requestLanguageId || bulkInFlightTokenRef.current !== requestToken) return;
          setBulkError(err instanceof Error ? err.message : 'Bulk action failed.');
        } finally {
          if (bulkInFlightTokenRef.current === requestToken) {
            bulkInFlightTokenRef.current = null;
            if (mountedRef.current && activeLanguageIdRef.current === requestLanguageId) {
              setBulkBusy(false);
            }
          }
        }
      })();
    });
  };

  const handleUndoBulk = () => {
    if (!bulkUndo || bulkInFlightTokenRef.current !== null || undoBusy || bulkBusy) return;
    const targetUndo = bulkUndo;
    requestGuardedAction(() => {
      if (bulkInFlightTokenRef.current !== null) return;
      const requestToken = {};
      bulkInFlightTokenRef.current = requestToken;
      const requestLanguageId = languageId;
      setUndoBusy(true);
      setBulkError(null);

      void (async () => {
        try {
          const result = await undoBulkSrsDeckCards(requestLanguageId, targetUndo.operationId);
          if (!mountedRef.current || activeLanguageIdRef.current !== requestLanguageId || bulkInFlightTokenRef.current !== requestToken) return;
          setBulkUndo(null);
          setRefreshToken(token => token + 1);
          setDetailRefreshToken(token => token + 1);
          if (result.alreadyUndone) {
            setStatusBanner({
              variant: 'success',
              message: 'That bulk action was already undone.',
            });
            return;
          }
          const undoneCount = result.undoneCount ?? 0;
          const conflicts = result.conflicts ?? [];
          const conflictCount = result.conflictCount ?? conflicts.length;
          if (conflictCount === 0) {
            setStatusBanner({
              variant: 'success',
              message: `Undid bulk action for ${undoneCount} card${undoneCount === 1 ? '' : 's'}.`,
            });
          } else {
            const terms = conflicts
              .map(c => c.term)
              .filter((t): t is string => Boolean(t))
              .slice(0, 5)
              .join(', ');
            const suffix = conflictCount > 5 ? ', …' : '';
            const details = terms ? ` (${terms}${suffix})` : '';
            setStatusBanner({
              variant: 'warning',
              message:
                undoneCount > 0
                  ? `Undid ${undoneCount} card${undoneCount === 1 ? '' : 's'}. Skipped ${conflictCount} card${conflictCount === 1 ? '' : 's'} that could not be restored${details}.`
                  : `Could not undo: none of the ${conflictCount} card${conflictCount === 1 ? '' : 's'} could be restored${details}.`,
            });
          }
        } catch (err) {
          if (!mountedRef.current || activeLanguageIdRef.current !== requestLanguageId || bulkInFlightTokenRef.current !== requestToken) return;
          setBulkError(err instanceof Error ? err.message : 'Could not undo bulk action.');
        } finally {
          if (bulkInFlightTokenRef.current === requestToken) {
            bulkInFlightTokenRef.current = null;
            if (mountedRef.current && activeLanguageIdRef.current === requestLanguageId) {
              setUndoBusy(false);
            }
          }
        }
      })();
    });
  };

  const toggleStage = (stage: DeckStage) => {
    requestGuardedAction(() => {
      applyUrlState(prev => {
        const exists = prev.stage.includes(stage);
        const nextStages = exists
          ? prev.stage.filter(s => s !== stage)
          : [...prev.stage, stage];
        return { ...prev, stage: nextStages, page: 1 };
      });
    });
  };

  const clearAllFilters = () => {
    requestGuardedAction(() => {
      setSearchInput('');
      setTagFilterInput('');
      applyUrlState(prev => ({
        ...prev,
        search: '',
        stage: [],
        availability: '',
        tags: [],
        flag: '',
        leech: false,
        missingTranslation: false,
        exampleState: '',
        page: 1,
      }));
    });
  };

  const loading = !isCurrentList;
  const deckNotFound = isCurrentList ? listFetchState.notFound : false;
  const error = isCurrentList ? listFetchState.error : null;
  const pageData = isCurrentList
    ? listFetchState.data
    : (listFetchState?.data?.languageId === languageId && listFetchState.deckId === urlState.deckId &&
      listFetchState.removedOnly === removedOnly
      ? listFetchState.data : null);
  const rows = pageData?.items ?? [];
  const totalCount = pageData?.totalCount ?? 0;
  const totalPages = pageData?.totalPages ?? 0;
  const deckTotalCards = pageData?.deckTotalCards ?? 0;
  const dueCount = pageData?.dueCount ?? 0;
  const availableTodayCount = pageData?.availableTodayCount ?? 0;
  const languageName = pageData?.languageName ?? currentLanguage?.name ?? `Deck ${rawLanguageId ?? ''}`;
  const selectedCardId = urlState.cardId;
  const isEditingSelected = editingCardId != null && editingCardId === selectedCardId;
  const activeFilters = hasActiveDeckFilters(urlState);
  const appliedNamedDeck = namedDecks.find(deck => deck.deckId === urlState.deckId);
  const changeDeckScope = (deckId: number | null) => {
    if (deckId !== urlState.deckId) applyUrlState(prev => ({ ...prev, deckId, page: 1, cardId: null }));
  };
  const runSavedSearch = (search: SrsSavedDeckSearch) => requestGuardedAction(() => {
    const next = restoreSavedDeckSearch(search);
    setFiltersOpen(hasActiveDeckFilters(next));
    const nextParams = buildDeckBrowserParams(next).toString();
    const currentQuery = buildDeckBrowserParams({ ...urlState, cardId: null }).toString();
    if (currentQuery === nextParams) setRefreshToken(token => token + 1);
    if (searchParams.toString() !== nextParams) applyUrlState(() => next);
  });
  const selectedRow = selectedCardId != null ? rows.find(r => r.srsCardReviewId === selectedCardId) : undefined;
  const isPendingPageClamp =
    !hasUnsavedDraft &&
    currentPageData != null &&
    ((totalPages > 0 && urlState.page > totalPages) || (totalPages === 0 && urlState.page > 1));

  const pageRowIds = useMemo(
    () => (pageData?.items ?? []).map(r => r.srsCardReviewId ?? 0).filter(id => id > 0),
    [pageData?.items]
  );
  const selectedOnPageCount = pageRowIds.filter(id => selectedBulkIds.has(id)).length;
  const allPageSelected = pageRowIds.length > 0 && selectedOnPageCount === pageRowIds.length;
  const somePageSelected = selectedOnPageCount > 0 && !allPageSelected;

  useEffect(() => {
    if (selectAllDesktopRef.current) {
      selectAllDesktopRef.current.indeterminate = somePageSelected;
    }
    if (selectAllMobileRef.current) {
      selectAllMobileRef.current.indeterminate = somePageSelected;
    }
  }, [somePageSelected]);

  const toggleSelectAllOnPage = () => {
    if (pageRowIds.length === 0) return;
    setSelectedBulkIds(prev => {
      const next = new Set(prev);
      if (allPageSelected) {
        pageRowIds.forEach(id => next.delete(id));
      } else {
        pageRowIds.forEach(id => next.add(id));
      }
      return next;
    });
  };

  if (!validLanguageParam) {
    return (
      <main className="container py-4">
        <div className="mb-3">
          <Link to="/srs/decks" className="btn btn-outline-secondary btn-sm">
            ← Flashcard decks
          </Link>
        </div>
        <Alert variant="warning">
          This language deck could not be found. Choose a deck from <Link to="/srs/decks">Flashcard decks</Link>.
        </Alert>
      </main>
    );
  }

  if (deckNotFound) {
    return (
      <main className="container py-4">
        <div className="mb-3">
          <Link to="/srs/decks" className="btn btn-outline-secondary btn-sm">
            ← Flashcard decks
          </Link>
        </div>
        <Alert variant="warning">
          {urlState.deckId == null
            ? <>This language deck could not be found. Choose a deck from <Link to="/srs/decks">Flashcard decks</Link>.</>
            : <>This deck could not be found. <Link to={`/srs/decks/${languageId}`}>Browse all decks in this language</Link>.</>}
        </Alert>
      </main>
    );
  }

  return (
    <main className="container-fluid px-3 px-lg-4 py-3 srs-deck-browser-page">
      <UnsavedNavigationBlocker
        dirtyRef={dirtyRef}
        onBlocked={handleBlocked}
        onUnblocked={handleUnblocked}
      />

      <Container fluid className="px-0">
        {/* Header */}
        <div className="d-flex flex-wrap align-items-start justify-content-between gap-3 mb-3">
          <div className="min-w-0">
            <div className="mb-1">
              <Link to="/srs/decks" className="text-decoration-none small">
                ← Flashcard decks
              </Link>
            </div>
            <h1 className="h3 mb-1" dir="auto">{appliedNamedDeck ? `${appliedNamedDeck.name} · ${languageName}` : `${languageName} deck`}</h1>
            <div className="d-flex flex-wrap gap-3 small text-muted">
              <span><strong>{deckTotalCards.toLocaleString()}</strong> total</span>
              <span><strong>{dueCount.toLocaleString()}</strong> due</span>
              <span><strong>{availableTodayCount.toLocaleString()}</strong> available today</span>
            </div>
          </div>

          <div className="d-flex flex-wrap align-items-center gap-2">
            <Button
              type="button"
              size="sm"
              variant="outline-primary"
              onClick={() => requestGuardedAction(() => setShowAddCardModal(true))}
            >
              + Add card
            </Button>
            <SrsDeckOptions
              language={currentLanguage ?? { languageId, name: languageName } as Language}
              onSaved={() => {
                setRefreshToken(t => t + 1);
                setDetailRefreshToken(t => t + 1);
              }}
            />
            <Link
              to={`/srs?languageId=${languageId}${urlState.deckId == null ? '' : `&deckId=${urlState.deckId}`}`}
              className="btn btn-primary btn-sm"
            >
              Study
            </Link>
          </div>
        </div>

        <div className="d-flex flex-column gap-2 mb-3">
          <SrsNamedDeckControl key={`named-${languageId}`} languageId={languageId} deckId={urlState.deckId} decks={namedDecks}
            disabled={bulkBusy || undoBusy} guard={requestGuardedAction}
            onSelect={deckId => requestGuardedAction(() => changeDeckScope(deckId))}
            onChanged={deckId => {
              if (!mountedRef.current || activeLanguageIdRef.current !== languageId) return;
              setRefreshToken(token => token + 1);
              setSavedSearchRevision(token => token + 1);
              changeDeckScope(deckId);
            }} />
          {namedDeckResult?.languageId === languageId && namedDeckResult.error && (
            <span className="small text-danger" role="status">{namedDeckResult.error}</span>
          )}
          <SrsSavedSearchControl key={`searches-${languageId}`} languageId={languageId} revision={savedSearchRevision} state={urlState}
            onLoad={runSavedSearch} />
          <div className="d-flex flex-wrap gap-2">
            <Button size="sm" variant="outline-primary" disabled={loading || totalCount === 0 || removedOnly}
              onClick={() => requestGuardedAction(() => setPracticeRequest({ deckId: urlState.deckId, filters: savedDeckFilters(urlState) }))}>
              Practice these cards
            </Button>
            <Button size="sm" variant="outline-secondary" onClick={() => requestGuardedAction(() => setTransfer('import'))}>
              Import deck
            </Button>
            <Button size="sm" variant="outline-secondary" disabled={loading || deckTotalCards === 0}
              onClick={() => requestGuardedAction(() => setTransfer('export'))}>Export deck</Button>
          </div>
        </div>

        {/* Search & Filter Toolbar */}
        <Card className="mb-3 srs-deck-summary-card">
          <Card.Body className="py-2">
            <Row className="g-2 align-items-end">
              <Col xs={12} md={5} lg={4}>
                <Form.Group controlId="deck-search">
                  <Form.Label className="small mb-1">Search term or translation</Form.Label>
                  <Form.Control
                    size="sm"
                    type="search"
                    placeholder="Search words or meanings..."
                    value={searchInput}
                    onChange={event => setSearchInput(event.target.value)}
                  />
                </Form.Group>
              </Col>
              <Col xs={7} sm={6} md={3} lg={2}>
                <Form.Group controlId="deck-sort">
                  <Form.Label className="small mb-1">Sort by</Form.Label>
                  <Form.Select
                    size="sm"
                    value={urlState.sortBy}
                    onChange={event => {
                      const nextSort = event.target.value as DeckSortBy;
                      requestGuardedAction(() => {
                        applyUrlState(prev => ({ ...prev, sortBy: nextSort, page: 1 }));
                      });
                    }}
                  >
                    <option value="next_review_asc">Next review (soonest)</option>
                    <option value="next_review_desc">Next review (latest)</option>
                    <option value="term_asc">Term (A–Z)</option>
                    <option value="term_desc">Term (Z–A)</option>
                    <option value="created_desc">Date added (newest)</option>
                    <option value="created_asc">Date added (oldest)</option>
                  </Form.Select>
                </Form.Group>
              </Col>
              <Col xs={5} sm={6} md={4} lg={3} className="d-flex flex-wrap gap-2">
                <Button
                  type="button"
                  size="sm"
                  variant={filtersOpen || activeFilters ? 'secondary' : 'outline-secondary'}
                  aria-expanded={filtersOpen}
                  onClick={() => setFiltersOpen(open => !open)}
                >
                  {filtersOpen ? 'Hide filters' : 'Filters'}
                </Button>
                {activeFilters && (
                  <Button type="button" size="sm" variant="outline-secondary" onClick={clearAllFilters}>
                    Clear filters
                  </Button>
                )}
              </Col>
            </Row>

            <Collapse in={filtersOpen}>
              <div className="pt-3 mt-2 border-top">
                <Row className="g-2">
                  <Col xs={12} lg={6}>
                    <div className="small fw-semibold mb-1">Scheduling stage</div>
                    <div className="d-flex flex-wrap gap-2">
                      {DECK_STAGES.map(stage => (
                        <Form.Check
                          key={stage}
                          inline
                          type="checkbox"
                          id={`deck-filter-stage-${stage}`}
                          label={STAGE_META[stage].label}
                          checked={urlState.stage.includes(stage)}
                          onChange={() => toggleStage(stage)}
                        />
                      ))}
                    </div>
                  </Col>

                  <Col xs={6} md={4} lg={2}>
                    <Form.Group controlId="deck-filter-availability">
                      <Form.Label className="small mb-1">Availability</Form.Label>
                      <Form.Select
                        size="sm"
                        value={urlState.availability}
                        onChange={event => {
                          const nextVal = event.target.value as DeckAvailability;
                          requestGuardedAction(() => {
                            applyUrlState(prev => ({ ...prev, availability: nextVal, page: 1 }));
                          });
                        }}
                      >
                        <option value="">All active cards</option>
                        <option value="due">Due</option>
                        <option value="buried">Buried</option>
                        <option value="suspended">Suspended</option>
                        <option value="removed">Removed</option>
                      </Form.Select>
                    </Form.Group>
                  </Col>

                  <Col xs={6} md={4} lg={2}>
                    <Form.Group controlId="deck-filter-flag">
                      <Form.Label className="small mb-1">Flag</Form.Label>
                      <Form.Select
                        size="sm"
                        value={urlState.flag}
                        onChange={event => {
                          const nextFlag = event.target.value;
                          requestGuardedAction(() => {
                            applyUrlState(prev => ({ ...prev, flag: nextFlag, page: 1 }));
                          });
                        }}
                      >
                        <option value="">Any / none</option>
                        <option value="any">Flagged (any)</option>
                        <option value="none">Unflagged</option>
                        <option value="1">🟥 Red</option>
                        <option value="2">🟧 Orange</option>
                        <option value="3">🟨 Yellow</option>
                        <option value="4">🟩 Green</option>
                      </Form.Select>
                    </Form.Group>
                  </Col>

                  <Col xs={12} md={4} lg={2}>
                    <Form.Group controlId="deck-filter-example">
                      <Form.Label className="small mb-1">Example state</Form.Label>
                      <Form.Select
                        size="sm"
                        value={urlState.exampleState}
                        onChange={event => {
                          const nextExample = event.target.value as DeckExampleState;
                          requestGuardedAction(() => {
                            applyUrlState(prev => ({ ...prev, exampleState: nextExample, page: 1 }));
                          });
                        }}
                      >
                        <option value="">All examples</option>
                        <option value="none">No saved example</option>
                        <option value="disabled">Examples turned off</option>
                        <option value="has_saved">Has saved example</option>
                        <option value="no_usable_cloze">No usable cloze example</option>
                      </Form.Select>
                    </Form.Group>
                  </Col>

                  <Col xs={12} md={6} lg={4}>
                    <Form.Group controlId="deck-filter-tags">
                      <Form.Label className="small mb-1">Tag (exact, comma-separated)</Form.Label>
                      <Form.Control
                        size="sm"
                        type="text"
                        list={tagListId}
                        placeholder="e.g. leech, literary"
                        value={tagFilterInput}
                        onChange={event => setTagFilterInput(event.target.value)}
                      />
                      <datalist id={tagListId}>
                        {(pageData?.availableTags ?? []).map(tag => (
                          <option key={tag} value={tag} />
                        ))}
                      </datalist>
                    </Form.Group>
                  </Col>

                  <Col xs={12} md={6} lg={8} className="d-flex flex-wrap align-items-end gap-3 pb-1">
                    <Form.Check
                      type="checkbox"
                      id="deck-filter-leech"
                      label="Leeches only"
                      checked={urlState.leech}
                      onChange={event => {
                        const checked = event.target.checked;
                        requestGuardedAction(() => {
                          applyUrlState(prev => ({ ...prev, leech: checked, page: 1 }));
                        });
                      }}
                    />
                    <Form.Check
                      type="checkbox"
                      id="deck-filter-missing-translation"
                      label="Missing translation"
                      checked={urlState.missingTranslation}
                      onChange={event => {
                        const checked = event.target.checked;
                        requestGuardedAction(() => {
                          applyUrlState(prev => ({ ...prev, missingTranslation: checked, page: 1 }));
                        });
                      }}
                    />
                  </Col>
                </Row>
              </div>
            </Collapse>
          </Card.Body>
        </Card>

        {statusBanner && (
          <Alert
            variant={statusBanner.variant}
            dismissible
            onClose={() => setStatusBanner(null)}
            className="py-2 small"
            data-testid="srs-deck-status-banner"
          >
            {statusBanner.message}
          </Alert>
        )}

        {bulkError && (
          <Alert
            variant="danger"
            dismissible
            onClose={() => setBulkError(null)}
            className="py-2 small"
            data-testid="srs-bulk-error-banner"
          >
            {bulkError}
          </Alert>
        )}

        {bulkUndo && (
          <Alert
            variant="info"
            dismissible
            onClose={() => setBulkUndo(null)}
            className="py-2 small d-flex flex-wrap align-items-center justify-content-between gap-2"
            data-testid="srs-bulk-result-banner"
          >
            <span>{bulkUndo.summary}</span>
            {bulkUndo.canUndo && (
              <Button
                type="button"
                size="sm"
                variant="outline-secondary"
                className="srs-alert-action-btn"
                disabled={undoBusy || bulkBusy}
                data-testid="srs-bulk-undo-button"
                onClick={handleUndoBulk}
              >
                {undoBusy ? 'Undoing...' : 'Undo'}
              </Button>
            )}
          </Alert>
        )}

        {selectedBulkIds.size > 0 && (
          <div className={selectedCardId != null ? 'd-none d-lg-block' : undefined}>
            <SrsBulkActionBar
              selectedCount={selectedBulkIds.size}
              selectedOnPageCount={selectedOnPageCount}
              availableTags={pageData?.availableTags ?? []}
              destinations={namedDecks.filter(deck => deck.deckId !== urlState.deckId)}
              busy={bulkBusy || undoBusy}
              removedOnly={removedOnly}
              onAddTags={(tags, onApplied) => executeBulkAction('add_tags', { tags, onApplied })}
              onRemoveTags={(tags, onApplied) => executeBulkAction('remove_tags', { tags, onApplied })}
              onSuspend={() => executeBulkAction('suspend')}
              onResume={() => executeBulkAction('resume')}
              onMove={destinationDeckId => executeBulkAction('move', { destinationDeckId })}
              onChangeRemoved={removed => executeBulkAction(removed ? 'remove' : 'restore')}
              onClearSelection={() => setSelectedBulkIds(new Set())}
            />
          </div>
        )}

        {error && (
          <Alert variant="danger" className="d-flex flex-wrap align-items-center justify-content-between gap-2">
            <span>{error}</span>
            <Button type="button" size="sm" variant="outline-danger" onClick={() => setRefreshToken(t => t + 1)}>
              Retry
            </Button>
          </Alert>
        )}

        {/* Master-detail layout */}
        <div className={`srs-deck-browser-layout ${selectedCardId != null ? 'has-selection' : ''}`}>
          <div className={`srs-deck-list-column ${selectedCardId != null ? 'd-none d-lg-block' : ''}`}>
            {loading && !pageData && (
              <div className="text-center py-5">
                <Spinner animation="border" role="status">
                  <span className="visually-hidden">Loading cards...</span>
                </Spinner>
              </div>
            )}

            {!loading && pageData && !removedOnly && deckTotalCards === 0 && (
              <Card data-testid="srs-deck-empty">
                <Card.Body className="text-center py-4">
                  <h2 className="h5 mb-2">This deck is empty</h2>
                  <p className="text-muted mb-3">
                    Save learning terms in {languageName} while reading or add a flashcard directly.
                  </p>
                  <Button
                    type="button"
                    size="sm"
                    variant="primary"
                    onClick={() => requestGuardedAction(() => setShowAddCardModal(true))}
                  >
                    + Add card
                  </Button>
                </Card.Body>
              </Card>
            )}

            {!loading && pageData && (removedOnly || deckTotalCards > 0) && rows.length === 0 && !isPendingPageClamp && (
              <Card data-testid="srs-deck-no-matches">
                <Card.Body className="text-center py-4">
                  <h2 className="h5 mb-2">{removedOnly ? 'No matching removed cards' : 'No matching cards'}</h2>
                  <p className="text-muted mb-3">
                    Try adjusting or clearing your search and filters.
                  </p>
                  {activeFilters && (
                    <Button type="button" size="sm" variant="outline-secondary" onClick={clearAllFilters}>
                      Clear filters
                    </Button>
                  )}
                </Card.Body>
              </Card>
            )}

            {rows.length > 0 && (
              <>
                <div className="d-flex justify-content-between align-items-center small text-muted mb-2">
                  <span>
                    Showing {(((pageData?.page ?? urlState.page) - 1) * PAGE_SIZE + 1).toLocaleString()}–
                    {Math.min((pageData?.page ?? urlState.page) * PAGE_SIZE, totalCount).toLocaleString()} of {totalCount.toLocaleString()} cards
                  </span>
                  {loading && <Spinner animation="border" size="sm" aria-label="Refreshing cards" />}
                </div>

                {/* Desktop table */}
                <div className="d-none d-lg-block">
                  <Table hover responsive size="sm" className="srs-deck-table align-middle mb-3">
                    <thead>
                      <tr>
                        <th className="srs-deck-select-col">
                          <Form.Check
                            ref={selectAllDesktopRef}
                            type="checkbox"
                            aria-label="Select all cards on this page"
                            checked={allPageSelected}
                            onChange={toggleSelectAllOnPage}
                          />
                        </th>
                        <th style={{ width: '22%' }}>Term</th>
                        <th>Translation</th>
                        <th style={{ width: '22%' }}>Status</th>
                        <th style={{ width: '5.5rem' }}>Due</th>
                        <th style={{ width: '14%' }}>Tags</th>
                      </tr>
                    </thead>
                    <tbody>
                      {rows.map(row => {
                        const cardReviewId = row.srsCardReviewId ?? 0;
                        const selected = cardReviewId === selectedCardId;
                        const checkedForBulk = selectedBulkIds.has(cardReviewId);
                        const stageMeta = STAGE_META[row.stage ?? 'new'] ?? STAGE_META.new;
                        const rowTags = splitCardTags(row.tags);
                        return (
                          <tr key={cardReviewId} className={selected ? 'srs-deck-row-selected' : undefined}>
                            <td className="srs-deck-select-col">
                              <Form.Check
                                type="checkbox"
                                aria-label={`Select ${row.term}`}
                                checked={checkedForBulk}
                                onChange={() => toggleBulkCard(cardReviewId)}
                              />
                            </td>
                            <td>
                              <button
                                ref={el => {
                                  if (el) desktopRowButtonRefs.current.set(cardReviewId, el);
                                  else desktopRowButtonRefs.current.delete(cardReviewId);
                                }}
                                type="button"
                                className="srs-deck-row-button fw-semibold"
                                dir="auto"
                                aria-current={selected ? 'true' : undefined}
                                onClick={() => requestGuardedAction(() => {
                                  applyUrlState(prev => ({ ...prev, cardId: cardReviewId }));
                                })}
                              >
                                {row.term}
                              </button>
                            </td>
                            <td className="text-break" dir="auto">
                              {row.translation || <em className="text-muted small">Missing</em>}
                            </td>
                            <td>
                              <div className="d-flex flex-wrap gap-1">
                                <Badge bg={stageMeta.bg} text={stageMeta.text}>{stageMeta.label}</Badge>
                                {row.isDue && <Badge bg="primary">Due</Badge>}
                                {row.isBuried && <Badge bg="secondary">Buried</Badge>}
                                {row.isSuspended && <Badge bg="dark">Suspended</Badge>}
                                {row.isRemoved && <Badge bg="secondary">Removed</Badge>}
                                {row.exampleSentenceDisabled && <Badge bg="light" text="dark" className="border">Examples off</Badge>}
                              </div>
                            </td>
                            <td className="small">{formatDueShort(row)}</td>
                            <td className="small text-break">
                              {(row.flag ?? 0) > 0 && (
                                <span
                                  className="me-1"
                                  role="img"
                                  aria-label={FLAG_LABELS[row.flag!] ?? 'Flagged'}
                                >
                                  {FLAG_COLORS[row.flag!]}
                                </span>
                              )}
                              {rowTags.length > 0 ? rowTags.join(', ') : <span className="text-muted">—</span>}
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </Table>
                </div>

                {/* Mobile card list */}
                <div className="d-lg-none d-flex flex-column gap-2 mb-3">
                  <div className="d-flex align-items-center justify-content-between px-1">
                    <Form.Check
                      ref={selectAllMobileRef}
                      type="checkbox"
                      id="deck-select-all-mobile"
                      label="Select all cards on this page"
                      checked={allPageSelected}
                      onChange={toggleSelectAllOnPage}
                    />
                  </div>
                  {rows.map(row => {
                    const cardReviewId = row.srsCardReviewId ?? 0;
                    const selected = cardReviewId === selectedCardId;
                    const checkedForBulk = selectedBulkIds.has(cardReviewId);
                    const stageMeta = STAGE_META[row.stage ?? 'new'] ?? STAGE_META.new;
                    const rowTags = splitCardTags(row.tags);
                    return (
                      <Card
                        key={cardReviewId}
                        className={`srs-deck-mobile-card ${selected ? 'is-selected' : ''}`}
                      >
                        <Card.Body className="py-2 px-3">
                          <div className="d-flex justify-content-between align-items-start gap-2">
                            <div className="d-flex align-items-start gap-2 min-w-0 flex-grow-1">
                              <Form.Check
                                type="checkbox"
                                className="srs-mobile-select-check"
                                aria-label={`Select ${row.term}`}
                                checked={checkedForBulk}
                                onChange={() => toggleBulkCard(cardReviewId)}
                              />
                              <button
                                ref={el => {
                                  if (el) mobileRowButtonRefs.current.set(cardReviewId, el);
                                  else mobileRowButtonRefs.current.delete(cardReviewId);
                                }}
                                type="button"
                                className="srs-deck-row-button fw-semibold"
                                dir="auto"
                                aria-current={selected ? 'true' : undefined}
                                onClick={() => requestGuardedAction(() => {
                                  applyUrlState(prev => ({ ...prev, cardId: cardReviewId }));
                                })}
                              >
                                {row.term}
                              </button>
                            </div>
                            {(row.flag ?? 0) > 0 && (
                              <span
                                role="img"
                                aria-label={FLAG_LABELS[row.flag!] ?? 'Flagged'}
                              >
                                {FLAG_COLORS[row.flag!]}
                              </span>
                            )}
                          </div>
                          <div className="small text-muted text-break mb-1" dir="auto">
                            {row.translation || <em>Missing translation</em>}
                          </div>
                          <div className="d-flex flex-wrap gap-1 align-items-center">
                            <Badge bg={stageMeta.bg} text={stageMeta.text}>{stageMeta.label}</Badge>
                            {row.isDue && <Badge bg="primary">Due</Badge>}
                            {row.isBuried && <Badge bg="secondary">Buried</Badge>}
                            {row.isSuspended && <Badge bg="dark">Suspended</Badge>}
                            {row.isRemoved && <Badge bg="secondary">Removed</Badge>}
                            {row.exampleSentenceDisabled && <Badge bg="light" text="dark" className="border">Examples off</Badge>}
                            {rowTags.map(tag => (
                              <Badge key={tag} bg="secondary">{tag}</Badge>
                            ))}
                          </div>
                        </Card.Body>
                      </Card>
                    );
                  })}
                </div>

                {/* Pagination */}
                {totalPages > 1 && (
                  <Pagination size="sm" className="flex-wrap">
                    <Pagination.Prev
                      disabled={urlState.page <= 1}
                      onClick={() => requestGuardedAction(() => {
                        applyUrlState(prev => ({ ...prev, page: Math.max(1, prev.page - 1) }));
                      })}
                    />
                    <Pagination.Item active>{urlState.page} / {totalPages}</Pagination.Item>
                    <Pagination.Next
                      disabled={urlState.page >= totalPages}
                      onClick={() => requestGuardedAction(() => {
                        applyUrlState(prev => ({ ...prev, page: Math.min(totalPages, prev.page + 1) }));
                      })}
                    />
                  </Pagination>
                )}
              </>
            )}
          </div>

          {selectedCardId != null && (
            <div className="srs-deck-detail-column">
              <SrsDeckCardDetail
                key={selectedCardId}
                cardId={selectedCardId}
                languageId={languageId}
                language={currentLanguage}
                selectedRow={selectedRow}
                targetLanguageCode={settings?.translationTargetLanguageCode || 'EN'}
                wordTranslationProvider={settings?.wordTranslationProvider || 'deepl'}
                knownCardAction={settings?.srsKnownCardAction}
                dayStartHour={settings?.srsDayStartHour}
                editing={isEditingSelected}
                dirtyRef={dirtyRef}
                focusEditorRef={focusEditorRef}
                refreshToken={detailRefreshToken}
                onDirtyChange={setHasUnsavedDraft}
                onStartEdit={() => setEditingCardId(selectedCardId)}
                onRequestCancelEdit={() => requestGuardedAction(() => {
                  setEditingCardId(null);
                })}
                onCloseDetail={() => requestGuardedAction(() => {
                  applyUrlState(prev => ({ ...prev, cardId: null }));
                })}
                onCardMutated={handleCardMutated}
                removalBusy={bulkBusy || undoBusy}
                onChangeRemoved={removed => executeBulkAction(removed ? 'remove' : 'restore', { cardIds: [selectedCardId] })}
              />
            </div>
          )}
        </div>
      </Container>

      <UnsavedChangesModal
        show={pendingAction != null || blockedNav?.state === 'blocked'}
        onKeepEditing={handleKeepEditing}
        onDiscard={handleDiscardChanges}
        onExited={() => {
          if (restoreFocusOnModalCloseRef.current) {
            restoreFocusOnModalCloseRef.current = false;
            focusEditorRef.current?.();
          }
        }}
      />

      <SrsAddDeckCardModal
        show={showAddCardModal}
        languageId={languageId}
        deckId={urlState.deckId}
        languageName={languageName}
        availableTags={pageData?.availableTags ?? []}
        knownCardAction={settings?.srsKnownCardAction}
        onHide={() => setShowAddCardModal(false)}
        onCardCreatedOrOpened={handleCardCreatedOrOpened}
        onOpenExistingCard={handleOpenExistingCard}
      />
      {practiceRequest && <SrsDeckPracticeModal languageId={languageId} language={currentLanguage}
        exampleDisplay={settings?.srsExampleSentenceDisplay} request={practiceRequest} onHide={() => setPracticeRequest(null)} />}
      {transfer && <SrsDeckTransferModal mode={transfer} languageId={languageId} deckId={urlState.deckId}
        decks={namedDecks.length ? namedDecks : [{ deckId: 0, name: 'Default' }]}
        onHide={() => setTransfer(null)} onImported={() => setRefreshToken(token => token + 1)} />}
    </main>
  );
}
