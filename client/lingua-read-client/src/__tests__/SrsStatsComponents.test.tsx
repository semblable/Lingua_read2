import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { SrsCalendarHeatmap } from '../components/statistics/srs/SrsCalendarHeatmap';
import { SrsFsrsSection } from '../components/statistics/srs/SrsFsrsSection';
import { SrsFsrsSimulatorCard } from '../components/statistics/srs/SrsFsrsSimulatorCard';
import SrsLeechesPanel from '../components/statistics/srs/SrsLeechesPanel';
import { SrsReviewsHistoryChart } from '../components/statistics/srs/SrsReviewsHistoryChart';
import { SrsTodaySummaryCard } from '../components/statistics/srs/SrsTodaySummaryCard';
import { SrsTrueRetentionSection } from '../components/statistics/srs/SrsTrueRetentionSection';
import { ApiError } from '../utils/api/client';
import {
  burySrsCard,
  simulateSrsWorkload,
  suspendSrsCard,
  unsuspendSrsCard,
  type SrsDetailedStats,
  type SrsSimulationResult,
} from '../utils/api/srs';

vi.mock('../utils/api/srs', () => ({
  simulateSrsWorkload: vi.fn(),
  burySrsCard: vi.fn(),
  suspendSrsCard: vi.fn(),
  unsuspendSrsCard: vi.fn(),
}));

const mockedSimulateSrsWorkload = vi.mocked(simulateSrsWorkload);
const mockedBurySrsCard = vi.mocked(burySrsCard);
const mockedSuspendSrsCard = vi.mocked(suspendSrsCard);
const mockedUnsuspendSrsCard = vi.mocked(unsuspendSrsCard);

const makeFsrsStats = (
  overrides?: Partial<NonNullable<SrsDetailedStats['fsrs']>>
): NonNullable<SrsDetailedStats['fsrs']> => ({
  estimatedKnowledge: {
    totalMemorizedCards: 142.5,
    learningMemorizedCards: 12.2,
    youngMemorizedCards: 40.3,
    matureMemorizedCards: 90.0,
    reviewedCardCount: 160,
    estimatedCardCount: 0,
    averageRetrievabilityPct: 89.4,
    reviewBurdenPerDay: 24.6,
    desiredRetention: 0.9,
    usingCustomWeights: true,
    ...overrides?.estimatedKnowledge,
  },
  difficulty: {
    measuredCardCount: 150,
    unmeasuredCardCount: 0,
    average: 5.2,
    median: 5.0,
    buckets: [
      { label: '1–2', count: 20, isMature: false },
      { label: '5–6', count: 80, isMature: false },
    ],
    ...overrides?.difficulty,
  },
  stability: {
    measuredCardCount: 150,
    unmeasuredCardCount: 0,
    averageDays: 28.5,
    medianDays: 19.0,
    buckets: [
      { label: '1–7d', count: 40, isMature: false },
      { label: '21d+', count: 110, isMature: true },
    ],
    ...overrides?.stability,
  },
  retrievability: {
    cardCount: 150,
    estimatedCardCount: 0,
    averagePct: 89.4,
    buckets: [
      { label: '80–90%', count: 55, isMature: false },
      { label: '90–100%', count: 95, isMature: true },
    ],
    ...overrides?.retrievability,
  },
});

const makeTrueRetention = (
  overrides?: Partial<NonNullable<SrsDetailedStats['trueRetention']>>
): NonNullable<SrsDetailedStats['trueRetention']> => ({
  targetRetentionPct: 90,
  periods: [
    {
      periodKey: 'today',
      label: 'Today',
      youngPassed: 5,
      youngTotal: 5,
      youngRatePct: 100,
      maturePassed: 0,
      matureTotal: 0,
      matureRatePct: null,
      totalPassed: 5,
      totalTotal: 5,
      totalRatePct: 100,
    },
    {
      periodKey: '7d',
      label: '7d',
      youngPassed: 18,
      youngTotal: 20,
      youngRatePct: 90,
      maturePassed: 27,
      matureTotal: 30,
      matureRatePct: 90,
      totalPassed: 45,
      totalTotal: 50,
      totalRatePct: 90,
    },
    {
      periodKey: 'all',
      label: 'All Time',
      youngPassed: 90,
      youngTotal: 100,
      youngRatePct: 90,
      maturePassed: 190,
      matureTotal: 200,
      matureRatePct: 95,
      totalPassed: 280,
      totalTotal: 300,
      totalRatePct: 93.3,
    },
  ],
  trend: [
    {
      date: '2026-11-27',
      label: 'Nov 27',
      retentionRatePct: 88.5,
      rolling7dRatePct: 90.2,
      totalReviews: 26,
      passedReviews: 23,
    },
    {
      date: '2026-11-28',
      label: 'Nov 28',
      retentionRatePct: 95.0,
      rolling7dRatePct: 91.0,
      totalReviews: 20,
      passedReviews: 19,
    },
  ],
  byWordStatus: [
    { status: 2, totalReviews: 40, goodReviews: 34, retentionRate: 85.0 },
    { status: 4, totalReviews: 50, goodReviews: 47, retentionRate: 94.0 },
  ],
  ...overrides,
});

