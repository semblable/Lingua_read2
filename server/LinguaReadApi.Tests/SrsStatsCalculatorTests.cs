using System;
using System.Collections.Generic;
using System.Linq;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;
using Xunit;

namespace LinguaReadApi.Tests;

/// <summary>Unit tests for <see cref="SrsStatsCalculator"/> and <see cref="SrsDetailedStatsAccumulator"/>.</summary>
public class SrsStatsCalculatorTests
{
    private static readonly DateOnly Today = new(2026, 6, 15);
    private const int DayStartHour = 4;
    private const int TzOffsetMinutes = 0;
    private static readonly DateTime TodayStartUtc = SrsDay.DayStartUtc(Today, TzOffsetMinutes, DayStartHour);
    private static readonly DateTime NowUtc = TodayStartUtc.AddHours(6);

    private static SrsStatsCardInput MakeCard(
        int cardId,
        bool isLearning = false,
        bool hasEverGraduated = true,
        DateTime? lastReviewedAt = null,
        DateTime? nextReviewAt = null,
        DateTime? createdAt = null,
        int interval = 5,
        double? stability = 5.0,
        double? difficulty = 5.0,
        int lapses = 0,
        bool isSuspended = false,
        string? suspendReason = null,
        DateTime? buriedUntil = null,
        int wordStatus = 2) => new(
            SrsCardReviewId: cardId,
            WordId: cardId,
            IsLearning: isLearning,
            HasEverGraduated: hasEverGraduated,
            LastReviewedAt: lastReviewedAt ?? NowUtc.AddDays(-1),
            NextReviewAt: nextReviewAt ?? TodayStartUtc,
            CreatedAt: createdAt ?? TodayStartUtc.AddDays(-10),
            Interval: interval,
            Stability: stability,
            Difficulty: difficulty,
            Lapses: lapses,
            IsSuspended: isSuspended,
            SuspendReason: suspendReason,
            BuriedUntil: buriedUntil,
            WordStatus: wordStatus);

    private static SrsStatsLogInput MakeLog(
        int cardId,
        DateTime reviewedAt,
        DateOnly? studyDay = null,
        int grade = 2,
        int kind = (int)SrsReviewKind.Review,
        int oldInterval = 5,
        int? newInterval = 10,
        int? durationMs = 3000,
        int wordStatus = 2) => new(
            SrsCardReviewId: cardId,
            ReviewedAt: reviewedAt,
            StudyDay: studyDay,
            Grade: grade,
            Kind: kind,
            OldInterval: oldInterval,
            NewInterval: newInterval,
            DurationMs: durationMs,
            WordStatus: wordStatus);

    private static SrsDetailedStatsAccumulator CreateAccumulator(
        string range = "1m",
        int? heatmapYear = null,
        int tzOffsetMinutes = TzOffsetMinutes,
        int dayStartHour = DayStartHour,
        double desiredRetention = 0.9,
        int leechThreshold = 8,
        bool usingCustomWeights = false,
        DateTime? nowUtc = null)
    {
        var effectiveNow = nowUtc ?? NowUtc;
        var effectiveToday = SrsDay.UserDay(effectiveNow, tzOffsetMinutes, dayStartHour);
        var options = new SrsSchedulerOptions
        {
            TimezoneOffsetMinutes = tzOffsetMinutes,
            DayStartHour = dayStartHour,
            DesiredRetention = desiredRetention,
        };

        return new SrsDetailedStatsAccumulator(
            effectiveToday,
            effectiveNow,
            range,
            heatmapYear,
            options,
            leechThreshold,
            usingCustomWeights);
    }

    [Fact]
    public void BuildForecast_OverdueVsDueTodayBoundary_AndBuriedShift()
    {
        var cards = new List<ForecastCardInput>
        {
            // Graduated card due exactly at TodayStartUtc while nowUtc > TodayStartUtc -> NOT overdue
            new(IsLearning: false, Interval: 5, NextReviewAt: TodayStartUtc, BuriedUntil: null),
            // Card due 1 minute before TodayStartUtc (belongs to yesterday) -> overdue once, inside Day 0 Count
            new(IsLearning: false, Interval: 30, NextReviewAt: TodayStartUtc.AddMinutes(-1), BuriedUntil: null),
            // Buried card shifted past now -> lands on unbury day (day 3)
            new(IsLearning: true, Interval: 0, NextReviewAt: TodayStartUtc, BuriedUntil: TodayStartUtc.AddDays(3).AddHours(1)),
            // Card whose BuriedUntil is already in the past -> uses NextReviewAt (day 1)
            new(IsLearning: false, Interval: 10, NextReviewAt: TodayStartUtc.AddDays(1), BuriedUntil: NowUtc.AddMinutes(-5)),
        };

        var result = SrsStatsCalculator.BuildForecast(
            cards, Today, horizonDays: 5, NowUtc, TzOffsetMinutes, DayStartHour);

        Assert.Equal(5, result.Days.Count);
        Assert.Equal(1, result.OverdueTotal);
        Assert.Equal(1, result.DueTomorrow);

        var day0 = result.Days[0];
        Assert.Equal(2, day0.Count);
        Assert.Equal(1, day0.OverdueCount);
        Assert.Equal(0, day0.LearningCount);
        Assert.Equal(1, day0.YoungCount);
        Assert.Equal(1, day0.MatureCount);

        var day1 = result.Days[1];
        Assert.Equal(1, day1.Count);
        Assert.Equal(0, day1.OverdueCount);
        Assert.Equal(1, day1.YoungCount);

        var day3 = result.Days[3];
        Assert.Equal(1, day3.Count);
        Assert.Equal(1, day3.LearningCount);
    }

