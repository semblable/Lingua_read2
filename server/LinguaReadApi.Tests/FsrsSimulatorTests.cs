using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using Xunit;
using Xunit.Abstractions;

namespace LinguaReadApi.Tests;

/// <summary>Unit and performance tests for <see cref="FsrsSimulator"/> and <see cref="SimGradeProfile"/>.</summary>
public class FsrsSimulatorTests
{
    private static readonly DateTime FixedNowUtc = new(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
    private readonly ITestOutputHelper _output;

    public FsrsSimulatorTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static List<SimInputCard> BuildDeck(int activeCount, int newCount = 0)
    {
        var cards = new List<SimInputCard>(activeCount + newCount);
        for (int i = 0; i < activeCount; i++)
        {
            int interval = 2 + (i % 40);
            int dueOffset = (i % 20) - 2; // mix of overdue, due today, and upcoming
            cards.Add(new SimInputCard(
                IsLearning: false,
                HasEverGraduated: true,
                LastReviewedAt: FixedNowUtc.AddDays(-(interval - dueOffset)),
                NextReviewAt: FixedNowUtc.AddDays(dueOffset),
                Interval: interval,
                Stability: interval,
                Difficulty: 4.0 + (i % 5)));
        }

        for (int i = 0; i < newCount; i++)
        {
            cards.Add(new SimInputCard(
                IsLearning: false,
                HasEverGraduated: false,
                LastReviewedAt: null,
                NextReviewAt: FixedNowUtc,
                Interval: 0,
                Stability: null,
                Difficulty: null));
        }

        return cards;
    }

    [Fact]
    public void Simulate_IsDeterministic_GivenIdenticalInputs()
    {
        var cards = BuildDeck(activeCount: 150, newCount: 50);
        var request = new SrsSimulationRequestDto
        {
            Days = 60,
            DesiredRetention = 0.90,
            NewCardsPerDay = 10,
            MaxReviewsPerDay = 120,
            UnlimitedNewCards = true,
            IncludeTradeoffCurve = true,
        };

        var first = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc, avgReviewDurationMs: 5000);
        var second = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc, avgReviewDurationMs: 5000);

        Assert.Equal(first.AverageDailyReviews, second.AverageDailyReviews);
        Assert.Equal(first.PeakDailyReviews, second.PeakDailyReviews);
        Assert.Equal(first.EndMemorizedCards, second.EndMemorizedCards);
        Assert.Equal(first.DailyProjection.Count, second.DailyProjection.Count);

        for (int i = 0; i < first.DailyProjection.Count; i++)
        {
            Assert.Equal(first.DailyProjection[i].Date, second.DailyProjection[i].Date);
            Assert.Equal(first.DailyProjection[i].Reviews, second.DailyProjection[i].Reviews);
            Assert.Equal(first.DailyProjection[i].NewCards, second.DailyProjection[i].NewCards);
            Assert.Equal(first.DailyProjection[i].MemorizedCards, second.DailyProjection[i].MemorizedCards);
        }