const sampleSimulationResult: SrsSimulationResult = {
  averageDailyReviews: 32.5,
  peakDailyReviews: 48,
  endMemorizedCards: 215.4,
  wasSampled: false,
  usedEmpiricalGrades: true,
  dailyProjection: [
    { dayIndex: 0, date: '2026-11-29', reviews: 30, newCards: 10, memorizedCards: 150.2 },
    { dayIndex: 1, date: '2026-11-30', reviews: 35, newCards: 10, memorizedCards: 158.7 },
  ],
  tradeoffCurve: null,
};

describe('SrsFsrsSection', () => {
  afterEach(() => {
    cleanup();
  });

  test('renders Knowledge & Burden KPIs, 3 histograms, and omits footnote when all cards are measured', () => {
    render(<SrsFsrsSection fsrs={makeFsrsStats()} />);

    expect(screen.getByText('FSRS-6 Knowledge & Burden')).toBeInTheDocument();
    expect(screen.getByText('Custom weights')).toBeInTheDocument();
    expect(screen.getByText('142.5')).toBeInTheDocument();
    expect(screen.getByText(/Learning: 12\.2 · Young: 40\.3 · Mature: 90/)).toBeInTheDocument();
    expect(screen.getByText('89.4%')).toBeInTheDocument();
    expect(screen.getByText('~24.6 reviews/day')).toBeInTheDocument();
    expect(screen.getByText('90%')).toBeInTheDocument();

    expect(screen.getByText('Card Difficulty (1–10)')).toBeInTheDocument();
    expect(screen.getByText('Card Stability (Memory Strength)')).toBeInTheDocument();
    expect(screen.getByText('Card Retrievability (Current Recall Chance)')).toBeInTheDocument();

    expect(screen.getByText('View data table: Card difficulty distribution')).toBeInTheDocument();
    expect(screen.getByText('View data table: Card stability distribution')).toBeInTheDocument();
    expect(screen.getByText('View data table: Card retrievability distribution')).toBeInTheDocument();

    expect(screen.queryByText(/unbackfilled SM-2/)).not.toBeInTheDocument();
  });

  test('renders empty states when histograms have no counts and shows partial-backfill footnote when counts > 0', () => {
    render(
      <SrsFsrsSection
        fsrs={makeFsrsStats({
          estimatedKnowledge: {
            totalMemorizedCards: 0,
            learningMemorizedCards: 0,
            youngMemorizedCards: 0,
            matureMemorizedCards: 0,
            reviewedCardCount: 0,
            estimatedCardCount: 3,
            averageRetrievabilityPct: null,
            reviewBurdenPerDay: 0,
            desiredRetention: 0.9,
            usingCustomWeights: false,
          },
          difficulty: {
            measuredCardCount: 0,
            unmeasuredCardCount: 2,
            average: null,
            median: null,
            buckets: [],
          },
          stability: {
            measuredCardCount: 0,
            unmeasuredCardCount: 2,
            averageDays: null,
            medianDays: null,
            buckets: [],
          },
          retrievability: {
            cardCount: 0,
            estimatedCardCount: 0,
            averagePct: null,
            buckets: [],
          },
        })}
      />
    );

    expect(screen.getByText('FSRS-6 defaults')).toBeInTheDocument();
    expect(screen.getByText('No cards with measured FSRS difficulty yet.')).toBeInTheDocument();
    expect(screen.getByText('No cards with measured FSRS stability yet.')).toBeInTheDocument();
    expect(screen.getByText('No reviewed cards with retrievability estimates yet.')).toBeInTheDocument();
    expect(screen.getByText(/3 unbackfilled SM-2 cards use interval-based estimates/)).toBeInTheDocument();
    expect(screen.getByText(/2 cards without stored FSRS parameters are excluded/)).toBeInTheDocument();
  });
});