    [Fact]
    public void BuildForecast_AdditiveStateBreakdownAcrossAllDays_AndBeyondHorizonCount()
    {
        var cards = new List<ForecastCardInput>
        {
            new(IsLearning: true, Interval: 0, NextReviewAt: TodayStartUtc.AddDays(-1), BuriedUntil: null),
            new(IsLearning: false, Interval: 5, NextReviewAt: TodayStartUtc, BuriedUntil: null),
            new(IsLearning: false, Interval: 21, NextReviewAt: TodayStartUtc.AddDays(2), BuriedUntil: null),
            new(IsLearning: true, Interval: 0, NextReviewAt: TodayStartUtc.AddDays(6), BuriedUntil: null),
            new(IsLearning: false, Interval: 12, NextReviewAt: TodayStartUtc.AddDays(7), BuriedUntil: null),  // beyond 7d horizon
            new(IsLearning: false, Interval: 45, NextReviewAt: TodayStartUtc.AddDays(10), BuriedUntil: null), // beyond 7d horizon
        };

        var result = SrsStatsCalculator.BuildForecast(
            cards, Today, horizonDays: 7, NowUtc, TzOffsetMinutes, DayStartHour);

        Assert.Equal(7, result.Days.Count);
        foreach (var day in result.Days)
        {
            Assert.Equal(day.Count, day.LearningCount + day.YoungCount + day.MatureCount);
        }
        Assert.Equal(4, result.Days[^1].CumulativeCount);
        Assert.Equal(2, result.DueBeyondHorizonCount);
    }

    [Fact]
    public void CardCounts_MutuallyExclusivePriority_AndIgnoredManualGoesToStatusSuspended()
    {
        var acc = CreateAccumulator();

        // 5 active cards across all 5 active states (one has expired BuriedUntil so it's Active, not Buried)
        acc.AddCard(new SrsStatsCardInput(1, 1, false, false, null, TodayStartUtc, TodayStartUtc.AddDays(-5), 0, null, null, 0, false, null, null, 1));
        acc.AddCard(MakeCard(2, isLearning: true, hasEverGraduated: false, interval: 0));
        acc.AddCard(MakeCard(3, isLearning: true, hasEverGraduated: true, interval: 0));
        acc.AddCard(MakeCard(4, isLearning: false, hasEverGraduated: true, interval: 10, buriedUntil: NowUtc.AddMinutes(-1)));
        acc.AddCard(MakeCard(5, isLearning: false, hasEverGraduated: true, interval: 21));

        // 1 buried card (active BuriedUntil > now)
        acc.AddCard(MakeCard(6, isLearning: false, hasEverGraduated: true, interval: 8, buriedUntil: NowUtc.AddHours(6)));

        // Suspended cards
        acc.AddCard(MakeCard(7, isSuspended: true, suspendReason: SrsSuspendReasons.Manual, wordStatus: 2));
        acc.AddCard(MakeCard(8, isSuspended: true, suspendReason: SrsSuspendReasons.Leech, wordStatus: 2));
        // Ignored word with SuspendReason="manual" must go to SuspendedByStatus (never SuspendedManual)
        acc.AddCard(MakeCard(9, isSuspended: true, suspendReason: SrsSuspendReasons.Manual, wordStatus: SrsCardLifecycle.StatusIgnored));
        acc.AddCard(MakeCard(10, isSuspended: true, suspendReason: SrsSuspendReasons.Known, wordStatus: SrsCardLifecycle.StatusKnown));
        // Suspended + buried -> strictly Suspended (not Buried)
        acc.AddCard(MakeCard(11, isSuspended: true, suspendReason: SrsSuspendReasons.Ignored, buriedUntil: NowUtc.AddDays(1), wordStatus: SrsCardLifecycle.StatusIgnored));

        var dto = acc.Build();
        var c = dto.CardCounts;

        Assert.Equal(1, c.New);
        Assert.Equal(1, c.Learning);
        Assert.Equal(1, c.Relearning);
        Assert.Equal(1, c.Young);
        Assert.Equal(1, c.Mature);
        Assert.Equal(5, c.TotalActive);
        Assert.Equal(1, c.Buried);
        Assert.Equal(1, c.SuspendedManual);
        Assert.Equal(1, c.SuspendedLeech);
        Assert.Equal(3, c.SuspendedByStatus);
        Assert.Equal(11, c.TotalAll);
        Assert.Equal(c.TotalAll, c.TotalActive + c.Buried + c.SuspendedManual + c.SuspendedLeech + c.SuspendedByStatus);
    }

