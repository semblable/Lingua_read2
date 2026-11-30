using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LinguaReadApi.Controllers;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;

namespace LinguaReadApi.Services.Srs
{
    public sealed record ForecastCardInput(
        bool IsLearning,
        int Interval,
        DateTime NextReviewAt,
        DateTime? BuriedUntil);

    public sealed record ForecastPoint(
        string Date,
        int Count,
        int OverdueCount,
        int LearningCount,
        int YoungCount,
        int MatureCount,
        int CumulativeCount);

    public sealed record ForecastComputationResult(
        IReadOnlyList<ForecastPoint> Days,
        int DueTomorrow,
        int OverdueTotal,
        int DueBeyondHorizonCount,
        double AveragePerDay);

    public sealed record SrsStatsCardInput(
        int SrsCardReviewId,
        int WordId,
        bool IsLearning,
        bool HasEverGraduated,
        DateTime? LastReviewedAt,
        DateTime NextReviewAt,
        DateTime CreatedAt,
        int Interval,
        double? Stability,
        double? Difficulty,
        int Lapses,
        bool IsSuspended,
        string? SuspendReason,
        DateTime? BuriedUntil,
        int WordStatus);

    public sealed record SrsStatsLogInput(
        int SrsCardReviewId,
        DateTime ReviewedAt,
        DateOnly? StudyDay,
        int Grade,
        int Kind,
        int OldInterval,
        int? NewInterval,
        int? DurationMs,
        int WordStatus);

    /// <summary>
    /// Pure, EF-free SRS statistics helpers and streaming accumulator.
    /// </summary>
    public static class SrsStatsCalculator
    {
        public static string NormalizeRange(string? range) => range?.Trim().ToLowerInvariant() switch
        {
            "1m" => "1m",
            "3m" => "3m",
            "1y" => "1y",
            "all" => "all",
            _ => "1m",
        };

        public static ForecastComputationResult BuildForecast(
            IEnumerable<ForecastCardInput> cards,
            DateOnly today,
            int horizonDays,
            DateTime nowUtc,
            int tzOffsetMinutes,
            int dayStartHour)
        {
            var clampedHorizon = Math.Clamp(horizonDays, 1, 366);
            var normalizedNow = SrsDay.AsUtc(nowUtc);
            var acc = new ForecastAccumulator();

            foreach (var card in cards)
            {
                acc.Add(
                    card.IsLearning,
                    card.Interval,
                    card.NextReviewAt,
                    card.BuriedUntil,
                    today,
                    normalizedNow,
                    tzOffsetMinutes,
                    dayStartHour);
            }

            return acc.Build(today, clampedHorizon);
        }

        internal static double? RatePct(int passed, int total) =>
            total > 0 ? Math.Round((double)passed / total * 100.0, 1) : null;

        internal static double Percentile(IReadOnlyList<double> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            if (sorted.Count == 1) return sorted[0];
            double index = p * (sorted.Count - 1);
            int lo = (int)Math.Floor(index);
            int hi = (int)Math.Ceiling(index);
            double frac = index - lo;
            return sorted[lo] + frac * (sorted[hi] - sorted[lo]);
        }

        internal static double Percentile(IReadOnlyList<int> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            if (sorted.Count == 1) return sorted[0];
            double index = p * (sorted.Count - 1);
            int lo = (int)Math.Floor(index);
            int hi = (int)Math.Ceiling(index);
            double frac = index - lo;
            return sorted[lo] + frac * (sorted[hi] - sorted[lo]);
        }
    }

    internal sealed class ForecastAccumulator
    {
        private readonly Dictionary<int, (int Learning, int Young, int Mature)> _byOffset = new();
        private int _overdueTotal;
        private int _maxOffset;

        public void Add(
            bool isLearning,
            int interval,
            DateTime nextReviewAt,
            DateTime? buriedUntil,
            DateOnly today,
            DateTime normalizedNowUtc,
            int tzOffsetMinutes,
            int dayStartHour)
        {
            var effectiveDueUtc = buriedUntil is { } buried
                && SrsDay.AsUtc(buried) > normalizedNowUtc
                && SrsDay.AsUtc(buried) > SrsDay.AsUtc(nextReviewAt)
                ? buried
                : nextReviewAt;

            var effectiveDueDay = SrsDay.UserDay(effectiveDueUtc, tzOffsetMinutes, dayStartHour);
            bool isOverdue = effectiveDueDay < today;
            int offset = isOverdue ? 0 : effectiveDueDay.DayNumber - today.DayNumber;

            if (isOverdue)
                _overdueTotal++;

            if (offset > _maxOffset)
                _maxOffset = offset;

            var current = _byOffset.GetValueOrDefault(offset);
            if (isLearning)
                current.Learning++;
            else if (interval < SrsSchedulerSettings.MatureIntervalDays)
                current.Young++;
            else
                current.Mature++;

            _byOffset[offset] = current;
        }

        public ForecastComputationResult Build(DateOnly today, int? fixedHorizonDays)
        {
            int horizon = fixedHorizonDays ?? Math.Clamp(_maxOffset + 1, 30, 365);
            var days = new List<ForecastPoint>(horizon);
            int cumulative = 0;

            for (int i = 0; i < horizon; i++)
            {
                var date = today.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var (learning, young, mature) = _byOffset.GetValueOrDefault(i);
                int count = learning + young + mature;
                int overdueCount = i == 0 ? _overdueTotal : 0;
                cumulative += count;
                days.Add(new ForecastPoint(date, count, overdueCount, learning, young, mature, cumulative));
            }

            var tomorrow = _byOffset.GetValueOrDefault(1);
            int dueTomorrow = tomorrow.Learning + tomorrow.Young + tomorrow.Mature;

            int dueBeyondHorizon = 0;
            foreach (var kvp in _byOffset)
            {
                if (kvp.Key >= horizon)
                    dueBeyondHorizon += kvp.Value.Learning + kvp.Value.Young + kvp.Value.Mature;
            }

            double averagePerDay = horizon > 0 ? Math.Round((double)cumulative / horizon, 1) : 0;
            return new ForecastComputationResult(days, dueTomorrow, _overdueTotal, dueBeyondHorizon, averagePerDay);
        }
    }

