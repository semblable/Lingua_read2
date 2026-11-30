import React, { useMemo } from 'react';
import { Card, Col, Row, Table } from 'react-bootstrap';
import {
  CartesianGrid,
  Legend,
  Line,
  LineChart,
  ReferenceLine,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import type { NameType, ValueType } from 'recharts/types/component/DefaultTooltipContent';
import type { SrsDetailedStats } from '../../../utils/api/srs';
import {
  createSrsTooltipFormatter,
  formatPct,
  getRetentionStatus,
  type RetentionStatus,
} from '../../../utils/srsStatistics';
import { WORD_STATUS_LABELS, type WordStatus } from '../../../types/wordStatus';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsTrueRetentionSectionProps {
  trueRetention: SrsDetailedStats['trueRetention'];
  bucketType?: string | null;
}

type RetentionTrendRow = {
  label: string;
  date: string;
  retentionRatePct: number | null;
  rolling7dRatePct: number | null;
  totalReviews: number;
  passedReviews: number;
};

type RetentionCellProps = {
  passed: number;
  total: number;
  ratePct: number | null | undefined;
  targetPct: number;
};

const RETENTION_STATUS_CUE: Record<RetentionStatus, string> = {
  above: 'Above target',
  near: 'Near target',
  below: 'Below target',
  none: 'No data',
};

const RETENTION_STATUS_SYMBOL: Record<RetentionStatus, string> = {
  above: '✓',
  near: '~',
  below: '↓',
  none: '',
};

const CANONICAL_PERIODS: ReadonlyArray<{ key: string; label: string }> = [
  { key: 'today', label: 'Today' },
  { key: '7d', label: '7d' },
  { key: '30d', label: '30d' },
  { key: '90d', label: '90d' },
  { key: '365d', label: '365d' },
  { key: 'all', label: 'All Time' },
];

const formatRetentionTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => createSrsTooltipFormatter((v) => formatPct(v))(value, name);

const RetentionMatrixCell = ({ passed, total, ratePct, targetPct }: RetentionCellProps) => {
  const status = getRetentionStatus(ratePct, targetPct);
  const cue = RETENTION_STATUS_CUE[status];
  const symbol = RETENTION_STATUS_SYMBOL[status];
  const statusClass = status === 'none' ? '' : `srs-retention-${status}`;

  return (
    <td className={statusClass} title={cue}>
      <div>
        <span>{formatPct(ratePct)}</span>
        <span className="visually-hidden"> ({cue})</span>
        {symbol && (
          <span aria-hidden="true" className="ms-1">
            {symbol}
          </span>
        )}
      </div>
      <div className="small text-muted fw-normal">
        ({passed.toLocaleString()}/{total.toLocaleString()})
      </div>
    </td>
  );
};

/**
 * Displays True Retention matrix across standard windows, bucketed retention trend,
 * and retention breakdown by reader word status.
 */
export const SrsTrueRetentionSection = ({
  trueRetention,
  bucketType,
}: SrsTrueRetentionSectionProps) => {
  const reducedMotion = useReducedMotion();
  const targetRetentionPct = trueRetention?.targetRetentionPct ?? 90;
  const periodAdj =
    bucketType === 'week'
      ? 'Weekly'
      : bucketType === 'month'
        ? 'Monthly'
        : 'Daily';

  const periodRows = useMemo(() => {
    const incoming = trueRetention?.periods ?? [];
    if (incoming.length === 0) {
      return CANONICAL_PERIODS.map((p) => ({
        periodKey: p.key,
        label: p.label,
        youngPassed: 0,
        youngTotal: 0,
        youngRatePct: null as number | null,
        maturePassed: 0,
        matureTotal: 0,
        matureRatePct: null as number | null,
        totalPassed: 0,
        totalTotal: 0,
        totalRatePct: null as number | null,
      }));
    }
    return incoming.map((row, idx) => ({
      periodKey: row.periodKey ?? CANONICAL_PERIODS[idx]?.key ?? String(idx),
      label: row.label ?? row.periodKey ?? CANONICAL_PERIODS[idx]?.label ?? '—',
      youngPassed: row.youngPassed ?? 0,
      youngTotal: row.youngTotal ?? 0,
      youngRatePct: row.youngRatePct ?? null,
      maturePassed: row.maturePassed ?? 0,
      matureTotal: row.matureTotal ?? 0,
      matureRatePct: row.matureRatePct ?? null,
      totalPassed: row.totalPassed ?? 0,
      totalTotal: row.totalTotal ?? 0,
      totalRatePct: row.totalRatePct ?? null,
    }));
  }, [trueRetention?.periods]);

  const trendRows = useMemo<RetentionTrendRow[]>(
    () =>
      (trueRetention?.trend ?? []).map((point) => ({
        label: point.label || point.date || '',
        date: point.date ?? '',
        retentionRatePct: point.retentionRatePct ?? null,
        rolling7dRatePct: point.rolling7dRatePct ?? null,
        totalReviews: point.totalReviews ?? 0,
        passedReviews: point.passedReviews ?? 0,
      })),
    [trueRetention?.trend]
  );

  const hasRolling7d = useMemo(
    () => trendRows.some((row) => row.rolling7dRatePct !== null && Number.isFinite(row.rolling7dRatePct)),
    [trendRows]
  );

  const hasTrendData = useMemo(
    () =>
      trendRows.some(
        (row) =>
          (row.retentionRatePct !== null && Number.isFinite(row.retentionRatePct)) ||
          (row.rolling7dRatePct !== null && Number.isFinite(row.rolling7dRatePct))
      ),
    [trendRows]
  );

  const wordStatusRows = useMemo(
    () =>
      (trueRetention?.byWordStatus ?? []).map((item) => {
        const statusNum = item.status ?? 0;
        const statusLabel = WORD_STATUS_LABELS[statusNum as WordStatus] ?? `Status ${statusNum}`;
        const totalReviews = item.totalReviews ?? 0;
        const goodReviews = item.goodReviews ?? 0;
        const retentionRate = item.retentionRate ?? null;
        return {
          status: statusNum,
          statusLabel,
          totalReviews,
          goodReviews,
          retentionRate,
        };
      }),
    [trueRetention?.byWordStatus]
  );

  const trendTableRows = useMemo(
    () =>
      trendRows.map((row) => ({
        label: row.label,
        retentionRatePct: row.retentionRatePct !== null ? formatPct(row.retentionRatePct) : null,
        ...(hasRolling7d
          ? { rolling7dRatePct: row.rolling7dRatePct !== null ? formatPct(row.rolling7dRatePct) : null }
          : {}),
        passedReviews: row.passedReviews,
        totalReviews: row.totalReviews,
      })),
    [trendRows, hasRolling7d]
  );

  const wordStatusTableRows = useMemo(
    () =>
      wordStatusRows.map((row) => ({
        statusLabel: row.statusLabel,
        retentionRate: row.retentionRate !== null ? formatPct(row.retentionRate) : null,
        goodReviews: row.goodReviews,
        totalReviews: row.totalReviews,
      })),
    [wordStatusRows]
  );

  return (
    <Row className="g-4">
      <Col lg={5}>
        <Card className="stats-card h-100 shadow-sm">
          <Card.Body>
            <Card.Title className="stats-eyebrow mb-2">True Retention Matrix</Card.Title>
            <div className="small text-muted mb-3">
              First graded review per graduated card each study day, compared with your {formatPct(targetRetentionPct, 0)} target.
            </div>
            <div className="srs-retention-matrix" tabIndex={0} role="region" aria-label="True retention matrix">
              <Table size="sm" bordered className="align-middle mb-0">
                <thead>
                  <tr>
                    <th scope="col">Period</th>
                    <th scope="col">Young</th>
                    <th scope="col">Mature</th>
                    <th scope="col">Total</th>
                  </tr>
                </thead>
                <tbody>
                  {periodRows.map((row) => (
                    <tr key={row.periodKey}>
                      <th scope="row">{row.label}</th>
                      <RetentionMatrixCell
                        passed={row.youngPassed}
                        total={row.youngTotal}
                        ratePct={row.youngRatePct}
                        targetPct={targetRetentionPct}
                      />
                      <RetentionMatrixCell
                        passed={row.maturePassed}
                        total={row.matureTotal}
                        ratePct={row.matureRatePct}
                        targetPct={targetRetentionPct}
                      />
                      <RetentionMatrixCell
                        passed={row.totalPassed}
                        total={row.totalTotal}
                        ratePct={row.totalRatePct}
                        targetPct={targetRetentionPct}
                      />
                    </tr>
                  ))}
                </tbody>
              </Table>
            </div>
          </Card.Body>
        </Card>
      </Col>

      <Col lg={7}>
        <ChartCard
          title={`${periodAdj} True Retention Trend`}
          summary={`${periodAdj} pass rate on graduated cards compared against ${formatPct(targetRetentionPct, 0)} target`}
          data={
            <ChartDataTable
              caption={`${periodAdj} true retention trend`}
              columns={[
                { key: 'label', label: 'Date' },
                { key: 'retentionRatePct', label: `${periodAdj} retention` },
                ...(hasRolling7d ? [{ key: 'rolling7dRatePct', label: '7-day rolling' }] : []),
                { key: 'passedReviews', label: 'Passed' },
                { key: 'totalReviews', label: 'Total' },
              ]}
              rows={trendTableRows}
            />
          }
        >
          {hasTrendData ? (
            <ResponsiveContainer width="100%" height="100%">
              <LineChart data={trendRows}>
                <CartesianGrid strokeDasharray="3 3" vertical={false} />
                <XAxis dataKey="label" tick={{ fontSize: 10 }} minTickGap={16} />
                <YAxis domain={[0, 100]} tick={{ fontSize: 10 }} unit="%" />
                <Tooltip formatter={formatRetentionTooltip} />
                <Legend />
                <ReferenceLine
                  y={targetRetentionPct}
                  stroke="var(--chart-srs-target)"
                  strokeDasharray="4 4"
                  label={{
                    value: `Target ${formatPct(targetRetentionPct, 0)}`,
                    position: 'insideTopRight',
                    fontSize: 11,
                    fill: 'var(--chart-srs-target)',
                  }}
                />
                <Line
                  type="monotone"
                  dataKey="retentionRatePct"
                  name={`${periodAdj} retention`}
                  stroke="var(--chart-srs-young)"
                  strokeWidth={2}
                  dot={{ r: 2 }}
                  connectNulls={false}
                  isAnimationActive={!reducedMotion}
                />
                {hasRolling7d && (
                  <Line
                    type="monotone"
                    dataKey="rolling7dRatePct"
                    name="7-day rolling"
                    stroke="var(--chart-srs-mature)"
                    strokeWidth={2}
                    dot={false}
                    connectNulls={false}
                    isAnimationActive={!reducedMotion}
                  />
                )}
              </LineChart>
            </ResponsiveContainer>
          ) : (
            <EmptyChart>No graduated reviews recorded in this period.</EmptyChart>
          )}
        </ChartCard>
      </Col>

      <Col xs={12}>
        <Card className="stats-card shadow-sm">
          <Card.Body>
            <Card.Title className="stats-eyebrow mb-2">Retention by Current Word Status</Card.Title>
            <div className="small text-muted mb-3">
              Past review pass rates grouped by each word&apos;s current status in the reader.
            </div>
            {wordStatusRows.length > 0 ? (
              <>
                <div className="srs-retention-matrix" tabIndex={0} role="region" aria-label="Retention by current word status">
                  <Table size="sm" bordered className="align-middle mb-0">
                    <thead>
                      <tr>
                        <th scope="col">Current Word Status</th>
                        <th scope="col">Pass Rate</th>
                        <th scope="col">Passed / Total</th>
                      </tr>
                    </thead>
                    <tbody>
                      {wordStatusRows.map((row) => {
                        const status = getRetentionStatus(row.retentionRate, targetRetentionPct);
                        const cue = RETENTION_STATUS_CUE[status];
                        const symbol = RETENTION_STATUS_SYMBOL[status];
                        const statusClass = status === 'none' ? '' : `srs-retention-${status}`;
                        return (
                          <tr key={row.status}>
                            <th scope="row">{row.statusLabel}</th>
                            <td className={statusClass} title={cue}>
                              <span>{formatPct(row.retentionRate)}</span>
                              <span className="visually-hidden"> ({cue})</span>
                              {symbol && (
                                <span aria-hidden="true" className="ms-1">
                                  {symbol}
                                </span>
                              )}
                            </td>
                            <td>
                              {row.goodReviews.toLocaleString()} / {row.totalReviews.toLocaleString()}
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </Table>
                </div>
                <ChartDataTable
                  caption="Retention by current word status"
                  columns={[
                    { key: 'statusLabel', label: 'Current word status' },
                    { key: 'retentionRate', label: 'Pass rate' },
                    { key: 'goodReviews', label: 'Passed' },
                    { key: 'totalReviews', label: 'Total reviews' },
                  ]}
                  rows={wordStatusTableRows}
                />
              </>
            ) : (
              <div className="small text-muted">No graduated reviews by word status in this period.</div>
            )}
          </Card.Body>
        </Card>
      </Col>
    </Row>
  );
};

export default SrsTrueRetentionSection;