    [Fact]
    public void BuriedCards_IncludedInIntervalsFsrsAndBurden_WhileSuspendedExcluded()
    {
        var acc = CreateAccumulator();

        acc.AddCard(MakeCard(
            cardId: 1,
            isLearning: false,
            hasEverGraduated: true,
            lastReviewedAt: NowUtc,
            nextReviewAt: NowUtc.AddDays(10),
            interval: 10,
            stability: 10.0,
            difficulty: 5.5,
            isSuspended: false,
            buriedUntil: NowUtc.AddDays(2)));

        acc.AddCard(MakeCard(
            cardId: 2,
            isLearning: false,
            hasEverGraduated: true,
            lastReviewedAt: NowUtc,
            nextReviewAt: NowUtc.AddDays(20),
            interval: 20,
            stability: 20.0,
            difficulty: 7.5,
            isSuspended: true,
            suspendReason: SrsSuspendReasons.Manual));

        var dto = acc.Build();

        Assert.Equal(1, dto.CardCounts.Buried);
        Assert.Equal(1, dto.CardCounts.SuspendedManual);
        Assert.Equal(0, dto.CardCounts.TotalActive);

        Assert.Equal(1, dto.ReviewIntervals.GraduatedCardCount);
        Assert.Equal(10, dto.ReviewIntervals.MaxDays);
        Assert.Equal(1, dto.Fsrs.Difficulty.MeasuredCardCount);
        Assert.Equal(5.5, dto.Fsrs.Difficulty.Average);
        Assert.Equal(1, dto.Fsrs.Stability.MeasuredCardCount);
        Assert.Equal(10.0, dto.Fsrs.Stability.AverageDays);
        Assert.Equal(1, dto.Fsrs.Retrievability.CardCount);
        Assert.Equal(1, dto.Fsrs.EstimatedKnowledge.ReviewedCardCount);
        Assert.Equal(0.1, dto.Fsrs.EstimatedKnowledge.ReviewBurdenPerDay);
    }

