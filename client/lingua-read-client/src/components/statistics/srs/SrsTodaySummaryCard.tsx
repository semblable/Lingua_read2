import { Badge, Card } from 'react-bootstrap';
import type { SrsDetailedStats } from '../../../utils/api/srs';
import {
  formatDurationMs,
  formatPct,
  formatSecondsPerCard,
  getRetentionStatus,
} from '../../../utils/srsStatistics';

export interface SrsTodaySummaryCardProps {
  today: SrsDetailedStats['today'];
  desiredRetention?: number;
}

const RETENTION_CLASS_BY_STATUS = {
  above: 'srs-retention-above',
  near: 'srs-retention-near',
  below: 'srs-retention-below',
  none: '',
} as const;

const RETENTION_CUE_BY_STATUS = {
  above: { symbol: '✓', label: 'Above target' },
  near: { symbol: '~', label: 'Near target' },
  below: { symbol: '↓', label: 'Below target' },
  none: { symbol: '', label: 'No data' },
} as const;

export function SrsTodaySummaryCard({ today, desiredRetention }: SrsTodaySummaryCardProps) {
  const reviewsCount = today?.reviewsCount ?? 0;
  const uniqueCardsCount = today?.uniqueCardsCount ?? 0;
  const learnReviews = today?.learnReviews ?? 0;
  const relearnReviews = today?.relearnReviews ?? 0;
  const youngReviews = today?.youngReviews ?? 0;
  const matureReviews = today?.matureReviews ?? 0;
  const passedGraduated = today?.passedGraduated ?? 0;
  const failedGraduated = today?.failedGraduated ?? 0;
  const graduatedTotal = passedGraduated + failedGraduated;
  const cardsMaturedToday = today?.cardsMaturedToday ?? 0;
  const timedReviewsCount = today?.timedReviewsCount ?? 0;

  const targetRetentionPct =
    desiredRetention !== undefined && Number.isFinite(desiredRetention)
      ? desiredRetention * 100
      : null;
  const retentionStatus = getRetentionStatus(today?.trueRetentionPct, targetRetentionPct);
  const retentionClass = RETENTION_CLASS_BY_STATUS[retentionStatus];
  const retentionCue = RETENTION_CUE_BY_STATUS[retentionStatus];

  const reviewLabel = reviewsCount === 1 ? 'review' : 'reviews';
  let timingNote: string | null = null;
  if (timedReviewsCount > 0) {
    timingNote =
      timedReviewsCount < reviewsCount
        ? `Studied ${reviewsCount.toLocaleString()} ${reviewLabel} · ${formatDurationMs(
            today?.totalDurationMs
          )} across ${timedReviewsCount.toLocaleString()} timed (${formatSecondsPerCard(
            today?.avgDurationMs
          )})`
        : `Studied ${reviewsCount.toLocaleString()} ${reviewLabel} in ${formatDurationMs(
            today?.totalDurationMs
          )} (${formatSecondsPerCard(today?.avgDurationMs)})`;
  } else if (reviewsCount > 0) {
    timingNote = "No timing data for today's reviews yet";
  }

  return (
    <Card className="stats-card shadow-sm" role="region" aria-label="Today's SRS summary">
      <Card.Body>
        <div className="d-flex justify-content-between align-items-start flex-wrap gap-2 mb-3">
          <Card.Title className="stats-eyebrow mb-0">Today&apos;s Summary</Card.Title>
          {timingNote && <div className="small text-muted">{timingNote}</div>}
        </div>

        <div className="srs-kpi-strip mb-3">
          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Reviews</div>
            <div className="fs-4 fw-bold">{reviewsCount.toLocaleString()}</div>
          </div>

          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Unique Cards</div>
            <div className="fs-4 fw-bold">{uniqueCardsCount.toLocaleString()}</div>
          </div>

          <div className="p-2 rounded border">
            <div className="stats-eyebrow">True Retention</div>
            <div className={`fs-4 fw-bold ${retentionClass}`} title={retentionCue.label}>
              <span>{formatPct(today?.trueRetentionPct)}</span>
              <span className="visually-hidden"> ({retentionCue.label})</span>
              {retentionCue.symbol && (
                <span aria-hidden="true" className="ms-1">
                  {retentionCue.symbol}
                </span>
              )}
            </div>
            <div className="small text-muted">
              {graduatedTotal > 0
                ? `${passedGraduated.toLocaleString()} / ${graduatedTotal.toLocaleString()} passed`
                : 'No graduated reviews'}
            </div>
          </div>

          <div className="p-2 rounded border">
            <div className="stats-eyebrow">Matured Today</div>
            <div className="fs-4 fw-bold">{cardsMaturedToday.toLocaleString()}</div>
          </div>
        </div>

        <div className="d-flex flex-wrap align-items-center gap-2 small">
          <span className="text-muted fw-semibold">Breakdown:</span>
          <Badge bg="secondary" className="fw-normal">
            Learn: {learnReviews.toLocaleString()}
          </Badge>
          <Badge bg="secondary" className="fw-normal">
            Relearn: {relearnReviews.toLocaleString()}
          </Badge>
          <Badge bg="secondary" className="fw-normal">
            Young: {youngReviews.toLocaleString()}
          </Badge>
          <Badge bg="secondary" className="fw-normal">
            Mature: {matureReviews.toLocaleString()}
          </Badge>
        </div>
      </Card.Body>
    </Card>
  );
}

export default SrsTodaySummaryCard;
