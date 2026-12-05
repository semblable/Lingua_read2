import { describe, test, expect, beforeEach, afterEach, vi } from 'vitest';
import { render, screen, cleanup, waitFor, fireEvent, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';

// Mock the whole api surface so Home + its children don't hit real endpoints.
vi.mock('../utils/api', () => ({
  getDashboard: vi.fn(),
  getRecentTexts: vi.fn(),
  getSrsStats: vi.fn(),
  getGoals: vi.fn(),
  getText: vi.fn(),
  getTexts: vi.fn(),
}));

// Stub LanguageDashboardCard: these tests assert which languages Home renders
// and in what order, not how a card looks.
vi.mock('../components/dashboard/LanguageDashboardCard', () => ({
  default: ({ lang }: { lang: { languageId: number; languageName: string } }) => (
    <div data-testid={`lang-card-${lang.languageId}`}>{lang.languageName}</div>
  ),
}));

// Stub GoalsCard so we can assert which `defaultLanguageId` Home passes in —
// it should be the user's most-active language, not the dashboard's first.
vi.mock('../components/goals/GoalsCard', () => ({
  default: ({ defaultLanguageId }: { defaultLanguageId?: number | null }) => (
    <div data-testid="goals-card" data-default-lang={defaultLanguageId ?? ''} />
  ),
}));

import {
  getDashboard,
  getGoals,
  getRecentTexts,
  getSrsStats,
  getText,
  getTexts,
} from '../utils/api';
import Home from '../pages/Home';

const mockedGetDashboard = vi.mocked(getDashboard);
const mockedGetRecentTexts = vi.mocked(getRecentTexts);
const mockedGetSrsStats = vi.mocked(getSrsStats);
const mockedGetGoals = vi.mocked(getGoals);
const mockedGetText = vi.mocked(getText);
const mockedGetTexts = vi.mocked(getTexts);

const renderHome = () =>
  render(
    <MemoryRouter>
      <Home />
    </MemoryRouter>
  );

beforeEach(() => {
  vi.clearAllMocks();
  // Default: empty everything — Home should fall into the onboarding path.
  mockedGetDashboard.mockResolvedValue({
    totalKnownWords: 0,
    totalWordsReadWeek: 0,
    totalListeningSecondsWeek: 0,
    totalLanguages: 0,
    languages: [],
  } as unknown as Awaited<ReturnType<typeof getDashboard>>);
  mockedGetRecentTexts.mockResolvedValue([] as unknown as Awaited<ReturnType<typeof getRecentTexts>>);
  mockedGetSrsStats.mockResolvedValue({ dueCount: 0 } as unknown as Awaited<ReturnType<typeof getSrsStats>>);
  mockedGetGoals.mockResolvedValue([] as unknown as Awaited<ReturnType<typeof getGoals>>);
  mockedGetTexts.mockResolvedValue([] as unknown as Awaited<ReturnType<typeof getTexts>>);
  mockedGetText.mockResolvedValue({
    textId: 99,
    title: 'Recent',
    totalWords: 100,
    knownWords: 80,
  } as unknown as Awaited<ReturnType<typeof getText>>);
});

afterEach(() => cleanup());

describe('Home (integration)', () => {
  test('shows the onboarding takeover when the user has no languages and no recent texts', async () => {
    renderHome();
    await waitFor(() => expect(screen.getByTestId('onboarding-home')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: /Add a book/i })).toHaveAttribute(
      'href',
      '/books/create'
    );
  });

  test('fires all four dashboard fetches in parallel on mount', async () => {
    renderHome();
    // React's dev double-invoke (when enabled by the test env) can fire the
    // effect twice — we only care that each endpoint was contacted at least once.
    await waitFor(() => expect(mockedGetDashboard).toHaveBeenCalled());
    expect(mockedGetRecentTexts).toHaveBeenCalled();
    expect(mockedGetSrsStats).toHaveBeenCalled();
    expect(mockedGetGoals).toHaveBeenCalled();
  });

  test('resumes an unfinished recent lesson when a completed one has no successor', async () => {
    mockedGetRecentTexts.mockResolvedValue([
      { textId: 7, title: 'Finished episode', isAudioLesson: true, isFinished: true, totalWords: 1200 },
      { textId: 8, title: 'Unfinished book part', isFinished: false, totalWords: 2000 },
    ]);

    renderHome();

    const card = await screen.findByTestId('continue-card');
    expect(within(card).getByRole('heading', { name: 'Unfinished book part' })).toBeVisible();
    expect(within(card).getByRole('button', { name: 'Resume' })).toHaveAttribute('href', '/texts/8');
    expect(within(await screen.findByTestId('more-to-resume')).getByText('Completed')).toBeVisible();
  });

  test('renders the command-center sections when the user has languages', async () => {
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 5432,
      totalWordsReadWeek: 1234,
      totalListeningSecondsWeek: 600,
      totalLanguages: 1,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 5432,
          totalWords: 9000,
          cefrLevel: 'B1',
          nextCefrLevel: 'B2',
          knownWordsToNextLevel: 1000,
          bandProgressPercent: 50,
          isCefrApproximate: false,
          todayWordsRead: 120,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 4,
          last14DaysWords: [],
          continueReadingTextId: 7,
          lastActivityAt: '2026-05-25',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    mockedGetRecentTexts.mockResolvedValue([
      {
        textId: 7,
        title: 'Una historia',
        languageName: 'Spanish',
        isAudioLesson: false,
      },
    ] as unknown as Awaited<ReturnType<typeof getRecentTexts>>);
    mockedGetSrsStats.mockResolvedValue({ dueCount: 12 } as unknown as Awaited<ReturnType<typeof getSrsStats>>);

    renderHome();

    // Hero greeting (any time-of-day) eventually appears once dashboard data lands.
    await waitFor(() =>
      expect(screen.getByRole('heading', { level: 1 })).toBeInTheDocument()
    );

    // Quick stats row hydrates with formatted values.
    await waitFor(() => expect(screen.getByText('5,432')).toBeInTheDocument());
    expect(screen.getByText('1,234')).toBeInTheDocument();

    // The review action hands off a bounded session size.
    expect(await screen.findByRole('button', { name: /Review up to 12 cards/ })).toHaveAttribute('href', '/srs?limit=12');

    // Continue learning card renders with the most-recent text title.
    expect(await screen.findByText('Una historia')).toBeInTheDocument();

    // Languages strip mirrors the one language back.
    expect(screen.getByTestId('lang-card-1')).toHaveTextContent('Spanish');

    // One header menu exposes every import route.
    expect(screen.getByTestId('quick-add-card')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Add content/ }));
    expect(screen.getByRole('link', { name: /Add book/i })).toHaveAttribute(
      'href',
      '/books/create'
    );

    // The review count is no longer repeated in a banner and a hero alert.
    expect(screen.queryByTestId('next-action-card')).not.toBeInTheDocument();
    expect(screen.queryByTestId('hero-chip-srs')).not.toBeInTheDocument();
  });

  test('shows today reviewable workload and backlog breakdown instead of raw untouched dueCount', async () => {
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 1200,
      totalWordsReadWeek: 450,
      totalListeningSecondsWeek: 0,
      totalLanguages: 1,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 1200,
          totalWords: 4000,
          knownWordsToNextLevel: 500,
          todayWordsRead: 100,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 2,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-05-25',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    mockedGetSrsStats.mockResolvedValue({
      dueCount: 2600,
      reviewableCount: 25,
      dueLearningCount: 0,
      dueReviewCount: 5,
      dueNewCount: 2595,
      reviewableReviewCount: 5,
      reviewableNewCount: 20,
      newCardsPausedByReviewLimit: false,
    } as unknown as Awaited<ReturnType<typeof getSrsStats>>);

    renderHome();

    expect(await screen.findByText('25 due')).toBeVisible();
    expect(screen.queryByText('2,600 due')).not.toBeInTheDocument();
    expect(screen.getByTestId('srs-due-breakdown')).toHaveTextContent(
      '5 reviews today · 20 new today · 2,575 saved for later'
    );
    expect(screen.getByRole('button', { name: /Review up to 25 cards/ })).toHaveAttribute('href', '/srs?limit=25');
  });

  test('shows calm backlog summary on Home when today limit is complete and untouched words remain', async () => {
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 1200,
      totalWordsReadWeek: 450,
      totalListeningSecondsWeek: 0,
      totalLanguages: 1,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 1200,
          totalWords: 4000,
          knownWordsToNextLevel: 500,
          todayWordsRead: 100,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 2,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-05-25',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    mockedGetSrsStats.mockResolvedValue({
      dueCount: 2600,
      reviewableCount: 0,
      dueLearningCount: 0,
      dueReviewCount: 0,
      dueNewCount: 2600,
      reviewableReviewCount: 0,
      reviewableNewCount: 0,
      newCardsPausedByReviewLimit: false,
    } as unknown as Awaited<ReturnType<typeof getSrsStats>>);

    renderHome();

    expect(await screen.findByRole('heading', { name: 'No reviews due' })).toBeVisible();
    expect(screen.getByTestId('srs-due-backlog')).toHaveTextContent('2,600 saved words waiting for future sessions.');
  });

  test('derives learning, deferred review, and review-limit pause props for SrsDueWidget on Home', async () => {
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 1200,
      totalWordsReadWeek: 450,
      totalListeningSecondsWeek: 0,
      totalLanguages: 1,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 1200,
          totalWords: 4000,
          knownWordsToNextLevel: 500,
          todayWordsRead: 100,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 2,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-05-25',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    mockedGetSrsStats.mockResolvedValue({
      dueCount: 753,
      reviewableCount: 203,
      dueLearningCount: 3,
      dueReviewCount: 250,
      dueNewCount: 500,
      reviewableReviewCount: 200,
      reviewableNewCount: 0,
      newCardsPausedByReviewLimit: true,
    } as unknown as Awaited<ReturnType<typeof getSrsStats>>);

    renderHome();

    expect(await screen.findByText('203 due')).toBeVisible();
    expect(screen.getByTestId('srs-due-breakdown')).toHaveTextContent(
      '3 learning · 200 reviews today · 50 more reviews queued · 500 saved for later'
    );
    expect(screen.getByTestId('srs-review-limit-note')).toHaveTextContent(
      'Some decks have paused new cards while reviews fill their daily limits.'
    );
  });

  test('falls back gracefully when individual fetches reject', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 100,
      totalWordsReadWeek: 0,
      totalListeningSecondsWeek: 0,
      totalLanguages: 1,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 100,
          totalWords: 500,
          cefrLevel: 'A2',
          nextCefrLevel: 'B1',
          knownWordsToNextLevel: 200,
          bandProgressPercent: 30,
          isCefrApproximate: false,
          todayWordsRead: 0,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 0,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-05-25',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    mockedGetSrsStats.mockRejectedValue(new Error('srs offline'));
    mockedGetGoals.mockRejectedValue(new Error('goals offline'));

    renderHome();

    // Page still renders the languages strip even though two fetches failed.
    await waitFor(() => expect(screen.getByTestId('lang-card-1')).toBeInTheDocument());
    // A failed stats request must remain distinct from a zero due count.
    expect(screen.getByRole('heading', { name: 'Review count unavailable' })).toBeInTheDocument();
    consoleErrorSpy.mockRestore();
  });

  test('keeps the library fallback usable when recent texts fail while other data loads', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 100,
      totalWordsReadWeek: 120,
      totalListeningSecondsWeek: 0,
      totalLanguages: 1,
      languages: [{
        languageId: 1,
        languageName: 'Spanish',
        knownWords: 100,
        totalWords: 500,
        knownWordsToNextLevel: 200,
        todayWordsRead: 120,
        todayListeningSeconds: 0,
        currentReadingStreakDays: 0,
      }],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    mockedGetRecentTexts.mockRejectedValue(new Error('recent texts offline'));

    try {
      renderHome();
      const fallback = await screen.findByTestId('continue-card-empty');
      expect(within(fallback).getByRole('heading', { name: 'Read or listen' })).toBeVisible();
      expect(within(fallback).getByRole('button', { name: 'Open library' })).toHaveAttribute('href', '/library');
      expect(screen.queryByRole('heading', { name: 'No recent texts' })).not.toBeInTheDocument();
      expect(screen.getByTestId('lang-card-1')).toHaveTextContent('Spanish');
      expect(screen.getByLabelText("Today's activity")).toHaveTextContent('120 words read today');
      expect(screen.getByRole('heading', { name: 'No reviews due' })).toBeVisible();
    } finally {
      consoleErrorSpy.mockRestore();
    }
  });

  test('builds the goal-summary fallback without a leading space when title and language are missing', async () => {
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 1,
      totalWordsReadWeek: 0,
      totalListeningSecondsWeek: 0,
      totalLanguages: 1,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 1,
          totalWords: 10,
          cefrLevel: 'A1',
          nextCefrLevel: 'A2',
          knownWordsToNextLevel: 9,
          bandProgressPercent: 10,
          isCefrApproximate: false,
          todayWordsRead: 0,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 0,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-05-25',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);
    // Overdue goal with no title and no language to drive the bare-fallback path.
    mockedGetGoals.mockResolvedValue([
      {
        goalId: 1,
        title: null,
        languageName: null,
        state: 'overdue',
        remainingToTarget: 0,
      },
    ] as unknown as Awaited<ReturnType<typeof getGoals>>);

    renderHome();

    // Subtitle is built from SRS · goal · streak; the goal slice must not
    // contain `" goal"` with a leading space inside the quotes.
    await waitFor(() =>
      expect(screen.getByText(/Goal "goal" is overdue/)).toBeInTheDocument()
    );
    expect(screen.queryByText(/Goal " goal" is overdue/)).not.toBeInTheDocument();
  });

  test('defaults the goal-creation language to the most recently active one', async () => {
    // Dashboard returns insertion order: Spanish first, French second. But the
    // user's been hammering French recently. The Goals modal default must follow
    // the user's perception (LanguagesStrip already sorts by activity), so French
    // should win even though it isn't first in the response.
    mockedGetDashboard.mockResolvedValue({
      totalKnownWords: 100,
      totalWordsReadWeek: 0,
      totalListeningSecondsWeek: 0,
      totalLanguages: 2,
      languages: [
        {
          languageId: 1,
          languageName: 'Spanish',
          knownWords: 50,
          totalWords: 100,
          cefrLevel: 'A1',
          nextCefrLevel: 'A2',
          knownWordsToNextLevel: 50,
          bandProgressPercent: 50,
          isCefrApproximate: false,
          todayWordsRead: 0,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 0,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-01-01T00:00:00Z',
        },
        {
          languageId: 2,
          languageName: 'French',
          knownWords: 50,
          totalWords: 100,
          cefrLevel: 'A1',
          nextCefrLevel: 'A2',
          knownWordsToNextLevel: 50,
          bandProgressPercent: 50,
          isCefrApproximate: false,
          todayWordsRead: 200,
          todayListeningSeconds: 0,
          currentReadingStreakDays: 4,
          last14DaysWords: [],
          continueReadingTextId: null,
          lastActivityAt: '2026-05-25T00:00:00Z',
        },
      ],
    } as unknown as Awaited<ReturnType<typeof getDashboard>>);

    renderHome();

    await waitFor(() => expect(screen.getByTestId('goals-card')).toBeInTheDocument());
    expect(screen.getByTestId('goals-card')).toHaveAttribute('data-default-lang', '2');
  });

  test('shows the fatal-error alert (not onboarding) when every fetch rejects', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    mockedGetDashboard.mockRejectedValue(new Error('dashboard offline'));
    mockedGetRecentTexts.mockRejectedValue(new Error('recent offline'));
    mockedGetSrsStats.mockRejectedValue(new Error('srs offline'));
    mockedGetGoals.mockRejectedValue(new Error('goals offline'));

    renderHome();

    // With no data at all the page would otherwise fall through to onboarding,
    // which is misleading. The user should see the actual failure.
    await waitFor(() =>
      expect(screen.getByText(/couldn't load your home page/i)).toBeInTheDocument()
    );
    expect(screen.queryByTestId('onboarding-home')).not.toBeInTheDocument();
    consoleErrorSpy.mockRestore();
  });
});