    /// <summary>
    /// Streaming single-pass accumulator for <see cref="SrsDetailedStatsDto"/>.
    /// Log memory is bounded by the number of days and the cards reviewed near the current log's study day.
    /// </summary>
    public sealed class SrsDetailedStatsAccumulator
    {
        private static readonly (string Label, bool IsMature)[] IntervalBucketDefs =
        {
            ("1d", false),
            ("2-3d", false),
            ("4-7d", false),
            ("8-14d", false),
            ("15-20d", false),
            ("21-30d", true),
            ("1-2m", true),
            ("2-3m", true),
            ("3-6m", true),
            ("6-12m", true),
            ("1-2y", true),
            ("2y+", true),
        };

        private static readonly string[] DifficultyBucketLabels =
        {
            "1-2", "2-3", "3-4", "4-5", "5-6", "6-7", "7-8", "8-9", "9-10"
        };

        private static readonly (string Label, bool IsMature)[] StabilityBucketDefs =
        {
            ("<1d", false),
            ("1-3d", false),
            ("3-7d", false),
            ("7-14d", false),
            ("14-21d", false),
            ("21-30d", true),
            ("1-3m", true),
            ("3-6m", true),
            ("6-12m", true),
            ("1-2y", true),
            ("2y+", true),
        };

        private static readonly string[] RetrievabilityBucketLabels =
        {
            "<50%", "50-60%", "60-70%", "70-80%", "80-85%", "85-90%", "90-95%", "95-100%"
        };

        private static readonly DateOnly MinAllRangeStartDay = new(2000, 1, 1);

        private readonly DateOnly _today;
        private readonly DateTime _nowUtc;
        private readonly string _range;
        private readonly int? _heatmapYear;
        private readonly SrsSchedulerOptions _options;
        private readonly FsrsAlgorithm _fsrs;
        private readonly int _tz;
        private readonly int _dayStartHour;
        private readonly int _leechThreshold;
        private readonly bool _usingCustomWeights;
        private readonly DateOnly? _fixedRangeStartDay;

        // Pass 1 state (cards)
        private readonly SrsCardCountsDto _cardCounts = new();
        private readonly ForecastAccumulator _forecast = new();
        private readonly Dictionary<DateOnly, int> _addedByDay = new();
        private DateOnly? _earliestCardCreatedDay;

        private readonly List<int> _graduatedIntervals = new();
        private readonly int[] _intervalBuckets = new int[IntervalBucketDefs.Length];

        private readonly List<double> _difficulties = new();
        private readonly int[] _difficultyBuckets = new int[DifficultyBucketLabels.Length];
        private int _unmeasuredDifficultyCount;

        private readonly List<double> _stabilities = new();
        private readonly int[] _stabilityBuckets = new int[StabilityBucketDefs.Length];
        private int _unmeasuredStabilityCount;

        private readonly int[] _retrievabilityBuckets = new int[RetrievabilityBucketLabels.Length];
        private double _totalMemorized;
        private double _learningMemorized;
        private double _youngMemorized;
        private double _matureMemorized;
        private int _reviewedWithRetrievabilityCount;
        private int _estimatedCardCount;
        private double _reviewBurdenPerDay;

        // Pass 2 state (logs)
        private readonly Dictionary<DateOnly, DayReviewAggregate> _reviewsByDay = new();
        private DateOnly? _earliestReviewDay;

        // Today summary
        private int _todayReviewsCount;
        private readonly HashSet<int> _todayUniqueCardIds = new();
        private int _todayLearnReviews;
        private int _todayRelearnReviews;
        private int _todayYoungReviews;
        private int _todayMatureReviews;
        private int _todayPassedGraduated;
        private int _todayFailedGraduated;
        private readonly HashSet<int> _maturedTodayCardIds = new();
        private readonly HashSet<int> _maturedThisWeekCardIds = new();
        private long _todayDurationMs;
        private int _todayTimedReviewsCount;

        // Range-scoped accumulators
        private readonly AnswerButtonCounter _btnLearning = new();
        private readonly AnswerButtonCounter _btnRelearning = new();
        private readonly AnswerButtonCounter _btnYoung = new();
        private readonly AnswerButtonCounter _btnMature = new();
        private readonly Dictionary<int, (int Total, int Passed)> _retentionByWordStatus = new();
        private readonly int[] _hourlyAll = new int[24];
        private readonly int[] _hourlyGraduated = new int[24];
        private readonly int[] _hourlyPassed = new int[24];

        // Fixed 6-period True Retention rows
        private readonly TrueRetentionPeriodCounter _trToday = new("today", "Today");
        private readonly TrueRetentionPeriodCounter _tr7d = new("7d", "7 days");
        private readonly TrueRetentionPeriodCounter _tr30d = new("30d", "30 days");
        private readonly TrueRetentionPeriodCounter _tr90d = new("90d", "90 days");
        private readonly TrueRetentionPeriodCounter _tr365d = new("365d", "1 year");
        private readonly TrueRetentionPeriodCounter _trAll = new("all", "All time");
        private readonly Dictionary<DateOnly, HashSet<int>> _retentionCardsByDay = new();
        private DateOnly? _latestRetentionUtcDay;

        public SrsDetailedStatsAccumulator(
            DateOnly today,
            DateTime nowUtc,
            string range,
            int? heatmapYear,
            SrsSchedulerOptions options,
            int leechThreshold,
            bool usingCustomWeights)
        {
            _today = today;
            _nowUtc = SrsDay.AsUtc(nowUtc);
            _range = SrsStatsCalculator.NormalizeRange(range);
            _heatmapYear = heatmapYear is { } y ? Math.Clamp(y, 1970, 2100) : null;
            _options = options;
            _fsrs = new FsrsAlgorithm(options.Parameters);
            _tz = options.TimezoneOffsetMinutes;
            _dayStartHour = options.DayStartHour;
            _leechThreshold = leechThreshold;
            _usingCustomWeights = usingCustomWeights;

            _fixedRangeStartDay = _range switch
            {
                "1m" => _today.AddDays(-29),
                "3m" => _today.AddDays(-89),
                "1y" => _today.AddDays(-364),
                _ => null,
            };
        }

