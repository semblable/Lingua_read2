using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;

namespace LinguaReadApi.Services.Srs
{
    /// <summary>Lightweight projection of an active card entering the FSRS simulator.</summary>
    public readonly record struct SimInputCard(
        bool IsLearning,
        bool HasEverGraduated,
        DateTime? LastReviewedAt,
        DateTime NextReviewAt,
        int Interval,
        double? Stability,
        double? Difficulty,
        DateTime? BuriedUntil = null);

    /// <summary>
    /// Empirical (or fallback) grade probabilities used during forward FSRS simulation.
    /// </summary>
    public sealed record SimGradeProfile
    {
        public const int MinEmpiricalSamples = 30;

        public double HardPct { get; init; } = 0.10;
        public double GoodPct { get; init; } = 0.80;
        public double EasyPct { get; init; } = 0.10;

        public double LearnAgainPct { get; init; } = 0.15;
        public double LearnHardPct { get; init; } = 0.15;
        public double LearnGoodPct { get; init; } = 0.60;
        public double LearnEasyPct { get; init; } = 0.10;

        public bool UsedEmpiricalGrades { get; init; }

        public static SimGradeProfile Default { get; } = new();

        /// <summary>
        /// Derives empirical passing-grade and initial learn-grade probabilities from pre-aggregated
        /// review counts when each bucket has at least 30 samples; otherwise falls back to defaults.
        /// </summary>
        public static SimGradeProfile FromCounts(
            int passHard,
            int passGood,
            int passEasy,
            int learnAgain,
            int learnHard,
            int learnGood,
            int learnEasy)
        {
            int passTotal = passHard + passGood + passEasy;
            int learnTotal = learnAgain + learnHard + learnGood + learnEasy;
            bool hasEmpiricalPass = passTotal >= MinEmpiricalSamples;
            bool hasEmpiricalLearn = learnTotal >= MinEmpiricalSamples;

            return new SimGradeProfile
            {
                HardPct = hasEmpiricalPass ? (double)passHard / passTotal : 0.10,
                GoodPct = hasEmpiricalPass ? (double)passGood / passTotal : 0.80,
                EasyPct = hasEmpiricalPass ? (double)passEasy / passTotal : 0.10,
                LearnAgainPct = hasEmpiricalLearn ? (double)learnAgain / learnTotal : 0.15,
                LearnHardPct = hasEmpiricalLearn ? (double)learnHard / learnTotal : 0.15,
                LearnGoodPct = hasEmpiricalLearn ? (double)learnGood / learnTotal : 0.60,
                LearnEasyPct = hasEmpiricalLearn ? (double)learnEasy / learnTotal : 0.10,
                UsedEmpiricalGrades = hasEmpiricalPass || hasEmpiricalLearn,
            };
        }

        /// <summary>
        /// Derives empirical passing-grade and first-exposure learn-grade probabilities from
        /// review logs when each bucket has at least 30 samples; otherwise falls back to defaults.
        /// </summary>
        public static SimGradeProfile FromLogs(IEnumerable<(int Kind, int Grade, bool IsFirstLearn)> logs)
        {
            ArgumentNullException.ThrowIfNull(logs);

            int passHard = 0, passGood = 0, passEasy = 0;
            int learnAgain = 0, learnHard = 0, learnGood = 0, learnEasy = 0;

            foreach (var (kind, grade, isFirstLearn) in logs)
            {
                if (kind == (int)SrsReviewKind.Review && grade is >= 1 and <= 3)
                {
                    switch (grade)
                    {
                        case 1: passHard++; break;
                        case 2: passGood++; break;
                        case 3: passEasy++; break;
                    }
                }
                else if (kind == (int)SrsReviewKind.Learn && isFirstLearn && grade is >= 0 and <= 3)
                {
                    switch (grade)
                    {
                        case 0: learnAgain++; break;
                        case 1: learnHard++; break;
                        case 2: learnGood++; break;
                        case 3: learnEasy++; break;
                    }
                }
            }

            return FromCounts(passHard, passGood, passEasy, learnAgain, learnHard, learnGood, learnEasy);
        }

