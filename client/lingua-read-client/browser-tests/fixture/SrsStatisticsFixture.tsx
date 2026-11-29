import { useRef, useState } from 'react';
import { Col, Row } from 'react-bootstrap';
import type { SrsDetailedStats } from '../../src/utils/api/srs';
import SrsCardInfoModal from '../../src/components/srs/SrsCardInfoModal';
import SrsAddedCardsChart from '../../src/components/statistics/srs/SrsAddedCardsChart';
import SrsAnswerButtonsChart from '../../src/components/statistics/srs/SrsAnswerButtonsChart';
import SrsCalendarHeatmap from '../../src/components/statistics/srs/SrsCalendarHeatmap';
import SrsCardCountsChart from '../../src/components/statistics/srs/SrsCardCountsChart';
import SrsFsrsSection from '../../src/components/statistics/srs/SrsFsrsSection';
import SrsFsrsSimulatorCard from '../../src/components/statistics/srs/SrsFsrsSimulatorCard';
import SrsFutureDueChart from '../../src/components/statistics/srs/SrsFutureDueChart';
import SrsHourlyBreakdownChart from '../../src/components/statistics/srs/SrsHourlyBreakdownChart';
import SrsIntervalsChart from '../../src/components/statistics/srs/SrsIntervalsChart';
import SrsLeechesPanel from '../../src/components/statistics/srs/SrsLeechesPanel';
import SrsReviewsHistoryChart from '../../src/components/statistics/srs/SrsReviewsHistoryChart';
import SrsTodaySummaryCard from '../../src/components/statistics/srs/SrsTodaySummaryCard';
import SrsTrueRetentionSection from '../../src/components/statistics/srs/SrsTrueRetentionSection';
import '../../src/components/statistics/Statistics.css';

const ANCHOR_UTC_MS = Date.UTC(2026, 10, 12);
const MS_PER_DAY = 86_400_000;

function formatUtcDate(offsetDays: number): string {
  const d = new Date(ANCHOR_UTC_MS + offsetDays * MS_PER_DAY);
  const yyyy = d.getUTCFullYear();
  const mm = String(d.getUTCMonth() + 1).padStart(2, '0');
  const dd = String(d.getUTCDate()).padStart(2, '0');
  return `${yyyy}-${mm}-${dd}`;
}

function formatShortLabel(offsetDays: number): string {
  const d = new Date(ANCHOR_UTC_MS + offsetDays * MS_PER_DAY);
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  return `${months[d.getUTCMonth()]} ${d.getUTCDate()}`;
}

const HEATMAP_DAYS: NonNullable<SrsDetailedStats['calendarHeatmap']>['days'] = Array.from(
  { length: 90 },
  (_, index) => {
    const offset = index - 89;
    if (offset === -1) {
      return { date: '2026-11-11', reviewCount: 38, durationMs: 285_000 };
    }
    if (offset === 0) {
      return { date: '2026-11-12', reviewCount: 42, durationMs: 315_000 };
    }
    const reviewCount = index % 7 === 0 ? 0 : 18 + ((index * 7) % 34);
    return {
      date: formatUtcDate(offset),
      reviewCount,
      durationMs: reviewCount * 7_400,
    };
  },
);

const FUTURE_DUE_DAYS: NonNullable<SrsDetailedStats['futureDue']>['days'] = Array.from(
  { length: 14 },
  (_, index) => {
    const learningCount = index === 0 ? 6 : index < 3 ? 2 : 0;
    const youngCount = 10 + ((index * 3) % 9);
    const matureCount = 8 + ((index * 5) % 14);
    const overdueCount = index === 0 ? 5 : 0;
    const count = learningCount + youngCount + matureCount;
    return {
      date: formatShortLabel(index),
      count,
      overdueCount,
      learningCount,
      youngCount,
      matureCount,
      cumulativeCount: (index + 1) * 26,
    };
  },
);

const REVIEWS_HISTORY_BUCKETS: NonNullable<SrsDetailedStats['reviewsHistory']>['buckets'] = Array.from(
  { length: 14 },
  (_, index) => {
    const offset = index - 13;
    const learning = 6 + (index % 5);
    const relearning = 2 + (index % 3);
    const young = 14 + ((index * 3) % 11);
    const mature = 12 + ((index * 2) % 9);
    const total = learning + relearning + young + mature;
    return {
      date: formatUtcDate(offset),
      label: formatShortLabel(offset),
      learning,
      relearning,
      young,
      mature,
      readingCredit: 3 + (index % 4),
      total,
      cumulative: 920 + (index + 1) * total,
      durationMs: total * 7_500,
      timedCount: total,
    };
  },
);