        public void AddCard(SrsStatsCardInput card)
        {
            // 1. Created day tracking (all cards)
            var createdDay = SrsDay.UserDay(card.CreatedAt, _tz, _dayStartHour);
            _addedByDay[createdDay] = _addedByDay.GetValueOrDefault(createdDay) + 1;
            if (_earliestCardCreatedDay == null || createdDay < _earliestCardCreatedDay.Value)
                _earliestCardCreatedDay = createdDay;

            // 2. Mutually exclusive CardCounts in strict priority order: Suspended -> Buried -> Active
            _cardCounts.TotalAll++;
            var state = SrsCardStates.Derive(card.IsLearning, card.HasEverGraduated, card.LastReviewedAt);

            if (card.IsSuspended)
            {
                if (card.WordStatus == SrsCardLifecycle.StatusIgnored
                    || card.SuspendReason is SrsSuspendReasons.Ignored or SrsSuspendReasons.Known)
                {
                    _cardCounts.SuspendedByStatus++;
                }
                else if (card.SuspendReason == SrsSuspendReasons.Leech)
                {
                    _cardCounts.SuspendedLeech++;
                }
                else
                {
                    _cardCounts.SuspendedManual++;
                }

                // Suspended cards are excluded from forecast, intervals, FSRS histograms, knowledge, and burden.
                return;
            }

            if (card.BuriedUntil is { } buriedUntil && SrsDay.AsUtc(buriedUntil) > _nowUtc)
            {
                _cardCounts.Buried++;
            }
            else
            {
                _cardCounts.TotalActive++;
                switch (state)
                {
                    case SrsCardState.Learning:
                        _cardCounts.Learning++;
                        break;
                    case SrsCardState.Relearning:
                        _cardCounts.Relearning++;
                        break;
                    case SrsCardState.New:
                        _cardCounts.New++;
                        break;
                    case SrsCardState.Review:
                        if (card.Interval < SrsSchedulerSettings.MatureIntervalDays)
                            _cardCounts.Young++;
                        else
                            _cardCounts.Mature++;
                        break;
                }
            }

            // 3. Future Due forecast (non-suspended scheduled cards; includes buried cards shifted to unbury day)
            if (card.IsLearning || card.LastReviewedAt != null)
            {
                _forecast.Add(
                    card.IsLearning,
                    card.Interval,
                    card.NextReviewAt,
                    card.BuriedUntil,
                    _today,
                    _nowUtc,
                    _tz,
                    _dayStartHour);
            }

            // 4. Review Intervals & Steady-State Burden (non-suspended graduated cards, including buried)
            if (!card.IsLearning && card.LastReviewedAt != null)
            {
                int interval = Math.Max(0, card.Interval);
                _graduatedIntervals.Add(interval);
                _intervalBuckets[ClassifyIntervalBucket(interval)]++;
                _reviewBurdenPerDay += 1.0 / Math.Max(1, card.Interval);
            }

            // 5. FSRS Difficulty, Stability, Retrievability, Estimated Knowledge (non-suspended reviewed/learning cards)
            if (card.IsLearning || card.LastReviewedAt != null)
            {
                if (card.Difficulty is { } diff && double.IsFinite(diff))
                {
                    _difficulties.Add(diff);
                    _difficultyBuckets[ClassifyDifficultyBucket(diff)]++;
                }
                else
                {
                    _unmeasuredDifficultyCount++;
                }

                if (card.Stability is { } stab && double.IsFinite(stab))
                {
                    double clampedStab = Math.Max(stab, FsrsAlgorithm.StabilityMin);
                    _stabilities.Add(clampedStab);
                    _stabilityBuckets[ClassifyStabilityBucket(clampedStab)]++;
                }
                else
                {
                    _unmeasuredStabilityCount++;
                }

                double? effStability = card.Stability is { } cs && double.IsFinite(cs) ? cs : null;
                bool isEstimated = false;
                if ((effStability == null || card.Difficulty is not { } cd || !double.IsFinite(cd))
                    && state is SrsCardState.Review or SrsCardState.Relearning)
                {
                    (effStability, _) = SrsMemoryStateInitializer.EstimateWithoutHistory(card.Interval);
                    isEstimated = true;
                }

                if (effStability is { } s && double.IsFinite(s) && card.LastReviewedAt is { } lastReviewedAt)
                {
                    double clampedS = Math.Max(s, FsrsAlgorithm.StabilityMin);
                    int elapsed = Math.Max(0, SrsDay.DaysBetween(lastReviewedAt, _nowUtc, _tz, _dayStartHour));
                    double r = _fsrs.Retrievability(elapsed, clampedS);
                    if (double.IsFinite(r))
                    {
                        _reviewedWithRetrievabilityCount++;
                        if (isEstimated)
                            _estimatedCardCount++;

                        _totalMemorized += r;
                        if (state is SrsCardState.Learning or SrsCardState.Relearning)
                            _learningMemorized += r;
                        else if (card.Interval < SrsSchedulerSettings.MatureIntervalDays)
                            _youngMemorized += r;
                        else
                            _matureMemorized += r;

                        _retrievabilityBuckets[ClassifyRetrievabilityBucket(r * 100.0)]++;
                    }
                }
            }
        }