        /// <summary>
        /// Derives empirical passing-grade and initial learn-grade probabilities from review
        /// logs when each bucket has at least 30 samples; otherwise falls back to defaults.
        /// </summary>
        public static SimGradeProfile FromLogs(IEnumerable<(int Kind, int Grade)> logs)
        {
            ArgumentNullException.ThrowIfNull(logs);
            return FromLogs(logs.Select(l => (l.Kind, l.Grade, l.Kind == (int)SrsReviewKind.Learn)));
        }

        /// <summary>Convenience overload accepting <see cref="SrsReviewLog"/> entities.</summary>
        public static SimGradeProfile FromLogs(IEnumerable<SrsReviewLog> logs)
        {
            ArgumentNullException.ThrowIfNull(logs);
            return FromLogs(logs.Select(l => (
                l.Kind,
                l.Grade,
                l.Kind == (int)SrsReviewKind.Learn && !l.OldIsLearning && l.OldLastReviewedAt == null)));
        }
    }

    /// <summary>
    /// Pure, allocation-free FSRS-6 forward workload and retention simulator.
    /// Uses a flat <c>struct SimCard[]</c> buffer and day-indexed scheduling buckets to run in
    /// <c>O(totalSimulatedReviews)</c> time with deterministic seeded randomness.
    /// </summary>
    public static class FsrsSimulator
    {
        public const int MaxSimulatedDeckSize = 10_000;
        public const int DefaultSeed = 42;
        public static readonly double[] TradeoffRetentionTargets = { 0.75, 0.80, 0.85, 0.90, 0.95 };

        private const int MemorizedInterpolationCardThreshold = 1500;
        private const int MemorizedInterpolationDaysThreshold = 90;
        private const int MemorizedEvaluationStride = 5;

        private struct SimCard
        {
            public double Stability;
            public double Difficulty;
            public int LastReviewDay;
            public bool IsRelearning;
        }

        private readonly record struct SimRunOutput(
            SrsSimulationResultDto Result,
            double AvgDailyTotalCards);

        /// <summary>
        /// Simulates daily review workload and expected memorized vocabulary over
        /// <paramref name="request"/>.<see cref="SrsSimulationRequestDto.Days"/> days.
        /// </summary>
        public static SrsSimulationResultDto Simulate(
            IReadOnlyList<SimInputCard> cards,
            SimGradeProfile gradeProfile,
            SrsSimulationRequestDto request,
            FsrsParameters? parameters = null,
            int maxIntervalDays = 36500,
            int lapseMinIntervalDays = 1,
            int dayStartHour = SrsDay.DefaultDayStartHour,
            DateTime? nowUtc = null,
            double? avgReviewDurationMs = null,
            CancellationToken cancellationToken = default,
            int? untouchedNewCountOverride = null,
            int? totalStartedCountOverride = null)
        {
            ArgumentNullException.ThrowIfNull(cards);
            ArgumentNullException.ThrowIfNull(gradeProfile);
            ArgumentNullException.ThrowIfNull(request);

            var (startedDeck, totalStarted, untouchedNewCount, wasSampled) =
                PrepareDeck(cards, untouchedNewCountOverride, totalStartedCountOverride);
            var fsrs = new FsrsAlgorithm(parameters ?? FsrsParameters.Default);

            int days = Math.Clamp(request.Days, 1, 365);
            double desiredRetention = double.IsFinite(request.DesiredRetention)
                ? Math.Clamp(request.DesiredRetention, 0.5, 0.99)
                : 0.90;
            int newCardsPerDay = Math.Clamp(request.NewCardsPerDay, 0, 500);
            int maxReviewsPerDay = Math.Clamp(request.MaxReviewsPerDay, 1, 2000);
            int clampedMaxInterval = Math.Max(1, maxIntervalDays);
            int clampedLapseMin = Math.Clamp(lapseMinIntervalDays, 1, clampedMaxInterval);
            int tzOffset = TimezoneOffset.Clamp(request.TimezoneOffsetMinutes);
            int clampedDayStart = SrsDay.ClampDayStartHour(dayStartHour);
            DateTime effectiveNowUtc = SrsDay.AsUtc(nowUtc ?? DateTime.UtcNow);
            double? sanitizedAvgDurationMs = avgReviewDurationMs is { } ms && double.IsFinite(ms) && ms >= 0
                ? ms
                : null;

            var scratchBuffer = AllocateScratchBuffer(
                startedDeck,
                untouchedNewCount,
                totalStarted,
                wasSampled,
                days,
                newCardsPerDay,
                maxReviewsPerDay,
                request.UnlimitedNewCards);

            var primaryRun = RunCore(
                startedDeck,
                totalStarted,
                untouchedNewCount,
                wasSampled,
                gradeProfile,
                fsrs,
                scratchBuffer,
                days,
                desiredRetention,
                newCardsPerDay,
                maxReviewsPerDay,
                request.UnlimitedNewCards,
                clampedMaxInterval,
                clampedLapseMin,
                tzOffset,
                clampedDayStart,
                effectiveNowUtc,
                computeDailyProjection: true,
                cancellationToken);

            var result = primaryRun.Result;
            if (request.IncludeTradeoffCurve)
            {
                result.TradeoffCurve = RunTradeoffCurveCore(
                    startedDeck,
                    totalStarted,
                    untouchedNewCount,
                    wasSampled,
                    gradeProfile,
                    fsrs,
                    scratchBuffer,
                    days,
                    newCardsPerDay,
                    maxReviewsPerDay,
                    request.UnlimitedNewCards,
                    clampedMaxInterval,
                    clampedLapseMin,
                    tzOffset,
                    clampedDayStart,
                    effectiveNowUtc,
                    sanitizedAvgDurationMs,
                    primaryRetention: desiredRetention,
                    primaryRun: primaryRun,
                    cancellationToken);
            }

            return result;
        }