describe('SrsTrueRetentionSection', () => {
  afterEach(() => {
    cleanup();
  });

  test('renders True Retention Matrix with — for null rates, trend chart, and retention by word status', () => {
    render(<SrsTrueRetentionSection trueRetention={makeTrueRetention()} />);

    const matrix = within(screen.getByRole('region', { name: 'True retention matrix' })).getByRole('table');
    expect(within(matrix).getByRole('rowheader', { name: 'Today' })).toBeInTheDocument();
    expect(within(matrix).getByRole('rowheader', { name: '7d' })).toBeInTheDocument();
    expect(within(matrix).getByRole('rowheader', { name: 'All Time' })).toBeInTheDocument();

    const todayRow = within(matrix).getByRole('rowheader', { name: 'Today' }).closest('tr')!;
    const todayCells = within(todayRow).getAllByRole('cell');
    expect(todayCells[0]).toHaveTextContent('100.0%');
    expect(todayCells[1]).toHaveTextContent('—');
    expect(todayCells[2]).toHaveTextContent('100.0%');

    expect(screen.getByText('Daily True Retention Trend')).toBeInTheDocument();
    expect(screen.getByText('View data table: Daily true retention trend')).toBeInTheDocument();

    expect(screen.getByText('Retention by Current Word Status')).toBeInTheDocument();
    const statusTable = within(
      screen.getByRole('region', { name: 'Retention by current word status' })
    ).getByRole('table');
    expect(within(statusTable).getByRole('rowheader', { name: 'Learning' })).toBeInTheDocument();
    expect(within(statusTable).getByRole('rowheader', { name: 'Advanced' })).toBeInTheDocument();
    expect(within(statusTable).getByText('85.0%')).toBeInTheDocument();
    expect(within(statusTable).getByText('94.0%')).toBeInTheDocument();
  });

  test('renders canonical periods with — and empty messages when data is absent', () => {
    render(
      <SrsTrueRetentionSection
        trueRetention={{
          targetRetentionPct: 90,
          periods: [],
          trend: [],
          byWordStatus: [],
        }}
      />
    );

    for (const label of ['Today', '7d', '30d', '90d', '365d', 'All Time']) {
      expect(screen.getByRole('rowheader', { name: label })).toBeInTheDocument();
    }
    expect(screen.getAllByText('—').length).toBe(18);
    expect(screen.getByText('No graduated reviews recorded in this period.')).toBeInTheDocument();
    expect(screen.getByText('No graduated reviews by word status in this period.')).toBeInTheDocument();
  });
});

describe('SrsCalendarHeatmap', () => {
  afterEach(() => {
    cleanup();
  });

  test('renders native date input, updates output on change, has zero tabindex in outer grid, and includes ChartDataTable', () => {
    const onYearChange = vi.fn();
    const { container } = render(
      <SrsCalendarHeatmap
        heatmap={{
          selectedYear: null,
          availableYears: [2025, 2026],
          currentStreak: 4,
          longestStreak: 12,
          dailyAverage: 18.5,
          percentDaysLearned: 64.2,
          days: [
            { date: '2026-11-27', reviewCount: 15, durationMs: 120_000 },
            { date: '2026-11-28', reviewCount: 0, durationMs: 0 },
          ],
        }}
        todayDate="2026-11-28"
        selectedYear={null}
        onYearChange={onYearChange}
      />
    );

    expect(container.querySelector('.stats-heatmap-outer [tabindex]')).toBeNull();

    const dateInput = screen.getByLabelText('Inspect daily SRS review activity') as HTMLInputElement;
    expect(dateInput).toHaveAttribute('type', 'date');
    expect(screen.getByRole('status')).toHaveTextContent('2026-11-28: no reviews');

    fireEvent.change(dateInput, { target: { value: '2026-11-27' } });
    expect(screen.getByRole('status')).toHaveTextContent('2026-11-27: 15 reviews (2m)');

    const table = screen.getByRole('table', { name: 'Daily SRS review activity', hidden: true });
    expect(table).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Select heatmap year'), { target: { value: '2026' } });
    expect(onYearChange).toHaveBeenCalledWith(2026);
  });
});

