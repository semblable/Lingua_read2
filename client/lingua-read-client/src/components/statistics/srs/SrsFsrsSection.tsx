import React, { useMemo } from 'react';
import { Badge, Card, Col, Row } from 'react-bootstrap';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { NameType, ValueType } from 'recharts/types/component/DefaultTooltipContent';
import type { SrsDetailedStats } from '../../../utils/api/srs';
import { formatPct, formatSrsTooltipValue } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsFsrsSectionProps {
  fsrs: SrsDetailedStats['fsrs'];
}

type FsrsHistogramRow = {
  label: string;
  count: number;
  isMature: boolean;
};

const formatCardCount = (value?: number | null): string => {
  if (value === null || value === undefined || !Number.isFinite(value)) return '0';
  return Number(value.toFixed(1)).toLocaleString();
};

const formatNumber = (value?: number | null, digits: number = 1): string => {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—';
  return value.toFixed(digits);
};

const formatCardsTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => formatSrsTooltipValue(value, name, 'cards');

/**
 * Displays FSRS-6 memory estimates (memorized cards, average retrievability,
 * steady-state review burden) and difficulty, stability, and retrievability histograms.
 */
export const SrsFsrsSection = ({ fsrs }: SrsFsrsSectionProps) => {
  const reducedMotion = useReducedMotion();

  const knowledge = fsrs?.estimatedKnowledge;
  const difficulty = fsrs?.difficulty;
  const stability = fsrs?.stability;
  const retrievability = fsrs?.retrievability;

  const difficultyRows = useMemo<FsrsHistogramRow[]>(
    () =>
      (difficulty?.buckets ?? []).map((b) => ({
        label: b.label ?? '',
        count: b.count ?? 0,
        isMature: Boolean(b.isMature),
      })),
    [difficulty?.buckets]
  );

  const stabilityRows = useMemo<FsrsHistogramRow[]>(
    () =>
      (stability?.buckets ?? []).map((b) => ({
        label: b.label ?? '',
        count: b.count ?? 0,
        isMature: Boolean(b.isMature),
      })),
    [stability?.buckets]
  );

  const retrievabilityRows = useMemo<FsrsHistogramRow[]>(
    () =>
      (retrievability?.buckets ?? []).map((b) => ({
        label: b.label ?? '',
        count: b.count ?? 0,
        isMature: Boolean(b.isMature),
      })),
    [retrievability?.buckets]
  );

  const difficultyTableRows = useMemo(
    () => difficultyRows.map((row) => ({ label: row.label, count: row.count })),
    [difficultyRows]
  );

  const stabilityTableRows = useMemo(
    () => stabilityRows.map((row) => ({ label: row.label, count: row.count })),
    [stabilityRows]
  );

  const retrievabilityTableRows = useMemo(
    () => retrievabilityRows.map((row) => ({ label: row.label, count: row.count })),
    [retrievabilityRows]
  );

  const unmeasuredCount = Math.max(
    difficulty?.unmeasuredCardCount ?? 0,
    stability?.unmeasuredCardCount ?? 0
  );
  const estimatedCount = knowledge?.estimatedCardCount ?? 0;
  const footnoteParts: string[] = [];
  if (estimatedCount > 0) {
    footnoteParts.push(
      `${estimatedCount.toLocaleString()} unbackfilled SM-2 ${
        estimatedCount === 1 ? 'card uses' : 'cards use'
      } interval-based estimates for memorized knowledge and retrievability`
    );
  }
  if (unmeasuredCount > 0) {
    footnoteParts.push(
      `${unmeasuredCount.toLocaleString()} ${
        unmeasuredCount === 1 ? 'card without' : 'cards without'
      } stored FSRS parameters ${
        unmeasuredCount === 1 ? 'is' : 'are'
      } excluded from the difficulty and stability histograms`
    );
  }

  const desiredRetentionPct = Math.round((knowledge?.desiredRetention ?? 0.9) * 100);
  const usingCustomWeights = Boolean(knowledge?.usingCustomWeights);

  const difficultyHasData = difficultyRows.some((r) => r.count > 0);
  const stabilityHasData = stabilityRows.some((r) => r.count > 0);
  const retrievabilityHasData = retrievabilityRows.some((r) => r.count > 0);

  return (
    <div className="d-flex flex-column gap-4">
      <Card className="stats-card shadow-sm">
        <Card.Body>
          <div className="d-flex justify-content-between align-items-center flex-wrap gap-2 mb-3">
            <Card.Title className="stats-eyebrow mb-0">FSRS-6 Knowledge &amp; Burden</Card.Title>
            <Badge bg={usingCustomWeights ? 'primary' : 'secondary'}>
              {usingCustomWeights ? 'Custom weights' : 'FSRS-6 defaults'}
            </Badge>
          </div>

          <div className="srs-fsrs-strip">
            <div className="border rounded p-3">
              <div className="stats-eyebrow mb-1">Estimated Memorized Cards</div>
              <div className="fs-4 fw-bold">
                {formatCardCount(knowledge?.totalMemorizedCards)}
              </div>
              <div className="small text-muted mt-1">
                Learning: {formatCardCount(knowledge?.learningMemorizedCards)} · Young:{' '}
                {formatCardCount(knowledge?.youngMemorizedCards)} · Mature:{' '}
                {formatCardCount(knowledge?.matureMemorizedCards)}
              </div>
            </div>

            <div className="border rounded p-3">
              <div className="stats-eyebrow mb-1">Average Retrievability</div>
              <div className="fs-4 fw-bold">
                {formatPct(knowledge?.averageRetrievabilityPct)}
              </div>
              <div className="small text-muted mt-1">
                Across {(knowledge?.reviewedCardCount ?? 0).toLocaleString()} reviewed cards
              </div>
            </div>

            <div className="border rounded p-3">
              <div className="stats-eyebrow mb-1">Steady-State Review Burden</div>
              <div className="fs-4 fw-bold">
                ~{formatCardCount(knowledge?.reviewBurdenPerDay)} reviews/day
              </div>
              <div className="small text-muted mt-1">
                Estimated daily maintenance workload
              </div>
            </div>

            <div className="border rounded p-3">
              <div className="stats-eyebrow mb-1">Target Retention</div>
              <div className="fs-4 fw-bold">{desiredRetentionPct}%</div>
              <div className="small text-muted mt-1">
                {usingCustomWeights ? 'Using custom deck weights' : 'Using FSRS-6 default weights'}
              </div>
            </div>
          </div>

          {footnoteParts.length > 0 && (
            <p className="small text-muted mb-0 mt-3">
              Note: {footnoteParts.join(', and ')}.
            </p>
          )}
        </Card.Body>
      </Card>

      <Row className="g-4">
        <Col lg={4}>
          <ChartCard
            title="Card Difficulty (1–10)"
            summary={`How hard each card is to remember (1 = easiest, 10 = hardest). Avg: ${formatNumber(
              difficulty?.average
            )} · Median: ${formatNumber(difficulty?.median)}`}
            data={
              <ChartDataTable
                caption="Card difficulty distribution"
                columns={[
                  { key: 'label', label: 'Difficulty' },
                  { key: 'count', label: 'Cards' },
                ]}
                rows={difficultyTableRows}
              />
            }
          >
            {difficultyHasData ? (
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={difficultyRows}>
                  <CartesianGrid strokeDasharray="3 3" vertical={false} />
                  <XAxis dataKey="label" tick={{ fontSize: 10 }} />
                  <YAxis allowDecimals={false} tick={{ fontSize: 10 }} />
                  <Tooltip formatter={formatCardsTooltip} />
                  <Bar
                    dataKey="count"
                    name="Cards"
                    fill="var(--chart-srs-learning)"
                    stroke="var(--font-color)"
                    strokeWidth={1}
                    radius={[4, 4, 0, 0]}
                    isAnimationActive={!reducedMotion}
                  />
                </BarChart>
              </ResponsiveContainer>
            ) : (
              <EmptyChart>No cards with measured FSRS difficulty yet.</EmptyChart>
            )}
          </ChartCard>
        </Col>

        <Col lg={4}>
          <ChartCard
            title="Card Stability (Memory Strength)"
            summary={`Days until recall probability drops from 100% to 90%. Avg: ${formatNumber(
              stability?.averageDays
            )}d · Median: ${formatNumber(stability?.medianDays)}d`}
            data={
              <ChartDataTable
                caption="Card stability distribution"
                columns={[
                  { key: 'label', label: 'Stability bucket' },
                  { key: 'count', label: 'Cards' },
                ]}
                rows={stabilityTableRows}
              />
            }
          >
            {stabilityHasData ? (
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={stabilityRows}>
                  <CartesianGrid strokeDasharray="3 3" vertical={false} />
                  <XAxis dataKey="label" tick={{ fontSize: 10 }} interval={0} angle={-25} textAnchor="end" height={45} />
                  <YAxis allowDecimals={false} tick={{ fontSize: 10 }} />
                  <Tooltip formatter={formatCardsTooltip} />
                  <Bar
                    dataKey="count"
                    name="Cards"
                    stroke="var(--font-color)"
                    strokeWidth={1}
                    radius={[4, 4, 0, 0]}
                    isAnimationActive={!reducedMotion}
                  >
                    {stabilityRows.map((entry) => (
                      <Cell
                        key={entry.label}
                        fill={entry.isMature ? 'var(--chart-srs-mature)' : 'var(--chart-srs-young)'}
                      />
                    ))}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            ) : (
              <EmptyChart>No cards with measured FSRS stability yet.</EmptyChart>
            )}
          </ChartCard>
        </Col>

        <Col lg={4}>
          <ChartCard
            title="Card Retrievability (Current Recall Chance)"
            summary={`Estimated probability you can recall each card right now. Average: ${formatPct(
              retrievability?.averagePct
            )}`}
            data={
              <ChartDataTable
                caption="Card retrievability distribution"
                columns={[
                  { key: 'label', label: 'Recall chance' },
                  { key: 'count', label: 'Cards' },
                ]}
                rows={retrievabilityTableRows}
              />
            }
          >
            {retrievabilityHasData ? (
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={retrievabilityRows}>
                  <CartesianGrid strokeDasharray="3 3" vertical={false} />
                  <XAxis dataKey="label" tick={{ fontSize: 10 }} />
                  <YAxis allowDecimals={false} tick={{ fontSize: 10 }} />
                  <Tooltip formatter={formatCardsTooltip} />
                  <Bar
                    dataKey="count"
                    name="Cards"
                    fill="var(--chart-srs-good)"
                    stroke="var(--font-color)"
                    strokeWidth={1}
                    radius={[4, 4, 0, 0]}
                    isAnimationActive={!reducedMotion}
                  />
                </BarChart>
              </ResponsiveContainer>
            ) : (
              <EmptyChart>No reviewed cards with retrievability estimates yet.</EmptyChart>
            )}
          </ChartCard>
        </Col>
      </Row>
    </div>
  );
};

export default SrsFsrsSection;