        /// <summary>Adds a review log in ascending review timestamp and log ID order.</summary>
        public void AddLog(SrsStatsLogInput log)
        {
            var logDay = log.StudyDay ?? SrsDay.UserDay(log.ReviewedAt, _tz, _dayStartHour);

            // Reading credit NEVER mixes into flashcard stats, streaks, heatmap, today, retention, or duration.
            if (log.Kind == (int)SrsReviewKind.Reading)
            {
                var agg = GetOrCreateDayAggregate(logDay);
                agg.ReadingCredit++;
                return;
            }

            if (_earliestReviewDay == null || logDay < _earliestReviewDay.Value)
                _earliestReviewDay = logDay;

            var dayAgg = GetOrCreateDayAggregate(logDay);
            bool isPassed = log.Grade >= 1;
            bool isMature = log.OldInterval >= SrsSchedulerSettings.MatureIntervalDays;

            switch (log.Kind)
            {
                case (int)SrsReviewKind.Learn:
                    dayAgg.Learning++;
                    break;
                case (int)SrsReviewKind.Relearn:
                    dayAgg.Relearning++;
                    break;
                case (int)SrsReviewKind.Review:
                    if (isMature)
                        dayAgg.Mature++;
                    else
                        dayAgg.Young++;
                    break;
            }

            if (log.DurationMs is { } durationMs)
            {
                dayAgg.DurationMs += durationMs;
                dayAgg.TimedCount++;
            }

            // Today summary
            if (logDay == _today)
            {
                _todayReviewsCount++;
                _todayUniqueCardIds.Add(log.SrsCardReviewId);

                switch (log.Kind)
                {
                    case (int)SrsReviewKind.Learn:
                        _todayLearnReviews++;
                        break;
                    case (int)SrsReviewKind.Relearn:
                        _todayRelearnReviews++;
                        break;
                    case (int)SrsReviewKind.Review:
                        if (isMature) _todayMatureReviews++;
                        else _todayYoungReviews++;

                        if (isPassed) _todayPassedGraduated++;
                        else _todayFailedGraduated++;
                        break;
                }

                if (log.OldInterval < SrsSchedulerSettings.MatureIntervalDays
                    && log.NewInterval >= SrsSchedulerSettings.MatureIntervalDays)
                {
                    _maturedTodayCardIds.Add(log.SrsCardReviewId);
                }

                if (log.DurationMs is { } todayMs)
                {
                    _todayDurationMs += todayMs;
                    _todayTimedReviewsCount++;
                }
            }

            // Cards matured this week (last 7 user days ending today)
            if (logDay >= _today.AddDays(-6) && logDay <= _today
                && log.OldInterval < SrsSchedulerSettings.MatureIntervalDays
                && log.NewInterval >= SrsSchedulerSettings.MatureIntervalDays)
            {
                _maturedThisWeekCardIds.Add(log.SrsCardReviewId);
            }

            bool countsForRetention = log.Kind == (int)SrsReviewKind.Review && CountFirstReviewOnStudyDay(log, logDay);
            if (countsForRetention)
            {
                if (isMature)
                {
                    dayAgg.MatureTotal++;
                    if (isPassed) dayAgg.MaturePassed++;
                }
                else
                {
                    dayAgg.YoungTotal++;
                    if (isPassed) dayAgg.YoungPassed++;
                }

                _trAll.Add(isMature, isPassed);
                if (logDay <= _today)
                {
                    if (logDay == _today) _trToday.Add(isMature, isPassed);
                    if (logDay >= _today.AddDays(-6)) _tr7d.Add(isMature, isPassed);
                    if (logDay >= _today.AddDays(-29)) _tr30d.Add(isMature, isPassed);
                    if (logDay >= _today.AddDays(-89)) _tr90d.Add(isMature, isPassed);
                    if (logDay >= _today.AddDays(-364)) _tr365d.Add(isMature, isPassed);
                }
            }

            // Range-scoped metrics: AnswerButtons, HourlyBreakdown, TrueRetention.ByWordStatus
            bool inSelectedRange = logDay <= _today
                && (_fixedRangeStartDay == null || logDay >= _fixedRangeStartDay.Value);

            if (inSelectedRange)
            {
                switch (log.Kind)
                {
                    case (int)SrsReviewKind.Learn:
                        _btnLearning.Add(log.Grade);
                        break;
                    case (int)SrsReviewKind.Relearn:
                        _btnRelearning.Add(log.Grade);
                        break;
                    case (int)SrsReviewKind.Review:
                        if (isMature) _btnMature.Add(log.Grade);
                        else _btnYoung.Add(log.Grade);

                        if (countsForRetention)
                        {
                            var statusEntry = _retentionByWordStatus.GetValueOrDefault(log.WordStatus);
                            statusEntry.Total++;
                            if (isPassed) statusEntry.Passed++;
                            _retentionByWordStatus[log.WordStatus] = statusEntry;
                        }
                        break;
                }

                int localHour = SrsDay.AsUtc(log.ReviewedAt).AddMinutes(_tz).Hour;
                _hourlyAll[localHour]++;
                if (log.Kind == (int)SrsReviewKind.Review)
                {
                    _hourlyGraduated[localHour]++;
                    if (isPassed) _hourlyPassed[localHour]++;
                }
            }
        }

        private bool CountFirstReviewOnStudyDay(SrsStatsLogInput log, DateOnly studyDay)
        {
            // With a UTC offset up to 14h behind and a rollover as late as 23:00,
            // a review can belong to a study day up to two dates before its UTC day.
            var utcDay = DateOnly.FromDateTime(SrsDay.AsUtc(log.ReviewedAt));
            if (_latestRetentionUtcDay is not { } latest || utcDay > latest)
            {
                _latestRetentionUtcDay = utcDay;
                foreach (var expiredDay in _retentionCardsByDay.Keys.Where(day => utcDay.DayNumber - day.DayNumber > 2).ToArray())
                    _retentionCardsByDay.Remove(expiredDay);
            }

            if (!_retentionCardsByDay.TryGetValue(studyDay, out var reviewedCards))
                _retentionCardsByDay[studyDay] = reviewedCards = new HashSet<int>();
            return reviewedCards.Add(log.SrsCardReviewId);
        }