        Assert.NotNull(first.TradeoffCurve);
        Assert.NotNull(second.TradeoffCurve);
        for (int i = 0; i < first.TradeoffCurve!.Count; i++)
        {
            Assert.Equal(first.TradeoffCurve[i].DesiredRetention, second.TradeoffCurve![i].DesiredRetention);
            Assert.Equal(first.TradeoffCurve[i].AvgDailyReviews, second.TradeoffCurve[i].AvgDailyReviews);
            Assert.Equal(first.TradeoffCurve[i].EndMemorizedCards, second.TradeoffCurve[i].EndMemorizedCards);
            Assert.Equal(first.TradeoffCurve[i].MinutesPerDayEstimate, second.TradeoffCurve[i].MinutesPerDayEstimate);
        }
    }

    [Fact]
    public void Simulate_HigherDesiredRetention_YieldsMoreReviewsAndHigherMemorizedCards()
    {
        var cards = BuildDeck(activeCount: 200, newCount: 100);

        var lowReq = new SrsSimulationRequestDto
        {
            Days = 90,
            DesiredRetention = 0.75,
            NewCardsPerDay = 10,
            MaxReviewsPerDay = 1000,
            UnlimitedNewCards = true,
        };
        var highReq = new SrsSimulationRequestDto
        {
            Days = 90,
            DesiredRetention = 0.95,
            NewCardsPerDay = 10,
            MaxReviewsPerDay = 1000,
            UnlimitedNewCards = true,
        };

        var lowRes = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, lowReq, nowUtc: FixedNowUtc);
        var highRes = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, highReq, nowUtc: FixedNowUtc);

        Assert.True(highRes.AverageDailyReviews > lowRes.AverageDailyReviews,
            $"Expected 0.95 AvgDailyReviews ({highRes.AverageDailyReviews}) > 0.75 ({lowRes.AverageDailyReviews})");
        Assert.True(highRes.EndMemorizedCards > lowRes.EndMemorizedCards,
            $"Expected 0.95 EndMemorizedCards ({highRes.EndMemorizedCards}) > 0.75 ({lowRes.EndMemorizedCards})");
    }

    [Fact]
    public void Simulate_MaxReviewsPerDayCap_IsRespectedOnEveryDay()
    {
        var cards = Enumerable.Range(0, 200).Select(_ => new SimInputCard(
            IsLearning: false,
            HasEverGraduated: true,
            LastReviewedAt: FixedNowUtc.AddDays(-5),
            NextReviewAt: FixedNowUtc.AddDays(-1),
            Interval: 4,
            Stability: 4.0,
            Difficulty: 5.0)).ToList();

        const int maxReviewsPerDay = 15;
        var request = new SrsSimulationRequestDto
        {
            Days = 30,
            DesiredRetention = 0.90,
            NewCardsPerDay = 10,
            MaxReviewsPerDay = maxReviewsPerDay,
            UnlimitedNewCards = true,
        };

        var result = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);

        Assert.All(result.DailyProjection, day =>
        {
            Assert.InRange(day.Reviews, 0, maxReviewsPerDay);
            Assert.InRange(day.Reviews + day.NewCards, 0, maxReviewsPerDay);
        });
        Assert.True(result.PeakDailyReviews <= maxReviewsPerDay);
    }

    [Fact]
    public void Simulate_UnlimitedNewCardsFalse_StopsWhenBacklogDepletes_WhileTrueContinues()
    {
        var cards = BuildDeck(activeCount: 0, newCount: 5);

        var finiteReq = new SrsSimulationRequestDto
        {
            Days = 10,
            DesiredRetention = 0.90,
            NewCardsPerDay = 3,
            MaxReviewsPerDay = 100,
            UnlimitedNewCards = false,
        };
        var unlimitedReq = new SrsSimulationRequestDto
        {
            Days = 10,
            DesiredRetention = 0.90,
            NewCardsPerDay = 3,
            MaxReviewsPerDay = 100,
            UnlimitedNewCards = true,
        };

        var finiteRes = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, finiteReq, nowUtc: FixedNowUtc);
        var unlimitedRes = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, unlimitedReq, nowUtc: FixedNowUtc);

        Assert.Equal(5, finiteRes.DailyProjection.Sum(d => d.NewCards));
        Assert.Equal(3, finiteRes.DailyProjection[0].NewCards);
        Assert.Equal(2, finiteRes.DailyProjection[1].NewCards);
        Assert.All(finiteRes.DailyProjection.Skip(2), d => Assert.Equal(0, d.NewCards));

        Assert.Equal(30, unlimitedRes.DailyProjection.Sum(d => d.NewCards));
        Assert.All(unlimitedRes.DailyProjection, d => Assert.Equal(3, d.NewCards));
    }

    [Fact]
    public void Simulate_IncludeTradeoffCurve_ProducesFivePointsWithOptionalMinutesEstimate()
    {
        var cards = BuildDeck(activeCount: 100, newCount: 30);
        var request = new SrsSimulationRequestDto
        {
            Days = 30,
            DesiredRetention = 0.85,
            NewCardsPerDay = 5,
            MaxReviewsPerDay = 200,
            IncludeTradeoffCurve = true,
        };

        var withDuration = FsrsSimulator.Simulate(
            cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc, avgReviewDurationMs: 6_000);

        Assert.NotNull(withDuration.TradeoffCurve);
        Assert.Equal(5, withDuration.TradeoffCurve!.Count);
        Assert.Equal(new[] { 0.75, 0.80, 0.85, 0.90, 0.95 },
            withDuration.TradeoffCurve.Select(p => p.DesiredRetention).ToArray());

        foreach (var point in withDuration.TradeoffCurve)
        {
            Assert.NotNull(point.MinutesPerDayEstimate);
            var pointReq = new SrsSimulationRequestDto
            {
                Days = request.Days,
                DesiredRetention = point.DesiredRetention,
                NewCardsPerDay = request.NewCardsPerDay,
                MaxReviewsPerDay = request.MaxReviewsPerDay,
                UnlimitedNewCards = request.UnlimitedNewCards,
                IncludeTradeoffCurve = false,
            };
            var pointSim = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, pointReq, nowUtc: FixedNowUtc);
            double totalReviews = pointSim.DailyProjection.Sum(d => d.Reviews);
            double totalNewCards = pointSim.DailyProjection.Sum(d => d.NewCards);
            var expectedMinutes = Math.Round((totalReviews + totalNewCards) / request.Days * 6_000.0 / 60_000.0, 1);
            Assert.Equal(expectedMinutes, point.MinutesPerDayEstimate);
        }

        var withoutDuration = FsrsSimulator.Simulate(
            cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc, avgReviewDurationMs: null);
        Assert.Null(withoutDuration.MinutesPerDayEstimate);
        Assert.All(withoutDuration.TradeoffCurve!, p => Assert.Null(p.MinutesPerDayEstimate));

        var disabledReq = new SrsSimulationRequestDto
        {
            Days = 30,
            IncludeTradeoffCurve = false,
        };
        var disabledRes = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, disabledReq, nowUtc: FixedNowUtc);
        Assert.Null(disabledRes.TradeoffCurve);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Simulate_EstimatesTimeForNewCardsWithOrWithoutTradeoff(bool includeTradeoff)
    {
        var request = new SrsSimulationRequestDto
        {
            Days = 1,
            NewCardsPerDay = 20,
            IncludeTradeoffCurve = includeTradeoff,
        };

        var result = FsrsSimulator.Simulate(
            Array.Empty<SimInputCard>(), SimGradeProfile.Default, request,
            nowUtc: FixedNowUtc, avgReviewDurationMs: 30_000);

        var day = Assert.Single(result.DailyProjection);
        Assert.Equal(0, day.Reviews);
        Assert.Equal(20, day.NewCards);
        Assert.Equal(10.0, result.MinutesPerDayEstimate);
        if (includeTradeoff)
            Assert.All(result.TradeoffCurve!, point => Assert.Equal(result.MinutesPerDayEstimate, point.MinutesPerDayEstimate));
    }

    [Fact]
    public void Simulate_PreCanceledToken_ThrowsOperationCanceledException()
    {
        var cards = BuildDeck(activeCount: 50);
        var request = new SrsSimulationRequestDto { Days = 30 };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            FsrsSimulator.Simulate(cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc, cancellationToken: cts.Token));

        Assert.Throws<OperationCanceledException>(() =>
            FsrsSimulator.RunTradeoffCurve(cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc, cancellationToken: cts.Token));
    }

    [Fact]
    public void Simulate_365DaysBy5000Cards_CompletesRapidly()
    {
        var cards = BuildDeck(activeCount: 4_500, newCount: 500);
        var request = new SrsSimulationRequestDto
        {
            Days = 365,
            DesiredRetention = 0.90,
            NewCardsPerDay = 20,
            MaxReviewsPerDay = 400,
            UnlimitedNewCards = true,
        };

        // Warmup JIT
        _ = FsrsSimulator.Simulate(cards.Take(50).ToList(), SimGradeProfile.Default,
            new SrsSimulationRequestDto { Days = 10 }, nowUtc: FixedNowUtc);

        var sw = Stopwatch.StartNew();
        var result = FsrsSimulator.Simulate(cards, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);
        sw.Stop();

        _output.WriteLine($"FsrsSimulator 365d x 5000 cards elapsed: {sw.Elapsed.TotalMilliseconds:F2} ms");
        Assert.Equal(365, result.DailyProjection.Count);
        Assert.False(result.WasSampled);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(500),
            $"Simulation took {sw.Elapsed.TotalMilliseconds:F2} ms, expected < 500 ms");
    }

    [Fact]
    public void Simulate_LargeDeckOverMaxSimulatedDeckSize_SetsWasSampledAndScalesCounts()
    {
        var exactBoundaryDeck = BuildDeck(activeCount: FsrsSimulator.MaxSimulatedDeckSize);
        var boundaryReq = new SrsSimulationRequestDto { Days = 10, NewCardsPerDay = 0, MaxReviewsPerDay = 500 };
        var boundaryRes = FsrsSimulator.Simulate(exactBoundaryDeck, SimGradeProfile.Default, boundaryReq, nowUtc: FixedNowUtc);
        Assert.False(boundaryRes.WasSampled);

        const int largeCount = 12_000;
        var largeDeck = Enumerable.Range(0, largeCount).Select(_ => new SimInputCard(
            IsLearning: false,
            HasEverGraduated: true,
            LastReviewedAt: FixedNowUtc.AddDays(-10),
            NextReviewAt: FixedNowUtc.AddDays(50),
            Interval: 60,
            Stability: 100.0,
            Difficulty: 4.0)).ToList();

        var largeReq = new SrsSimulationRequestDto
        {
            Days = 5,
            DesiredRetention = 0.90,
            NewCardsPerDay = 0,
            MaxReviewsPerDay = 500,
            UnlimitedNewCards = false,
        };

        var largeRes = FsrsSimulator.Simulate(largeDeck, SimGradeProfile.Default, largeReq, nowUtc: FixedNowUtc);

        Assert.True(largeRes.WasSampled);
        // Memorized cards are scaled from the 10_000 sample up to 12_000 (> 10_000).
        Assert.True(largeRes.EndMemorizedCards > 10_500,
            $"Expected scaled EndMemorizedCards > 10_500 for 12_000-card deck, got {largeRes.EndMemorizedCards}");
    }

    [Fact]
    public void SimGradeProfile_FromLogs_Requires30SamplesAndIgnoresReadingCredit()
    {
        var belowThreshold = Enumerable.Repeat(((int)SrsReviewKind.Review, 2), 29)
            .Concat(Enumerable.Repeat(((int)SrsReviewKind.Reading, 2), 40));

        var fallback = SimGradeProfile.FromLogs(belowThreshold);
        Assert.False(fallback.UsedEmpiricalGrades);
        Assert.Equal(SimGradeProfile.Default.GoodPct, fallback.GoodPct);

        var empiricalLogs = Enumerable.Repeat(((int)SrsReviewKind.Review, 3), 30);
        var empirical = SimGradeProfile.FromLogs(empiricalLogs);
        Assert.True(empirical.UsedEmpiricalGrades);
        Assert.Equal(1.0, empirical.EasyPct);
        Assert.Equal(0.0, empirical.GoodPct);
    }

    [Fact]
    public void Simulate_LargeUntouchedNewBacklogWithSmallStartedDeck_DoesNotTriggerSampling()
    {
        var startedCards = BuildDeck(activeCount: 100, newCount: 0);
        var fullDeckWithHugeNewBacklog = BuildDeck(activeCount: 100, newCount: 15_000);
        var request = new SrsSimulationRequestDto
        {
            Days = 30,
            DesiredRetention = 0.90,
            NewCardsPerDay = 10,
            MaxReviewsPerDay = 200,
            UnlimitedNewCards = false,
        };

        var directRes = FsrsSimulator.Simulate(fullDeckWithHugeNewBacklog, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);
        var overrideRes = FsrsSimulator.Simulate(
            startedCards,
            SimGradeProfile.Default,
            request,
            nowUtc: FixedNowUtc,
            untouchedNewCountOverride: 15_000,
            totalStartedCountOverride: 100);

        Assert.False(directRes.WasSampled);
        Assert.False(overrideRes.WasSampled);
        Assert.Equal(directRes.AverageDailyReviews, overrideRes.AverageDailyReviews);
        Assert.Equal(directRes.EndMemorizedCards, overrideRes.EndMemorizedCards);
        Assert.Equal(300, directRes.DailyProjection.Sum(d => d.NewCards));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Simulate_SampledStartedDeck_IntroducesAndReviewsLastUntouchedCard(bool useCountOverrides)
    {
        const int startedCount = 12_000;
        var farFuture = new SimInputCard(
            IsLearning: false,
            HasEverGraduated: true,
            LastReviewedAt: FixedNowUtc,
            NextReviewAt: FixedNowUtc.AddDays(50),
            Interval: 50,
            Stability: 50.0,
            Difficulty: 4.0);
        var started = Enumerable.Repeat(farFuture, startedCount).ToArray();
        var untouched = BuildDeck(activeCount: 0, newCount: 1);
        var request = new SrsSimulationRequestDto
        {
            Days = 3,
            NewCardsPerDay = 1,
            MaxReviewsPerDay = 1,
            UnlimitedNewCards = false,
        };

        var result = useCountOverrides
            ? FsrsSimulator.Simulate(started.Take(FsrsSimulator.MaxSimulatedDeckSize).ToArray(), SimGradeProfile.Default,
                request, maxIntervalDays: 1, nowUtc: FixedNowUtc, untouchedNewCountOverride: 1, totalStartedCountOverride: startedCount)
            : FsrsSimulator.Simulate(started.Concat(untouched).ToArray(), SimGradeProfile.Default,
                request, maxIntervalDays: 1, nowUtc: FixedNowUtc);
        var startedOnly = FsrsSimulator.Simulate(started, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);

        Assert.True(result.WasSampled);
        Assert.Equal(new[] { 1, 0, 0 }, result.DailyProjection.Select(day => day.NewCards));
        Assert.Equal(new[] { 0, 1, 1 }, result.DailyProjection.Select(day => day.Reviews));
        Assert.Equal(startedOnly.EndMemorizedCards + 1.0, result.EndMemorizedCards, 8);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Simulate_FractionalStartedWork_DoesNotConsumeAnExactReview(int startedDueDay)
    {
        var farFuture = new SimInputCard(false, true, FixedNowUtc, FixedNowUtc.AddDays(50), 50, 50, 4);
        var started = Enumerable.Repeat(farFuture, FsrsSimulator.MaxSimulatedDeckSize).ToArray();
        started[0] = farFuture with { NextReviewAt = FixedNowUtc.AddDays(startedDueDay) };
        var profile = new SimGradeProfile
        {
            HardPct = 0, GoodPct = 1, EasyPct = 0,
            LearnAgainPct = 1, LearnHardPct = 0, LearnGoodPct = 0, LearnEasyPct = 0,
        };
        var request = new SrsSimulationRequestDto
        {
            Days = 3,
            NewCardsPerDay = 1,
            MaxReviewsPerDay = 2,
            UnlimitedNewCards = false,
        };

        var result = FsrsSimulator.Simulate(started, profile, request, nowUtc: FixedNowUtc,
            avgReviewDurationMs: 30_000, untouchedNewCountOverride: 1, totalStartedCountOverride: 15_000);

        Assert.Equal(startedDueDay == 0 ? new[] { 2, 0, 1 } : new[] { 0, 2, 1 },
            result.DailyProjection.Select(day => day.Reviews));
        Assert.Equal(startedDueDay == 0 ? new[] { 0, 1, 0 } : new[] { 1, 0, 0 },
            result.DailyProjection.Select(day => day.NewCards));
        Assert.Equal(0.7, result.MinutesPerDayEstimate);
    }

    [Fact]
    public void Simulate_RelearningIntervalCannotBeFuzzedBelowMinimum()
    {
        var card = new SimInputCard(true, true, FixedNowUtc, FixedNowUtc, 0, 0.05, 5);
        var request = new SrsSimulationRequestDto { Days = 4, NewCardsPerDay = 0 };

        var result = FsrsSimulator.Simulate([card], SimGradeProfile.Default, request,
            maxIntervalDays: 3, lapseMinIntervalDays: 3, nowUtc: FixedNowUtc);

        Assert.Equal(new[] { 1, 0, 0, 1 }, result.DailyProjection.Select(day => day.Reviews));
    }

    [Fact]
    public void Simulate_SampledSaturatedBacklog_NeverExceedsDailyCaps()
    {
        var saturatedBacklog = Enumerable.Range(0, 12_500).Select(_ => new SimInputCard(
            IsLearning: false,
            HasEverGraduated: true,
            LastReviewedAt: FixedNowUtc.AddDays(-10),
            NextReviewAt: FixedNowUtc.AddDays(-2),
            Interval: 8,
            Stability: 8.0,
            Difficulty: 5.0)).Concat(BuildDeck(activeCount: 0, newCount: 5_000)).ToList();

        foreach (var (maxReviews, newPerDay) in new[] { (7, 3), (1, 1) })
        {
            var request = new SrsSimulationRequestDto
            {
                Days = 30,
                DesiredRetention = 0.90,
                NewCardsPerDay = newPerDay,
                MaxReviewsPerDay = maxReviews,
                UnlimitedNewCards = false,
            };

            var result = FsrsSimulator.Simulate(saturatedBacklog, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);

            Assert.True(result.WasSampled);
            Assert.True(result.PeakDailyReviews <= maxReviews);
            Assert.All(result.DailyProjection, day =>
            {
                Assert.InRange(day.Reviews, 0, maxReviews);
                Assert.InRange(day.NewCards, 0, newPerDay);
                Assert.InRange(day.Reviews + day.NewCards, 0, maxReviews);
            });
        }
    }

    [Fact]
    public void SimGradeProfile_FromLogsEntities_IgnoresRepeatedLearningSteps()
    {
        static SrsReviewLog MakeEntityLog(int kind, int grade, bool oldIsLearning, DateTime? oldLastReviewedAt) => new()
        {
            Kind = kind,
            Grade = grade,
            OldIsLearning = oldIsLearning,
            OldLastReviewedAt = oldLastReviewedAt,
        };

        // 29 first-exposure Learn logs + 40 repeated learning-step logs (OldIsLearning = true) -> below 30 threshold
        var belowThreshold = Enumerable.Range(0, 29).Select(_ => MakeEntityLog((int)SrsReviewKind.Learn, 2, false, null))
            .Concat(Enumerable.Range(0, 40).Select(_ => MakeEntityLog((int)SrsReviewKind.Learn, 0, true, FixedNowUtc)));

        var fallback = SimGradeProfile.FromLogs(belowThreshold);
        Assert.False(fallback.UsedEmpiricalGrades);
        Assert.Equal(SimGradeProfile.Default.LearnGoodPct, fallback.LearnGoodPct);

        // 30 first-exposure Good logs + 40 repeated Again logs + 30 non-null OldLastReviewedAt Again logs -> 100% LearnGoodPct
        var empiricalLogs = Enumerable.Range(0, 30).Select(_ => MakeEntityLog((int)SrsReviewKind.Learn, 2, false, null))
            .Concat(Enumerable.Range(0, 40).Select(_ => MakeEntityLog((int)SrsReviewKind.Learn, 0, true, FixedNowUtc)))
            .Concat(Enumerable.Range(0, 30).Select(_ => MakeEntityLog((int)SrsReviewKind.Learn, 0, false, FixedNowUtc)));

        var empirical = SimGradeProfile.FromLogs(empiricalLogs);
        Assert.True(empirical.UsedEmpiricalGrades);
        Assert.Equal(1.0, empirical.LearnGoodPct);
        Assert.Equal(0.0, empirical.LearnAgainPct);
        Assert.Equal(0.0, empirical.LearnHardPct);
        Assert.Equal(0.0, empirical.LearnEasyPct);
    }

    [Fact]
    public void Simulate_BuriedStartedCard_ShiftsToUnburyDayInsteadOfDay0()
    {
        var futureBuried = new SimInputCard(
            IsLearning: false,
            HasEverGraduated: true,
            LastReviewedAt: FixedNowUtc.AddDays(-5),
            NextReviewAt: FixedNowUtc,
            Interval: 5,
            Stability: 5.0,
            Difficulty: 5.0,
            BuriedUntil: FixedNowUtc.AddDays(3));

        var expiredBuried = new SimInputCard(
            IsLearning: false,
            HasEverGraduated: true,
            LastReviewedAt: FixedNowUtc.AddDays(-5),
            NextReviewAt: FixedNowUtc,
            Interval: 5,
            Stability: 5.0,
            Difficulty: 5.0,
            BuriedUntil: FixedNowUtc.AddMinutes(-1));

        var request = new SrsSimulationRequestDto
        {
            Days = 6,
            DesiredRetention = 0.90,
            NewCardsPerDay = 0,
            MaxReviewsPerDay = 50,
            UnlimitedNewCards = false,
        };

        var futureRes = FsrsSimulator.Simulate(new[] { futureBuried }, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);
        Assert.Equal(0, futureRes.DailyProjection[0].Reviews);
        Assert.Equal(0, futureRes.DailyProjection[1].Reviews);
        Assert.Equal(0, futureRes.DailyProjection[2].Reviews);
        Assert.Equal(1, futureRes.DailyProjection[3].Reviews);

        var expiredRes = FsrsSimulator.Simulate(new[] { expiredBuried }, SimGradeProfile.Default, request, nowUtc: FixedNowUtc);
        Assert.Equal(1, expiredRes.DailyProjection[0].Reviews);
    }
}
