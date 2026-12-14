import React, { useEffect, useId, useState } from 'react';
import { Alert, Badge, Col, Row, Spinner, Table } from 'react-bootstrap';
import { Modal } from '../SessionPortals';
import { ApiError } from '../../utils/api/client';
import { getSrsCardInfo, getSrsCardInfoByWord, type SrsCardInfo } from '../../utils/api/srs';
import { WORD_STATUS_LABELS, WORD_STATUS_VARIANTS, type WordStatus } from '../../types/wordStatus';
import { formatDurationMs, formatSecondsPerCard } from '../../utils/srsStatistics';

export type SrsCardInfoModalProps = {
  cardId?: number | null;
  wordId?: number | null;
  hideAnswer?: boolean;
  show: boolean;
  onHide: () => void;
};

type FetchState = {
  key: string;
  info: SrsCardInfo | null;
  error: string | null;
  notFound: boolean;
  fetchedAtMs: number;
} | null;

const STATE_LABELS: Record<string, { label: string; bg: string; text?: 'dark' }> = {
  new: { label: 'New', bg: 'info', text: 'dark' },
  learning: { label: 'Learning', bg: 'warning', text: 'dark' },
  review: { label: 'Review', bg: 'success' },
  relearning: { label: 'Relearning', bg: 'danger' },
};

const KIND_LABELS: Record<number, string> = {
  0: 'Learn',
  1: 'Review',
  2: 'Relearn',
  3: 'Reading credit',
};

const GRADE_LABELS: Record<number, { label: string; bg: string; text?: 'dark' }> = {
  0: { label: 'Again', bg: 'danger' },
  1: { label: 'Hard', bg: 'warning', text: 'dark' },
  2: { label: 'Good', bg: 'success' },
  3: { label: 'Easy', bg: 'info', text: 'dark' },
};

const FLAG_LABELS = ['None', 'Red', 'Orange', 'Yellow', 'Green'];
const FLAG_COLORS = ['', '🟥', '🟧', '🟨', '🟩'];

const formatDateTime = (value?: string | null): string => {
  if (!value) return '—';
  const parsed = new Date(value);
  if (Number.isNaN(parsed.getTime())) return '—';
  return parsed.toLocaleString();
};

const formatIntervalDays = (days?: number | null): string => {
  if (days === null || days === undefined) return '—';
  return `${days}d`;
};

const isNotFoundError = (err: unknown): boolean => {
  if (err instanceof ApiError) return err.status === 404;
  if (typeof err === 'object' && err !== null && 'status' in err) {
    if ((err as { status?: unknown }).status === 404) return true;
  }
  if (err instanceof Error && /\b404\b|not found/i.test(err.message)) return true;
  return false;
};

/**
 * Modal displaying scheduling, FSRS memory state, timing, and review log history
 * for an SRS card (looked up by cardId or wordId), with spoiler protection when
 * opened on an unrevealed review card.
 */