        public SrsDetailedStatsDto Build(List<LeechCardDto>? leeches = null)
        {
            // 1. Future Due
            int? fixedForecastHorizon = _range switch
            {
                "1m" => 30,
                "3m" => 90,
                "1y" => 365,
                _ => null,
            };
            var forecastResult = _forecast.Build(_today, fixedForecastHorizon);
            var futureDue = new SrsFutureDueSectionDto
            {
                HorizonDays = forecastResult.Days.Count,
                AveragePerDay = forecastResult.AveragePerDay,
                DueTomorrow = forecastResult.DueTomorrow,
                OverdueTotal = forecastResult.OverdueTotal,
                DueBeyondHorizonCount = forecastResult.DueBeyondHorizonCount,
                Days = forecastResult.Days.Select(p => new SrsForecastDto
                {
                    Date = p.Date,
                    Count = p.Count,
                    OverdueCount = p.OverdueCount,
                    LearningCount = p.LearningCount,
                    YoungCount = p.YoungCount,
                    MatureCount = p.MatureCount,
                    CumulativeCount = p.CumulativeCount,
                }).ToList(),
            };

            // 2. Resolve time-series window & bucket granularity for ReviewsHistory, AddedCards, TrueRetention.Trend
            var (windowStartDay, bucketType) = ResolveWindowAndBucketType();
            int totalDaysInWindow = _today.DayNumber - windowStartDay.DayNumber + 1;
            var buckets = BuildTimeBuckets(windowStartDay, _today, bucketType);

            var (reviewsHistory, retentionTrend, addedCards) = BuildTimeSeriesSections(
                windowStartDay, totalDaysInWindow, bucketType, buckets);

            // 3. Calendar Heatmap
            var heatmap = BuildCalendarHeatmap();

            // 4. Today summary
            int todayGradTotal = _todayPassedGraduated + _todayFailedGraduated;
            var todaySummary = new SrsTodaySummaryDto
            {
                ReviewsCount = _todayReviewsCount,
                UniqueCardsCount = _todayUniqueCardIds.Count,
                LearnReviews = _todayLearnReviews,
                RelearnReviews = _todayRelearnReviews,
                YoungReviews = _todayYoungReviews,
                MatureReviews = _todayMatureReviews,
                PassedGraduated = _todayPassedGraduated,
                FailedGraduated = _todayFailedGraduated,
                TrueRetentionPct = SrsStatsCalculator.RatePct(_todayPassedGraduated, todayGradTotal),
                CardsMaturedToday = _maturedTodayCardIds.Count,
                TotalDurationMs = _todayDurationMs,
                TimedReviewsCount = _todayTimedReviewsCount,
                AvgDurationMs = _todayTimedReviewsCount > 0
                    ? Math.Round((double)_todayDurationMs / _todayTimedReviewsCount, 1)
                    : null,
            };

            // 5. True Retention
            var trueRetention = new SrsTrueRetentionSectionDto
            {
                TargetRetentionPct = Math.Round(_options.DesiredRetention * 100.0, 1),
                Periods = new List<SrsTrueRetentionRowDto>
                {
                    _trToday.ToDto(),
                    _tr7d.ToDto(),
                    _tr30d.ToDto(),
                    _tr90d.ToDto(),
                    _tr365d.ToDto(),
                    _trAll.ToDto(),
                },
                Trend = retentionTrend,
                ByWordStatus = _retentionByWordStatus
                    .OrderBy(kvp => kvp.Key)
                    .Select(kvp => new RetentionByStatusDto
                    {
                        Status = kvp.Key,
                        TotalReviews = kvp.Value.Total,
                        GoodReviews = kvp.Value.Passed,
                        RetentionRate = kvp.Value.Total > 0
                            ? Math.Round((double)kvp.Value.Passed / kvp.Value.Total * 100.0, 1)
                            : 0,
                    })
                    .ToList(),
            };

            // 6. Review Intervals
            var reviewIntervals = BuildReviewIntervalsSection();

            // 7. Hourly Breakdown (24 entries rotated starting at dayStartHour)
            var hourlyBreakdown = new List<SrsHourlyBucketDto>(24);
            for (int i = 0; i < 24; i++)
            {
                int hour = (_dayStartHour + i) % 24;
                int grad = _hourlyGraduated[hour];
                int passed = _hourlyPassed[hour];
                hourlyBreakdown.Add(new SrsHourlyBucketDto
                {
                    Hour = hour,
                    GraduatedReviews = grad,
                    PassedReviews = passed,
                    PassRatePct = SrsStatsCalculator.RatePct(passed, grad),
                    AllReviews = _hourlyAll[hour],
                });
            }

            // 8. FSRS section
            var fsrsSection = BuildFsrsSection();

            return new SrsDetailedStatsDto
            {
                TodayDate = _today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Range = _range,
                DayStartHour = _dayStartHour,
                DesiredRetention = _options.DesiredRetention,
                Today = todaySummary,
                CardCounts = _cardCounts,
                FutureDue = futureDue,
                ReviewsHistory = reviewsHistory,
                CalendarHeatmap = heatmap,
                AnswerButtons = new SrsAnswerButtonsDto
                {
                    Learning = _btnLearning.ToDto(),
                    Relearning = _btnRelearning.ToDto(),
                    Young = _btnYoung.ToDto(),
                    Mature = _btnMature.ToDto(),
                },
                TrueRetention = trueRetention,
                ReviewIntervals = reviewIntervals,
                HourlyBreakdown = hourlyBreakdown,
                AddedCards = addedCards,
                Fsrs = fsrsSection,
                Leeches = leeches ?? new List<LeechCardDto>(),
                LeechThreshold = _leechThreshold,
                CardsMaturedThisWeek = _maturedThisWeekCardIds.Count,
            };
        }

        private (DateOnly WindowStartDay, string BucketType) ResolveWindowAndBucketType()
        {
            if (_fixedRangeStartDay is { } fixedStart)
            {
                string type = _range == "1y" ? "week" : "day";
                return (fixedStart, type);
            }

            // "all" range: earliest of review logs or card creation, clamped <= today
            DateOnly? earliest = _earliestReviewDay;
            if (_earliestCardCreatedDay is { } cardEarliest
                && (earliest == null || cardEarliest < earliest.Value))
            {
                earliest = cardEarliest;
            }

            var start = earliest ?? _today;
            if (start < MinAllRangeStartDay)
                start = MinAllRangeStartDay;
            if (start > _today)
                start = _today;

            int span = _today.DayNumber - start.DayNumber + 1;
            string bucketType = span > 365 ? "month" : span > 90 ? "week" : "day";
            return (start, bucketType);
        }

        private static List<(DateOnly Start, DateOnly End, string DateStr, string Label)> BuildTimeBuckets(
            DateOnly windowStartDay, DateOnly today, string bucketType)
        {
            var list = new List<(DateOnly, DateOnly, string, string)>();
            if (bucketType == "day")
            {
                for (var d = windowStartDay; d <= today; d = d.AddDays(1))
                {
                    list.Add((
                        d,
                        d,
                        d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        d.ToString("MMM d", CultureInfo.InvariantCulture)));
                }
            }
            else if (bucketType == "week")
            {
                int offsetFromMonday = ((int)windowStartDay.DayOfWeek + 6) % 7;
                var start = windowStartDay.AddDays(-offsetFromMonday);
                for (var w = start; w <= today; w = w.AddDays(7))
                {
                    var wEnd = w.AddDays(6);
                    if (wEnd > today) wEnd = today;
                    list.Add((
                        w,
                        wEnd,
                        w.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        w.ToString("MMM d", CultureInfo.InvariantCulture)));
                }
            }
            else // "month"
            {
                var start = new DateOnly(windowStartDay.Year, windowStartDay.Month, 1);
                for (var m = start; m <= today; m = m.AddMonths(1))
                {
                    var mEnd = m.AddMonths(1).AddDays(-1);
                    if (mEnd > today) mEnd = today;
                    list.Add((
                        m,
                        mEnd,
                        m.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        m.ToString("MMM yyyy", CultureInfo.InvariantCulture)));
                }
            }

            return list;
        }

