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
import { formatSrsTooltipValue } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

interface SrsAddedCardsChartProps {
  addedCards: SrsDetailedStats['addedCards'];
}

type AddedCardsRow = {
  date: string;
  label: string;
  count: number;
  cumulative: number;
};

const formatAddedTooltip = (
  value: ValueType | undefined,
  name: NameType | undefined
): [string, string] => formatSrsTooltipValue(value, name, 'cards');

/**
 * Displays newly created SRS cards over the selected window alongside
 * the running cumulative deck total.
 */
export const SrsAddedCardsChart = ({ addedCards }: SrsAddedCardsChartProps) => {
  const reducedMotion = useReducedMotion();

  const rows = useMemo<AddedCardsRow[]>(
    () =>
      (addedCards?.buckets ?? []).map((bucket) => ({
        date: bucket.date ?? '',
        label: bucket.label || bucket.date || '',
        count: bucket.count ?? 0,
        cumulative: bucket.cumulative ?? 0,
      })),
    [addedCards?.buckets]
  );

  const totalAdded = addedCards?.totalAdded ?? 0;
  const avgPerDay = addedCards?.avgPerDay ?? 0;
  const priorCount = addedCards?.priorCount ?? 0;

  const summary = `${totalAdded.toLocaleString()} added in window · ${avgPerDay.toFixed(
    1
  )}/day avg · ${priorCount.toLocaleString()} prior cards`;

  const tableRows = useMemo(
    () =>
      rows.map((row) => ({
        label: row.label,
        count: row.count,
        cumulative: row.cumulative,
      })),
    [rows]
  );

  return (
    <ChartCard
      title="Added Cards"
      summary={summary}
      data={
        <ChartDataTable
          caption="Added cards over time"
          columns={[
            { key: 'label', label: 'Period' },
            { key: 'count', label: 'Added' },
            { key: 'cumulative', label: 'Cumulative' },
          ]}
          rows={tableRows}
        />
      }
    >
      {rows.length > 0 && (totalAdded > 0 || priorCount > 0) ? (
        <ResponsiveContainer width="100%" height="100%">
          <ComposedChart data={rows}>
            <CartesianGrid strokeDasharray="3 3" vertical={false} />
            <XAxis dataKey="label" tick={{ fontSize: 10 }} minTickGap={16} />
            <YAxis yAxisId="daily" allowDecimals={false} tick={{ fontSize: 10 }} />
            <YAxis yAxisId="cumulative" orientation="right" allowDecimals={false} tick={{ fontSize: 10 }} />
            <Tooltip formatter={formatAddedTooltip} />
            <Legend />
            <Bar
              yAxisId="daily"
              dataKey="count"
              name="Added"
              fill="var(--chart-srs-new)"
              stroke="var(--font-color)"
              strokeWidth={1}
              radius={[3, 3, 0, 0]}
              isAnimationActive={!reducedMotion}
            />
            <Line
              yAxisId="cumulative"
              type="monotone"
              dataKey="cumulative"
              name="Total cards"
              stroke="var(--chart-srs-cumulative)"
              strokeWidth={2}
              dot={false}
              isAnimationActive={!reducedMotion}
            />
          </ComposedChart>
        </ResponsiveContainer>
      ) : (
        <EmptyChart>No added cards recorded in this window.</EmptyChart>
      )}
    </ChartCard>
  );
};

export default SrsAddedCardsChart;
