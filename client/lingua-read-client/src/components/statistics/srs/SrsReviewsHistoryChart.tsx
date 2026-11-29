import { useId, useMemo, useState } from 'react';
import { Button, ButtonGroup, Form } from 'react-bootstrap';
import {
  Bar,
  BarChart,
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
import {
  createSrsTooltipFormatter,
  formatDurationMs,
  formatPct,
  formatSecondsPerCard,
  formatSrsTooltipValue,
} from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

export interface SrsReviewsHistoryChartProps {
  history: SrsDetailedStats['reviewsHistory'];
}

type HistoryMode = 'reviews' | 'time';

type ReviewsHistoryRow = {
  bucketLabel: string;
  learning: number;
  relearning: number;
  young: number;
  mature: number;
  total: number;
  cumulative: number;
  readingCredit: number;
  minutes: number | null;
};

const formatMinutesTooltip = createSrsTooltipFormatter((numeric) => `${numeric.toFixed(1)} min`);

export function SrsReviewsHistoryChart({ history }: SrsReviewsHistoryChartProps) {
  const [mode, setMode] = useState<HistoryMode>('reviews');
  const [showCumulative, setShowCumulative] = useState(false);
  const [showReadingCredits, setShowReadingCredits] = useState(false);
  const cumulativeToggleId = useId();
  const readingCreditsToggleId = useId();
  const reducedMotion = useReducedMotion();

  const rows = useMemo<ReviewsHistoryRow[]>(() => {
    return (history?.buckets ?? []).map((bucket) => {
      const learning = bucket.learning ?? 0;
      const relearning = bucket.relearning ?? 0;
      const young = bucket.young ?? 0;
      const mature = bucket.mature ?? 0;
      const durationMs = bucket.durationMs ?? 0;
      const timedCount = bucket.timedCount ?? 0;
      return {
        bucketLabel: bucket.label || bucket.date || '',
        learning,
        relearning,
        young,
        mature,
        total: bucket.total ?? learning + relearning + young + mature,
        cumulative: bucket.cumulative ?? 0,
        readingCredit: bucket.readingCredit ?? 0,
        minutes: timedCount > 0 ? Math.round((durationMs / 60000) * 10) / 10 : null,
      };
    });
  }, [history]);

  const daysStudied = history?.daysStudied ?? 0;
  const totalDays = history?.totalDays ?? 0;
  const avgPerCalendarDay = history?.avgPerCalendarDay ?? 0;
  const avgPerStudyDay = history?.avgPerStudyDay ?? 0;
  const timedReviewsCount = history?.timedReviewsCount ?? 0;

  const hasReviewData = useMemo(
    () => rows.some((r) => r.total > 0 || (showReadingCredits && r.readingCredit > 0)),
    [rows, showReadingCredits]
  );

  const hasTimeData = useMemo(
    () => timedReviewsCount > 0 || rows.some((r) => (r.minutes ?? 0) > 0),
    [timedReviewsCount, rows]
  );

  const baseSummary = `${daysStudied.toLocaleString()}/${totalDays.toLocaleString()} days studied (${formatPct(
    history?.percentDaysStudied
  )}) · ${avgPerCalendarDay.toFixed(1)}/day avg · ${avgPerStudyDay.toFixed(1)}/study day`;

  const summary =
    timedReviewsCount > 0
      ? `${baseSummary} · ${formatDurationMs(
          history?.avgDurationPerStudyDayMs
        )}/study day · ${formatSecondsPerCard(history?.avgMsPerTimedReview)}`
      : baseSummary;

  const actions = (
    <div className="d-flex align-items-center flex-wrap gap-2">
      <ButtonGroup size="sm" className="stats-chart-mode" aria-label="Reviews history mode">
        <Button
          variant={mode === 'reviews' ? 'primary' : 'outline-primary'}
          aria-pressed={mode === 'reviews'}
          onClick={() => setMode('reviews')}
        >
          Reviews
        </Button>
        <Button
          variant={mode === 'time' ? 'primary' : 'outline-primary'}
          aria-pressed={mode === 'time'}
          onClick={() => setMode('time')}
        >
          Time
        </Button>
      </ButtonGroup>

      <Form.Check
        id={cumulativeToggleId}
        type="switch"
        label="Cumulative"
        checked={showCumulative}
        disabled={mode !== 'reviews'}
        onChange={(e) => setShowCumulative(e.target.checked)}
        className="small mb-0"
      />

      <Form.Check
        id={readingCreditsToggleId}
        type="switch"
        label="Reading credits"
        checked={showReadingCredits}
        disabled={mode !== 'reviews'}
        onChange={(e) => setShowReadingCredits(e.target.checked)}
        className="small mb-0"
      />
    </div>
  );

  return (
    <ChartCard
      title="Reviews History"
      summary={summary}
      actions={actions}
      data={
        <ChartDataTable
          caption="SRS reviews history"
          rows={rows}
          columns={[
            { key: 'bucketLabel', label: 'Date / Bucket' },
            { key: 'learning', label: 'Learning' },
            { key: 'relearning', label: 'Relearning' },
            { key: 'young', label: 'Young' },
            { key: 'mature', label: 'Mature' },
            { key: 'total', label: 'Total' },
            { key: 'cumulative', label: 'Cumulative' },
            { key: 'readingCredit', label: 'Reading Credits' },
            { key: 'minutes', label: 'Minutes' },
          ]}
        />
      }
    >
      {mode === 'reviews' ? (
        hasReviewData ? (
          <ResponsiveContainer width="100%" height="100%">
            <ComposedChart data={rows}>
              <CartesianGrid strokeDasharray="3 3" vertical={false} />
              <XAxis dataKey="bucketLabel" tick={{ fontSize: 10 }} />
              <YAxis yAxisId="daily" tick={{ fontSize: 10 }} allowDecimals={false} />
              {showCumulative && (
                <YAxis
                  yAxisId="cum"
                  orientation="right"
                  tick={{ fontSize: 10 }}
                  allowDecimals={false}
                />
              )}
              <Tooltip
                formatter={(value, name) =>
                  formatSrsTooltipValue(
                    value,
                    name,
                    String(name) === 'Reading credits' ? 'credits' : 'reviews'
                  )
                }
              />
              <Legend />
              <Bar
                yAxisId="daily"
                stackId="reviews"
                dataKey="learning"
                name="Learning"
                fill="var(--chart-srs-learning)"
                stroke="var(--font-color)"
                strokeWidth={1}
                isAnimationActive={!reducedMotion}
              />
              <Bar
                yAxisId="daily"
                stackId="reviews"
                dataKey="relearning"
                name="Relearning"
                fill="var(--chart-srs-relearning)"
                stroke="var(--font-color)"
                strokeWidth={1}
                isAnimationActive={!reducedMotion}
              />
              <Bar
                yAxisId="daily"
                stackId="reviews"
                dataKey="young"
                name="Young"
                fill="var(--chart-srs-young)"
                stroke="var(--font-color)"
                strokeWidth={1}
                isAnimationActive={!reducedMotion}
              />
              <Bar
                yAxisId="daily"
                stackId="reviews"
                dataKey="mature"
                name="Mature"
                fill="var(--chart-srs-mature)"
                stroke="var(--font-color)"
                strokeWidth={1}
                isAnimationActive={!reducedMotion}
              />
              {showReadingCredits && (
                <Bar
                  yAxisId="daily"
                  dataKey="readingCredit"
                  name="Reading credits"
                  fill="var(--chart-srs-reading-credit)"
                  stroke="var(--font-color)"
                  strokeWidth={1}
                  isAnimationActive={!reducedMotion}
                />
              )}
              {showCumulative && (
                <Line
                  yAxisId="cum"
                  type="monotone"
                  dataKey="cumulative"
                  name="Cumulative"
                  stroke="var(--chart-srs-cumulative)"
                  strokeWidth={2}
                  strokeDasharray="4 3"
                  dot={false}
                  isAnimationActive={!reducedMotion}
                />
              )}
            </ComposedChart>
          </ResponsiveContainer>
        ) : (
          <EmptyChart>No review history in this period.</EmptyChart>
        )
      ) : hasTimeData ? (
        <ResponsiveContainer width="100%" height="100%">
          <BarChart data={rows}>
            <CartesianGrid strokeDasharray="3 3" vertical={false} />
            <XAxis dataKey="bucketLabel" tick={{ fontSize: 10 }} />
            <YAxis tick={{ fontSize: 10 }} />
            <Tooltip formatter={formatMinutesTooltip} />
            <Legend />
            <Bar
              dataKey="minutes"
              name="Study time"
              fill="var(--chart-srs-good)"
              stroke="var(--font-color)"
              strokeWidth={1}
              isAnimationActive={!reducedMotion}
            />
          </BarChart>
        </ResponsiveContainer>
      ) : (
        <EmptyChart>No review timing data recorded in this period yet.</EmptyChart>
      )}
    </ChartCard>
  );
}

export default SrsReviewsHistoryChart;