        private (SrsReviewsHistorySectionDto History, List<SrsRetentionTrendPointDto> Trend, SrsAddedCardsSectionDto Added)
            BuildTimeSeriesSections(
                DateOnly windowStartDay,
                int totalDaysInWindow,
                string bucketType,
                List<(DateOnly Start, DateOnly End, string DateStr, string Label)> buckets)
        {
            var historyBuckets = new List<SrsReviewsHistoryBucketDto>(buckets.Count);
            var trendPoints = new List<SrsRetentionTrendPointDto>(buckets.Count);
            var addedBuckets = new List<SrsAddedCardsBucketDto>(buckets.Count);

            int daysStudied = 0;
            int timedStudyDays = 0;
            int totalReviews = 0;
            long totalDurationMs = 0;
            int totalTimedCount = 0;
            int cumulativeReviews = 0;

            int priorAdded = 0;
            foreach (var kvp in _addedByDay)
            {
                if (kvp.Key < windowStartDay)
                    priorAdded += kvp.Value;
            }
            int cumulativeAdded = priorAdded;
            int totalAdded = 0;

            foreach (var (bStart, bEnd, dateStr, label) in buckets)
            {
                var effStart = bStart < windowStartDay ? windowStartDay : bStart;

                int learn = 0, relearn = 0, young = 0, mature = 0, readingCredit = 0;
                long bucketDurationMs = 0;
                int bucketTimedCount = 0;

                int yTotal = 0, yPassed = 0, mTotal = 0, mPassed = 0;
                int addedCount = 0;

                for (var d = effStart; d <= bEnd; d = d.AddDays(1))
                {
                    if (_reviewsByDay.TryGetValue(d, out var dayAgg))
                    {
                        learn += dayAgg.Learning;
                        relearn += dayAgg.Relearning;
                        young += dayAgg.Young;
                        mature += dayAgg.Mature;
                        readingCredit += dayAgg.ReadingCredit;
                        bucketDurationMs += dayAgg.DurationMs;
                        bucketTimedCount += dayAgg.TimedCount;

                        if (dayAgg.TotalReviews > 0)
                            daysStudied++;
                        if (dayAgg.TimedCount > 0)
                            timedStudyDays++;

                        yTotal += dayAgg.YoungTotal;
                        yPassed += dayAgg.YoungPassed;
                        mTotal += dayAgg.MatureTotal;
                        mPassed += dayAgg.MaturePassed;
                    }

                    if (_addedByDay.TryGetValue(d, out var added))
                        addedCount += added;
                }

                int bucketTotal = learn + relearn + young + mature;
                totalReviews += bucketTotal;
                cumulativeReviews += bucketTotal;
                totalDurationMs += bucketDurationMs;
                totalTimedCount += bucketTimedCount;

                historyBuckets.Add(new SrsReviewsHistoryBucketDto
                {
                    Date = dateStr,
                    Label = label,
                    Learning = learn,
                    Relearning = relearn,
                    Young = young,
                    Mature = mature,
                    ReadingCredit = readingCredit,
                    Total = bucketTotal,
                    Cumulative = cumulativeReviews,
                    DurationMs = bucketDurationMs,
                    TimedCount = bucketTimedCount,
                });

                int gradTotal = yTotal + mTotal;
                int gradPassed = yPassed + mPassed;
                double? rolling7d = null;
                if (bucketType == "day")
                {
                    int wTotal = 0, wPassed = 0;
                    for (var rd = bEnd.AddDays(-6); rd <= bEnd; rd = rd.AddDays(1))
                    {
                        if (_reviewsByDay.TryGetValue(rd, out var rAgg))
                        {
                            wTotal += rAgg.YoungTotal + rAgg.MatureTotal;
                            wPassed += rAgg.YoungPassed + rAgg.MaturePassed;
                        }
                    }
                    rolling7d = SrsStatsCalculator.RatePct(wPassed, wTotal);
                }

                trendPoints.Add(new SrsRetentionTrendPointDto
                {
                    Date = dateStr,
                    Label = label,
                    TotalReviews = gradTotal,
                    PassedReviews = gradPassed,
                    RetentionRatePct = SrsStatsCalculator.RatePct(gradPassed, gradTotal),
                    YoungRatePct = SrsStatsCalculator.RatePct(yPassed, yTotal),
                    MatureRatePct = SrsStatsCalculator.RatePct(mPassed, mTotal),
                    Rolling7dRatePct = rolling7d,
                });

                totalAdded += addedCount;
                cumulativeAdded += addedCount;
                addedBuckets.Add(new SrsAddedCardsBucketDto
                {
                    Date = dateStr,
                    Label = label,
                    Count = addedCount,
                    Cumulative = cumulativeAdded,
                });
            }

            var historySection = new SrsReviewsHistorySectionDto
            {
                BucketType = bucketType,
                DaysStudied = daysStudied,
                TotalDays = totalDaysInWindow,
                PercentDaysStudied = totalDaysInWindow > 0
                    ? Math.Round((double)daysStudied / totalDaysInWindow * 100.0, 1)
                    : 0,
                TotalReviews = totalReviews,
                AvgPerCalendarDay = totalDaysInWindow > 0
                    ? Math.Round((double)totalReviews / totalDaysInWindow, 1)
                    : 0,
                AvgPerStudyDay = daysStudied > 0
                    ? Math.Round((double)totalReviews / daysStudied, 1)
                    : 0,
                TotalDurationMs = totalDurationMs,
                TimedReviewsCount = totalTimedCount,
                AvgDurationPerStudyDayMs = timedStudyDays > 0
                    ? Math.Round((double)totalDurationMs / timedStudyDays, 1)
                    : null,
                AvgMsPerTimedReview = totalTimedCount > 0
                    ? Math.Round((double)totalDurationMs / totalTimedCount, 1)
                    : null,
                Buckets = historyBuckets,
            };

            var addedSection = new SrsAddedCardsSectionDto
            {
                PriorCount = priorAdded,
                TotalAdded = totalAdded,
                AvgPerDay = totalDaysInWindow > 0
                    ? Math.Round((double)totalAdded / totalDaysInWindow, 1)
                    : 0,
                Buckets = addedBuckets,
            };

            return (historySection, trendPoints, addedSection);
        }

