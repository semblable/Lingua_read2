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
        private const double ReviewRoomTolerance = 1e-9;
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

        /// <summary>
        /// Simulates daily review workload and expected memorized vocabulary over
        /// <paramref name="request"/>.<see cref="SrsSimulationRequestDto.Days"/> days.
        /// </summary>
        /// <param name="newCardsAvailableByDay">In finite mode, the number of untouched new cards
        /// first available on each day, including day zero. Without a schedule the entire backlog is available immediately.</param>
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
            int? totalStartedCountOverride = null,
            IReadOnlyList<int>? newCardsAvailableByDay = null)
        {
            ArgumentNullException.ThrowIfNull(cards);
            ArgumentNullException.ThrowIfNull(gradeProfile);
            ArgumentNullException.ThrowIfNull(request);

            var (startedDeck, totalStarted, untouchedNewCount, wasSampled) =
                PrepareDeck(cards, untouchedNewCountOverride, totalStartedCountOverride);
            untouchedNewCount = newCardsAvailableByDay?.Sum() ?? untouchedNewCount;
            var fsrs = new FsrsAlgorithm(parameters ?? FsrsParameters.Default);
            double startedCardWeight = wasSampled ? totalStarted / (double)MaxSimulatedDeckSize : 1.0;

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
                days,
                newCardsPerDay,
                maxReviewsPerDay,
                request.UnlimitedNewCards);

            var result = RunCore(
                startedDeck,
                untouchedNewCount,
                newCardsAvailableByDay,
                startedCardWeight,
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
                sanitizedAvgDurationMs,
                computeDailyProjection: true,
                cancellationToken);

            if (request.IncludeTradeoffCurve)
            {
                result.TradeoffCurve = RunTradeoffCurveCore(
                    startedDeck,
                    untouchedNewCount,
                    newCardsAvailableByDay,
                    startedCardWeight,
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
                    primaryRun: result,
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
            double startedCardWeight = wasSampled ? totalStarted / (double)MaxSimulatedDeckSize : 1.0;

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
                days,
                newCardsPerDay,
                maxReviewsPerDay,
                request.UnlimitedNewCards);

            return RunTradeoffCurveCore(
                startedDeck,
                untouchedNewCount,
                newCardsAvailableByDay: null,
                startedCardWeight,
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
            int untouchedNewCount,
            IReadOnlyList<int>? newCardsAvailableByDay,
            double startedCardWeight,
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
            SrsSimulationResultDto? primaryRun,
            CancellationToken cancellationToken)
        {
            var points = new List<SrsRetentionTradeoffPointDto>(TradeoffRetentionTargets.Length);
            foreach (double target in TradeoffRetentionTargets)
            {
                cancellationToken.ThrowIfCancellationRequested();

                SrsSimulationResultDto run;
                if (primaryRun is { } existing && primaryRetention.HasValue && Math.Abs(target - primaryRetention.Value) < 1e-9)
                {
                    run = existing;
                }
                else
                {
                    run = RunCore(
                        startedDeck,
                        untouchedNewCount,
                        newCardsAvailableByDay,
                        startedCardWeight,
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
                        avgReviewDurationMs,
                        computeDailyProjection: false,
                        cancellationToken);
                }

                points.Add(new SrsRetentionTradeoffPointDto
                {
                    DesiredRetention = target,
                    AvgDailyReviews = run.AverageDailyReviews,
                    EndMemorizedCards = run.EndMemorizedCards,
                    MinutesPerDayEstimate = run.MinutesPerDayEstimate,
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

            int maxNewSlots = days * Math.Min(newCardsPerDay, maxReviewsPerDay);
            if (!unlimitedNewCards)
            {
                maxNewSlots = Math.Min(maxNewSlots, untouchedNewCount);
            }

            return new SimCard[existingActiveCount + maxNewSlots];
        }

        private static SrsSimulationResultDto RunCore(
            IReadOnlyList<SimInputCard> startedDeck,
            int untouchedNewCount,
            IReadOnlyList<int>? newCardsAvailableByDay,
            double startedCardWeight,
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
            double? avgReviewDurationMs,
            bool computeDailyProjection,
            CancellationToken cancellationToken)
        {
            DateOnly startDay = SrsDay.UserDay(effectiveNowUtc, tzOffsetMinutes, dayStartHour);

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

            int startedActiveCount = activeCount;
            var rng = new Random(DefaultSeed);
            var dailyReviews = computeDailyProjection ? new int[days] : null;
            var dailyNewCards = computeDailyProjection ? new int[days] : null;
            var dailyMemorized = computeDailyProjection ? new double[days] : null;

            int remainingNewCards = newCardsAvailableByDay == null ? untouchedNewCount : 0;
            double pendingReviewWork = 0.0;
            double sampledRoundingRemainder = 0.0;
            int lastExactMemorizedDay = -1;
            long totalReviews = 0;
            long totalNewCards = 0;
            int peakReviews = 0;
            double endMemorized = 0.0;

            for (int d = 0; d < days; d++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (dueByDay[d] is { } todayDue)
                {
                    foreach (int cardIdx in todayDue)
                        overdueQueue.Enqueue(cardIdx);

                    dueByDay[d] = null;
                }

                double reviewRoom = maxReviewsPerDay;
                int exactReviews = 0;
                while (reviewRoom > 0 && overdueQueue.TryPeek(out int cardIdx))
                {
                    bool isSampledReview = startedCardWeight > 1.0 && cardIdx < startedActiveCount;
                    double workToFinish = isSampledReview ? startedCardWeight - pendingReviewWork : 1.0;
                    if (workToFinish > reviewRoom + ReviewRoomTolerance)
                    {
                        // A sampled group can span days. An individual review needs a full slot.
                        if (isSampledReview)
                        {
                            pendingReviewWork += reviewRoom;
                            reviewRoom = 0;
                        }
                        break;
                    }

                    pendingReviewWork = 0;
                    reviewRoom = Math.Max(0, reviewRoom - workToFinish);
                    if (!isSampledReview)
                        exactReviews++;
                    overdueQueue.Dequeue();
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
                }

                // Round sampled work separately so fractional carry cannot change exact review counts.
                int sampledCapacity = maxReviewsPerDay - exactReviews;
                double estimatedSampledReviews = sampledCapacity - reviewRoom + sampledRoundingRemainder;
                int reportedSampledReviews = Math.Clamp((int)Math.Round(estimatedSampledReviews), 0, sampledCapacity);
                sampledRoundingRemainder = estimatedSampledReviews - reportedSampledReviews;
                int reportedReviews = exactReviews + reportedSampledReviews;

                int remainingWholeSlots = (int)Math.Floor(reviewRoom + ReviewRoomTolerance);
                int newToIntroduce = Math.Min(newCardsPerDay, Math.Min(remainingWholeSlots, maxReviewsPerDay - reportedReviews));
                if (!unlimitedNewCards)
                {
                    if (newCardsAvailableByDay != null && d < newCardsAvailableByDay.Count)
                        remainingNewCards += newCardsAvailableByDay[d];
                    newToIntroduce = Math.Min(newToIntroduce, remainingNewCards);
                    remainingNewCards -= newToIntroduce;
                }

                for (int n = 0; n < newToIntroduce; n++)
                {
                    FsrsRating learnRating = SampleLearnRating(rng, gradeProfile);
                    double stability = fsrs.InitialStability(learnRating);
                    double difficulty = fsrs.InitialDifficulty(learnRating);
                    int nextInterval = fsrs.ScheduleIntervalDays(stability, desiredRetention, maxIntervalDays, rng);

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

                totalReviews += reportedReviews;
                totalNewCards += newToIntroduce;
                if (reportedReviews > peakReviews)
                {
                    peakReviews = reportedReviews;
                }

                if (computeDailyProjection)
                {
                    dailyReviews![d] = reportedReviews;
                    dailyNewCards![d] = newToIntroduce;

                    bool interpolate = activeCount > MemorizedInterpolationCardThreshold
                        && days > MemorizedInterpolationDaysThreshold;
                    bool evaluateExact = !interpolate
                        || d == 0
                        || d == days - 1
                        || d % MemorizedEvaluationStride == 0;

                    if (evaluateExact)
                    {
                        double sumR = ComputeExactMemorized(simCards, startedActiveCount, activeCount, startedCardWeight, d, fsrs);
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
                    endMemorized = ComputeExactMemorized(simCards, startedActiveCount, activeCount, startedCardWeight, d, fsrs);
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

            return new SrsSimulationResultDto
            {
                DailyProjection = projection,
                AverageDailyReviews = totalReviews / (double)days,
                PeakDailyReviews = peakReviews,
                EndMemorizedCards = endMemorized,
                MinutesPerDayEstimate = avgReviewDurationMs is { } durationMs
                    ? Math.Round((totalReviews + totalNewCards) / (double)days * durationMs / 60_000.0, 1)
                    : null,
                WasSampled = startedCardWeight > 1.0,
                UsedEmpiricalGrades = gradeProfile.UsedEmpiricalGrades,
            };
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
            int nextInterval = fsrs.ScheduleIntervalDays(nextStability, desiredRetention, maxIntervalDays,
                rng, fromLapse ? lapseMinIntervalDays : 1);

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

        private static double ComputeExactMemorized(
            SimCard[] simCards, int startedActiveCount, int activeCount, double startedCardWeight, int dayIndex, FsrsAlgorithm fsrs)
        {
            if (startedCardWeight == 1.0)
                return SumRetrievability(simCards.AsSpan(0, activeCount), dayIndex, fsrs);

            return SumRetrievability(simCards.AsSpan(0, startedActiveCount), dayIndex, fsrs) * startedCardWeight
                + SumRetrievability(simCards.AsSpan(startedActiveCount, activeCount - startedActiveCount), dayIndex, fsrs);
        }

        private static double SumRetrievability(ReadOnlySpan<SimCard> simCards, int dayIndex, FsrsAlgorithm fsrs)
        {
            double sum = 0.0;
            foreach (ref readonly var card in simCards)
            {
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