describe('SrsFsrsSimulatorCard', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  afterEach(() => {
    cleanup();
  });

  const renderSimulator = () =>
    render(
      <MemoryRouter>
        <SrsFsrsSimulatorCard
          languageId={1}
          defaultRetention={0.9}
        />
      </MemoryRouter>
    );

  test('is collapsed by default and makes zero API calls on mount or parameter edits', () => {
    renderSimulator();

    const toggleBtn = screen.getByRole('button', { name: 'Open Simulator' });
    expect(toggleBtn).toHaveAttribute('aria-expanded', 'false');
    expect(mockedSimulateSrsWorkload).not.toHaveBeenCalled();

    fireEvent.click(toggleBtn);
    expect(screen.getByRole('button', { name: 'Hide Simulator' })).toHaveAttribute(
      'aria-expanded',
      'true'
    );

    fireEvent.change(screen.getAllByLabelText(/Days \(90\)/i)[0], { target: { value: '120' } });
    fireEvent.change(screen.getAllByLabelText(/Desired Retention/i)[0], { target: { value: '0.88' } });
    fireEvent.change(screen.getByLabelText('Max Reviews / Day'), { target: { value: '150' } });
    fireEvent.click(screen.getByLabelText('Assume continuous new-card supply from reading'));
    fireEvent.change(screen.getByLabelText('New Cards / Day'), { target: { value: '15' } });

    expect(mockedSimulateSrsWorkload).not.toHaveBeenCalled();
  });

  test('sends includeTradeoffCurve: false on Run Simulation and true on Compare Retention Targets, rendering ChartDataTable', async () => {
    mockedSimulateSrsWorkload
      .mockResolvedValueOnce(sampleSimulationResult)
      .mockResolvedValueOnce({
        ...sampleSimulationResult,
        tradeoffCurve: [
          { desiredRetention: 0.75, avgDailyReviews: 14.2, endMemorizedCards: 180.0, minutesPerDayEstimate: 1.4 },
          { desiredRetention: 0.9, avgDailyReviews: 32.5, endMemorizedCards: 215.4, minutesPerDayEstimate: 3.3 },
        ],
      });

    renderSimulator();
    fireEvent.click(screen.getByRole('button', { name: 'Open Simulator' }));

    fireEvent.click(screen.getByRole('button', { name: 'Run Simulation' }));
    await waitFor(() => {
      expect(mockedSimulateSrsWorkload).toHaveBeenCalledWith(
        expect.objectContaining({
          languageId: 1,
          days: 90,
          desiredRetention: 0.9,
          includeTradeoffCurve: false,
        })
      );
    });

    expect(await screen.findByText(/Avg 32\.5\/day/)).toBeInTheDocument();
    expect(screen.getByText('View data table: Simulated daily SRS workload')).toBeInTheDocument();
    expect(screen.queryByText('View data table: Retention vs workload tradeoff')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Compare Retention Targets (75%–95%)' }));
    await waitFor(() => {
      expect(mockedSimulateSrsWorkload).toHaveBeenLastCalledWith(
        expect.objectContaining({
          includeTradeoffCurve: true,
        })
      );
    });

    expect(await screen.findByText('View data table: Retention vs workload tradeoff')).toBeInTheDocument();
  });

  test('handles HTTP 503 ApiError cleanly', async () => {
    mockedSimulateSrsWorkload.mockRejectedValue(new ApiError('Service Unavailable', 503));

    renderSimulator();
    fireEvent.click(screen.getByRole('button', { name: 'Open Simulator' }));
    fireEvent.click(screen.getByRole('button', { name: 'Run Simulation' }));

    expect(
      await screen.findByText('Simulation server is currently busy. Please wait a moment and try again.')
    ).toBeInTheDocument();
  });

  test('displays the workload time estimate even when every card is new', async () => {
    mockedSimulateSrsWorkload.mockResolvedValue({
      averageDailyReviews: 0,
      peakDailyReviews: 0,
      minutesPerDayEstimate: 10,
      dailyProjection: [{ dayIndex: 0, date: '2026-11-25', reviews: 0, newCards: 20, memorizedCards: 20 }],
    });
    renderSimulator();
    fireEvent.click(screen.getByRole('button', { name: 'Open Simulator' }));
    fireEvent.click(screen.getByRole('button', { name: 'Run Simulation' }));

    expect(await screen.findByText('(~10.0 min/day)')).toBeInTheDocument();
  });

  test('keeps New Cards / Day enabled while unlimitedNewCards is on and sends updated newCardsPerDay', async () => {
    mockedSimulateSrsWorkload.mockResolvedValue(sampleSimulationResult);
    renderSimulator();
    fireEvent.click(screen.getByRole('button', { name: 'Open Simulator' }));

    const continuousSwitch = screen.getByLabelText('Assume continuous new-card supply from reading');
    const newCardsInput = screen.getByLabelText('New Cards / Day') as HTMLInputElement;
    expect(continuousSwitch).toBeChecked();
    expect(newCardsInput).toBeEnabled();

    fireEvent.change(newCardsInput, { target: { value: '35' } });
    fireEvent.blur(newCardsInput);
    fireEvent.click(screen.getByRole('button', { name: 'Run Simulation' }));

    await waitFor(() => {
      expect(mockedSimulateSrsWorkload).toHaveBeenCalledWith(
        expect.objectContaining({
          newCardsPerDay: 35,
          unlimitedNewCards: true,
        })
      );
    });
  });

  test('allows typing multi-digit Days (180) and decimal Desired Retention (0.85) without mid-keystroke snapping', async () => {
    mockedSimulateSrsWorkload.mockResolvedValue(sampleSimulationResult);
    renderSimulator();
    fireEvent.click(screen.getByRole('button', { name: 'Open Simulator' }));

    const daysInput = screen.getByRole('spinbutton', { name: /Days \(/i }) as HTMLInputElement;
    const retentionInput = screen.getByRole('spinbutton', { name: /Desired Retention/i }) as HTMLInputElement;

    fireEvent.change(daysInput, { target: { value: '' } });
    expect(daysInput.value).toBe('');
    fireEvent.change(daysInput, { target: { value: '1' } });
    expect(daysInput.value).toBe('1');
    fireEvent.change(daysInput, { target: { value: '18' } });
    expect(daysInput.value).toBe('18');
    fireEvent.change(daysInput, { target: { value: '180' } });
    expect(daysInput.value).toBe('180');
    fireEvent.blur(daysInput);
    expect(daysInput.value).toBe('180');

    fireEvent.change(retentionInput, { target: { value: '' } });
    expect(retentionInput.value).toBe('');
    fireEvent.change(retentionInput, { target: { value: '0' } });
    expect(retentionInput.value).toBe('0');
    fireEvent.change(retentionInput, { target: { value: '0.8' } });
    expect(retentionInput.value).toBe('0.8');
    fireEvent.change(retentionInput, { target: { value: '0.85' } });
    expect(retentionInput.value).toBe('0.85');
    fireEvent.blur(retentionInput);
    expect(retentionInput.value).toBe('0.85');

    fireEvent.click(screen.getByRole('button', { name: 'Run Simulation' }));
    await waitFor(() => {
      expect(mockedSimulateSrsWorkload).toHaveBeenCalledWith(
        expect.objectContaining({
          days: 180,
          desiredRetention: 0.85,
        })
      );
    });
  });

  test('assigns distinct DOM IDs to sliders and number inputs with zero duplicate IDs', () => {
    const { container } = renderSimulator();
    fireEvent.click(screen.getByRole('button', { name: 'Open Simulator' }));

    const daysRange = screen.getByLabelText('Days slider');
    const daysNumber = screen.getByRole('spinbutton', { name: /Days \(/i });
    expect(daysRange).toHaveAttribute('type', 'range');
    expect(daysNumber).toHaveAttribute('type', 'number');
    expect(daysRange.id).not.toBe('');
    expect(daysNumber.id).not.toBe('');
    expect(daysRange.id).not.toBe(daysNumber.id);

    const retentionRange = screen.getByLabelText('Desired retention slider');
    const retentionNumber = screen.getByRole('spinbutton', { name: /Desired Retention/i });
    expect(retentionRange).toHaveAttribute('type', 'range');
    expect(retentionNumber).toHaveAttribute('type', 'number');
    expect(retentionRange.id).not.toBe('');
    expect(retentionNumber.id).not.toBe('');
    expect(retentionRange.id).not.toBe(retentionNumber.id);

    const allIds = Array.from(container.querySelectorAll('[id]')).map((el) => el.id);
    expect(new Set(allIds).size).toBe(allIds.length);
  });
});

describe('SrsReviewsHistoryChart', () => {
  afterEach(() => {
    cleanup();
  });

  const makeHistory = (
    overrides?: Partial<NonNullable<SrsDetailedStats['reviewsHistory']>>
  ): NonNullable<SrsDetailedStats['reviewsHistory']> => ({
    bucketType: 'day',
    daysStudied: 2,
    totalDays: 30,
    percentDaysStudied: 6.7,
    totalReviews: 25,
    avgPerCalendarDay: 0.8,
    avgPerStudyDay: 12.5,
    totalDurationMs: 180_000,
    timedReviewsCount: 25,
    avgDurationPerStudyDayMs: 90_000,
    avgMsPerTimedReview: 7_200,
    buckets: [
      {
        date: '2026-11-27',
        label: 'Nov 27',
        learning: 2,
        relearning: 1,
        young: 5,
        mature: 4,
        readingCredit: 1,
        total: 12,
        cumulative: 12,
        durationMs: 84_000,
        timedCount: 12,
      },
      {
        date: '2026-11-28',
        label: 'Nov 28',
        learning: 3,
        relearning: 0,
        young: 6,
        mature: 4,
        readingCredit: 2,
        total: 13,
        cumulative: 25,
        durationMs: 96_000,
        timedCount: 13,
      },
    ],
    ...overrides,
  });

  test('switches between Reviews and Time mode and disables review-only switches in Time mode', () => {
    render(<SrsReviewsHistoryChart history={makeHistory()} />);

    const reviewsBtn = screen.getByRole('button', { name: 'Reviews' });
    const timeBtn = screen.getByRole('button', { name: 'Time' });
    const cumulativeSwitch = screen.getByLabelText('Cumulative');
    const creditsSwitch = screen.getByLabelText('Reading credits');

    expect(reviewsBtn).toHaveAttribute('aria-pressed', 'true');
    expect(timeBtn).toHaveAttribute('aria-pressed', 'false');
    expect(cumulativeSwitch).toBeEnabled();
    expect(creditsSwitch).toBeEnabled();

    fireEvent.click(timeBtn);

    expect(reviewsBtn).toHaveAttribute('aria-pressed', 'false');
    expect(timeBtn).toHaveAttribute('aria-pressed', 'true');
    expect(cumulativeSwitch).toBeDisabled();
    expect(creditsSwitch).toBeDisabled();
    expect(screen.queryByText('No review timing data recorded in this period yet.')).not.toBeInTheDocument();

    fireEvent.click(reviewsBtn);

    expect(reviewsBtn).toHaveAttribute('aria-pressed', 'true');
    expect(cumulativeSwitch).toBeEnabled();
    expect(creditsSwitch).toBeEnabled();
  });

  test('renders empty timing state when timedReviewsCount is 0', () => {
    render(
      <SrsReviewsHistoryChart
        history={makeHistory({
          totalDurationMs: 0,
          timedReviewsCount: 0,
          avgDurationPerStudyDayMs: 0,
          avgMsPerTimedReview: null,
          buckets: [
            {
              date: '2026-11-28',
              label: 'Nov 28',
              learning: 2,
              relearning: 0,
              young: 3,
              mature: 1,
              readingCredit: 0,
              total: 6,
              cumulative: 6,
              durationMs: 0,
              timedCount: 0,
            },
          ],
        })}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: 'Time' }));
    expect(screen.getByText('No review timing data recorded in this period yet.')).toBeInTheDocument();
  });
});