        private SrsCalendarHeatmapDto BuildCalendarHeatmap()
        {
            var activeDays = new List<DateOnly>();
            var years = new HashSet<int>();

            foreach (var kvp in _reviewsByDay)
            {
                if (kvp.Value.TotalReviews > 0 && kvp.Key <= _today)
                {
                    activeDays.Add(kvp.Key);
                    years.Add(kvp.Key.Year);
                }
            }

            activeDays.Sort();
            var availableYears = years.OrderByDescending(y => y).ToList();

            // Streaks are always evaluated across all time up to _today (ignoring _heatmapYear).
            int longestStreak = 0;
            int run = 0;
            DateOnly? prevDay = null;
            foreach (var d in activeDays)
            {
                if (prevDay != null && d.DayNumber == prevDay.Value.DayNumber + 1)
                    run++;
                else
                    run = 1;

                if (run > longestStreak)
                    longestStreak = run;
                prevDay = d;
            }

            var activeSet = activeDays.Count > 0 ? new HashSet<DateOnly>(activeDays) : null;
            int currentStreak = 0;
            if (activeSet != null)
            {
                DateOnly? cursor = activeSet.Contains(_today)
                    ? _today
                    : activeSet.Contains(_today.AddDays(-1))
                        ? _today.AddDays(-1)
                        : null;

                while (cursor != null && activeSet.Contains(cursor.Value))
                {
                    currentStreak++;
                    cursor = cursor.Value.AddDays(-1);
                }
            }

            // Scoped heatmap display window
            DateOnly hmStart;
            DateOnly hmEnd;
            int windowDays;
            if (_heatmapYear is { } year)
            {
                hmStart = new DateOnly(year, 1, 1);
                var yearEnd = new DateOnly(year, 12, 31);
                if (year == _today.Year)
                {
                    hmEnd = _today;
                    windowDays = _today.DayNumber - hmStart.DayNumber + 1;
                }
                else if (year < _today.Year)
                {
                    hmEnd = yearEnd;
                    windowDays = yearEnd.DayNumber - hmStart.DayNumber + 1;
                }
                else
                {
                    hmEnd = yearEnd;
                    windowDays = 0;
                }
            }
            else
            {
                hmStart = _today.AddDays(-364);
                hmEnd = _today;
                windowDays = 365;
            }

            var days = new List<SrsHeatmapDayDto>();
            long windowReviews = 0;
            int learnedDaysInWindow = 0;

            foreach (var d in activeDays)
            {
                if (d < hmStart || d > hmEnd) continue;
                var agg = _reviewsByDay[d];
                windowReviews += agg.TotalReviews;
                learnedDaysInWindow++;
                days.Add(new SrsHeatmapDayDto
                {
                    Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ReviewCount = agg.TotalReviews,
                    DurationMs = agg.DurationMs,
                });
            }

            return new SrsCalendarHeatmapDto
            {
                SelectedYear = _heatmapYear,
                AvailableYears = availableYears,
                CurrentStreak = currentStreak,
                LongestStreak = longestStreak,
                DailyAverage = windowDays > 0 ? Math.Round((double)windowReviews / windowDays, 1) : 0,
                PercentDaysLearned = windowDays > 0 ? Math.Round((double)learnedDaysInWindow / windowDays * 100.0, 1) : 0,
                Days = days,
            };
        }

        private SrsIntervalsSectionDto BuildReviewIntervalsSection()
        {
            var buckets = new List<SrsHistogramBucketDto>(IntervalBucketDefs.Length);
            for (int i = 0; i < IntervalBucketDefs.Length; i++)
            {
                buckets.Add(new SrsHistogramBucketDto
                {
                    Label = IntervalBucketDefs[i].Label,
                    Count = _intervalBuckets[i],
                    IsMature = IntervalBucketDefs[i].IsMature,
                });
            }

            if (_graduatedIntervals.Count == 0)
            {
                return new SrsIntervalsSectionDto
                {
                    GraduatedCardCount = 0,
                    Buckets = buckets,
                };
            }

            _graduatedIntervals.Sort();
            double sum = 0;
            for (int i = 0; i < _graduatedIntervals.Count; i++)
                sum += _graduatedIntervals[i];

            return new SrsIntervalsSectionDto
            {
                GraduatedCardCount = _graduatedIntervals.Count,
                AverageDays = Math.Round(sum / _graduatedIntervals.Count, 1),
                MedianDays = Math.Round(SrsStatsCalculator.Percentile(_graduatedIntervals, 0.50), 1),
                P95Days = Math.Round(SrsStatsCalculator.Percentile(_graduatedIntervals, 0.95), 1),
                MaxDays = _graduatedIntervals[^1],
                Buckets = buckets,
            };
        }