        /// <summary>
        /// Evaluates the 5 standard retention targets (<c>0.75..0.95</c>) to compare daily
        /// review workload against end-of-horizon memorized vocabulary.
        /// </summary>
        public static List<SrsRetentionTradeoffPointDto> RunTradeoffCurve(
            IReadOnlyList<SimInputCard> cards,
            SimGradeProfile gradeProfile,
            SrsSimulationRequestDto request,
            FsrsParameters? parameters = null,
            int maxIntervalDays = 36500,
            int lapseMinIntervalDays = 1,
            int dayStartHour = SrsDay.DefaultDayStartHour,
            DateTime? nowUtc = null,
            double? avgReviewDurationMs = null,
            CancellationToken cancellationToken = default,
            int? untouchedNewCountOverride = null,
            int? totalStartedCountOverride = null)
        {
            ArgumentNullException.ThrowIfNull(cards);
            ArgumentNullException.ThrowIfNull(gradeProfile);
            ArgumentNullException.ThrowIfNull(request);

            var (startedDeck, totalStarted, untouchedNewCount, wasSampled) =
                PrepareDeck(cards, untouchedNewCountOverride, totalStartedCountOverride);
            var fsrs = new FsrsAlgorithm(parameters ?? FsrsParameters.Default);

            int days = Math.Clamp(request.Days, 1, 365);
            int newCardsPerDay = Math.Clamp(request.NewCardsPerDay, 0, 500);
            int maxReviewsPerDay = Math.Clamp(request.MaxReviewsPerDay, 1, 2000);
            int clampedMaxInterval = Math.Max(1, maxIntervalDays);
            int clampedLapseMin = Math.Clamp(lapseMinIntervalDays, 1, clampedMaxInterval);
            int tzOffset = TimezoneOffset.Clamp(request.TimezoneOffsetMinutes);
            int clampedDayStart = SrsDay.ClampDayStartHour(dayStartHour);
            DateTime effectiveNowUtc = SrsDay.AsUtc(nowUtc ?? DateTime.UtcNow);
            double? sanitizedAvgDurationMs = avgReviewDurationMs is { } ms && double.IsFinite(ms) && ms >= 0
                ? ms
                : null;

            var scratchBuffer = AllocateScratchBuffer(
                startedDeck,
                untouchedNewCount,
                totalStarted,
                wasSampled,
                days,
                newCardsPerDay,
                maxReviewsPerDay,
                request.UnlimitedNewCards);

            return RunTradeoffCurveCore(
                startedDeck,
                totalStarted,
                untouchedNewCount,
                wasSampled,
                gradeProfile,
                fsrs,
                scratchBuffer,
                days,
                newCardsPerDay,
                maxReviewsPerDay,
                request.UnlimitedNewCards,
                clampedMaxInterval,
                clampedLapseMin,
                tzOffset,
                clampedDayStart,
                effectiveNowUtc,
                sanitizedAvgDurationMs,
                primaryRetention: null,
                primaryRun: null,
                cancellationToken);
        }

