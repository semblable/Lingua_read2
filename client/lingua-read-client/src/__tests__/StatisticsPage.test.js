import React from 'react';
import { render, screen, fireEvent, within } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import '@testing-library/jest-dom';

const baseHookValue = {
  stats: {
    totalWords: 100,
    knownWords: 30,
    learningWords: 70,
    totalBooks: 1,
    finishedBooks: 0,
    lastActivity: null,
    totalLanguages: 1,
    languageStatistics: [
      {
        languageId: 1,
        languageName: 'French',
        languageCode: 'fr',
        wordCount: 100,
        knownWords: 30,
        learningWords: 70,
        totalWordsRead: 200,
        totalSecondsListened: 120,
        totalTextsCompleted: 0,
        bookCount: 1,
        finishedBookCount: 0,
        cefrLevel: 'A1',
        nextCefrLevel: 'A2',
        knownWordsToNextLevel: 600,
        bandProgressPercent: 30,
        isCefrApproximate: false
      }
    ]
  },
  readingActivity: {
    totalWordsRead: 200,
    activityByDate: [],
    activityByLanguage: [{ languageId: 1, languageName: 'French', totalWords: 200 }]
  },
  listeningActivity: {
    totalListeningSeconds: 120,
    listeningByDate: [],
    listeningByLanguage: [{ languageId: 1, languageName: 'French', totalSeconds: 120 }]
  },
  knownWordsActivity: {
    totalKnownWords: 30,
    knownWordsByDate: [],
    knownWordsByLanguage: []
  },
  previousReadingActivity: { totalWordsRead: 0, activityByDate: [], activityByLanguage: [] },
  previousListeningActivity: {
    totalListeningSeconds: 0,
    listeningByDate: [],
    listeningByLanguage: []
  },
  previousKnownWordsActivity: {
    totalKnownWords: 0,
    knownWordsByDate: [],
    knownWordsByLanguage: []
  },
  loading: false,
  loadingActivity: false,
  error: '',
  networkStatus: 'connected',
  refetchAll: vi.fn(),
  refetchActivity: vi.fn()
};

const mockHookFn = vi.fn(() => baseHookValue);

const baseSrsHookValue = {
  data: {
    todayDate: '2026-11-28',
    range: '1m',
    desiredRetention: 0.9,
    today: {
      reviewsCount: 10,
      uniqueCardsCount: 8,
      learnReviews: 2,
      relearnReviews: 0,
      youngReviews: 5,
      matureReviews: 3,
      passedGraduated: 7,
      failedGraduated: 1,
      trueRetentionPct: 87.5,
      cardsMaturedToday: 1,
      totalDurationMs: 60000,
      timedReviewsCount: 10,
      avgDurationMs: 6000
    },
    cardCounts: {
      new: 5,
      learning: 3,
      relearning: 1,
      young: 10,
      mature: 20,
      buried: 0,
      suspendedManual: 0,
      suspendedLeech: 0,
      suspendedByStatus: 0,
      totalActive: 39,
      totalAll: 39
    },
    futureDue: { horizonDays: 30, averagePerDay: 4, dueTomorrow: 5, overdueTotal: 0, dueBeyondHorizonCount: 10, days: [] },
    reviewsHistory: {
      bucketType: 'day',
      daysStudied: 5,
      totalDays: 30,
      percentDaysStudied: 16.7,
      totalReviews: 40,
      avgPerCalendarDay: 1.3,
      avgPerStudyDay: 8,
      totalDurationMs: 240000,
      timedReviewsCount: 40,
      avgDurationPerStudyDayMs: 48000,
      avgMsPerTimedReview: 6000,
      buckets: []
    },
    calendarHeatmap: {
      selectedYear: null,
      availableYears: [2026],
      currentStreak: 2,
      longestStreak: 5,
      dailyAverage: 4.5,
      percentDaysLearned: 25,
      days: [{ date: '2026-11-28', reviewCount: 10, durationMs: 60000 }]
    },
    answerButtons: {
      learning: { again: 1, hard: 0, good: 3, easy: 0, total: 4, passed: 3, passRatePct: 75 },
      relearning: { again: 0, hard: 0, good: 0, easy: 0, total: 0, passed: 0, passRatePct: null },
      young: { again: 1, hard: 1, good: 6, easy: 1, total: 9, passed: 8, passRatePct: 88.9 },
      mature: { again: 0, hard: 1, good: 8, easy: 2, total: 11, passed: 11, passRatePct: 100 }
    },
    trueRetention: { targetRetentionPct: 90, periods: [], trend: [], byWordStatus: [] },
    reviewIntervals: { graduatedCardCount: 30, averageDays: 14, medianDays: 10, p95Days: 45, maxDays: 60, buckets: [] },
    hourlyBreakdown: [],
    addedCards: { totalAdded: 39, avgPerDay: 1.3, buckets: [] },
    fsrs: {
      estimatedKnowledge: {
        totalMemorizedCards: 25,
        learningMemorizedCards: 2,
        youngMemorizedCards: 8,
        matureMemorizedCards: 15,
        reviewedCardCount: 34,
        estimatedCardCount: 0,
        averageRetrievabilityPct: 91,
        reviewBurdenPerDay: 5.5,
        desiredRetention: 0.9,
        usingCustomWeights: false
      },
      difficulty: { measuredCardCount: 34, unmeasuredCardCount: 0, average: 5, median: 5, buckets: [] },
      stability: { measuredCardCount: 34, unmeasuredCardCount: 0, averageDays: 15, medianDays: 12, buckets: [] },
      retrievability: { cardCount: 34, estimatedCardCount: 0, averagePct: 91, buckets: [] }
    },
    leeches: [],
    leechThreshold: 8,
    cardsMaturedThisWeek: 2
  },
  loading: false,
  error: '',
  refetch: vi.fn()
};