const ADDED_CARDS_BUCKETS: NonNullable<SrsDetailedStats['addedCards']>['buckets'] = Array.from(
  { length: 14 },
  (_, index) => {
    const offset = index - 13;
    const count = 3 + ((index * 2) % 7);
    return {
      date: formatUtcDate(offset),
      label: formatShortLabel(offset),
      count,
      cumulative: 410 + index * 5 + count,
    };
  },
);

const RETENTION_TREND: NonNullable<SrsDetailedStats['trueRetention']>['trend'] = Array.from(
  { length: 14 },
  (_, index) => {
    const offset = index - 13;
    const totalReviews = 26 + (index % 8);
    const passedReviews = Math.round(totalReviews * (0.86 + (index % 5) * 0.025));
    const retentionRatePct = Number(((passedReviews / totalReviews) * 100).toFixed(1));
    return {
      date: formatUtcDate(offset),
      label: formatShortLabel(offset),
      totalReviews,
      passedReviews,
      retentionRatePct,
      youngRatePct: Math.max(75, retentionRatePct - 2.1),
      matureRatePct: Math.min(98, retentionRatePct + 2.4),
      rolling7dRatePct: Number((89.2 + (index % 4) * 0.6).toFixed(1)),
    };
  },
);

const HOURLY_BREAKDOWN: NonNullable<SrsDetailedStats['hourlyBreakdown']> = Array.from(
  { length: 24 },
  (_, hour) => {
    const activeHours = new Set([7, 8, 9, 12, 13, 18, 19, 20, 21, 22]);
    if (!activeHours.has(hour)) {
      return { hour, allReviews: 0, graduatedReviews: 0, passedReviews: 0, passRatePct: null };
    }
    const allReviews = 18 + ((hour * 11) % 64);
    const graduatedReviews = Math.round(allReviews * 0.72);
    const passedReviews = Math.round(graduatedReviews * (0.86 + (hour % 3) * 0.04));
    return {
      hour,
      allReviews,
      graduatedReviews,
      passedReviews,
      passRatePct: Number(((passedReviews / graduatedReviews) * 100).toFixed(1)),
    };
  },
);

