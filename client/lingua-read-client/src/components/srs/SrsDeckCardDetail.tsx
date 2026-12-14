import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Alert, Badge, Button, Card, Form, Spinner } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { Link } from 'react-router-dom';
import type { Language } from '../../utils/api/languages';
import { ApiError } from '../../utils/api/client';
import {
  getSrsCardInfo, repairSrsCardSchedule, suspendSrsCard, unsuspendSrsCard, updateSrsCard,
  type SrsCardInfo, type SrsDeckCardRow,
} from '../../utils/api/srs';
import {
  previewSrsCard,
  type SrsCardContent,
  type SrsCardPreview as SrsCardPreviewData,
} from '../../utils/api/srsCardContent';
import { WORD_STATUS_LABELS, WORD_STATUS_VARIANTS, type WordStatus } from '../../types/wordStatus';
import { computeCardIsDue, parseUtcMs, splitCardTags } from '../../utils/srsDeckBrowserQuery';
import { studyDateOffsetMinutes } from '../../utils/timezone';
import SrsCardEditor from './SrsCardEditor';
import SrsCardInfoModal from './SrsCardInfoModal';
import SrsCardPreview from './SrsCardPreview';

export type CardMutationSummary = {
  term: string;
  translation: string;
  stage: string;
  isDue: boolean;
  isBuried: boolean;
  isSuspended: boolean;
  isRemoved: boolean;
  tags: string | null;
  flag: number;
  isLeech: boolean;
  exampleSentenceDisabled: boolean;
  savedExampleCount: number;
};

type Props = {
  cardId: number;
  languageId: number;
  language?: Language;
  selectedRow?: SrsDeckCardRow;
  targetLanguageCode?: string;
  wordTranslationProvider?: string;
  knownCardAction?: string;
  dayStartHour?: number;
  editing: boolean;
  dirtyRef: React.MutableRefObject<boolean>;
  focusEditorRef: React.MutableRefObject<(() => void) | null>;
  refreshToken: number;
  onDirtyChange?: (dirty: boolean) => void;
  onStartEdit: () => void;
  onRequestCancelEdit: () => void;
  onCloseDetail: () => void;
  onCardMutated: (summary: CardMutationSummary, message: string, options?: { keepEditingClosed?: boolean }) => void;
  removalBusy: boolean;
  onChangeRemoved: (removed: boolean) => void;
};

type FetchState = {
  key: string;
  cardId: number;
  info: SrsCardInfo | null;
  preview: SrsCardPreviewData | null;
  notFound: boolean;
  error: string | null;
  previewError: string | null;
  fetchedAtMs: number;
} | null;

const STAGE_BADGES: Record<string, { label: string; bg: string; text?: 'dark' }> = {
  new: { label: 'New', bg: 'info', text: 'dark' },
  learning: { label: 'Learning', bg: 'warning', text: 'dark' },
  relearning: { label: 'Relearning', bg: 'danger' },
  review: { label: 'Review', bg: 'success' },
};

const FLAG_OPTIONS = [
  { value: 0, label: 'No flag' },
  { value: 1, label: '🟥 Red' },
  { value: 2, label: '🟧 Orange' },
  { value: 3, label: '🟨 Yellow' },
  { value: 4, label: '🟩 Green' },
];

const formatDateTime = (value?: string | null): string => {
  if (!value) return '—';
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? '—' : parsed.toLocaleString();
};

const isNotFound = (err: unknown): boolean =>
  (err instanceof ApiError && err.status === 404) ||
  (typeof err === 'object' && err !== null && 'status' in err && (err as { status?: unknown }).status === 404);

