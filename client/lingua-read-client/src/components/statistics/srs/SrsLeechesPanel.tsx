import React, { useState } from 'react';
import { Alert, Badge, Button, Card } from 'react-bootstrap';
import {
  burySrsCard,
  suspendSrsCard,
  unsuspendSrsCard,
  type SrsAnalytics,
} from '../../../utils/api/srs';
import { WORD_STATUS_LABELS, WORD_STATUS_VARIANTS, type WordStatus } from '../../../types/wordStatus';

export type LeechCard = NonNullable<SrsAnalytics['leechCards']>[number];

export type SrsLeechesPanelProps = {
  leeches: LeechCard[];
  leechThreshold?: number;
  onInspectCard?: (cardId: number) => void;
  onChanged?: () => void | Promise<void>;
};

/**
 * Displays struggling cards and leeches with quick Bury / Suspend / Unsuspend
 * actions and click-to-inspect card details.
 */
const SrsLeechesPanel: React.FC<SrsLeechesPanelProps> = ({
  leeches,
  leechThreshold,
  onInspectCard,
  onChanged,
}) => {
  const [busyCardId, setBusyCardId] = useState<number | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);

  const handleCardAction = async (
    cardId: number,
    action: 'bury' | 'suspend' | 'unsuspend',
  ) => {
    setBusyCardId(cardId);
    setActionError(null);
    try {
      if (action === 'bury') {
        await burySrsCard(cardId);
      } else if (action === 'suspend') {
        await suspendSrsCard(cardId);
      } else {
        await unsuspendSrsCard(cardId);
      }
      await onChanged?.();
    } catch (err: unknown) {
      setActionError(err instanceof Error ? err.message : 'Failed to update card.');
    } finally {
      setBusyCardId(null);
    }
  };

  return (
    <Card className="stats-card shadow-sm">
      <Card.Body>
        <div className="d-flex justify-content-between align-items-baseline flex-wrap gap-2 mb-2">
          <Card.Title className="stats-eyebrow mb-0">
            Struggling Cards &amp; Leeches
          </Card.Title>
          {(leechThreshold ?? 0) > 0 && (
            <small className="text-muted">Leech threshold: {leechThreshold} lapses</small>
          )}
        </div>

        {actionError && (
          <Alert variant="danger" className="py-2 small mb-2" dismissible onClose={() => setActionError(null)}>
            {actionError}
          </Alert>
        )}

        {leeches.length === 0 ? (
          <p className="text-muted small mb-0">
            No struggling cards or leeches detected for this filter.
          </p>
        ) : (
          <div className="srs-leech-list">
            {leeches.map((card, idx) => {
              const cardId = card.srsCardReviewId ?? null;
              const isBusy = cardId !== null && busyCardId === cardId;
              const status = card.wordStatus as WordStatus | undefined;
              const statusLabel = status != null ? WORD_STATUS_LABELS[status] : undefined;
              const statusVariant = status != null ? WORD_STATUS_VARIANTS[status] : 'secondary';

              return (
                <div
                  key={cardId ?? `${card.wordId ?? 'leech'}-${idx}`}
                  className="border rounded px-2 py-2 d-flex flex-wrap align-items-center justify-content-between gap-2"
                >
                  <button
                    type="button"
                    className="btn btn-link text-start text-decoration-none p-0 flex-grow-1"
                    disabled={cardId == null || !onInspectCard}
                    onClick={() => {
                      if (cardId != null) {
                        onInspectCard?.(cardId);
                      }
                    }}
                  >
                    <span className="d-flex flex-wrap align-items-center gap-2">
                      <span className="fw-semibold">{card.term || '—'}</span>
                      {card.translation && (
                        <span className="text-muted small">{card.translation}</span>
                      )}
                      {statusLabel && (
                        <Badge
                          bg={statusVariant}
                          text={statusVariant === 'warning' || statusVariant === 'info' ? 'dark' : undefined}
                        >
                          {statusLabel}
                        </Badge>
                      )}
                      <Badge bg="warning" text="dark">
                        {card.lapseCount ?? 0} lapses
                      </Badge>
                      {card.difficulty != null && (
                        <small className="text-muted">
                          Diff {card.difficulty.toFixed(1)}/10
                        </small>
                      )}
                      {card.isSuspended && (
                        <Badge bg="secondary">Suspended</Badge>
                      )}
                    </span>
                  </button>

                  {cardId != null && (
                    <div className="d-flex align-items-center gap-1 flex-shrink-0">
                      {card.isSuspended ? (
                        <Button
                          variant="outline-success"
                          size="sm"
                          disabled={isBusy}
                          onClick={(e) => {
                            e.stopPropagation();
                            void handleCardAction(cardId, 'unsuspend');
                          }}
                        >
                          Unsuspend
                        </Button>
                      ) : (
                        <>
                          <Button
                            variant="outline-secondary"
                            size="sm"
                            disabled={isBusy}
                            onClick={(e) => {
                              e.stopPropagation();
                              void handleCardAction(cardId, 'bury');
                            }}
                          >
                            Bury
                          </Button>
                          <Button
                            variant="outline-warning"
                            size="sm"
                            disabled={isBusy}
                            onClick={(e) => {
                              e.stopPropagation();
                              void handleCardAction(cardId, 'suspend');
                            }}
                          >
                            Suspend
                          </Button>
                        </>
                      )}
                    </div>
                  )}
                </div>
              );
            })}
          </div>
        )}
      </Card.Body>
    </Card>
  );
};

export default SrsLeechesPanel;