describe('SrsLeechesPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockedBurySrsCard.mockResolvedValue({});
    mockedSuspendSrsCard.mockResolvedValue({});
    mockedUnsuspendSrsCard.mockResolvedValue({});
  });

  afterEach(() => {
    cleanup();
  });

  test('inspects a leech card and executes Bury, Suspend, and Unsuspend actions without triggering inspect', async () => {
    const onInspectCard = vi.fn();
    const onChanged = vi.fn();

    render(
      <SrsLeechesPanel
        leechThreshold={8}
        onInspectCard={onInspectCard}
        onChanged={onChanged}
        leeches={[
          {
            srsCardReviewId: 501,
            wordId: 901,
            term: 'efímero',
            translation: 'ephemeral',
            lapseCount: 10,
            wordStatus: 2,
            difficulty: 8.6,
            isSuspended: false,
          },
          {
            srsCardReviewId: 502,
            wordId: 902,
            term: 'tenaz',
            translation: 'tenacious',
            lapseCount: 9,
            wordStatus: 3,
            difficulty: 7.9,
            isSuspended: true,
          },
        ]}
      />
    );

    fireEvent.click(screen.getByRole('button', { name: /efímero/i }));
    expect(onInspectCard).toHaveBeenCalledTimes(1);
    expect(onInspectCard).toHaveBeenCalledWith(501);

    fireEvent.click(screen.getByRole('button', { name: 'Bury' }));
    await waitFor(() => expect(mockedBurySrsCard).toHaveBeenCalledWith(501));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(onInspectCard).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('button', { name: 'Suspend' }));
    await waitFor(() => expect(mockedSuspendSrsCard).toHaveBeenCalledWith(501));
    expect(onChanged).toHaveBeenCalledTimes(2);
    expect(onInspectCard).toHaveBeenCalledTimes(1);

    fireEvent.click(screen.getByRole('button', { name: 'Unsuspend' }));
    await waitFor(() => expect(mockedUnsuspendSrsCard).toHaveBeenCalledWith(502));
    expect(onChanged).toHaveBeenCalledTimes(3);
    expect(onInspectCard).toHaveBeenCalledTimes(1);
  });
});

