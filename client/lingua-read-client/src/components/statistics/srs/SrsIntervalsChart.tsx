import React, { useMemo } from 'react';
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
import { formatSrsTooltipValue } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsIntervalsChartProps {
  intervals: SrsDetailedStats['reviewIntervals'];
}

type IntervalBucketRow = {
  label: string;
  count: number;
  isMature: boolean;
  stage: 'Mature' | 'Young';
};

const formatDays = (value?: number | null): string => {
  if (value === null || value === undefined || !Number.isFinite(value)) return '0';
  return Number.isInteger(value) ? String(value) : value.toFixed(1);
};

const formatIntervalTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => formatSrsTooltipValue(value, name, 'cards');

/**
 * Renders the graduated card interval distribution with Young vs. Mature shading
 * and percentile summary KPIs.
 */
export const SrsIntervalsChart = ({ intervals }: SrsIntervalsChartProps) => {
  const reducedMotion = useReducedMotion();

  const rows = useMemo<IntervalBucketRow[]>(
    () =>
      (intervals?.buckets ?? []).map((bucket) => {
        const isMature = Boolean(bucket.isMature);
        return {
          label: bucket.label ?? '',
          count: bucket.count ?? 0,
          isMature,
          stage: isMature ? 'Mature' : 'Young',
        };
      }),
    [intervals?.buckets]
  );

  const hasGraduatedCards = (intervals?.graduatedCardCount ?? 0) > 0;
  const hasCards = useMemo(
    () => hasGraduatedCards || rows.some((row) => row.count > 0),
    [hasGraduatedCards, rows]
  );

  const formatIntervalKpi = (value?: number | null): string =>
    hasGraduatedCards ? `${formatDays(value)}d` : '—';

  const summary = `Median (p50): ${formatIntervalKpi(intervals?.medianDays)} · 95th: ${formatIntervalKpi(
    intervals?.p95Days
  )} · Avg: ${formatIntervalKpi(intervals?.averageDays)} · Longest: ${formatIntervalKpi(
    intervals?.maxDays
  )}`;

  const tableRows = useMemo(
    () =>
      rows.map((row) => ({
        label: row.label,
        count: row.count,
        stage: row.stage,
      })),
    [rows]
  );

  return (
    <ChartCard
      title="Review Intervals"
      summary={summary}
      data={
        <ChartDataTable
          caption="Review intervals distribution"
          columns={[
            { key: 'label', label: 'Interval bucket' },
            { key: 'count', label: 'Cards' },
            { key: 'stage', label: 'Stage' },
          ]}
          rows={tableRows}
        />
      }
    >
      {hasCards && rows.length > 0 ? (
        <ResponsiveContainer width="100%" height="100%">
          <BarChart data={rows}>
            <CartesianGrid strokeDasharray="3 3" vertical={false} />
            <XAxis dataKey="label" tick={{ fontSize: 10 }} interval={0} angle={-25} textAnchor="end" height={45} />
            <YAxis allowDecimals={false} tick={{ fontSize: 10 }} />
            <Tooltip formatter={formatIntervalTooltip} />
            <Bar
              dataKey="count"
              name="Cards"
              stroke="var(--font-color)"
              strokeWidth={1}
              radius={[4, 4, 0, 0]}
              isAnimationActive={!reducedMotion}
            >
              {rows.map((entry) => (
                <Cell
                  key={entry.label}
                  fill={entry.isMature ? 'var(--chart-srs-mature)' : 'var(--chart-srs-young)'}
                />
              ))}
            </Bar>
          </BarChart>
        </ResponsiveContainer>
      ) : (
        <EmptyChart>No graduated cards with intervals yet.</EmptyChart>
      )}
    </ChartCard>
  );
};

export default SrsIntervalsChart;