const mockSrsHookFn = vi.fn(() => baseSrsHookValue);

vi.mock('../hooks/useStatisticsData', () => ({
  default: (...args) => mockHookFn(...args),
  useStatisticsData: (...args) => mockHookFn(...args)
}));

vi.mock('../hooks/useSrsStatisticsData', () => ({
  default: (...args) => mockSrsHookFn(...args),
  useSrsStatisticsData: (...args) => mockSrsHookFn(...args)
}));

vi.mock('../utils/api', () => ({
  API_URL: 'http://localhost/api'
}));

import Statistics from '../pages/Statistics';

const LocationProbe = () => {
  const location = useLocation();
  return (
    <>
      <div data-testid="location-search">{location.search}</div>
      <div data-testid="location-state">{location.state === null ? 'null' : JSON.stringify(location.state)}</div>
    </>
  );
};

const renderStatistics = (initialEntries = ['/statistics']) =>
  render(
    <MemoryRouter
      initialEntries={initialEntries}
      future={{ v7_startTransition: true, v7_relativeSplatPath: true }}
    >
      <Statistics />
      <LocationProbe />
    </MemoryRouter>
  );

describe('Statistics page', () => {
  beforeEach(() => {
    mockHookFn.mockReset();
    mockHookFn.mockReturnValue(baseHookValue);
    mockSrsHookFn.mockReset();
    mockSrsHookFn.mockReturnValue(baseSrsHookValue);
    baseHookValue.refetchAll.mockClear();
    baseHookValue.refetchActivity.mockClear();
    baseSrsHookValue.refetch.mockClear();
  });

  test('renders the reading loading state inside the selected tab panel', () => {
    mockHookFn.mockReturnValue({ ...baseHookValue, loading: true });
    renderStatistics();

    const tabs = screen.getByRole('tablist', { name: 'Statistics sections' });
    expect(within(tabs).getByRole('tab', { name: 'Reading & Vocabulary' })).toHaveAttribute('aria-selected', 'true');
    expect(within(tabs).getByRole('tab', { name: 'SRS / Flashcards' })).toBeEnabled();
    const readingPanel = screen.getByRole('tabpanel', { name: 'Reading & Vocabulary' });
    expect(within(readingPanel).getByRole('status')).toHaveTextContent('Loading your statistics...');
  });

  test('renders the main content when data is loaded', () => {
    renderStatistics();
    expect(screen.getByText('Statistics')).toBeInTheDocument();
    // "All Languages" appears both as the page header (selectedLanguageName) and
    // as an option label in StatsFilters; both is correct.
    expect(screen.getAllByText('All Languages').length).toBeGreaterThan(0);
  });

  test('renders the error banner with a retry button when the hook reports an error', () => {
    mockHookFn.mockReturnValue({ ...baseHookValue, error: 'Failed to load' });
    renderStatistics();
    expect(screen.getByText('Error Loading Statistics')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Retry/i }));
    expect(baseHookValue.refetchAll).toHaveBeenCalledTimes(1);
  });

  test('renders the disconnected banner when networkStatus is "error"', () => {
    mockHookFn.mockReturnValue({ ...baseHookValue, networkStatus: 'error' });
    renderStatistics();
    expect(screen.getByText(/Unable to connect to server/i)).toBeInTheDocument();
  });

  test('renders the "no statistics" empty state when there are no languages', () => {
    // buildLanguageStats merges stats.languageStatistics with activity-by-language
    // sources, so all of them must be empty for the empty state to render.
    mockHookFn.mockReturnValue({
      ...baseHookValue,
      stats: { ...baseHookValue.stats, languageStatistics: [] },
      readingActivity: { totalWordsRead: 0, activityByDate: [], activityByLanguage: [] },
      listeningActivity: {
        totalListeningSeconds: 0,
        listeningByDate: [],
        listeningByLanguage: []
      },
      knownWordsActivity: {
        totalKnownWords: 0,
        knownWordsByDate: [],
        knownWordsByLanguage: []
      }
    });
    renderStatistics();
    expect(screen.getByText('No Statistics Available')).toBeInTheDocument();

    // The empty state used to offer "Initialize Languages", which POSTed to
    // /admin/initialize-languages — an endpoint that does not exist on the server. The 404 was
    // swallowed into console.error, so the one actionable control on a new user's screen did
    // nothing. It now links to the page that can actually help.
    expect(screen.queryByRole('button', { name: /Initialize Languages/i })).not.toBeInTheDocument();
    const manageLink = screen.getByRole('link', { name: /Manage languages/i });
    expect(manageLink).toHaveAttribute('href', '/settings/languages');
  });

  test('mounts the SRS tab when navigated to /statistics?tab=srs&languageId=1', () => {
    renderStatistics(['/statistics?tab=srs&languageId=1']);

    const srsTab = screen.getByRole('tab', { name: 'SRS / Flashcards' });
    const readingTab = screen.getByRole('tab', { name: 'Reading & Vocabulary' });
    expect(srsTab).toHaveAttribute('aria-selected', 'true');
    expect(readingTab).toHaveAttribute('aria-selected', 'false');

    expect(mockSrsHookFn).toHaveBeenCalledWith(
      expect.objectContaining({ languageId: '1', range: '1m' })
    );
    expect(screen.getByLabelText('Select SRS timeframe')).toBeInTheDocument();
    expect(screen.getByText("Today's Summary")).toBeInTheDocument();
    expect(screen.getByText('Review Calendar')).toBeInTheDocument();
  });

  test('updates query params cleanly when switching between Reading and SRS tabs', () => {
    renderStatistics(['/statistics?languageId=1']);

    expect(mockSrsHookFn).not.toHaveBeenCalled();
    expect(screen.getByTestId('location-search')).toHaveTextContent('?languageId=1');

    fireEvent.click(screen.getByRole('tab', { name: 'SRS / Flashcards' }));
    expect(screen.getByTestId('location-search')).toHaveTextContent('?languageId=1&tab=srs');
    expect(mockSrsHookFn).toHaveBeenCalledWith(
      expect.objectContaining({ languageId: '1', range: '1m' })
    );
    expect(screen.getByText("Today's Summary")).toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'Reading & Vocabulary' }));
    expect(screen.getByTestId('location-search')).toHaveTextContent('?languageId=1');
    expect(screen.queryByText("Today's Summary")).not.toBeInTheDocument();
  });

  test('supports ArrowRight, ArrowLeft, Home, and End keyboard navigation on #stats-tab-reading and #stats-tab-srs', () => {
    renderStatistics(['/statistics']);

    const readingTab = document.getElementById('stats-tab-reading');
    const srsTab = document.getElementById('stats-tab-srs');
    expect(readingTab).toBeInTheDocument();
    expect(srsTab).toBeInTheDocument();

    expect(readingTab).toHaveAttribute('aria-selected', 'true');
    expect(readingTab).toHaveAttribute('aria-controls', 'stats-tabpanel-reading');
    expect(readingTab).toHaveAttribute('tabindex', '0');
    expect(srsTab).toHaveAttribute('aria-selected', 'false');
    expect(srsTab).toHaveAttribute('aria-controls', 'stats-tabpanel-srs');
    expect(srsTab).toHaveAttribute('tabindex', '-1');
    expect(screen.getByRole('tabpanel')).toHaveAttribute('id', 'stats-tabpanel-reading');

    readingTab.focus();
    fireEvent.keyDown(readingTab, { key: 'ArrowRight' });

    expect(srsTab).toHaveFocus();
    expect(srsTab).toHaveAttribute('aria-selected', 'true');
    expect(srsTab).toHaveAttribute('tabindex', '0');
    expect(readingTab).toHaveAttribute('aria-selected', 'false');
    expect(readingTab).toHaveAttribute('tabindex', '-1');
    expect(screen.getByRole('tabpanel')).toHaveAttribute('id', 'stats-tabpanel-srs');
    expect(screen.getByText("Today's Summary")).toBeInTheDocument();

    fireEvent.keyDown(srsTab, { key: 'ArrowLeft' });
    expect(readingTab).toHaveFocus();
    expect(readingTab).toHaveAttribute('aria-selected', 'true');
    expect(readingTab).toHaveAttribute('tabindex', '0');
    expect(srsTab).toHaveAttribute('aria-selected', 'false');
    expect(srsTab).toHaveAttribute('tabindex', '-1');
    expect(screen.getByRole('tabpanel')).toHaveAttribute('id', 'stats-tabpanel-reading');

    fireEvent.keyDown(readingTab, { key: 'End' });
    expect(srsTab).toHaveFocus();
    expect(srsTab).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tabpanel')).toHaveAttribute('id', 'stats-tabpanel-srs');

    fireEvent.keyDown(srsTab, { key: 'Home' });
    expect(readingTab).toHaveFocus();
    expect(readingTab).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tabpanel')).toHaveAttribute('id', 'stats-tabpanel-reading');
  });

  test('keeps keyboard focus on the tabs when switching to reading while it is loading', () => {
    mockHookFn.mockReturnValue({ ...baseHookValue, loading: true });
    renderStatistics(['/statistics?tab=srs']);

    const readingTab = screen.getByRole('tab', { name: 'Reading & Vocabulary' });
    const srsTab = screen.getByRole('tab', { name: 'SRS / Flashcards' });
    srsTab.focus();
    fireEvent.keyDown(srsTab, { key: 'ArrowLeft' });

    expect(readingTab).toHaveFocus();
    expect(readingTab).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tabpanel', { name: 'Reading & Vocabulary' })).toHaveTextContent('Loading your statistics...');

    fireEvent.keyDown(readingTab, { key: 'ArrowRight' });

    expect(srsTab).toHaveFocus();
    expect(srsTab).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('tabpanel', { name: 'SRS / Flashcards' })).toHaveTextContent("Today's Summary");
  });

  test('preserves ?tab=srs&languageId=1 when handling location.state.refreshStats', () => {
    renderStatistics([
      {
        pathname: '/statistics',
        search: '?tab=srs&languageId=1',
        state: { refreshStats: true }
      }
    ]);

    expect(baseHookValue.refetchAll).toHaveBeenCalledTimes(1);
    expect(screen.getByTestId('location-search')).toHaveTextContent('?tab=srs&languageId=1');
    expect(screen.getByTestId('location-state')).toHaveTextContent('null');
    expect(screen.getByRole('tab', { name: 'SRS / Flashcards' })).toHaveAttribute('aria-selected', 'true');
  });

  test('renders languageId 2 cleanly in the language dropdown on direct /statistics?tab=srs&languageId=2 before Reading stats finish loading', () => {
    mockHookFn.mockReturnValue({
      ...baseHookValue,
      stats: null,
      readingActivity: null,
      listeningActivity: null,
      knownWordsActivity: null,
      loading: true
    });

    renderStatistics(['/statistics?tab=srs&languageId=2']);

    expect(screen.queryByText(/Loading your statistics/i)).not.toBeInTheDocument();
    const languageSelect = screen.getByLabelText('Select language');
    expect(languageSelect).toBeEnabled();
    expect(languageSelect).toHaveValue('2');
    expect(within(languageSelect).getByRole('option', { name: 'Selected Language' })).toHaveValue('2');
    expect(screen.getByRole('button', { name: 'Clear filter' })).toBeInTheDocument();
    expect(screen.getByText("Today's Summary")).toBeInTheDocument();
  });
});