describe('SrsTodaySummaryCard', () => {
  afterEach(() => {
    cleanup();
  });

  test('renders singular "1 review", partial timing wording, and non-color retention cues', () => {
    const { rerender } = render(
      <SrsTodaySummaryCard
        desiredRetention={0.9}
        today={{
          reviewsCount: 1,
          uniqueCardsCount: 1,
          learnReviews: 0,
          relearnReviews: 0,
          youngReviews: 1,
          matureReviews: 0,
          passedGraduated: 1,
          failedGraduated: 0,
          trueRetentionPct: 100,
          cardsMaturedToday: 0,
          totalDurationMs: 8_000,
          timedReviewsCount: 1,
          avgDurationMs: 8_000,
        }}
      />
    );

    expect(screen.getByText('Studied 1 review in 8s (8.0s/card)')).toBeInTheDocument();
    expect(screen.getByText('100.0%')).toBeInTheDocument();
    expect(screen.getByText('(Above target)')).toBeInTheDocument();
    expect(screen.getByText('✓')).toBeInTheDocument();

    rerender(
      <SrsTodaySummaryCard
        desiredRetention={0.9}
        today={{
          reviewsCount: 10,
          uniqueCardsCount: 9,
          learnReviews: 2,
          relearnReviews: 1,
          youngReviews: 4,
          matureReviews: 3,
          passedGraduated: 6,
          failedGraduated: 1,
          trueRetentionPct: 88.0,
          cardsMaturedToday: 1,
          totalDurationMs: 42_000,
          timedReviewsCount: 6,
          avgDurationMs: 7_000,
        }}
      />
    );

    expect(screen.getByText('Studied 10 reviews · 42s across 6 timed (7.0s/card)')).toBeInTheDocument();
    expect(screen.getByText('(Near target)')).toBeInTheDocument();
    expect(screen.getByText('~')).toBeInTheDocument();

    rerender(
      <SrsTodaySummaryCard
        desiredRetention={0.9}
        today={{
          reviewsCount: 5,
          uniqueCardsCount: 5,
          learnReviews: 0,
          relearnReviews: 0,
          youngReviews: 3,
          matureReviews: 2,
          passedGraduated: 4,
          failedGraduated: 1,
          trueRetentionPct: 80.0,
          cardsMaturedToday: 0,
          totalDurationMs: 0,
          timedReviewsCount: 0,
          avgDurationMs: null,
        }}
      />
    );

    expect(screen.getByText("No timing data for today's reviews yet")).toBeInTheDocument();
    expect(screen.getByText('(Below target)')).toBeInTheDocument();
    expect(screen.getByText('↓')).toBeInTheDocument();
  });
});
