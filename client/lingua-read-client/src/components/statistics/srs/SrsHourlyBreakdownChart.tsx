import React, { useMemo } from 'react';
import {
  Bar,
  CartesianGrid,
  ComposedChart,
  Legend,
  Line,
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
  formatSrsTooltipValue,
} from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsHourlyBreakdownChartProps {
  hourly: SrsDetailedStats['hourlyBreakdown'];
}

type HourlyRow = {
  hourLabel: string;
  hour: number;
  allReviews: number;
  graduatedReviews: number;
  passedReviews: number;
  passRatePct: number | null;
};

const formatHourlyTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => {
  if (String(name).includes('Pass rate')) {
    return createSrsTooltipFormatter((v) => formatPct(v))(value, name);
  }
  return formatSrsTooltipValue(value, name, 'reviews');
};

/**
 * Displays 24-hour local study volume alongside graduated-card pass rate per hour.
 */
export const SrsHourlyBreakdownChart = ({ hourly }: SrsHourlyBreakdownChartProps) => {
  const reducedMotion = useReducedMotion();

  const rows = useMemo<HourlyRow[]>(
    () =>
      (hourly ?? []).map((bucket) => {
        const hour = bucket.hour ?? 0;
        return {
          hour,
          hourLabel: `${hour}:00`,
          allReviews: bucket.allReviews ?? 0,
          graduatedReviews: bucket.graduatedReviews ?? 0,
          passedReviews: bucket.passedReviews ?? 0,
          passRatePct: bucket.passRatePct ?? null,
        };
      }),
    [hourly]
  );

  const hasReviews = useMemo(() => rows.some((row) => row.allReviews > 0), [rows]);

  const tableRows = useMemo(
    () =>
      rows.map((row) => ({
        hourLabel: row.hourLabel,
        allReviews: row.allReviews,
        graduatedReviews: row.graduatedReviews,
        passedReviews: row.passedReviews,
        passRatePct: row.passRatePct !== null ? formatPct(row.passRatePct) : null,
      })),
    [rows]
  );

  return (
    <ChartCard
      title="Hourly Breakdown"
      summary="Total reviews and graduated pass rate across the 24 hours of your study day"
      data={
        <ChartDataTable
          caption="Hourly breakdown"
          columns={[
            { key: 'hourLabel', label: 'Hour' },
            { key: 'allReviews', label: 'Reviews' },
            { key: 'graduatedReviews', label: 'Graduated' },
            { key: 'passedReviews', label: 'Passed' },
            { key: 'passRatePct', label: 'Pass rate' },
          ]}
          rows={tableRows}
        />
      }
    >
      {rows.length > 0 && hasReviews ? (
        <ResponsiveContainer width="100%" height="100%">
          <ComposedChart data={rows}>
            <CartesianGrid strokeDasharray="3 3" vertical={false} />
            <XAxis dataKey="hourLabel" tick={{ fontSize: 10 }} interval={2} />
            <YAxis yAxisId="count" allowDecimals={false} tick={{ fontSize: 10 }} />
            <YAxis yAxisId="rate" orientation="right" domain={[0, 100]} tick={{ fontSize: 10 }} unit="%" />
            <Tooltip formatter={formatHourlyTooltip} />
            <Legend />
            <Bar
              yAxisId="count"
              dataKey="allReviews"
              name="Reviews"
              fill="var(--chart-srs-new)"
              stroke="var(--font-color)"
              strokeWidth={1}
              radius={[3, 3, 0, 0]}
              isAnimationActive={!reducedMotion}
            />
            <Line
              yAxisId="rate"
              type="monotone"
              dataKey="passRatePct"
              name="Pass rate"
              stroke="var(--chart-srs-good)"
              strokeWidth={2}
              dot={{ r: 2.5 }}
              connectNulls={false}
              isAnimationActive={!reducedMotion}
            />
          </ComposedChart>
        </ResponsiveContainer>
      ) : (
        <EmptyChart>No reviews recorded in this period.</EmptyChart>
      )}
    </ChartCard>
  );
};

export default SrsHourlyBreakdownChart;