        private static List<SrsRetentionTradeoffPointDto> RunTradeoffCurveCore(
            IReadOnlyList<SimInputCard> startedDeck,
            int totalStarted,
            int untouchedNewCount,
            bool wasSampled,
            SimGradeProfile gradeProfile,
            FsrsAlgorithm fsrs,
            SimCard[] scratchBuffer,
            int days,
            int newCardsPerDay,
            int maxReviewsPerDay,
            bool unlimitedNewCards,
            int maxIntervalDays,
            int lapseMinIntervalDays,
            int tzOffsetMinutes,
            int dayStartHour,
            DateTime effectiveNowUtc,
            double? avgReviewDurationMs,
            double? primaryRetention,
            SimRunOutput? primaryRun,
            CancellationToken cancellationToken)
        {
            var points = new List<SrsRetentionTradeoffPointDto>(TradeoffRetentionTargets.Length);
            foreach (double target in TradeoffRetentionTargets)
            {
                cancellationToken.ThrowIfCancellationRequested();

                SimRunOutput run;
                if (primaryRun is { } existing && primaryRetention.HasValue && Math.Abs(target - primaryRetention.Value) < 1e-9)
                {
                    run = existing;
                }
                else
                {
                    run = RunCore(
                        startedDeck,
                        totalStarted,
                        untouchedNewCount,
                        wasSampled,
                        gradeProfile,
                        fsrs,
                        scratchBuffer,
                        days,
                        desiredRetention: target,
                        newCardsPerDay,
                        maxReviewsPerDay,
                        unlimitedNewCards,
                        maxIntervalDays,
                        lapseMinIntervalDays,
                        tzOffsetMinutes,
                        dayStartHour,
                        effectiveNowUtc,
                        computeDailyProjection: false,
                        cancellationToken);
                }

                points.Add(new SrsRetentionTradeoffPointDto
                {
                    DesiredRetention = target,
                    AvgDailyReviews = run.Result.AverageDailyReviews,
                    EndMemorizedCards = run.Result.EndMemorizedCards,
                    MinutesPerDayEstimate = avgReviewDurationMs.HasValue
                        ? Math.Round(run.AvgDailyTotalCards * avgReviewDurationMs.Value / 60_000.0, 1)
                        : null,
                });
            }

            return points;
        }

        private static bool IsUntouchedNew(in SimInputCard card) =>
            !card.IsLearning && card.LastReviewedAt == null;

        private static (IReadOnlyList<SimInputCard> StartedDeck, int TotalStarted, int UntouchedNewCount, bool WasSampled) PrepareDeck(
            IReadOnlyList<SimInputCard> cards,
            int? untouchedNewCountOverride,
            int? totalStartedCountOverride)
        {
            if (untouchedNewCountOverride is { } newOverride && totalStartedCountOverride is { } startedOverride)
            {
                int clampedNew = Math.Max(0, newOverride);
                int clampedStarted = Math.Max(cards.Count, startedOverride);
                bool sampled = clampedStarted > MaxSimulatedDeckSize;

                if (cards.Count <= MaxSimulatedDeckSize)
                {
                    return (cards, clampedStarted, clampedNew, sampled);
                }

                return (ReservoirSampleStarted(cards, ignoreUntouchedNew: false), clampedStarted, clampedNew, true);
            }

            int untouchedNewCount = 0;
            int startedCount = 0;
            for (int i = 0; i < cards.Count; i++)
            {
                if (IsUntouchedNew(cards[i]))
                {
                    untouchedNewCount++;
                }
                else
                {
                    startedCount++;
                }
            }

            if (startedCount <= MaxSimulatedDeckSize)
            {
                return (cards, startedCount, untouchedNewCount, false);
            }

            return (ReservoirSampleStarted(cards, ignoreUntouchedNew: true), startedCount, untouchedNewCount, true);
        }