const SYNTHETIC_SRS_STATS: SrsDetailedStats = {
  todayDate: '2026-11-12',
  range: '1m',
  dayStartHour: 4,
  desiredRetention: 0.9,
  cardsMaturedThisWeek: 11,
  leechThreshold: 8,
  today: {
    reviewsCount: 42,
    uniqueCardsCount: 36,
    learnReviews: 8,
    relearnReviews: 3,
    youngReviews: 17,
    matureReviews: 14,
    passedGraduated: 28,
    failedGraduated: 3,
    trueRetentionPct: 90.3,
    cardsMaturedToday: 2,
    totalDurationMs: 315_000,
    timedReviewsCount: 40,
    avgDurationMs: 7_875,
  },
  calendarHeatmap: {
    selectedYear: null,
    availableYears: [2025, 2026],
    currentStreak: 19,
    longestStreak: 34,
    dailyAverage: 33.6,
    percentDaysLearned: 88.9,
    days: HEATMAP_DAYS,
  },
  futureDue: {
    horizonDays: 14,
    averagePerDay: 26.4,
    dueTomorrow: 24,
    overdueTotal: 5,
    dueBeyondHorizonCount: 162,
    days: FUTURE_DUE_DAYS,
  },
  reviewsHistory: {
    bucketType: 'day',
    daysStudied: 14,
    totalDays: 14,
    percentDaysStudied: 100,
    totalReviews: 532,
    avgPerCalendarDay: 38.0,
    avgPerStudyDay: 38.0,
    totalDurationMs: 3_990_000,
    timedReviewsCount: 518,
    avgDurationPerStudyDayMs: 285_000,
    avgMsPerTimedReview: 7_703,
    buckets: REVIEWS_HISTORY_BUCKETS,
  },
  cardCounts: {
    new: 64,
    learning: 18,
    relearning: 7,
    young: 118,
    mature: 214,
    buried: 6,
    suspendedManual: 5,
    suspendedLeech: 3,
    suspendedByStatus: 12,
    totalActive: 421,
    totalAll: 447,
  },
  addedCards: {
    priorCount: 410,
    totalAdded: 74,
    avgPerDay: 5.3,
    buckets: ADDED_CARDS_BUCKETS,
  },
  trueRetention: {
    targetRetentionPct: 90,
    periods: [
      {
        periodKey: 'today',
        label: 'Today',
        youngPassed: 15,
        youngTotal: 17,
        youngRatePct: 88.2,
        maturePassed: 13,
        matureTotal: 14,
        matureRatePct: 92.9,
        totalPassed: 28,
        totalTotal: 31,
        totalRatePct: 90.3,
      },
      {
        periodKey: '7d',
        label: '7d',
        youngPassed: 82,
        youngTotal: 96,
        youngRatePct: 85.4,
        maturePassed: 91,
        matureTotal: 98,
        matureRatePct: 92.9,
        totalPassed: 173,
        totalTotal: 194,
        totalRatePct: 89.2,
      },
      {
        periodKey: '30d',
        label: '30d',
        youngPassed: 304,
        youngTotal: 345,
        youngRatePct: 88.1,
        maturePassed: 382,
        matureTotal: 412,
        matureRatePct: 92.7,
        totalPassed: 686,
        totalTotal: 757,
        totalRatePct: 90.6,
      },
      {
        periodKey: '90d',
        label: '90d',
        youngPassed: 740,
        youngTotal: 860,
        youngRatePct: 86.0,
        maturePassed: 988,
        matureTotal: 1080,
        matureRatePct: 91.5,
        totalPassed: 1728,
        totalTotal: 1940,
        totalRatePct: 89.1,
      },
      {
        periodKey: '365d',
        label: '365d',
        youngPassed: 1210,
        youngTotal: 1380,
        youngRatePct: 87.7,
        maturePassed: 1680,
        matureTotal: 1830,
        matureRatePct: 91.8,
        totalPassed: 2890,
        totalTotal: 3210,
        totalRatePct: 90.0,
      },
      {
        periodKey: 'all',
        label: 'All Time',
        youngPassed: 1412,
        youngTotal: 1610,
        youngRatePct: 87.7,
        maturePassed: 1924,
        matureTotal: 2095,
        matureRatePct: 91.8,
        totalPassed: 3336,
        totalTotal: 3705,
        totalRatePct: 90.0,
      },
    ],
    trend: RETENTION_TREND,
    byWordStatus: [
      { status: 1, totalReviews: 68, goodReviews: 56, retentionRate: 82.4 },
      { status: 2, totalReviews: 142, goodReviews: 125, retentionRate: 88.0 },
      { status: 3, totalReviews: 164, goodReviews: 149, retentionRate: 90.9 },
      { status: 4, totalReviews: 112, goodReviews: 105, retentionRate: 93.8 },
    ],
  },
  answerButtons: {
    learning: { again: 14, hard: 19, good: 62, easy: 15, total: 110, passed: 96, passRatePct: 87.3 },
    relearning: { again: 8, hard: 11, good: 29, easy: 4, total: 52, passed: 44, passRatePct: 84.6 },
    young: { again: 24, hard: 31, good: 145, easy: 28, total: 228, passed: 204, passRatePct: 89.5 },
    mature: { again: 15, hard: 22, good: 164, easy: 35, total: 236, passed: 221, passRatePct: 93.6 },
  },
  reviewIntervals: {
    graduatedCardCount: 332,
    averageDays: 29.4,
    medianDays: 16,
    p95Days: 96,
    maxDays: 184,
    buckets: [
      { label: '1–3d', count: 34, isMature: false },
      { label: '4–7d', count: 48, isMature: false },
      { label: '8–14d', count: 62, isMature: false },
      { label: '15–20d', count: 39, isMature: false },
      { label: '21–45d', count: 74, isMature: true },
      { label: '46–90d', count: 49, isMature: true },
      { label: '91d+', count: 26, isMature: true },
    ],
  },
  hourlyBreakdown: HOURLY_BREAKDOWN,
  fsrs: {
    estimatedKnowledge: {
      totalMemorizedCards: 312.4,
      learningMemorizedCards: 14.2,
      youngMemorizedCards: 99.6,
      matureMemorizedCards: 198.6,
      reviewedCardCount: 357,
      estimatedCardCount: 12,
      averageRetrievabilityPct: 91.4,
      reviewBurdenPerDay: 24.8,
      desiredRetention: 0.9,
      usingCustomWeights: false,
    },
    difficulty: {
      measuredCardCount: 345,
      unmeasuredCardCount: 12,
      average: 5.4,
      median: 5.2,
      buckets: [
        { label: '1–2', count: 24, isMature: true },
        { label: '3–4', count: 68, isMature: true },
        { label: '5–6', count: 142, isMature: false },
        { label: '7–8', count: 84, isMature: false },
        { label: '9–10', count: 27, isMature: false },
      ],
    },
    stability: {
      measuredCardCount: 345,
      unmeasuredCardCount: 12,
      averageDays: 31.8,
      medianDays: 18.5,
      buckets: [
        { label: '<7d', count: 44, isMature: false },
        { label: '7–20d', count: 96, isMature: false },
        { label: '21–60d', count: 118, isMature: true },
        { label: '61–120d', count: 62, isMature: true },
        { label: '121d+', count: 25, isMature: true },
      ],
    },
    retrievability: {
      cardCount: 357,
      estimatedCardCount: 12,
      averagePct: 91.4,
      buckets: [
        { label: '<70%', count: 11, isMature: false },
        { label: '70–79%', count: 29, isMature: false },
        { label: '80–89%', count: 88, isMature: false },
        { label: '90–94%', count: 124, isMature: true },
        { label: '95–100%', count: 105, isMature: true },
      ],
    },
  },
  leeches: [
    {
      srsCardReviewId: 501,
      wordId: 901,
      term: 'époustouflant',
      translation: 'breathtaking',
      lapseCount: 11,
      wordStatus: 2,
      difficulty: 8.9,
      isSuspended: false,
    },
    {
      srsCardReviewId: 502,
      wordId: 902,
      term: 'néanmoins',
      translation: 'nevertheless',
      lapseCount: 9,
      wordStatus: 3,
      difficulty: 7.8,
      isSuspended: false,
    },
    {
      srsCardReviewId: 503,
      wordId: 903,
      term: 'quelconque',
      translation: 'ordinary / any',
      lapseCount: 14,
      wordStatus: 1,
      difficulty: 9.4,
      isSuspended: true,
    },
  ],
};