        private SrsFsrsStatsDto BuildFsrsSection()
        {
            double? avgRetrievabilityPct = _reviewedWithRetrievabilityCount > 0
                ? Math.Round(_totalMemorized / _reviewedWithRetrievabilityCount * 100.0, 1)
                : null;

            var knowledge = new SrsEstimatedKnowledgeDto
            {
                TotalMemorizedCards = Math.Round(_totalMemorized, 1),
                LearningMemorizedCards = Math.Round(_learningMemorized, 1),
                YoungMemorizedCards = Math.Round(_youngMemorized, 1),
                MatureMemorizedCards = Math.Round(_matureMemorized, 1),
                ReviewedCardCount = _reviewedWithRetrievabilityCount,
                EstimatedCardCount = _estimatedCardCount,
                AverageRetrievabilityPct = avgRetrievabilityPct,
                ReviewBurdenPerDay = Math.Round(_reviewBurdenPerDay, 1),
                DesiredRetention = _options.DesiredRetention,
                UsingCustomWeights = _usingCustomWeights,
            };

            var diffBuckets = new List<SrsHistogramBucketDto>(DifficultyBucketLabels.Length);
            for (int i = 0; i < DifficultyBucketLabels.Length; i++)
            {
                diffBuckets.Add(new SrsHistogramBucketDto
                {
                    Label = DifficultyBucketLabels[i],
                    Count = _difficultyBuckets[i],
                    IsMature = false,
                });
            }

            double? diffAvg = null;
            double? diffMedian = null;
            if (_difficulties.Count > 0)
            {
                _difficulties.Sort();
                diffAvg = Math.Round(_difficulties.Average(), 2);
                diffMedian = Math.Round(SrsStatsCalculator.Percentile(_difficulties, 0.50), 2);
            }

            var difficulty = new SrsDifficultyHistogramDto
            {
                MeasuredCardCount = _difficulties.Count,
                UnmeasuredCardCount = _unmeasuredDifficultyCount,
                Average = diffAvg,
                Median = diffMedian,
                Buckets = diffBuckets,
            };

            var stabBuckets = new List<SrsHistogramBucketDto>(StabilityBucketDefs.Length);
            for (int i = 0; i < StabilityBucketDefs.Length; i++)
            {
                stabBuckets.Add(new SrsHistogramBucketDto
                {
                    Label = StabilityBucketDefs[i].Label,
                    Count = _stabilityBuckets[i],
                    IsMature = StabilityBucketDefs[i].IsMature,
                });
            }

            double? stabAvg = null;
            double? stabMedian = null;
            if (_stabilities.Count > 0)
            {
                _stabilities.Sort();
                stabAvg = Math.Round(_stabilities.Average(), 1);
                stabMedian = Math.Round(SrsStatsCalculator.Percentile(_stabilities, 0.50), 1);
            }

            var stability = new SrsStabilityHistogramDto
            {
                MeasuredCardCount = _stabilities.Count,
                UnmeasuredCardCount = _unmeasuredStabilityCount,
                AverageDays = stabAvg,
                MedianDays = stabMedian,
                Buckets = stabBuckets,
            };

            var retBuckets = new List<SrsHistogramBucketDto>(RetrievabilityBucketLabels.Length);
            for (int i = 0; i < RetrievabilityBucketLabels.Length; i++)
            {
                retBuckets.Add(new SrsHistogramBucketDto
                {
                    Label = RetrievabilityBucketLabels[i],
                    Count = _retrievabilityBuckets[i],
                    IsMature = i >= 5, // 85%+ bins
                });
            }

            var retrievability = new SrsRetrievabilityHistogramDto
            {
                CardCount = _reviewedWithRetrievabilityCount,
                EstimatedCardCount = _estimatedCardCount,
                AveragePct = avgRetrievabilityPct,
                Buckets = retBuckets,
            };

            return new SrsFsrsStatsDto
            {
                EstimatedKnowledge = knowledge,
                Difficulty = difficulty,
                Stability = stability,
                Retrievability = retrievability,
            };
        }

        private DayReviewAggregate GetOrCreateDayAggregate(DateOnly day)
        {
            if (!_reviewsByDay.TryGetValue(day, out var agg))
            {
                agg = new DayReviewAggregate();
                _reviewsByDay[day] = agg;
            }
            return agg;
        }

        private static int ClassifyIntervalBucket(int intervalDays) => intervalDays switch
        {
            <= 1 => 0,
            <= 3 => 1,
            <= 7 => 2,
            <= 14 => 3,
            <= 20 => 4,
            <= 30 => 5,
            <= 60 => 6,
            <= 90 => 7,
            <= 180 => 8,
            <= 365 => 9,
            <= 730 => 10,
            _ => 11,
        };

        private static int ClassifyDifficultyBucket(double difficulty) =>
            difficulty >= 9.0 ? 8 : Math.Clamp((int)Math.Floor(difficulty) - 1, 0, 8);

        private static int ClassifyStabilityBucket(double stabilityDays) => stabilityDays switch
        {
            < 1.0 => 0,
            < 3.0 => 1,
            < 7.0 => 2,
            < 14.0 => 3,
            < 21.0 => 4,
            < 30.0 => 5,
            < 90.0 => 6,
            < 180.0 => 7,
            < 365.0 => 8,
            < 730.0 => 9,
            _ => 10,
        };

        private static int ClassifyRetrievabilityBucket(double rPct) => rPct switch
        {
            < 50.0 => 0,
            < 60.0 => 1,
            < 70.0 => 2,
            < 80.0 => 3,
            < 85.0 => 4,
            < 90.0 => 5,
            < 95.0 => 6,
            _ => 7,
        };

        private sealed class DayReviewAggregate
        {
            public int Learning;
            public int Relearning;
            public int Young;
            public int Mature;
            public int ReadingCredit;
            public long DurationMs;
            public int TimedCount;
            public int YoungTotal;
            public int YoungPassed;
            public int MatureTotal;
            public int MaturePassed;

            public int TotalReviews => Learning + Relearning + Young + Mature;
        }

        private sealed class AnswerButtonCounter
        {
            private int _again;
            private int _hard;
            private int _good;
            private int _easy;

            public void Add(int grade)
            {
                switch (grade)
                {
                    case 0: _again++; break;
                    case 1: _hard++; break;
                    case 2: _good++; break;
                    case 3: _easy++; break;
                }
            }

            public SrsAnswerButtonGroupDto ToDto()
            {
                int total = _again + _hard + _good + _easy;
                int passed = _hard + _good + _easy;
                return new SrsAnswerButtonGroupDto
                {
                    Again = _again,
                    Hard = _hard,
                    Good = _good,
                    Easy = _easy,
                    Total = total,
                    Passed = passed,
                    PassRatePct = SrsStatsCalculator.RatePct(passed, total),
                };
            }
        }

        private sealed class TrueRetentionPeriodCounter
        {
            private readonly string _key;
            private readonly string _label;
            private int _youngPassed;
            private int _youngTotal;
            private int _maturePassed;
            private int _matureTotal;

            public TrueRetentionPeriodCounter(string key, string label)
            {
                _key = key;
                _label = label;
            }

            public void Add(bool isMature, bool isPassed)
            {
                if (isMature)
                {
                    _matureTotal++;
                    if (isPassed) _maturePassed++;
                }
                else
                {
                    _youngTotal++;
                    if (isPassed) _youngPassed++;
                }
            }

            public SrsTrueRetentionRowDto ToDto()
            {
                int totalPassed = _youngPassed + _maturePassed;
                int totalTotal = _youngTotal + _matureTotal;
                return new SrsTrueRetentionRowDto
                {
                    PeriodKey = _key,
                    Label = _label,
                    YoungPassed = _youngPassed,
                    YoungTotal = _youngTotal,
                    YoungRatePct = SrsStatsCalculator.RatePct(_youngPassed, _youngTotal),
                    MaturePassed = _maturePassed,
                    MatureTotal = _matureTotal,
                    MatureRatePct = SrsStatsCalculator.RatePct(_maturePassed, _matureTotal),
                    TotalPassed = totalPassed,
                    TotalTotal = totalTotal,
                    TotalRatePct = SrsStatsCalculator.RatePct(totalPassed, totalTotal),
                };
            }
        }
    }
}
