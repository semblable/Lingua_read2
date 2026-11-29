import { useMemo } from 'react';
import { Cell, Pie, PieChart, ResponsiveContainer, Tooltip } from 'recharts';
import type { SrsDetailedStats } from '../../../utils/api/srs';
import { createSrsTooltipFormatter, formatPct } from '../../../utils/srsStatistics';
import { useReducedMotion } from '../../../hooks/useReducedMotion';
import { ChartCard, EmptyChart } from '../ChartCard';
import ChartDataTable from '../ChartDataTable';

export interface SrsCardCountsChartProps {
  counts: SrsDetailedStats['cardCounts'];
}

type CardCountSlice = {
  key: string;
  name: string;
  value: number;
  color: string;
};

type CardCountTableRow = {
  state: string;
  count: number;
};

export function SrsCardCountsChart({ counts }: SrsCardCountsChartProps) {
  const reducedMotion = useReducedMotion();

  const newCount = counts?.new ?? 0;
  const learningCount = counts?.learning ?? 0;
  const relearningCount = counts?.relearning ?? 0;
  const youngCount = counts?.young ?? 0;
  const matureCount = counts?.mature ?? 0;
  const buriedCount = counts?.buried ?? 0;
  const suspendedManual = counts?.suspendedManual ?? 0;
  const suspendedLeech = counts?.suspendedLeech ?? 0;
  const suspendedByStatus = counts?.suspendedByStatus ?? 0;
  const totalSuspended = suspendedManual + suspendedLeech + suspendedByStatus;
  const totalActive = counts?.totalActive ?? 0;
  const totalAll = counts?.totalAll ?? 0;

  const nonZeroSlices = useMemo<CardCountSlice[]>(() => {
    const candidates: CardCountSlice[] = [
      { key: 'new', name: 'New', value: newCount, color: 'var(--chart-srs-new)' },
      {
        key: 'learning',
        name: 'Learning',
        value: learningCount,
        color: 'var(--chart-srs-learning)',
      },
      {
        key: 'relearning',
        name: 'Relearning',
        value: relearningCount,
        color: 'var(--chart-srs-relearning)',
      },
      { key: 'young', name: 'Young', value: youngCount, color: 'var(--chart-srs-young)' },
      { key: 'mature', name: 'Mature', value: matureCount, color: 'var(--chart-srs-mature)' },
      { key: 'buried', name: 'Buried', value: buriedCount, color: 'var(--chart-srs-buried)' },
      {
        key: 'suspended',
        name: 'Suspended',
        value: totalSuspended,
        color: 'var(--chart-srs-suspended)',
      },
    ];
    return candidates.filter((slice) => slice.value > 0);
  }, [
    newCount,
    learningCount,
    relearningCount,
    youngCount,
    matureCount,
    buriedCount,
    totalSuspended,
  ]);

  const breakdownRows = useMemo<CardCountTableRow[]>(
    () => [
      { state: 'New', count: newCount },
      { state: 'Learning', count: learningCount },
      { state: 'Relearning', count: relearningCount },
      { state: 'Young', count: youngCount },
      { state: 'Mature', count: matureCount },
      { state: 'Total Active', count: totalActive },
      { state: 'Buried', count: buriedCount },
      { state: 'Suspended Manual', count: suspendedManual },
      { state: 'Suspended Leech', count: suspendedLeech },
      { state: 'Status-Suspended', count: suspendedByStatus },
      { state: 'Total All', count: totalAll },
    ],
    [
      newCount,
      learningCount,
      relearningCount,
      youngCount,
      matureCount,
      totalActive,
      buriedCount,
      suspendedManual,
      suspendedLeech,
      suspendedByStatus,
      totalAll,
    ]
  );

  const legendItems = [
    { label: 'New', count: newCount, color: 'var(--chart-srs-new)' },
    { label: 'Learning', count: learningCount, color: 'var(--chart-srs-learning)' },
    { label: 'Relearning', count: relearningCount, color: 'var(--chart-srs-relearning)' },
    { label: 'Young', count: youngCount, color: 'var(--chart-srs-young)' },
    { label: 'Mature', count: matureCount, color: 'var(--chart-srs-mature)' },
    { label: 'Total Active', count: totalActive, color: null },
    { label: 'Buried', count: buriedCount, color: 'var(--chart-srs-buried)' },
    { label: 'Suspended Manual', count: suspendedManual, color: 'var(--chart-srs-suspended)' },
    { label: 'Suspended Leech', count: suspendedLeech, color: 'var(--chart-srs-suspended)' },
    { label: 'Status-Suspended', count: suspendedByStatus, color: 'var(--chart-srs-suspended)' },
    { label: 'Total All', count: totalAll, color: null },
  ];

  return (
    <ChartCard
      title="Card Counts"
      summary={`${totalActive.toLocaleString()} active · ${totalAll.toLocaleString()} total`}
      data={
        <>
          <ul className="list-unstyled small mt-3 mb-0 row row-cols-2 g-2">
            {legendItems.map((item) => (
              <li key={item.label} className="col d-flex justify-content-between align-items-center gap-2">
                <span className="d-inline-flex align-items-center gap-2 text-truncate">
                  {item.color && (
                    <span
                      aria-hidden="true"
                      style={{
                        width: 10,
                        height: 10,
                        borderRadius: 2,
                        backgroundColor: item.color,
                        border: '1px solid var(--font-color)',
                        flexShrink: 0,
                      }}
                    />
                  )}
                  <span className={item.color ? '' : 'fw-semibold'}>{item.label}</span>
                </span>
                <span className="fw-semibold">{item.count.toLocaleString()}</span>
              </li>
            ))}
          </ul>

          <ChartDataTable
            caption="SRS card counts by state"
            rows={breakdownRows}
            columns={[
              { key: 'state', label: 'State' },
              { key: 'count', label: 'Count' },
            ]}
          />
        </>
      }
    >
      {nonZeroSlices.length > 0 ? (
        <ResponsiveContainer width="100%" height="100%">
          <PieChart>
            <Pie
              data={nonZeroSlices}
              dataKey="value"
              nameKey="name"
              cx="50%"
              cy="50%"
              innerRadius={55}
              outerRadius={85}
              stroke="var(--font-color)"
              strokeWidth={1}
              isAnimationActive={!reducedMotion}
            >
              {nonZeroSlices.map((slice) => (
                <Cell
                  key={slice.key}
                  fill={slice.color}
                  stroke="var(--font-color)"
                  strokeWidth={1}
                />
              ))}
            </Pie>
            <Tooltip formatter={createSrsTooltipFormatter((count) => {
              const cards = `${count.toLocaleString()} cards`;
              return totalAll > 0 ? `${cards} (${formatPct(count / totalAll * 100)})` : cards;
            })} />
          </PieChart>
        </ResponsiveContainer>
      ) : (
        <EmptyChart>No SRS cards found.</EmptyChart>
      )}
    </ChartCard>
  );
}

export default SrsCardCountsChart;