        private static SimInputCard[] ReservoirSampleStarted(IReadOnlyList<SimInputCard> cards, bool ignoreUntouchedNew)
        {
            // Reservoir sample so large decks stay bounded without allocating a full-size shuffle buffer.
            var rng = new Random(DefaultSeed);
            var sampled = new SimInputCard[MaxSimulatedDeckSize];
            int seenStarted = 0;

            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                if (ignoreUntouchedNew && IsUntouchedNew(card))
                {
                    continue;
                }

                int index = seenStarted++;
                if (index < MaxSimulatedDeckSize)
                {
                    sampled[index] = card;
                }
                else
                {
                    int j = rng.Next(index + 1);
                    if (j < MaxSimulatedDeckSize)
                    {
                        sampled[j] = card;
                    }
                }
            }

            return sampled;
        }

        private static SimCard[] AllocateScratchBuffer(
            IReadOnlyList<SimInputCard> startedDeck,
            int untouchedNewCount,
            int totalStarted,
            bool wasSampled,
            int days,
            int newCardsPerDay,
            int maxReviewsPerDay,
            bool unlimitedNewCards)
        {
            int existingActiveCount = 0;
            for (int i = 0; i < startedDeck.Count; i++)
            {
                if (!IsUntouchedNew(startedDeck[i]))
                {
                    existingActiveCount++;
                }
            }

            double scale = wasSampled ? totalStarted / (double)MaxSimulatedDeckSize : 1.0;
            int effectiveNewPerDay = Math.Min(newCardsPerDay, maxReviewsPerDay);

            long rawBound = effectiveNewPerDay == 0
                ? 0L
                : wasSampled
                    ? (long)Math.Ceiling(days * (effectiveNewPerDay / scale)) + 1L
                    : (long)days * effectiveNewPerDay;

            if (!unlimitedNewCards)
            {
                long finiteLimit = wasSampled
                    ? (long)Math.Ceiling(untouchedNewCount / scale) + 1L
                    : untouchedNewCount;
                rawBound = Math.Min(rawBound, finiteLimit);
            }

            int maxNewSlots = (int)Math.Clamp(rawBound, 0L, int.MaxValue - existingActiveCount);
            return new SimCard[existingActiveCount + maxNewSlots];
        }

