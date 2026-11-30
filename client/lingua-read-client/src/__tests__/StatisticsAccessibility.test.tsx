import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import ActivityHeatmap from '../components/statistics/ActivityHeatmap';
import ChartDataTable from '../components/statistics/ChartDataTable';
import SrsCalendarHeatmap from '../components/statistics/srs/SrsCalendarHeatmap';
import SrsTrueRetentionSection from '../components/statistics/srs/SrsTrueRetentionSection';

afterEach(() => { cleanup(); vi.useRealTimers(); });

test('daily values can be inspected through a native date control and a table without hundreds of Tab stops', () => {
  vi.useFakeTimers();
  vi.setSystemTime(new Date(2026, 10, 13, 12));
  const { container } = render(<ActivityHeatmap period="last_week"
    readingActivity={{ totalWordsRead: 321, activityByDate: [{ date: '2026-11-12', wordsRead: 321 }], activityByLanguage: [] }}
    listeningActivity={{ totalListeningSeconds: 150, listeningByDate: [{ date: '2026-11-12', minutesListened: 2.5 }], listeningByLanguage: [] }} />);
  const inspector = screen.getByLabelText('Inspect daily reading activity');
  fireEvent.change(inspector, { target: { value: '2026-11-12' } });
  expect(screen.getByRole('status')).toHaveTextContent('2026-11-12: 321 words');
  const table = screen.getByRole('table', { name: 'Daily reading activity', hidden: true });
  expect(within(table).getAllByRole('row', { hidden: true })).toHaveLength(8);
  const row = within(table).getByRole('rowheader', { name: '2026-11-12', hidden: true }).closest('tr')!;
  expect(within(row).getByRole('cell', { name: '321', hidden: true })).toBeInTheDocument();
  expect(container.querySelector('.stats-heatmap-outer [tabindex]')).toBeNull();
  fireEvent.click(screen.getByLabelText('Listening'));
  expect(screen.getByLabelText('Inspect daily listening activity')).toHaveValue('2026-11-12');
  expect(screen.getByRole('status')).toHaveTextContent('2.5 minutes');
});

test('chart data distinguishes missing comparison values from zero', () => {
  render(<ChartDataTable caption="Reading comparison" columns={[
    { key: 'date', label: 'Date' }, { key: 'current', label: 'Current' }, { key: 'previous', label: 'Previous' },
  ]} rows={[{ date: '2026-11-13', current: 0, previous: null }]} />);
  fireEvent.click(screen.getByText('View data table: Reading comparison'));
  const table = screen.getByRole('table', { name: 'Reading comparison' });
  expect(within(table).getByRole('cell', { name: /^0$/ })).toBeInTheDocument();
  expect(within(table).getByRole('cell', { name: 'No data' })).toBeInTheDocument();
});

test('SRS calendar heatmap exposes a native date input, output status, and ChartDataTable with zero tabindex stops in the grid', () => {
  const { container } = render(
    <SrsCalendarHeatmap
      heatmap={{
        selectedYear: null,
        availableYears: [2026],
        currentStreak: 2,
        longestStreak: 5,
        dailyAverage: 12.0,
        percentDaysLearned: 50,
        days: [
          { date: '2026-11-27', reviewCount: 14, durationMs: 90_000 },
          { date: '2026-11-28', reviewCount: 0, durationMs: 0 },
        ],
      }}
      todayDate="2026-11-28"
      selectedYear={null}
      onYearChange={vi.fn()}
    />
  );

  const outer = container.querySelector('.stats-heatmap-outer');
  expect(outer).toHaveAttribute('aria-hidden', 'true');
  expect(container.querySelector('.stats-heatmap-outer [tabindex]')).toBeNull();

  const inspector = screen.getByLabelText('Inspect daily SRS review activity');
  expect(inspector).toHaveAttribute('type', 'date');
  expect(screen.getByRole('status')).toHaveTextContent('2026-11-28: no reviews');

  fireEvent.change(inspector, { target: { value: '2026-11-27' } });
  expect(screen.getByRole('status')).toHaveTextContent('2026-11-27: 14 reviews (1m)');

  const table = screen.getByRole('table', { name: 'Daily SRS review activity', hidden: true });
  const row = within(table).getByRole('rowheader', { name: '2026-11-27', hidden: true }).closest('tr')!;
  expect(within(row).getByRole('cell', { name: '14', hidden: true })).toBeInTheDocument();
});

test('SRS true retention tables use semantic headers, non-color cues, and — for null rates', () => {
  render(
    <SrsTrueRetentionSection
      trueRetention={{
        targetRetentionPct: 90,
        periods: [
          {
            periodKey: 'today',
            label: 'Today',
            youngPassed: 0,
            youngTotal: 0,
            youngRatePct: null,
            maturePassed: 9,
            matureTotal: 10,
            matureRatePct: 90,
            totalPassed: 9,
            totalTotal: 10,
            totalRatePct: 90,
          },
        ],
        trend: [],
        byWordStatus: [
          { status: 1, totalReviews: 0, goodReviews: 0, retentionRate: undefined },
          { status: 3, totalReviews: 10, goodReviews: 7, retentionRate: 70 },
        ],
      }}
    />
  );

  const matrixRegion = screen.getByRole('region', { name: 'True retention matrix' });
  const matrixTable = within(matrixRegion).getByRole('table');
  for (const col of ['Period', 'Young', 'Mature', 'Total']) {
    expect(within(matrixTable).getByRole('columnheader', { name: col })).toBeInTheDocument();
  }

  const todayRow = within(matrixTable).getByRole('rowheader', { name: 'Today' }).closest('tr')!;
  const cells = within(todayRow).getAllByRole('cell');
  expect(cells[0]).toHaveTextContent('— (No data)');
  expect(cells[1]).toHaveTextContent('90.0% (Above target)');

  const statusRegion = screen.getByRole('region', { name: 'Retention by current word status' });
  const statusTable = within(statusRegion).getByRole('table');
  const newRow = within(statusTable).getByRole('rowheader', { name: 'New' }).closest('tr')!;
  expect(within(newRow).getAllByRole('cell')[0]).toHaveTextContent('— (No data)');
  const familiarRow = within(statusTable).getByRole('rowheader', { name: 'Familiar' }).closest('tr')!;
  expect(within(familiarRow).getAllByRole('cell')[0]).toHaveTextContent('70.0% (Below target)');
});