    [Fact]
    public void ReadingCredit_ExcludedFromAllFlashcardMetrics_WhilePopulatingReadingCredit()
    {
        var acc = CreateAccumulator();
        acc.AddCard(MakeCard(1, interval: 5));

        // Reading logs on Today and Yesterday (must NOT create streak, today counts, retention, buttons, or duration)
        acc.AddLog(MakeLog(1, NowUtc, studyDay: Today, grade: 2, kind: (int)SrsReviewKind.Reading, durationMs: 4500));
        acc.AddLog(MakeLog(1, NowUtc.AddHours(1), studyDay: Today, grade: 2, kind: (int)SrsReviewKind.Reading, durationMs: 2500));
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-1), studyDay: Today.AddDays(-1), grade: 2, kind: (int)SrsReviewKind.Reading, durationMs: 3000));

        // One real review two days ago
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-2), studyDay: Today.AddDays(-2), grade: 2, kind: (int)SrsReviewKind.Review, oldInterval: 5, newInterval: 10, durationMs: 2000));

        var dto = acc.Build();

        Assert.Equal(0, dto.Today.ReviewsCount);
        Assert.Equal(0, dto.Today.UniqueCardsCount);
        Assert.Equal(0, dto.Today.TotalDurationMs);
        Assert.Equal(0, dto.Today.TimedReviewsCount);
        Assert.Null(dto.Today.AvgDurationMs);

        Assert.Equal(1, dto.TrueRetention.Periods.Single(p => p.PeriodKey == "all").TotalTotal);
        Assert.Equal(0, dto.TrueRetention.Periods.Single(p => p.PeriodKey == "today").TotalTotal);
        Assert.Equal(1, Assert.Single(dto.TrueRetention.ByWordStatus).TotalReviews);

        Assert.Equal(1, dto.AnswerButtons.Young.Total);
        Assert.Equal(0, dto.AnswerButtons.Learning.Total);
        Assert.Equal(1, dto.HourlyBreakdown.Sum(h => h.AllReviews));

        Assert.Single(dto.CalendarHeatmap.Days);
        Assert.Equal(0, dto.CalendarHeatmap.CurrentStreak);
        Assert.Equal(1, dto.CalendarHeatmap.LongestStreak);

        Assert.Equal(1, dto.ReviewsHistory.TotalReviews);
        Assert.Equal(2000, dto.ReviewsHistory.TotalDurationMs);

        var todayBucket = dto.ReviewsHistory.Buckets[^1];
        Assert.Equal(0, todayBucket.Total);
        Assert.Equal(0, todayBucket.DurationMs);
        Assert.Equal(2, todayBucket.ReadingCredit);

        var yesterdayBucket = dto.ReviewsHistory.Buckets[^2];
        Assert.Equal(0, yesterdayBucket.Total);
        Assert.Equal(1, yesterdayBucket.ReadingCredit);
    }

    [Fact]
    public void TrueRetention_UsesFirstGraduatedAnswerPerCardAndStoredStudyDay()
    {
        var acc = CreateAccumulator();
        var yesterday = Today.AddDays(-1);
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-1), studyDay: yesterday, grade: 0, oldInterval: 21));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(-10), studyDay: Today, grade: 0));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(-5), studyDay: yesterday, oldInterval: 21));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(-2), studyDay: Today));
        acc.AddLog(MakeLog(2, NowUtc, studyDay: Today));

        var dto = acc.Build();
        var retention = dto.TrueRetention.Periods.Single(p => p.PeriodKey == "7d");
        Assert.Equal((0, 1, 1, 3), (retention.MaturePassed, retention.MatureTotal, retention.TotalPassed, retention.TotalTotal));
        Assert.Equal(33.3, dto.TrueRetention.Trend[^1].Rolling7dRatePct);
        Assert.Equal(3, Assert.Single(dto.TrueRetention.ByWordStatus).TotalReviews);
        Assert.Equal(5, dto.ReviewsHistory.TotalReviews);
        Assert.Equal(2, dto.AnswerButtons.Mature.Total);
        Assert.Equal((1, 1), (dto.Today.PassedGraduated, dto.Today.FailedGraduated));
        Assert.Equal(3, dto.Today.YoungReviews);
        Assert.Equal(50.0, dto.Today.TrueRetentionPct);
        Assert.Equal(dto.TrueRetention.Periods.Single(p => p.PeriodKey == "today").TotalRatePct, dto.Today.TrueRetentionPct);
    }

    [Fact]
    public void Rolling7dRatePct_IsReviewWeighted_AndNullWhenNonDayOrZeroWindow()
    {
        var accDay = CreateAccumulator(range: "1m");
        accDay.AddCard(MakeCard(1, interval: 10));

        var yesterday = Today.AddDays(-1);
        for (int i = 0; i < 90; i++)
            accDay.AddLog(MakeLog(i + 1, NowUtc.AddDays(-1), studyDay: yesterday, grade: 2, kind: (int)SrsReviewKind.Review));
        for (int i = 0; i < 10; i++)
            accDay.AddLog(MakeLog(i + 91, NowUtc.AddDays(-1), studyDay: yesterday, grade: 0, kind: (int)SrsReviewKind.Review));

        accDay.AddLog(MakeLog(1, NowUtc, studyDay: Today, grade: 0, kind: (int)SrsReviewKind.Review));

        var dayDto = accDay.Build();
        Assert.Equal("day", dayDto.ReviewsHistory.BucketType);
        var todayPoint = dayDto.TrueRetention.Trend[^1];
        Assert.Equal(0.0, todayPoint.RetentionRatePct);
        Assert.Equal(89.1, todayPoint.Rolling7dRatePct); // 90 / 101 * 100 = 89.1, NOT (90 + 0) / 2 = 45.0
        Assert.Null(dayDto.TrueRetention.Trend[0].Rolling7dRatePct); // 0 reviews in window

        // Non-day bucketType ("1y" -> "week") yields null Rolling7dRatePct
        var accWeek = CreateAccumulator(range: "1y");
        accWeek.AddCard(MakeCard(1, interval: 10));
        accWeek.AddLog(MakeLog(1, NowUtc, studyDay: Today, grade: 2, kind: (int)SrsReviewKind.Review));
        var weekDto = accWeek.Build();
        Assert.Equal("week", weekDto.ReviewsHistory.BucketType);
        Assert.All(weekDto.TrueRetention.Trend, p => Assert.Null(p.Rolling7dRatePct));
    }

    [Fact]
    public void HourlyBreakdown_RotatesFromDayStartHour_AndNullPassRateWithoutGraduatedReviews()
    {
        const int tzPlus2 = 120;
        var nowLocal = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
        var acc = CreateAccumulator(tzOffsetMinutes: tzPlus2, dayStartHour: 4, nowUtc: nowLocal);
        acc.AddCard(MakeCard(1, interval: 10));

        // 02:30 UTC + 120m = 04:30 local (Hour 4): Learn only -> GraduatedReviews == 0 => PassRatePct == null
        acc.AddLog(MakeLog(1, new DateTime(2026, 6, 15, 2, 30, 0, DateTimeKind.Utc), grade: 2, kind: (int)SrsReviewKind.Learn));

        // 23:30 UTC on June 14 + 120m = 01:30 local on June 15 (Hour 1): 1 pass + 1 fail => 50.0%
        acc.AddLog(MakeLog(1, new DateTime(2026, 6, 14, 23, 30, 0, DateTimeKind.Utc), grade: 2, kind: (int)SrsReviewKind.Review));
        acc.AddLog(MakeLog(1, new DateTime(2026, 6, 14, 23, 40, 0, DateTimeKind.Utc), grade: 0, kind: (int)SrsReviewKind.Review));

        var dto = acc.Build();

        Assert.Equal(24, dto.HourlyBreakdown.Count);
        Assert.Equal(4, dto.HourlyBreakdown[0].Hour);
        Assert.Equal(3, dto.HourlyBreakdown[23].Hour);

        var hour4 = dto.HourlyBreakdown[0];
        Assert.Equal(4, hour4.Hour);
        Assert.Equal(1, hour4.AllReviews);
        Assert.Equal(0, hour4.GraduatedReviews);
        Assert.Null(hour4.PassRatePct);

        var hour1 = dto.HourlyBreakdown.Single(h => h.Hour == 1);
        Assert.Equal(2, hour1.AllReviews);
        Assert.Equal(2, hour1.GraduatedReviews);
        Assert.Equal(1, hour1.PassedReviews);
        Assert.Equal(50.0, hour1.PassRatePct);

        var emptyHour = dto.HourlyBreakdown.Single(h => h.Hour == 10);
        Assert.Equal(0, emptyHour.AllReviews);
        Assert.Null(emptyHour.PassRatePct);
    }

    [Fact]
    public void AddedCards_PriorCountFlowsContinuouslyIntoCumulative()
    {
        var acc = CreateAccumulator(range: "1m"); // windowStartDay = Today.AddDays(-29)

        // 2 prior cards created before windowStartDay
        acc.AddCard(MakeCard(1, createdAt: TodayStartUtc.AddDays(-40)));
        acc.AddCard(MakeCard(2, createdAt: TodayStartUtc.AddDays(-30)));

        // 1 card on windowStartDay, 3 cards on Today
        acc.AddCard(MakeCard(3, createdAt: TodayStartUtc.AddDays(-29)));
        acc.AddCard(MakeCard(4, createdAt: TodayStartUtc));
        acc.AddCard(MakeCard(5, createdAt: TodayStartUtc));
        acc.AddCard(MakeCard(6, createdAt: TodayStartUtc));

        var dto = acc.Build();
        var added = dto.AddedCards;

        Assert.Equal(2, added.PriorCount);
        Assert.Equal(4, added.TotalAdded);
        Assert.Equal(30, added.Buckets.Count);
        Assert.Equal(1, added.Buckets[0].Count);
        Assert.Equal(3, added.Buckets[0].Cumulative);
        Assert.Equal(3, added.Buckets[^1].Count);
        Assert.Equal(6, added.Buckets[^1].Cumulative);

        for (int i = 1; i < added.Buckets.Count; i++)
        {
            Assert.Equal(added.Buckets[i - 1].Cumulative + added.Buckets[i].Count, added.Buckets[i].Cumulative);
        }
    }

    [Fact]
    public void FsrsBoundaryCases_DifficultyBins_SameDayRetrievability_MemorizedSum_UnbackfilledSm2_AndBurden()
    {
        // Part A: Difficulty boundaries (1.0 & 10.0), same-day retrievability == 1.0, memorized sum, burden
        var acc = CreateAccumulator();
        acc.AddCard(MakeCard(1, isLearning: true, hasEverGraduated: false, lastReviewedAt: NowUtc.AddMinutes(-10), interval: 0, stability: 2.0, difficulty: 1.0));
        acc.AddCard(MakeCard(2, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc, interval: 2, stability: 2.0, difficulty: 10.0));
        acc.AddCard(MakeCard(3, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc.AddDays(-5), interval: 5, stability: 5.0, difficulty: 3.0));
        acc.AddCard(MakeCard(4, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc.AddDays(-25), interval: 25, stability: 25.0, difficulty: 5.0));

        var dto = acc.Build();
        var fsrs = dto.Fsrs;

        Assert.Equal(1, fsrs.Difficulty.Buckets.Single(b => b.Label == "1-2").Count);
        Assert.Equal(1, fsrs.Difficulty.Buckets.Single(b => b.Label == "9-10").Count);
        Assert.Equal(2, fsrs.Retrievability.Buckets.Single(b => b.Label == "95-100%").Count);
        Assert.Equal(2, fsrs.Retrievability.Buckets.Single(b => b.Label == "90-95%").Count);

        var ek = fsrs.EstimatedKnowledge;
        Assert.InRange(
            Math.Abs((ek.LearningMemorizedCards + ek.YoungMemorizedCards + ek.MatureMemorizedCards) - ek.TotalMemorizedCards),
            0.0,
            0.3);
        // 1/2 + 1/5 + 1/25 = 0.5 + 0.2 + 0.04 = 0.74 -> 0.7
        Assert.Equal(0.7, ek.ReviewBurdenPerDay);

        // Part B: Unbackfilled SM-2 card vs measured FSRS card
        var sm2Acc = CreateAccumulator();
        sm2Acc.AddCard(MakeCard(10, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc.AddDays(-3), interval: 15, stability: null, difficulty: null));
        sm2Acc.AddCard(MakeCard(11, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc.AddDays(-3), interval: 15, stability: 15.0, difficulty: 5.0));

        var sm2Dto = sm2Acc.Build();
        Assert.Equal(1, sm2Dto.Fsrs.Difficulty.MeasuredCardCount);
        Assert.Equal(1, sm2Dto.Fsrs.Difficulty.UnmeasuredCardCount);
        Assert.Equal(1, sm2Dto.Fsrs.Stability.MeasuredCardCount);
        Assert.Equal(1, sm2Dto.Fsrs.Stability.UnmeasuredCardCount);
        Assert.Equal(2, sm2Dto.Fsrs.EstimatedKnowledge.ReviewedCardCount);
        Assert.Equal(1, sm2Dto.Fsrs.EstimatedKnowledge.EstimatedCardCount);
        Assert.Equal(2, sm2Dto.Fsrs.Retrievability.CardCount);
        Assert.Equal(1, sm2Dto.Fsrs.Retrievability.EstimatedCardCount);
    }

    [Fact]
    public void UntimedLegacyLogs_DoNotDiluteDurationAverages()
    {
        var acc = CreateAccumulator();
        acc.AddCard(MakeCard(1, interval: 5));

        acc.AddLog(MakeLog(1, NowUtc, studyDay: Today, durationMs: 4000));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(1), studyDay: Today, durationMs: 6000));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(2), studyDay: Today, durationMs: null));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(3), studyDay: Today, durationMs: null));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(4), studyDay: Today, durationMs: null));

        var dto = acc.Build();

        Assert.Equal(5, dto.Today.ReviewsCount);
        Assert.Equal(2, dto.Today.TimedReviewsCount);
        Assert.Equal(10_000, dto.Today.TotalDurationMs);
        Assert.Equal(5000.0, dto.Today.AvgDurationMs);

        Assert.Equal(5, dto.ReviewsHistory.TotalReviews);
        Assert.Equal(2, dto.ReviewsHistory.TimedReviewsCount);
        Assert.Equal(10_000, dto.ReviewsHistory.TotalDurationMs);
        Assert.Equal(5000.0, dto.ReviewsHistory.AvgMsPerTimedReview);

        // When all logs are untimed, averages are null rather than 0
        var untimedAcc = CreateAccumulator();
        untimedAcc.AddCard(MakeCard(1, interval: 5));
        untimedAcc.AddLog(MakeLog(1, NowUtc, studyDay: Today, durationMs: null));
        var untimedDto = untimedAcc.Build();

        Assert.Equal(1, untimedDto.Today.ReviewsCount);
        Assert.Equal(0, untimedDto.Today.TimedReviewsCount);
        Assert.Null(untimedDto.Today.AvgDurationMs);
        Assert.Null(untimedDto.ReviewsHistory.AvgMsPerTimedReview);
        Assert.Null(untimedDto.ReviewsHistory.AvgDurationPerStudyDayMs);
    }

    [Fact]
    public void MultiDayUntimedAndTimedLogs_AvgDurationPerStudyDayMsUsesTimedStudyDaysDenominator()
    {
        var acc = CreateAccumulator(range: "1m");
        acc.AddCard(MakeCard(1, interval: 5));

        // Day 1 (2 days ago): untimed legacy logs only -> counts in DaysStudied, NOT in timedStudyDays
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-2), studyDay: Today.AddDays(-2), durationMs: null));
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-2).AddMinutes(5), studyDay: Today.AddDays(-2), durationMs: null));

        // Day 2 (yesterday): 2 timed logs totaling 10_000 ms
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-1), studyDay: Today.AddDays(-1), durationMs: 4000));
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-1).AddMinutes(5), studyDay: Today.AddDays(-1), durationMs: 6000));

        // Day 3 (today): 1 timed log (20_000 ms) + 1 untimed log
        acc.AddLog(MakeLog(1, NowUtc, studyDay: Today, durationMs: 20_000));
        acc.AddLog(MakeLog(1, NowUtc.AddMinutes(5), studyDay: Today, durationMs: null));

        var dto = acc.Build();

        Assert.Equal(3, dto.ReviewsHistory.DaysStudied);
        Assert.Equal(6, dto.ReviewsHistory.TotalReviews);
        Assert.Equal(3, dto.ReviewsHistory.TimedReviewsCount);
        Assert.Equal(30_000, dto.ReviewsHistory.TotalDurationMs);
        // 30_000 / 2 timed study days = 15_000.0 (NOT 30_000 / 3 = 10_000.0)
        Assert.Equal(15_000.0, dto.ReviewsHistory.AvgDurationPerStudyDayMs);
        Assert.Equal(10_000.0, dto.ReviewsHistory.AvgMsPerTimedReview);
    }

    [Theory]
    [InlineData(0, 1970)]
    [InlineData(9999, 2100)]
    public void HeatmapYear_OutOfRange_IsClampedWithoutException(int requestedYear, int expectedYear)
    {
        var acc = CreateAccumulator(heatmapYear: requestedYear);
        acc.AddCard(MakeCard(1, interval: 5));
        acc.AddLog(MakeLog(1, NowUtc, studyDay: Today, durationMs: 2000));

        var dto = acc.Build();

        Assert.Equal(expectedYear, dto.CalendarHeatmap.SelectedYear);
        Assert.Empty(dto.CalendarHeatmap.Days);
        Assert.Equal(0.0, dto.CalendarHeatmap.DailyAverage);
        Assert.Equal(0.0, dto.CalendarHeatmap.PercentDaysLearned);
    }

    [Fact]
    public void FutureStudyDays_ExcludedFromLongestStreakAndAvailableYears()
    {
        var acc = CreateAccumulator();
        acc.AddCard(MakeCard(1, interval: 5));

        // Valid 2-day streak up to Today (2026)
        acc.AddLog(MakeLog(1, NowUtc.AddDays(-1), studyDay: Today.AddDays(-1)));
        acc.AddLog(MakeLog(1, NowUtc, studyDay: Today));

        // Future StudyDays (same year and future year) must be ignored in streaks & available years
        acc.AddLog(MakeLog(1, NowUtc.AddDays(1), studyDay: Today.AddDays(1)));
        acc.AddLog(MakeLog(1, NowUtc.AddDays(2), studyDay: Today.AddDays(2)));
        acc.AddLog(MakeLog(1, NowUtc.AddDays(3), studyDay: Today.AddDays(3)));
        acc.AddLog(MakeLog(1, new DateTime(2028, 1, 1, 10, 0, 0, DateTimeKind.Utc), studyDay: new DateOnly(2028, 1, 1)));

        var dto = acc.Build();

        Assert.Equal(2, dto.CalendarHeatmap.CurrentStreak);
        Assert.Equal(2, dto.CalendarHeatmap.LongestStreak);
        Assert.Equal(new[] { Today.Year }, dto.CalendarHeatmap.AvailableYears);
    }

    [Fact]
    public void NonPositiveAndNaNStabilityOrDifficulty_ClampedSafelyWithoutNaNOrExceptions()
    {
        var acc = CreateAccumulator();

        acc.AddCard(MakeCard(1, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc, interval: 5, stability: 0.0, difficulty: 0.0));
        acc.AddCard(MakeCard(2, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc, interval: 5, stability: -1.0, difficulty: -1.0));
        acc.AddCard(MakeCard(3, isLearning: false, hasEverGraduated: true, lastReviewedAt: NowUtc.AddDays(-2), interval: 10, stability: double.NaN, difficulty: double.NaN));
        acc.AddCard(MakeCard(4, isLearning: true, hasEverGraduated: false, lastReviewedAt: NowUtc, interval: 0, stability: double.PositiveInfinity, difficulty: double.NegativeInfinity));

        var dto = acc.Build();
        var fsrs = dto.Fsrs;

        Assert.Equal(2, fsrs.Difficulty.MeasuredCardCount);
        Assert.Equal(2, fsrs.Difficulty.UnmeasuredCardCount);
        Assert.Equal(2, fsrs.Difficulty.Buckets.Single(b => b.Label == "1-2").Count);
        Assert.NotNull(fsrs.Difficulty.Average);
        Assert.True(double.IsFinite(fsrs.Difficulty.Average!.Value));

        Assert.Equal(2, fsrs.Stability.MeasuredCardCount);
        Assert.Equal(2, fsrs.Stability.UnmeasuredCardCount);
        Assert.Equal(2, fsrs.Stability.Buckets.Single(b => b.Label == "<1d").Count);
        Assert.NotNull(fsrs.Stability.AverageDays);
        Assert.True(double.IsFinite(fsrs.Stability.AverageDays!.Value));
        Assert.True(fsrs.Stability.AverageDays!.Value >= 0.0);

        Assert.Equal(3, fsrs.EstimatedKnowledge.ReviewedCardCount);
        Assert.Equal(1, fsrs.EstimatedKnowledge.EstimatedCardCount);
        Assert.True(double.IsFinite(fsrs.EstimatedKnowledge.TotalMemorizedCards));
        Assert.NotNull(fsrs.EstimatedKnowledge.AverageRetrievabilityPct);
        Assert.True(double.IsFinite(fsrs.EstimatedKnowledge.AverageRetrievabilityPct!.Value));
        Assert.NotNull(fsrs.Retrievability.AveragePct);
        Assert.True(double.IsFinite(fsrs.Retrievability.AveragePct!.Value));
    }

    [Fact]
    public void LegacyNullSuspendReason_RangeBuckets_ReviewIntervals12Bins_AndTrueRetentionHorizons()
    {
        // 1. Legacy IsSuspended = true, SuspendReason = null -> SuspendedManual + ReviewIntervals 12 bins
        int[] intervals = { 1, 2, 4, 8, 15, 21, 32, 62, 92, 183, 386, 766 };
        var acc3m = CreateAccumulator(range: "3m");
        acc3m.AddCard(MakeCard(100, isSuspended: true, suspendReason: null, wordStatus: 2));
        for (int i = 0; i < intervals.Length; i++)
        {
            acc3m.AddCard(MakeCard(i + 1, isLearning: false, hasEverGraduated: true, interval: intervals[i], stability: intervals[i], difficulty: 5.0));
        }

        // True retention logs across all 6 horizons
        acc3m.AddLog(MakeLog(8, NowUtc.AddDays(-400), studyDay: Today.AddDays(-400), grade: 2, kind: (int)SrsReviewKind.Review, oldInterval: 40));
        acc3m.AddLog(MakeLog(1, NowUtc.AddDays(-200), studyDay: Today.AddDays(-200), grade: 2, kind: (int)SrsReviewKind.Review, oldInterval: 5));
        acc3m.AddLog(MakeLog(7, NowUtc.AddDays(-60), studyDay: Today.AddDays(-60), grade: 0, kind: (int)SrsReviewKind.Review, oldInterval: 30));
        acc3m.AddLog(MakeLog(6, NowUtc.AddDays(-15), studyDay: Today.AddDays(-15), grade: 2, kind: (int)SrsReviewKind.Review, oldInterval: 21));
        acc3m.AddLog(MakeLog(2, NowUtc.AddDays(-3), studyDay: Today.AddDays(-3), grade: 0, kind: (int)SrsReviewKind.Review, oldInterval: 10));
        acc3m.AddLog(MakeLog(1, NowUtc, studyDay: Today, grade: 2, kind: (int)SrsReviewKind.Review, oldInterval: 5));

        var dto3m = acc3m.Build();

        Assert.Equal(1, dto3m.CardCounts.SuspendedManual);
        Assert.Equal(0, dto3m.CardCounts.SuspendedLeech);
        Assert.Equal(0, dto3m.CardCounts.SuspendedByStatus);

        Assert.Equal("day", dto3m.ReviewsHistory.BucketType);
        Assert.Equal(90, dto3m.ReviewsHistory.TotalDays);
        Assert.Equal(90, dto3m.FutureDue.HorizonDays);

        Assert.Equal(12, dto3m.ReviewIntervals.GraduatedCardCount);
        Assert.Equal(12, dto3m.ReviewIntervals.Buckets.Count);
        Assert.All(dto3m.ReviewIntervals.Buckets, b => Assert.Equal(1, b.Count));
        Assert.All(dto3m.ReviewIntervals.Buckets.Take(5), b => Assert.False(b.IsMature));
        Assert.All(dto3m.ReviewIntervals.Buckets.Skip(5), b => Assert.True(b.IsMature));
        Assert.Equal(131.0, dto3m.ReviewIntervals.AverageDays);
        Assert.Equal(26.5, dto3m.ReviewIntervals.MedianDays);
        Assert.Equal(557.0, dto3m.ReviewIntervals.P95Days);
        Assert.Equal(766, dto3m.ReviewIntervals.MaxDays);

        var periods = dto3m.TrueRetention.Periods.ToDictionary(p => p.PeriodKey);
        Assert.Equal((1, 1, 0, 0), (periods["today"].YoungPassed, periods["today"].YoungTotal, periods["today"].MaturePassed, periods["today"].MatureTotal));
        Assert.Equal((1, 2, 0, 0), (periods["7d"].YoungPassed, periods["7d"].YoungTotal, periods["7d"].MaturePassed, periods["7d"].MatureTotal));
        Assert.Equal((1, 2, 1, 1), (periods["30d"].YoungPassed, periods["30d"].YoungTotal, periods["30d"].MaturePassed, periods["30d"].MatureTotal));
        Assert.Equal((1, 2, 1, 2), (periods["90d"].YoungPassed, periods["90d"].YoungTotal, periods["90d"].MaturePassed, periods["90d"].MatureTotal));
        Assert.Equal((2, 3, 1, 2), (periods["365d"].YoungPassed, periods["365d"].YoungTotal, periods["365d"].MaturePassed, periods["365d"].MatureTotal));
        Assert.Equal((2, 3, 2, 3), (periods["all"].YoungPassed, periods["all"].YoungTotal, periods["all"].MaturePassed, periods["all"].MatureTotal));

        // 2. "1y" -> week buckets + 365d forecast
        var acc1y = CreateAccumulator(range: "1y");
        acc1y.AddCard(MakeCard(1, interval: 5));
        var dto1y = acc1y.Build();
        Assert.Equal("week", dto1y.ReviewsHistory.BucketType);
        Assert.Equal(365, dto1y.ReviewsHistory.TotalDays);
        Assert.Equal(365, dto1y.FutureDue.HorizonDays);

        // 3. "all" switches dynamically: <=90d -> day, 91..365d -> week, >365d -> month
        var accAllDay = CreateAccumulator(range: "all");
        accAllDay.AddCard(MakeCard(1, createdAt: TodayStartUtc.AddDays(-20)));
        Assert.Equal("day", accAllDay.Build().ReviewsHistory.BucketType);

        var accAllWeek = CreateAccumulator(range: "all");
        accAllWeek.AddCard(MakeCard(1, createdAt: TodayStartUtc.AddDays(-120)));
        Assert.Equal("week", accAllWeek.Build().ReviewsHistory.BucketType);

        var accAllMonth = CreateAccumulator(range: "all");
        accAllMonth.AddCard(MakeCard(1, createdAt: TodayStartUtc.AddDays(-400)));
        Assert.Equal("month", accAllMonth.Build().ReviewsHistory.BucketType);
    }
}