        private static SimRunOutput RunCore(
            IReadOnlyList<SimInputCard> startedDeck,
            int totalStarted,
            int untouchedNewCount,
            bool wasSampled,
            SimGradeProfile gradeProfile,
            FsrsAlgorithm fsrs,
            SimCard[] simCards,
            int days,
            double desiredRetention,
            int newCardsPerDay,
            int maxReviewsPerDay,
            bool unlimitedNewCards,
            int maxIntervalDays,
            int lapseMinIntervalDays,
            int tzOffsetMinutes,
            int dayStartHour,
            DateTime effectiveNowUtc,
            bool computeDailyProjection,
            CancellationToken cancellationToken)
        {
            DateOnly startDay = SrsDay.UserDay(effectiveNowUtc, tzOffsetMinutes, dayStartHour);
            double scale = wasSampled ? totalStarted / (double)MaxSimulatedDeckSize : 1.0;

            var dueByDay = new List<int>?[days];
            var overdueQueue = new Queue<int>();
            int activeCount = 0;

            for (int i = 0; i < startedDeck.Count; i++)
            {
                var input = startedDeck[i];
                if (IsUntouchedNew(input))
                {
                    continue;
                }

                var state = SrsCardStates.Derive(input.IsLearning, input.HasEverGraduated, input.LastReviewedAt);
                double stability;
                double difficulty;
                if (input.Stability is { } s && double.IsFinite(s)
                    && input.Difficulty is { } diff && double.IsFinite(diff))
                {
                    stability = Math.Max(s, FsrsAlgorithm.StabilityMin);
                    difficulty = Math.Clamp(diff, FsrsAlgorithm.DifficultyMin, FsrsAlgorithm.DifficultyMax);
                }
                else if (input.Interval > 0 || state is SrsCardState.Review or SrsCardState.Relearning)
                {
                    (stability, difficulty) = SrsMemoryStateInitializer.EstimateWithoutHistory(input.Interval);
                    stability = Math.Max(stability, FsrsAlgorithm.StabilityMin);
                    difficulty = Math.Clamp(difficulty, FsrsAlgorithm.DifficultyMin, FsrsAlgorithm.DifficultyMax);
                }
                else
                {
                    stability = fsrs.InitialStability(FsrsRating.Good);
                    difficulty = fsrs.InitialDifficulty(FsrsRating.Good);
                }

                int lastReviewDay = input.LastReviewedAt is { } lastUtc
                    ? SrsDay.UserDay(lastUtc, tzOffsetMinutes, dayStartHour).DayNumber - startDay.DayNumber
                    : -Math.Max(0, input.Interval);

                DateTime effectiveDueUtc = input.BuriedUntil is { } buried
                    && SrsDay.AsUtc(buried) > effectiveNowUtc
                    && SrsDay.AsUtc(buried) > SrsDay.AsUtc(input.NextReviewAt)
                    ? buried
                    : input.NextReviewAt;

                int dueDay = SrsDay.UserDay(effectiveDueUtc, tzOffsetMinutes, dayStartHour).DayNumber - startDay.DayNumber;
                int cardIdx = activeCount++;
                simCards[cardIdx] = new SimCard
                {
                    Stability = stability,
                    Difficulty = difficulty,
                    LastReviewDay = lastReviewDay,
                    IsRelearning = state == SrsCardState.Relearning,
                };

                if (dueDay < 0)
                {
                    overdueQueue.Enqueue(cardIdx);
                }
                else if (dueDay < days)
                {
                    (dueByDay[dueDay] ??= new List<int>()).Add(cardIdx);
                }
            }

            var rng = new Random(DefaultSeed);
            var dailyReviews = computeDailyProjection ? new int[days] : null;
            var dailyNewCards = computeDailyProjection ? new int[days] : null;
            var dailyMemorized = computeDailyProjection ? new double[days] : null;

            double remainingNewReal = untouchedNewCount;
            double reviewQuotaFrac = 0.0;
            double newQuotaFrac = 0.0;
            int lastExactMemorizedDay = -1;
            long totalReviews = 0;
            long totalNewCards = 0;
            int peakReviews = 0;
            double endMemorized = 0.0;

            for (int d = 0; d < days; d++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                double availReviews = 0.0;
                double availNew = 0.0;
                int dayReviewCap;
                int dayNewCap;
                if (wasSampled)
                {
                    availReviews = (maxReviewsPerDay / scale) + reviewQuotaFrac;
                    dayReviewCap = (int)Math.Floor(availReviews);

                    availNew = (newCardsPerDay / scale) + newQuotaFrac;
                    dayNewCap = (int)Math.Floor(availNew);
                }
                else
                {
                    dayReviewCap = maxReviewsPerDay;
                    dayNewCap = newCardsPerDay;
                }

                int initialOverdueCount = overdueQueue.Count;
                var todayDue = dueByDay[d];
                int todayDueCount = todayDue?.Count ?? 0;
                int dueCount = initialOverdueCount + todayDueCount;

                int reviewsDone = 0;
                while (reviewsDone < dayReviewCap && overdueQueue.Count > 0)
                {
                    int cardIdx = overdueQueue.Dequeue();
                    SimulateSingleReview(
                        ref simCards[cardIdx],
                        cardIdx,
                        d,
                        days,
                        desiredRetention,
                        maxIntervalDays,
                        lapseMinIntervalDays,
                        fsrs,
                        gradeProfile,
                        rng,
                        dueByDay);
                    reviewsDone++;
                }

                if (todayDue != null)
                {
                    int todayIdx = 0;
                    while (reviewsDone < dayReviewCap && todayIdx < todayDueCount)
                    {
                        int cardIdx = todayDue[todayIdx++];
                        SimulateSingleReview(
                            ref simCards[cardIdx],
                            cardIdx,
                            d,
                            days,
                            desiredRetention,
                            maxIntervalDays,
                            lapseMinIntervalDays,
                            fsrs,
                            gradeProfile,
                            rng,
                            dueByDay);
                        reviewsDone++;
                    }

                    while (todayIdx < todayDueCount)
                    {
                        overdueQueue.Enqueue(todayDue[todayIdx++]);
                    }
                }

                // Release today's bucket memory once processed.
                dueByDay[d] = null!;

                int remainingReviewRoom = Math.Max(0, dayReviewCap - reviewsDone);
                int newToIntroduce = Math.Min(dayNewCap, remainingReviewRoom);
                if (!unlimitedNewCards)
                {
                    int maxAvailNew = wasSampled
                        ? (int)Math.Floor(remainingNewReal / scale + 1e-9)
                        : (int)remainingNewReal;
                    newToIntroduce = Math.Min(newToIntroduce, Math.Max(0, maxAvailNew));
                    if (newToIntroduce > 0)
                    {
                        remainingNewReal = Math.Max(0.0, remainingNewReal - (wasSampled ? newToIntroduce * scale : newToIntroduce));
                    }
                }

                for (int n = 0; n < newToIntroduce; n++)
                {
                    FsrsRating learnRating = SampleLearnRating(rng, gradeProfile);
                    double stability = fsrs.InitialStability(learnRating);
                    double difficulty = fsrs.InitialDifficulty(learnRating);
                    int nextInterval = fsrs.NextIntervalDays(stability, desiredRetention, maxIntervalDays);
                    nextInterval = FsrsAlgorithm.Fuzz(nextInterval, maxIntervalDays, rng);

                    int cardIdx = activeCount++;
                    simCards[cardIdx] = new SimCard
                    {
                        Stability = stability,
                        Difficulty = difficulty,
                        LastReviewDay = d,
                        IsRelearning = false,
                    };

                    if (nextInterval < days - d)
                    {
                        int nextDay = d + nextInterval;
                        (dueByDay[nextDay] ??= new List<int>()).Add(cardIdx);
                    }
                }

                int reportedReviews;
                int reportedNew;
                if (wasSampled)
                {
                    reviewQuotaFrac = (reviewsDone + newToIntroduce) == dayReviewCap
                        ? availReviews - dayReviewCap
                        : 0.0;
                    newQuotaFrac = newToIntroduce == dayNewCap
                        ? availNew - dayNewCap
                        : 0.0;

                    if (reviewsDone == dayReviewCap && dueCount >= dayReviewCap && dayReviewCap > 0)
                    {
                        reportedReviews = maxReviewsPerDay;
                        reportedNew = 0;
                    }
                    else
                    {
                        reportedReviews = Math.Min(maxReviewsPerDay, (int)Math.Round(reviewsDone * scale));
                        reportedNew = Math.Min(newCardsPerDay, (int)Math.Round(newToIntroduce * scale));
                        if (reportedReviews + reportedNew > maxReviewsPerDay)
                        {
                            reportedNew = Math.Max(0, maxReviewsPerDay - reportedReviews);
                        }
                    }
                }
                else
                {
                    reportedReviews = reviewsDone;
                    reportedNew = newToIntroduce;
                }

                totalReviews += reportedReviews;
                totalNewCards += reportedNew;
                if (reportedReviews > peakReviews)
                {
                    peakReviews = reportedReviews;
                }

                if (computeDailyProjection)
                {
                    dailyReviews![d] = reportedReviews;
                    dailyNewCards![d] = reportedNew;

                    bool interpolate = activeCount > MemorizedInterpolationCardThreshold
                        && days > MemorizedInterpolationDaysThreshold;
                    bool evaluateExact = !interpolate
                        || d == 0
                        || d == days - 1
                        || d % MemorizedEvaluationStride == 0;

                    if (evaluateExact)
                    {
                        double sumR = ComputeExactMemorized(simCards, activeCount, d, fsrs) * scale;
                        dailyMemorized![d] = sumR;

                        if (lastExactMemorizedDay >= 0 && d - lastExactMemorizedDay > 1)
                        {
                            InterpolateRange(dailyMemorized, lastExactMemorizedDay, d);
                        }

                        lastExactMemorizedDay = d;
                    }
                }
                else if (d == days - 1)
                {
                    endMemorized = ComputeExactMemorized(simCards, activeCount, d, fsrs) * scale;
                }
            }

            List<SrsSimulationDayDto> projection;
            if (computeDailyProjection)
            {
                projection = new List<SrsSimulationDayDto>(days);
                for (int d = 0; d < days; d++)
                {
                    projection.Add(new SrsSimulationDayDto
                    {
                        DayIndex = d,
                        Date = startDay.AddDays(d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        Reviews = dailyReviews![d],
                        NewCards = dailyNewCards![d],
                        MemorizedCards = dailyMemorized![d],
                    });
                }
                endMemorized = dailyMemorized![days - 1];
            }
            else
            {
                projection = new List<SrsSimulationDayDto>(0);
            }

            var dto = new SrsSimulationResultDto
            {
                DailyProjection = projection,
                AverageDailyReviews = totalReviews / (double)days,
                PeakDailyReviews = peakReviews,
                EndMemorizedCards = endMemorized,
                WasSampled = wasSampled,
                UsedEmpiricalGrades = gradeProfile.UsedEmpiricalGrades,
            };

            return new SimRunOutput(dto, (totalReviews + totalNewCards) / (double)days);
        }

        private static void SimulateSingleReview(
            ref SimCard card,
            int cardIdx,
            int d,
            int days,
            double desiredRetention,
            int maxIntervalDays,
            int lapseMinIntervalDays,
            FsrsAlgorithm fsrs,
            SimGradeProfile gradeProfile,
            Random rng,
            List<int>?[] dueByDay)
        {
            int elapsed = Math.Max(0, d - card.LastReviewDay);
            double r = fsrs.Retrievability(elapsed, card.Stability);
            bool passed = rng.NextDouble() < r;

            FsrsRating rating = passed
                ? SamplePassingRating(rng, gradeProfile)
                : FsrsRating.Again;

            double nextStability = elapsed < 1
                ? fsrs.ShortTermStability(card.Stability, rating)
                : fsrs.NextStability(card.Difficulty, card.Stability, r, rating);
            double nextDifficulty = fsrs.NextDifficulty(card.Difficulty, rating);

            bool fromLapse = !passed || card.IsRelearning;
            int nextInterval = fsrs.NextIntervalDays(nextStability, desiredRetention, maxIntervalDays);
            if (fromLapse)
            {
                nextInterval = Math.Clamp(nextInterval, lapseMinIntervalDays, maxIntervalDays);
            }
            nextInterval = FsrsAlgorithm.Fuzz(nextInterval, maxIntervalDays, rng);

            card.Stability = nextStability;
            card.Difficulty = nextDifficulty;
            card.LastReviewDay = d;
            card.IsRelearning = !passed;

            if (nextInterval < days - d)
            {
                int nextDay = d + nextInterval;
                (dueByDay[nextDay] ??= new List<int>()).Add(cardIdx);
            }
        }

        private static double ComputeExactMemorized(SimCard[] simCards, int activeCount, int dayIndex, FsrsAlgorithm fsrs)
        {
            double sum = 0.0;
            for (int i = 0; i < activeCount; i++)
            {
                ref readonly var card = ref simCards[i];
                int elapsed = Math.Max(0, dayIndex - card.LastReviewDay);
                sum += fsrs.Retrievability(elapsed, card.Stability);
            }
            return sum;
        }

        private static void InterpolateRange(double[] values, int startDay, int endDay)
        {
            int span = endDay - startDay;
            double startVal = values[startDay];
            double delta = values[endDay] - startVal;

            for (int k = startDay + 1; k < endDay; k++)
            {
                values[k] = startVal + delta * ((double)(k - startDay) / span);
            }
        }

        private static FsrsRating SamplePassingRating(Random rng, SimGradeProfile profile)
        {
            double roll = rng.NextDouble();
            if (roll < profile.HardPct)
            {
                return FsrsRating.Hard;
            }
            if (roll < profile.HardPct + profile.GoodPct)
            {
                return FsrsRating.Good;
            }
            return FsrsRating.Easy;
        }

        private static FsrsRating SampleLearnRating(Random rng, SimGradeProfile profile)
        {
            double roll = rng.NextDouble();
            if (roll < profile.LearnAgainPct)
            {
                return FsrsRating.Again;
            }
            if (roll < profile.LearnAgainPct + profile.LearnHardPct)
            {
                return FsrsRating.Hard;
            }
            if (roll < profile.LearnAgainPct + profile.LearnHardPct + profile.LearnGoodPct)
            {
                return FsrsRating.Good;
            }
            return FsrsRating.Easy;
        }
    }
}