export default function SrsStatisticsFixture() {
  const [activeTab, setActiveTab] = useState<'reading' | 'srs'>('srs');
  const [heatmapYear, setHeatmapYear] = useState<number | null>(null);
  const [inspectedCardId, setInspectedCardId] = useState<number | null>(null);
  const readingTabRef = useRef<HTMLButtonElement | null>(null);
  const srsTabRef = useRef<HTMLButtonElement | null>(null);

  const handleTabKeyDown = (event: React.KeyboardEvent<HTMLButtonElement>) => {
    const tabs: ReadonlyArray<'reading' | 'srs'> = ['reading', 'srs'];
    const currentIndex = tabs.indexOf(activeTab);
    let nextTab: 'reading' | 'srs' | null = null;
    if (event.key === 'ArrowRight') {
      nextTab = tabs[(currentIndex + 1) % tabs.length];
    } else if (event.key === 'ArrowLeft') {
      nextTab = tabs[(currentIndex - 1 + tabs.length) % tabs.length];
    } else if (event.key === 'Home') {
      nextTab = tabs[0];
    } else if (event.key === 'End') {
      nextTab = tabs[tabs.length - 1];
    }
    if (!nextTab) return;
    event.preventDefault();
    setActiveTab(nextTab);
    const targetRef = nextTab === 'reading' ? readingTabRef : srsTabRef;
    targetRef.current?.focus();
  };

  return (
    <main aria-label="SRS statistics fixture" className="container py-3">
      <h1 className="mb-3">SRS statistics samples</h1>
      <p className="text-muted">Wholly authored synthetic SRS analytics data anchored to 2026-11-12.</p>

      <div
        className="nav nav-tabs stats-tabs mb-4"
        role="tablist"
        aria-label="Statistics sections"
      >
        <button
          ref={readingTabRef}
          type="button"
          id="stats-tab-reading"
          role="tab"
          className={`nav-link${activeTab === 'reading' ? ' active' : ''}`}
          aria-selected={activeTab === 'reading'}
          aria-controls="stats-tabpanel-reading"
          tabIndex={activeTab === 'reading' ? 0 : -1}
          onClick={() => setActiveTab('reading')}
          onKeyDown={handleTabKeyDown}
        >
          Reading &amp; Vocabulary
        </button>
        <button
          ref={srsTabRef}
          type="button"
          id="stats-tab-srs"
          role="tab"
          className={`nav-link${activeTab === 'srs' ? ' active' : ''}`}
          aria-selected={activeTab === 'srs'}
          aria-controls="stats-tabpanel-srs"
          tabIndex={activeTab === 'srs' ? 0 : -1}
          onClick={() => setActiveTab('srs')}
          onKeyDown={handleTabKeyDown}
        >
          SRS / Flashcards
        </button>
      </div>

      <div
        role="tabpanel"
        id={`stats-tabpanel-${activeTab}`}
        aria-labelledby={`stats-tab-${activeTab}`}
      >
        {activeTab === 'reading' ? (
          <section className="card stats-card shadow-sm">
            <div className="card-body">
              <h2 className="h5 mb-2">Reading &amp; Vocabulary</h2>
              <p className="text-muted mb-0">
                Sample reading statistics panel for accessible tab switcher verification.
              </p>
            </div>
          </section>
        ) : (
          <>
            <div className="mb-4">
              <SrsTodaySummaryCard
                today={SYNTHETIC_SRS_STATS.today}
                desiredRetention={SYNTHETIC_SRS_STATS.desiredRetention}
              />
            </div>

            <div className="mb-4">
              <SrsCalendarHeatmap
                heatmap={SYNTHETIC_SRS_STATS.calendarHeatmap}
                todayDate={SYNTHETIC_SRS_STATS.todayDate ?? '2026-11-12'}
                selectedYear={heatmapYear}
                onYearChange={setHeatmapYear}
              />
            </div>

            <Row className="g-4 mb-4">
              <Col xs={12} lg={6}>
                <SrsFutureDueChart futureDue={SYNTHETIC_SRS_STATS.futureDue} />
              </Col>
              <Col xs={12} lg={6}>
                <SrsReviewsHistoryChart history={SYNTHETIC_SRS_STATS.reviewsHistory} />
              </Col>
            </Row>

            <Row className="g-4 mb-4">
              <Col xs={12} lg={5}>
                <SrsCardCountsChart counts={SYNTHETIC_SRS_STATS.cardCounts} />
              </Col>
              <Col xs={12} lg={7}>
                <SrsAddedCardsChart addedCards={SYNTHETIC_SRS_STATS.addedCards} />
              </Col>
            </Row>

            <div className="mb-4">
              <SrsTrueRetentionSection trueRetention={SYNTHETIC_SRS_STATS.trueRetention} />
            </div>

            <div className="mb-4">
              <SrsAnswerButtonsChart answerButtons={SYNTHETIC_SRS_STATS.answerButtons} />
            </div>

            <Row className="g-4 mb-4">
              <Col xs={12} lg={6}>
                <SrsIntervalsChart intervals={SYNTHETIC_SRS_STATS.reviewIntervals} />
              </Col>
              <Col xs={12} lg={6}>
                <SrsHourlyBreakdownChart hourly={SYNTHETIC_SRS_STATS.hourlyBreakdown} />
              </Col>
            </Row>

            <div className="mb-4">
              <SrsFsrsSection fsrs={SYNTHETIC_SRS_STATS.fsrs} />
            </div>

            <div className="mb-4">
              <SrsLeechesPanel
                leeches={SYNTHETIC_SRS_STATS.leeches ?? []}
                leechThreshold={SYNTHETIC_SRS_STATS.leechThreshold}
                onInspectCard={setInspectedCardId}
                onChanged={() => {}}
              />
            </div>

            <div className="mb-4">
              <SrsFsrsSimulatorCard
                languageId={21}
                defaultRetention={SYNTHETIC_SRS_STATS.desiredRetention}
                avgReviewDurationMs={SYNTHETIC_SRS_STATS.reviewsHistory?.avgMsPerTimedReview ?? null}
              />
            </div>

            <SrsCardInfoModal
              cardId={inspectedCardId}
              show={inspectedCardId != null}
              onHide={() => setInspectedCardId(null)}
            />
          </>
        )}
      </div>
    </main>
  );
}
