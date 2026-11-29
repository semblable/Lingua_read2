import { useMemo } from 'react';
import { Badge } from 'react-bootstrap';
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
import type { SrsDetailedStats } from '../../../utils/api/srs';
import { formatSrsTooltipValue } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

export interface SrsFutureDueChartProps {
  futureDue: SrsDetailedStats['futureDue'];
}

type FutureDueRow = {
  date: string;
  totalDue: number;
  learningCount: number;
  youngCount: number;
  matureCount: number;
  overdueCount: number;
  cumulativeCount: number;
};

export function SrsFutureDueChart({ futureDue }: SrsFutureDueChartProps) {
  const reducedMotion = useReducedMotion();

  const rows = useMemo<FutureDueRow[]>(() => {
    return (futureDue?.days ?? []).map((day) => {
      const learningCount = day.learningCount ?? 0;
      const youngCount = day.youngCount ?? 0;
      const matureCount = day.matureCount ?? 0;
      return {
        date: day.date ?? '',
        totalDue: day.count ?? learningCount + youngCount + matureCount,
        learningCount,
        youngCount,
        matureCount,
        overdueCount: day.overdueCount ?? 0,
        cumulativeCount: day.cumulativeCount ?? 0,
      };
    });
  }, [futureDue]);

  const averagePerDay = futureDue?.averagePerDay ?? 0;
  const dueTomorrow = futureDue?.dueTomorrow ?? 0;
  const overdueTotal = futureDue?.overdueTotal ?? 0;
  const dueBeyondHorizonCount = futureDue?.dueBeyondHorizonCount ?? 0;
  const horizonDays = futureDue?.horizonDays ?? rows.length;
  const hasDueCards = useMemo(() => rows.some((r) => r.totalDue > 0), [rows]);

  const summary = (
    <span className="d-inline-flex flex-wrap align-items-center gap-2">
      <span>
        Average {averagePerDay.toFixed(1)}/day · Tomorrow {dueTomorrow.toLocaleString()}
      </span>
      {overdueTotal > 0 && (
        <Badge bg="warning" text="dark">
          {overdueTotal.toLocaleString()} overdue
        </Badge>
      )}
      {dueBeyondHorizonCount > 0 && (
        <span>
          · {dueBeyondHorizonCount.toLocaleString()} due beyond {horizonDays}d horizon
        </span>
      )}
    </span>
  );

  return (
    <ChartCard
      title="Future Due"
      summary={summary}
      data={
        <ChartDataTable
          caption="Future due cards forecast"
          rows={rows}
          columns={[
            { key: 'date', label: 'Date' },
            { key: 'totalDue', label: 'Total Due' },
            { key: 'learningCount', label: 'Learning' },
            { key: 'youngCount', label: 'Young' },
            { key: 'matureCount', label: 'Mature' },
            { key: 'overdueCount', label: 'Overdue (Day 0)' },
            { key: 'cumulativeCount', label: 'Cumulative' },
          ]}
        />
      }
    >
      {hasDueCards ? (
        <ResponsiveContainer width="100%" height="100%">
          <ComposedChart data={rows}>
            <CartesianGrid strokeDasharray="3 3" vertical={false} />
            <XAxis dataKey="date" tick={{ fontSize: 10 }} />
            <YAxis yAxisId="daily" tick={{ fontSize: 10 }} allowDecimals={false} />
            <YAxis
              yAxisId="cum"
              orientation="right"
              tick={{ fontSize: 10 }}
              allowDecimals={false}
            />
            <Tooltip formatter={(value, name) => formatSrsTooltipValue(value, name, 'cards')} />
            <Legend />
            <Bar
              yAxisId="daily"
              stackId="due"
              dataKey="learningCount"
              name="Learning"
              fill="var(--chart-srs-learning)"
              stroke="var(--font-color)"
              strokeWidth={1}
              isAnimationActive={!reducedMotion}
            />
            <Bar
              yAxisId="daily"
              stackId="due"
              dataKey="youngCount"
              name="Young"
              fill="var(--chart-srs-young)"
              stroke="var(--font-color)"
              strokeWidth={1}
              isAnimationActive={!reducedMotion}
            />
            <Bar
              yAxisId="daily"
              stackId="due"
              dataKey="matureCount"
              name="Mature"
              fill="var(--chart-srs-mature)"
              stroke="var(--font-color)"
              strokeWidth={1}
              isAnimationActive={!reducedMotion}
            />
            <Line
              yAxisId="cum"
              type="monotone"
              dataKey="cumulativeCount"
              name="Cumulative"
              stroke="var(--chart-srs-cumulative)"
              strokeWidth={2}
              strokeDasharray="4 3"
              dot={false}
              isAnimationActive={!reducedMotion}
            />
          </ComposedChart>
        </ResponsiveContainer>
      ) : (
        <EmptyChart>
          {dueBeyondHorizonCount > 0
            ? `No upcoming due cards in the next ${horizonDays} days (${dueBeyondHorizonCount.toLocaleString()} due beyond ${horizonDays}d).`
            : 'No upcoming due cards scheduled.'}
        </EmptyChart>
      )}
    </ChartCard>
  );
}

export default SrsFutureDueChart;