export default function SrsDeckCardDetail({
  cardId,
  languageId,
  language,
  selectedRow,
  targetLanguageCode = 'EN',
  wordTranslationProvider = 'deepl',
  knownCardAction,
  dayStartHour = 4,
  editing,
  dirtyRef,
  focusEditorRef,
  refreshToken,
  onDirtyChange,
  onStartEdit,
  onRequestCancelEdit,
  onCloseDetail,
  onCardMutated,
  removalBusy,
  onChangeRemoved,
}: Props) {
  const [localReloadToken, setLocalReloadToken] = useState(0);
  const targetKey = `${cardId}:${refreshToken}:${localReloadToken}`;
  const [fetchState, setFetchState] = useState<FetchState>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [actionBusy, setActionBusy] = useState(false);
  const [tagInput, setTagInput] = useState('');
  const [showCardInfoModal, setShowCardInfoModal] = useState(false);
  const [scheduleAction, setScheduleAction] = useState<'set_due_date' | 'reset_to_new' | null>(null);
  const [dueDate, setDueDate] = useState('');
  const editButtonRef = useRef<HTMLButtonElement | null>(null);
  const prevEditingRef = useRef(editing);
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  useEffect(() => {
    if (prevEditingRef.current && !editing) {
      editButtonRef.current?.focus();
    }
    prevEditingRef.current = editing;
  }, [editing]);

  useEffect(() => {
    const controller = new AbortController();

    (async () => {
      let cardInfo: SrsCardInfo;
      try {
        cardInfo = await getSrsCardInfo(cardId, controller.signal);
      } catch (err) {
        if (controller.signal.aborted) return;
        const missing = isNotFound(err);
        setFetchState({
          key: targetKey,
          cardId,
          info: null,
          preview: null,
          notFound: missing,
          error: missing ? null : (err instanceof Error ? err.message : 'Could not load this card.'),
          previewError: null,
          fetchedAtMs: Date.now(),
        });
        return;
      }

      if (controller.signal.aborted) return;
      if (cardInfo.languageId != null && cardInfo.languageId !== languageId) {
        setFetchState({
          key: targetKey,
          cardId,
          info: cardInfo,
          preview: null,
          notFound: false,
          error: null,
          previewError: null,
          fetchedAtMs: Date.now(),
        });
        setActionError(null);
        return;
      }

      let cardPreview: SrsCardPreviewData | null = null;
      let nextPreviewError: string | null = null;
      try {
        cardPreview = await previewSrsCard(cardId, {}, controller.signal);
      } catch (err) {
        if (controller.signal.aborted) return;
        nextPreviewError = err instanceof Error ? err.message : 'Could not load preview.';
      }

      if (controller.signal.aborted) return;
      setFetchState({
        key: targetKey,
        cardId,
        info: cardInfo,
        preview: cardPreview,
        notFound: false,
        error: null,
        previewError: nextPreviewError,
        fetchedAtMs: Date.now(),
      });
      setActionError(null);
    })();

    return () => controller.abort();
  }, [cardId, languageId, targetKey]);

  const isCurrent = fetchState?.key === targetKey;
  const hasSameCard = fetchState?.cardId === cardId;
  const loading = !isCurrent && !hasSameCard;
  const info = hasSameCard ? fetchState.info : null;
  const preview = hasSameCard ? fetchState.preview : null;
  const notFound = hasSameCard ? fetchState.notFound : false;
  const error = hasSameCard ? fetchState.error : null;
  const previewError = hasSameCard ? fetchState.previewError : null;
  const previewLoading = !isCurrent && (preview == null || previewError != null);
  const fetchedAtMs = hasSameCard ? fetchState.fetchedAtMs : 0;

  const patchLocalInfo = (updater: (current: SrsCardInfo) => SrsCardInfo) => {
    setFetchState(prev => (prev && prev.cardId === cardId && prev.info
      ? { ...prev, info: updater(prev.info) }
      : prev));
  };

  const buildSummary = (overrides: Partial<CardMutationSummary> = {}): CardMutationSummary => {
    const currentTags = info?.tags ?? null;
    const isSuspended = overrides.isSuspended ?? (info?.isSuspended ?? false);
    const isRemoved = Boolean(info?.isRemoved);
    const isBuried = overrides.isBuried ?? (!isSuspended && parseUtcMs(info?.buriedUntil) > fetchedAtMs);
    const stage = (info?.state ?? 'new').toLowerCase();
    const isDue = !isRemoved && (overrides.isDue ?? (
      (selectedRow && selectedRow.isSuspended === isSuspended && selectedRow.isBuried === isBuried)
        ? Boolean(selectedRow.isDue)
        : computeCardIsDue(stage, info?.nextReviewAt, isSuspended, isBuried, fetchedAtMs, dayStartHour)
    ));
    const tagsList = splitCardTags(currentTags).map(t => t.toLowerCase());
    const isLeech = (isSuspended && info?.suspendReason === 'leech') || tagsList.includes('leech');

    return {
      term: info?.term ?? '',
      translation: info?.translation ?? '',
      stage,
      isDue,
      isBuried,
      isSuspended,
      isRemoved,
      tags: currentTags,
      flag: info?.flag ?? 0,
      isLeech,
      exampleSentenceDisabled: preview?.exampleSentenceDisabled ?? false,
      savedExampleCount: (preview?.exampleSentenceDisabled ? info?.phraseCount : preview?.phrases?.length) ?? info?.phraseCount ?? 0,
      ...overrides,
    };
  };

  const handleScheduleRepair = async (event: FormEvent) => {
    event.preventDefault();
    if (!info?.nextReviewAt || !scheduleAction || actionBusy || (scheduleAction === 'set_due_date' && !dueDate)) return;
    setActionBusy(true);
    setActionError(null);
    try {
      const updated = await repairSrsCardSchedule(cardId, {
        action: scheduleAction,
        dueDate: scheduleAction === 'set_due_date' ? dueDate : undefined,
        dueTimezoneOffsetMinutes: scheduleAction === 'set_due_date' ? studyDateOffsetMinutes(dueDate, dayStartHour) : undefined,
        expectedSchedulingRevision: info.schedulingRevision ?? 0,
        expectedLatestReviewLogId: info.latestReviewLogId,
        expectedNextReviewAt: info.nextReviewAt,
        expectedLastReviewedAt: info.lastReviewedAt ?? undefined,
      });
      if (!mountedRef.current) return;
      patchLocalInfo(() => updated);
      setScheduleAction(null);
      const stage = updated.state ?? 'new';
      const now = Date.now();
      const isSuspended = Boolean(updated.isSuspended);
      const isBuried = !isSuspended && parseUtcMs(updated.buriedUntil) > now;
      onCardMutated(buildSummary({ stage, isSuspended, isBuried,
        isDue: computeCardIsDue(stage, updated.nextReviewAt, isSuspended, isBuried, now, dayStartHour),
      }), scheduleAction === 'set_due_date' ? `Updated the due date for "${info.term}".` : `Reset "${info.term}" to new.`);
    } catch (err) {
      if (!mountedRef.current) return;
      setActionError(err instanceof Error ? err.message : 'Could not change the card schedule.');
    } finally {
      if (mountedRef.current) setActionBusy(false);
    }
  };

  const handleFlagChange = async (nextFlag: number) => {
    if (!info || actionBusy) return;
    setActionBusy(true);
    setActionError(null);
    try {
      const updated = await updateSrsCard(cardId, { flag: nextFlag });
      if (!mountedRef.current) return;
      patchLocalInfo(current => ({ ...current, flag: updated.flag ?? nextFlag }));
      onCardMutated(
        buildSummary({ flag: updated.flag ?? nextFlag }),
        nextFlag === 0 ? `Cleared flag on "${info.term}".` : `Updated flag on "${info.term}".`
      );
    } catch (err) {
      if (!mountedRef.current) return;
      setActionError(err instanceof Error ? err.message : 'Could not update the card flag.');
    } finally {
      if (mountedRef.current) setActionBusy(false);
    }
  };

  const handleAddTag = async (event: FormEvent) => {
    event.preventDefault();
    if (!info || actionBusy) return;
    const trimmed = tagInput.trim();
    if (!trimmed) return;
    setActionBusy(true);
    setActionError(null);
    try {
      const updated = await updateSrsCard(cardId, { addTags: [trimmed] });
      if (!mountedRef.current) return;
      setTagInput('');
      patchLocalInfo(current => ({ ...current, tags: updated.tags ?? null }));
      onCardMutated(
        buildSummary({ tags: updated.tags ?? null, isLeech: updated.isLeech ?? false }),
        `Added tag "${trimmed}" to "${info.term}".`
      );
    } catch (err) {
      if (!mountedRef.current) return;
      setActionError(err instanceof Error ? err.message : 'Could not add tag.');
    } finally {
      if (mountedRef.current) setActionBusy(false);
    }
  };

  const handleRemoveTag = async (tag: string) => {
    if (!info || actionBusy) return;
    setActionBusy(true);
    setActionError(null);
    try {
      const updated = await updateSrsCard(cardId, { removeTags: [tag] });
      if (!mountedRef.current) return;
      patchLocalInfo(current => ({ ...current, tags: updated.tags ?? null }));
      onCardMutated(
        buildSummary({ tags: updated.tags ?? null, isLeech: updated.isLeech ?? false }),
        `Removed tag "${tag}" from "${info.term}".`
      );
    } catch (err) {
      if (!mountedRef.current) return;
      setActionError(err instanceof Error ? err.message : 'Could not remove tag.');
    } finally {
      if (mountedRef.current) setActionBusy(false);
    }
  };

  const retireKnown = (knownCardAction ?? 'keep').toLowerCase() === 'suspend';

  const handleSuspend = async () => {
    if (!info || actionBusy) return;
    setActionBusy(true);
    setActionError(null);
    try {
      await suspendSrsCard(cardId);
      if (!mountedRef.current) return;
      const nextReason = (info.wordStatus === 5 && retireKnown) ? 'known' : 'manual';
      patchLocalInfo(current => ({ ...current, isSuspended: true, suspendReason: nextReason }));
      onCardMutated(
        buildSummary({ isSuspended: true, isBuried: false, isDue: false }),
        `Suspended "${info.term}".`
      );
    } catch (err) {
      if (!mountedRef.current) return;
      setActionError(err instanceof Error ? err.message : 'Could not suspend card.');
    } finally {
      if (mountedRef.current) setActionBusy(false);
    }
  };

  const handleResume = async () => {
    if (!info || actionBusy) return;
    setActionBusy(true);
    setActionError(null);
    try {
      await unsuspendSrsCard(cardId);
      if (!mountedRef.current) return;
      patchLocalInfo(current => ({ ...current, isSuspended: false, suspendReason: null }));
      const tagsList = splitCardTags(info.tags).map(t => t.toLowerCase());
      const nowMs = Date.now();
      const isBuried = parseUtcMs(info.buriedUntil) > nowMs;
      const isDue = computeCardIsDue((info.state ?? 'new').toLowerCase(), info.nextReviewAt, false, isBuried, nowMs, dayStartHour);
      onCardMutated(
        buildSummary({
          isSuspended: false,
          isBuried,
          isLeech: tagsList.includes('leech'),
          isDue,
        }),
        `Resumed "${info.term}".`
      );
    } catch (err) {
      if (!mountedRef.current) return;
      setActionError(err instanceof Error ? err.message : 'Could not resume card.');
    } finally {
      if (mountedRef.current) setActionBusy(false);
    }
  };

  const handleEditorSaved = (content: SrsCardContent, meta?: { exampleSentenceDisabled: boolean }) => {
    const nextTranslation = content.translation ?? info?.translation ?? '';
    const disabled = meta?.exampleSentenceDisabled ?? false;
    const nextPhrases = disabled ? [] : (content.phrases ?? preview?.phrases);
    const nextPrimaryId = disabled ? null : (content.primaryExamplePhraseId ?? null);
    const nextPrimaryExample = disabled || nextPrimaryId == null
      ? undefined
      : (nextPhrases?.find(p => p.srsPhraseId === nextPrimaryId) ?? preview?.primaryExample);
    const nextClozeSentence = disabled ? null : (content.clozeSentence ?? null);

    setFetchState(prev => {
      if (!prev || prev.cardId !== cardId) return prev;
      const nextFallsBackToTranslation = !disabled &&
        (prev.preview?.cardType === 'cloze' || prev.preview?.cardType === 'mixed') &&
        !nextClozeSentence;
      return {
        ...prev,
        info: prev.info ? {
          ...prev.info,
          translation: nextTranslation,
          ...(!disabled && content.phrases ? { phraseCount: content.phrases.length } : {}),
        } : prev.info,
        preview: prev.preview ? {
          ...prev.preview,
          translation: nextTranslation,
          exampleSentenceDisabled: disabled,
          ...(nextPhrases ? { phrases: nextPhrases } : {}),
          primaryExamplePhraseId: nextPrimaryId,
          primaryExample: nextPrimaryExample,
          clozeSentence: nextClozeSentence,
          fallsBackToTranslation: nextFallsBackToTranslation,
        } : prev.preview,
      };
    });
    setLocalReloadToken(token => token + 1);
    const savedExampleCount = disabled ? (info?.phraseCount ?? 0) : (content.phrases?.length ?? 0);
    onCardMutated(
      buildSummary({
        translation: nextTranslation,
        savedExampleCount,
        exampleSentenceDisabled: disabled,
      }),
      `Saved "${info?.term ?? 'card'}".`,
      { keepEditingClosed: true }
    );
  };

  if (loading && !info) {
    return (
      <Card className="srs-deck-detail-card">
        <Card.Body className="text-center py-5">
          <Spinner animation="border" role="status">
            <span className="visually-hidden">Loading card details...</span>
          </Spinner>
        </Card.Body>
      </Card>
    );
  }

  if (notFound) {
    return (
      <Card className="srs-deck-detail-card" data-testid="srs-deck-card-unavailable">
        <Card.Body>
          <div className="d-flex justify-content-between align-items-center mb-3">
            <h2 className="h5 mb-0">Card unavailable</h2>
            <Button type="button" size="sm" variant="outline-secondary" onClick={onCloseDetail}>
              Back to cards
            </Button>
          </div>
          <Alert variant="info" className="mb-0">
            This card could not be found or is no longer available in your collection.
          </Alert>
        </Card.Body>
      </Card>
    );
  }

  if (error && !info) {
    return (
      <Card className="srs-deck-detail-card">
        <Card.Body>
          <div className="d-flex justify-content-between align-items-center mb-3">
            <h2 className="h5 mb-0">Could not load card</h2>
            <Button type="button" size="sm" variant="outline-secondary" onClick={onCloseDetail}>
              Back to cards
            </Button>
          </div>
          <Alert variant="danger" className="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-0">
            <span>{error}</span>
            <Button type="button" size="sm" variant="outline-danger" onClick={() => setLocalReloadToken(t => t + 1)}>
              Retry
            </Button>
          </Alert>
        </Card.Body>
      </Card>
    );
  }

  if (!info) return null;

  if (info.languageId != null && info.languageId !== languageId) {
    return (
      <Card className="srs-deck-detail-card" data-testid="srs-deck-card-wrong-language">
        <Card.Body>
          <div className="d-flex justify-content-between align-items-center mb-3">
            <h2 className="h5 mb-0" dir="auto">{info.term}</h2>
            <Button type="button" size="sm" variant="outline-secondary" onClick={onCloseDetail}>
              Back to cards
            </Button>
          </div>
          <Alert variant="warning" className="mb-0">
            <p className="mb-2">
              This card belongs to the <strong>{info.languageName || `Language ${info.languageId}`}</strong> deck, not this deck.
            </p>
            <Link to={`/srs/decks/${info.languageId}?cardId=${cardId}`} className="btn btn-sm srs-alert-action-btn">
              Open in {info.languageName || 'its'} deck
            </Link>
          </Alert>
        </Card.Body>
      </Card>
    );
  }

  const stageKey = (info.state ?? 'new').toLowerCase();
  const stageBadge = STAGE_BADGES[stageKey];
  const wordStatus = info.wordStatus as WordStatus | undefined;
  const statusLabel = wordStatus != null ? (WORD_STATUS_LABELS[wordStatus] ?? String(wordStatus)) : '—';
  const statusVariant = wordStatus != null ? (WORD_STATUS_VARIANTS[wordStatus] ?? 'secondary') : 'secondary';
  const isBuried = !info.isSuspended && parseUtcMs(info.buriedUntil) > fetchedAtMs;
  const isDue = !info.isRemoved && ((selectedRow && selectedRow.isSuspended === Boolean(info.isSuspended) && selectedRow.isBuried === isBuried)
    ? Boolean(selectedRow.isDue)
    : computeCardIsDue(stageKey, info.nextReviewAt, Boolean(info.isSuspended), isBuried, fetchedAtMs, dayStartHour));
  const tags = splitCardTags(info.tags);
  const isLeech = (info.isSuspended && info.suspendReason === 'leech') || tags.some(t => t.toLowerCase() === 'leech');
  const isStatusSuspended = Boolean(info.isSuspended) && (
    wordStatus === 6 ||
    info.suspendReason === 'ignored' ||
    (wordStatus === 5 && retireKnown)
  );

  return (
    <Card className="srs-deck-detail-card" data-testid="srs-deck-card-detail">
      <Card.Header className="d-flex flex-wrap align-items-start justify-content-between gap-2">
        <div className="min-w-0">
          <div className="d-flex flex-wrap align-items-center gap-2 mb-1">
            <h2 className="h4 mb-0 text-break" dir="auto">{info.term}</h2>
            <Badge
              bg={statusVariant}
              text={statusVariant === 'warning' || statusVariant === 'info' ? 'dark' : undefined}
            >
              {statusLabel}
            </Badge>
            {stageBadge && (
              <Badge bg={stageBadge.bg} text={stageBadge.text}>
                {stageBadge.label}
              </Badge>
            )}
            {isDue && <Badge bg="primary">Due</Badge>}
            {info.isRemoved && <Badge bg="secondary">Removed</Badge>}
            {isBuried && <Badge bg="secondary">Buried</Badge>}
            {info.isSuspended && (
              <Badge bg="dark">
                Suspended{info.suspendReason ? ` (${info.suspendReason})` : ''}
              </Badge>
            )}
            {isLeech && <Badge bg="warning" text="dark">Leech</Badge>}
          </div>
          <div className="text-muted text-break" dir="auto">
            {info.translation ? info.translation : <em>Missing translation</em>}
          </div>
        </div>
        <Button type="button" size="sm" variant="outline-secondary" onClick={onCloseDetail}>
          <span className="d-lg-none">← Back to cards</span>
          <span className="d-none d-lg-inline">Close</span>
        </Button>
      </Card.Header>

      <Card.Body className="d-flex flex-column gap-3">
        {actionError && (
          <Alert variant="danger" dismissible onClose={() => setActionError(null)} className="mb-0">
            {actionError}
          </Alert>
        )}

        {isStatusSuspended && (
          <Alert variant="secondary" className="mb-0 small" data-testid="srs-status-suspension-notice">
            {wordStatus === 6 || info.suspendReason === 'ignored'
              ? 'Suspended automatically because this term is Ignored. Change the word’s status in the reader to review it again.'
              : info.suspendReason === 'known'
                ? 'Suspended automatically because this term is Known and Known cards are retired. Change the word’s status in the reader (or update Known-word SRS settings) to review it again.'
                : 'Suspended while this term is Known and Known cards are retired. Change the word’s status in the reader or update Known-word SRS settings before resuming it.'}
          </Alert>
        )}

        {editing ? (
          <SrsCardEditor
            key={`inline-${cardId}`}
            cardId={cardId}
            variant="inline"
            mode="card"
            term={info.term ?? ''}
            currentExampleId={preview?.primaryExamplePhraseId ?? undefined}
            sourceLanguageCode={language?.code ?? preview?.languageCode ?? undefined}
            targetLanguageCode={targetLanguageCode}
            wordTranslationProvider={wordTranslationProvider}
            dictionaries={language?.dictionaries}
            sentenceContext={preview?.primaryExample?.sentence ?? undefined}
            dirtyRef={dirtyRef}
            focusEditorRef={focusEditorRef}
            onDirtyChange={onDirtyChange}
            onClose={onRequestCancelEdit}
            onSaved={handleEditorSaved}
          />
        ) : (
          <>
            <div className="d-flex flex-wrap gap-2">
              <Button
                ref={editButtonRef}
                type="button"
                size="sm"
                variant="primary"
                onClick={onStartEdit}
              >
                Edit card
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline-secondary"
                onClick={() => setShowCardInfoModal(true)}
              >
                Card info
              </Button>
              {!info.isRemoved && !info.isSuspended && (
                <Button
                  type="button"
                  size="sm"
                  variant="outline-secondary"
                  disabled={actionBusy}
                  onClick={handleSuspend}
                >
                  Suspend
                </Button>
              )}
              {!info.isRemoved && info.isSuspended && !isStatusSuspended && (
                <Button
                  type="button"
                  size="sm"
                  variant="outline-success"
                  disabled={actionBusy}
                  onClick={handleResume}
                >
                  Resume card
                </Button>
              )}
              <Button type="button" size="sm" variant={info.isRemoved ? 'outline-success' : 'outline-danger'}
                disabled={actionBusy || removalBusy || !isCurrent} onClick={() => onChangeRemoved(!info.isRemoved)}>
                {info.isRemoved ? 'Restore card' : 'Remove from flashcards'}
              </Button>
            </div>

            <SrsCardPreview
              preview={preview}
              loading={previewLoading}
              error={previewError}
              onRetry={() => setLocalReloadToken(t => t + 1)}
            />

            <div className="border rounded p-2 small">
              <div className="fw-semibold text-uppercase text-muted mb-2">Schedule</div>
              <dl className="row g-1 mb-0">
                <dt className="col-5 text-muted fw-normal">{info.isRemoved ? 'Saved due date' : 'Next review'}</dt>
                <dd className="col-7 mb-0">{formatDateTime(info.nextReviewAt)}</dd>
                <dt className="col-5 text-muted fw-normal">Interval</dt>
                <dd className="col-7 mb-0">{info.interval ?? 0}d</dd>
                <dt className="col-5 text-muted fw-normal">Repetitions / Lapses</dt>
                <dd className="col-7 mb-0">{info.repetitions ?? 0} / {info.lapses ?? 0}</dd>
                <dt className="col-5 text-muted fw-normal">Created</dt>
                <dd className="col-7 mb-0">{formatDateTime(info.createdAt)}</dd>
                {isBuried && (
                  <>
                    <dt className="col-5 text-muted fw-normal">Buried until</dt>
                    <dd className="col-7 mb-0">{formatDateTime(info.buriedUntil)}</dd>
                  </>
                )}
              </dl>
              {!info.isRemoved && <div className="d-flex flex-wrap gap-2 mt-2">
                <Button size="sm" variant="outline-secondary" disabled={actionBusy} onClick={() => {
                  setActionError(null);
                  setDueDate('');
                  setScheduleAction('set_due_date');
                }}>Set due date</Button>
                <Button size="sm" variant="outline-secondary" disabled={actionBusy} onClick={() => {
                  setActionError(null);
                  setScheduleAction('reset_to_new');
                }}>Reset to new</Button>
              </div>}
            </div>

            <div className="border rounded p-2">
              <Form.Group controlId={`deck-detail-flag-${cardId}`} className="mb-3">
                <Form.Label className="small fw-semibold text-uppercase text-muted mb-1">Flag</Form.Label>
                <Form.Select
                  size="sm"
                  value={info.flag ?? 0}
                  disabled={actionBusy}
                  onChange={event => void handleFlagChange(Number(event.target.value))}
                >
                  {FLAG_OPTIONS.map(option => (
                    <option key={option.value} value={option.value}>{option.label}</option>
                  ))}
                </Form.Select>
              </Form.Group>

              <div>
                <div className="small fw-semibold text-uppercase text-muted mb-2">Tags</div>
                <div className="d-flex flex-wrap gap-1 mb-2">
                  {tags.length === 0 ? (
                    <span className="small text-muted">No tags</span>
                  ) : (
                    tags.map(tag => (
                      <Badge
                        key={tag}
                        bg="secondary"
                        className="d-inline-flex align-items-center gap-1"
                      >
                        <span>{tag}</span>
                        <button
                          type="button"
                          className="btn-close btn-close-white ms-1"
                          style={{ fontSize: '0.55rem' }}
                          aria-label={`Remove tag ${tag}`}
                          disabled={actionBusy}
                          onClick={() => void handleRemoveTag(tag)}
                        />
                      </Badge>
                    ))
                  )}
                </div>
                <Form onSubmit={handleAddTag} className="d-flex gap-2">
                  <Form.Control
                    size="sm"
                    type="text"
                    aria-label="Add tag"
                    placeholder="Add a tag..."
                    maxLength={64}
                    value={tagInput}
                    disabled={actionBusy}
                    onChange={event => setTagInput(event.target.value)}
                  />
                  <Button
                    type="submit"
                    size="sm"
                    variant="outline-secondary"
                    disabled={actionBusy || !tagInput.trim()}
                  >
                    Add tag
                  </Button>
                </Form>
              </div>
            </div>
          </>
        )}
      </Card.Body>

      <SrsCardInfoModal
        cardId={cardId}
        show={showCardInfoModal}
        onHide={() => setShowCardInfoModal(false)}
      />
      <Modal show={scheduleAction !== null} animation={false} aria-labelledby={`schedule-title-${cardId}`} onHide={() => {
        if (!actionBusy) setScheduleAction(null);
      }}>
        <Form onSubmit={handleScheduleRepair}>
          <Modal.Header closeButton={!actionBusy}>
            <Modal.Title id={`schedule-title-${cardId}`}>{scheduleAction === 'set_due_date' ? 'Set due date' : 'Reset to new'}</Modal.Title>
          </Modal.Header>
          <Modal.Body>
            {scheduleAction === 'set_due_date' ? (
              <>
                <p>The card becomes due at the start of the selected study day. Its learning state, review history, and daily counts are preserved.</p>
                <Form.Group controlId={`schedule-date-${cardId}`}>
                  <Form.Label>Due date</Form.Label>
                  <Form.Control type="date" min="1900-01-01" max="9998-12-31" required value={dueDate}
                    onChange={event => setDueDate(event.target.value)} disabled={actionBusy} />
                </Form.Group>
              </>
            ) : (
              <p>This clears the card’s learning state and FSRS memory and makes it eligible as a new card. Review history, daily counts, word status, and suspension are preserved.</p>
            )}
            {actionError && <Alert variant="danger" className="mt-3 mb-0">
              {actionError}{' '}
              <Button size="sm" variant="outline-danger" onClick={() => setLocalReloadToken(token => token + 1)}>Reload card</Button>
            </Alert>}
          </Modal.Body>
          <Modal.Footer>
            <Button variant="secondary" disabled={actionBusy} onClick={() => setScheduleAction(null)}>Cancel</Button>
            <Button type="submit" variant={scheduleAction === 'reset_to_new' ? 'danger' : 'primary'} disabled={actionBusy}>
              {scheduleAction === 'set_due_date' ? 'Save due date' : 'Reset card'}
            </Button>
          </Modal.Footer>
        </Form>
      </Modal>
    </Card>
  );
}