const SrsCardInfoModal: React.FC<SrsCardInfoModalProps> = ({
  cardId,
  wordId,
  hideAnswer = false,
  show,
  onHide,
}) => {
  const modalTitleId = useId();
  const [prevShow, setPrevShow] = useState(show);
  const [openSeq, setOpenSeq] = useState(0);
  const [fetchState, setFetchState] = useState<FetchState>(null);

  if (prevShow !== show) {
    setPrevShow(show);
    if (show) {
      setOpenSeq((seq) => seq + 1);
    }
  }

  const targetKey = !show
    ? null
    : cardId != null
      ? `card:${cardId}:${openSeq}`
      : wordId != null
        ? `word:${wordId}:${openSeq}`
        : null;

  useEffect(() => {
    if (!targetKey) return;
    let cancelled = false;

    const loadCardInfo = async () => {
      try {
        const data = cardId != null
          ? await getSrsCardInfo(cardId)
          : await getSrsCardInfoByWord(wordId!);
        if (!cancelled) {
          setFetchState({
            key: targetKey,
            info: data,
            error: null,
            notFound: false,
            fetchedAtMs: Date.now(),
          });
        }
      } catch (err: unknown) {
        if (cancelled) return;
        const notFound = isNotFoundError(err);
        setFetchState({
          key: targetKey,
          info: null,
          error: notFound ? null : (err instanceof Error ? err.message : 'Failed to load card info.'),
          notFound,
          fetchedAtMs: Date.now(),
        });
      }
    };

    void loadCardInfo();
    return () => {
      cancelled = true;
    };
  }, [targetKey, cardId, wordId]);

  const isCurrent = targetKey !== null && fetchState?.key === targetKey;
  const loading = targetKey !== null && !isCurrent;
  const info = isCurrent ? fetchState.info : null;
  const notFound = isCurrent ? fetchState.notFound : false;
  const error = isCurrent ? fetchState.error : null;
  const fetchedAtMs = isCurrent ? fetchState.fetchedAtMs : 0;
  const isActivelyBuried = Boolean(info?.buriedUntil && Date.parse(info.buriedUntil) > fetchedAtMs);

  const modalTitle = hideAnswer
    ? 'Card Info (answer hidden until reveal)'
    : 'Card Info';

  const history = info?.history ?? [];
  const totalLogCount = info?.totalLogCount ?? history.length;
  const stateMeta = info?.state ? STATE_LABELS[info.state.toLowerCase()] : undefined;
  const wordStatus = info?.wordStatus as WordStatus | undefined;
  const statusLabel = wordStatus != null ? (WORD_STATUS_LABELS[wordStatus] ?? String(wordStatus)) : '—';
  const statusVariant = wordStatus != null ? (WORD_STATUS_VARIANTS[wordStatus] ?? 'secondary') : 'secondary';
  const flagIdx = info?.flag ?? 0;

  return (
    <Modal
      show={show}
      onHide={onHide}
      onExited={() => setFetchState(null)}
      aria-labelledby={modalTitleId}
      size="lg"
      scrollable
      centered
    >
      <Modal.Header closeButton>
        <Modal.Title id={modalTitleId}>{modalTitle}</Modal.Title>
      </Modal.Header>
      <Modal.Body>
        {loading && (
          <div className="text-center py-4">
            <Spinner animation="border" role="status">
              <span className="visually-hidden">Loading card info...</span>
            </Spinner>
          </div>
        )}

        {!loading && notFound && (
          <Alert variant="info" className="mb-0">
            No SRS card for this word yet.
          </Alert>
        )}

        {!loading && error && (
          <Alert variant="danger" className="mb-0">
            {error}
          </Alert>
        )}

        {!loading && !notFound && !error && info && (
          <>
            {/* Header summary (strictly spoiler-safe when hideAnswer is true) */}
            <div className="border-bottom pb-3 mb-3">
              <div className="d-flex flex-wrap justify-content-between align-items-start gap-2">
                <div>
                  {hideAnswer ? (
                    <>
                      <div className="fs-5 fw-semibold text-muted">[Hidden until reveal]</div>
                      <div className="small text-muted">
                        Term and translation are hidden until you reveal the card.
                      </div>
                    </>
                  ) : (
                    <>
                      <h5 className="mb-1">{info.term || '—'}</h5>
                      <div className="text-muted">
                        {info.translation || <em>No translation</em>}
                      </div>
                    </>
                  )}
                </div>
                <div className="d-flex flex-wrap align-items-center gap-2">
                  {info.languageName && (
                    <Badge bg="secondary">{info.languageName}</Badge>
                  )}
                  <Badge
                    bg={statusVariant}
                    text={statusVariant === 'warning' || statusVariant === 'info' ? 'dark' : undefined}
                  >
                    {statusLabel}
                  </Badge>
                  {stateMeta ? (
                    <Badge bg={stateMeta.bg} text={stateMeta.text}>
                      {stateMeta.label}
                    </Badge>
                  ) : (
                    info.state && <Badge bg="secondary">{info.state}</Badge>
                  )}
                </div>
              </div>
            </div>

            {/* Scheduling & FSRS metadata grid */}
            <h6 className="text-uppercase text-muted small fw-bold mb-2">
              Scheduling &amp; FSRS State
            </h6>
            <Row className="g-2 small mb-3">
              <Col xs={6} md={3}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">State</div>
                  <div className="fw-semibold">{stateMeta?.label ?? info.state ?? '—'}</div>
                </div>
              </Col>
              <Col xs={6} md={3}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Interval</div>
                  <div className="fw-semibold">{formatIntervalDays(info.interval)}</div>
                </div>
              </Col>
              <Col xs={6} md={3}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Repetitions</div>
                  <div className="fw-semibold">{info.repetitions ?? 0}</div>
                </div>
              </Col>
              <Col xs={6} md={3}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Lapses</div>
                  <div className="fw-semibold">{info.lapses ?? 0}</div>
                </div>
              </Col>
              <Col xs={6} md={4}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Stability</div>
                  <div className="fw-semibold">
                    {info.stability != null ? `${info.stability.toFixed(1)} days` : '—'}
                  </div>
                </div>
              </Col>
              <Col xs={6} md={4}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Difficulty</div>
                  <div className="fw-semibold">
                    {info.difficulty != null ? `${info.difficulty.toFixed(1)} / 10` : '—'}
                  </div>
                </div>
              </Col>
              <Col xs={12} md={4}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Retrievability</div>
                  <div className="fw-semibold">
                    {info.retrievability != null ? `${Math.round(info.retrievability * 100)}%` : '—'}
                  </div>
                </div>
              </Col>
            </Row>

            {/* Dates & card flags */}
            <Row className="g-2 small mb-3">
              <Col xs={12} sm={6}>
                <div className="border rounded p-2 h-100">
                  <div><span className="text-muted">Created:</span> {formatDateTime(info.createdAt)}</div>
                  <div><span className="text-muted">First reviewed:</span> {formatDateTime(info.firstReviewedAt)}</div>
                  <div><span className="text-muted">Last reviewed:</span> {formatDateTime(info.lastReviewedAt)}</div>
                  <div><span className="text-muted">{info.isRemoved ? 'Saved due date' : 'Next review'}:</span> {formatDateTime(info.nextReviewAt)}</div>
                </div>
              </Col>
              <Col xs={12} sm={6}>
                <div className="border rounded p-2 h-100">
                  {info.isRemoved && <div>Removed from flashcards</div>}
                  <div>
                    <span className="text-muted">Suspended:</span>{' '}
                    {info.isSuspended
                      ? `Yes${info.suspendReason ? ` (${info.suspendReason})` : ''}`
                      : 'No'}
                  </div>
                  <div>
                    <span className="text-muted">Buried until:</span>{' '}
                    {isActivelyBuried ? formatDateTime(info.buriedUntil) : 'No'}
                  </div>
                  <div>
                    <span className="text-muted">Flag / Tags:</span>{' '}
                    {flagIdx > 0 ? `${FLAG_COLORS[flagIdx] ?? ''} ${FLAG_LABELS[flagIdx] ?? flagIdx}` : 'No flag'}
                    {info.tags?.trim() ? ` · ${info.tags}` : ' · No tags'}
                  </div>
                  <div>
                    <span className="text-muted">Saved phrases:</span> {info.phraseCount ?? 0}
                  </div>
                </div>
              </Col>
            </Row>

            {/* Timing summary */}
            <h6 className="text-uppercase text-muted small fw-bold mb-2">
              Review Timing
            </h6>
            <Row className="g-2 small mb-3">
              <Col xs={4}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Total time</div>
                  <div className="fw-semibold">
                    {(info.timedReviewCount ?? 0) > 0
                      ? formatDurationMs(info.totalReviewDurationMs ?? 0)
                      : '—'}
                  </div>
                </div>
              </Col>
              <Col xs={4}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Timed reviews</div>
                  <div className="fw-semibold">{info.timedReviewCount ?? 0}</div>
                </div>
              </Col>
              <Col xs={4}>
                <div className="border rounded p-2 h-100">
                  <div className="text-muted">Avg pace</div>
                  <div className="fw-semibold">
                    {formatSecondsPerCard(info.avgReviewDurationMs)}
                  </div>
                </div>
              </Col>
            </Row>

            {/* Review history */}
            <div className="d-flex justify-content-between align-items-center mb-2">
              <h6 className="text-uppercase text-muted small fw-bold mb-0">
                Review History
              </h6>
              {totalLogCount > history.length && (
                <small className="text-muted">
                  Showing latest {history.length} of {totalLogCount} entries
                </small>
              )}
            </div>
            {history.length === 0 ? (
              <p className="text-muted small mb-0">No reviews recorded yet.</p>
            ) : (
              <div className="table-responsive" tabIndex={0} role="region" aria-label="Card review history">
                <Table size="sm" striped hover className="mb-0 small srs-card-info-table">
                  <thead>
                    <tr>
                      <th scope="col">Date</th>
                      <th scope="col">Type</th>
                      <th scope="col">Grade</th>
                      <th scope="col">Interval</th>
                      <th scope="col">Stability</th>
                      <th scope="col">Status</th>
                      <th scope="col">Duration</th>
                    </tr>
                  </thead>
                  <tbody>
                    {history.map((entry, idx) => {
                      const isCredit = entry.kind === 3;
                      const kindLabel = entry.kind != null ? (KIND_LABELS[entry.kind] ?? String(entry.kind)) : '—';
                      const gradeMeta = entry.grade != null ? GRADE_LABELS[entry.grade] : undefined;
                      const hasStatusChange = entry.wordStatusBefore != null || entry.wordStatusAfter != null;
                      const beforeLabel = entry.wordStatusBefore != null
                        ? (WORD_STATUS_LABELS[entry.wordStatusBefore as WordStatus] ?? String(entry.wordStatusBefore))
                        : '—';
                      const afterLabel = entry.wordStatusAfter != null
                        ? (WORD_STATUS_LABELS[entry.wordStatusAfter as WordStatus] ?? String(entry.wordStatusAfter))
                        : '—';
                      return (
                        <tr key={entry.srsReviewLogId ?? `${entry.reviewedAt ?? 'row'}-${idx}`}>
                          <td className="text-nowrap">{formatDateTime(entry.reviewedAt)}</td>
                          <td>{kindLabel}</td>
                          <td>
                            {isCredit ? (
                              <Badge bg="secondary">Credit</Badge>
                            ) : gradeMeta ? (
                              <Badge bg={gradeMeta.bg} text={gradeMeta.text}>{gradeMeta.label}</Badge>
                            ) : (
                              entry.grade ?? '—'
                            )}
                          </td>
                          <td className="text-nowrap">
                            {formatIntervalDays(entry.oldInterval)} → {formatIntervalDays(entry.newInterval)}
                          </td>
                          <td>
                            {entry.oldStability != null ? `${entry.oldStability.toFixed(1)}d` : '—'}
                          </td>
                          <td className="text-nowrap">
                            {hasStatusChange ? `${beforeLabel} → ${afterLabel}` : '—'}
                          </td>
                          <td className="text-nowrap">
                            {entry.durationMs != null ? `${(entry.durationMs / 1000).toFixed(1)}s` : '—'}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </Table>
              </div>
            )}
          </>
        )}
      </Modal.Body>
    </Modal>
  );
};

export default SrsCardInfoModal;
