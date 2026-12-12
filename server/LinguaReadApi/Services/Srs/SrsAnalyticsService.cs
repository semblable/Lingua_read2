using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services.Srs
{
    /// <summary>
    /// Streams user SRS card and review-log projections sequentially into
    /// <see cref="SrsDetailedStatsAccumulator"/> and serves per-card info, forecast, and stats supplements.
    /// </summary>
    public sealed class SrsAnalyticsService
    {
        private const int KeysetBatchSize = 5000;

        private readonly AppDbContext _context;
        private readonly TimeProvider _clock;

        public SrsAnalyticsService(AppDbContext context, TimeProvider? clock = null)
        {
            _context = context;
            _clock = clock ?? TimeProvider.System;
        }

        private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

        public async Task<SrsDetailedStatsDto> GetDetailedStatsAsync(
            Guid userId,
            int? languageId = null,
            string range = "1m",
            int? heatmapYear = null,
            int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default,
            TimeZoneInfo? timeZone = null)
        {
            var settings = await _context.UserSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

            var now = UtcNow;
            var options = SrsSchedulerSettings.FromUserSettings(settings, timezoneOffsetMinutes, timeZone);
            var today = options.StudyDay(now);
            var normalizedRange = SrsStatsCalculator.NormalizeRange(range);
            int leechThreshold = SrsLeeches.Threshold(settings);
            bool usingCustomWeights = !string.IsNullOrWhiteSpace(settings?.SrsFsrsWeights);

            var acc = new SrsDetailedStatsAccumulator(
                today,
                now,
                normalizedRange,
                heatmapYear,
                options,
                leechThreshold,
                usingCustomWeights);

            // Pass 1: keyset-paginate card projections so retrying execution strategies stay bounded in memory.
            var cardBaseQuery = _context.SrsCardReviews
                .AsNoTracking()
                .Where(scr => scr.UserId == userId);
            if (languageId.HasValue)
                cardBaseQuery = cardBaseQuery.Where(scr => scr.Word.LanguageId == languageId.Value);

            int? lastCardId = null;
            while (true)
            {
                var q = cardBaseQuery;
                if (lastCardId is { } prevCardId)
                    q = q.Where(scr => scr.SrsCardReviewId > prevCardId);

                var cardBatch = await q
                    .OrderBy(scr => scr.SrsCardReviewId)
                    .Take(KeysetBatchSize)
                    .Select(scr => new SrsStatsCardInput(
                        scr.SrsCardReviewId,
                        scr.WordId,
                        scr.IsLearning,
                        scr.HasEverGraduated,
                        scr.LastReviewedAt,
                        SrsLegacyDueDates.Resolve(options, scr.NextReviewAt, scr.IsLearning, scr.LastReviewedAt, scr.Interval,
                            scr.SchedulingRevision, scr.PortableSourceId != null),
                        scr.CreatedAt,
                        scr.Interval,
                        scr.Stability,
                        scr.Difficulty,
                        scr.Lapses,
                        scr.IsSuspended,
                        scr.SuspendReason,
                        scr.BuriedUntil,
                        scr.Word.Status,
                        scr.IsRemoved))
                    .ToListAsync(cancellationToken);

                if (cardBatch.Count == 0)
                    break;

                for (int i = 0; i < cardBatch.Count; i++)
                {
                    acc.AddCard(cardBatch[i]);
                }

                lastCardId = cardBatch[^1].SrsCardReviewId;
                if (cardBatch.Count < KeysetBatchSize)
                    break;
            }

            // Pass 2: keyset-paginate review log projections ordered by (ReviewedAt, SrsReviewLogId).
            var logBaseQuery = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(log => log.UserId == userId);
            if (languageId.HasValue)
                logBaseQuery = logBaseQuery.Where(log => log.SrsCardReview.Word.LanguageId == languageId.Value);

            DateTime? lastReviewedAt = null;
            int lastLogId = 0;
            while (true)
            {
                var q = logBaseQuery;
                if (lastReviewedAt is { } prevAt)
                {
                    int prevLogId = lastLogId;
                    q = q.Where(log => log.ReviewedAt > prevAt
                        || (log.ReviewedAt == prevAt && log.SrsReviewLogId > prevLogId));
                }

                var logBatch = await q
                    .OrderBy(log => log.ReviewedAt)
                    .ThenBy(log => log.SrsReviewLogId)
                    .Take(KeysetBatchSize)
                    .Select(log => new
                    {
                        log.SrsReviewLogId,
                        Input = new SrsStatsLogInput(
                            log.SrsCardReviewId,
                            log.ReviewedAt,
                            log.StudyDay,
                            log.Grade,
                            log.Kind,
                            log.OldInterval,
                            log.NewInterval,
                            log.DurationMs,
                            log.SrsCardReview.Word.Status),
                    })
                    .ToListAsync(cancellationToken);

                if (logBatch.Count == 0)
                    break;

                for (int i = 0; i < logBatch.Count; i++)
                {
                    acc.AddLog(logBatch[i].Input);
                }

                var lastLog = logBatch[^1];
                lastReviewedAt = SrsDay.AsUtc(lastLog.Input.ReviewedAt);
                lastLogId = lastLog.SrsReviewLogId;
                if (logBatch.Count < KeysetBatchSize)
                    break;
            }

            // Pass 3: top 20 leeches (matching GetAnalytics threshold rules).
            int listFrom = Math.Max(2, (leechThreshold > 0 ? leechThreshold : SrsLeeches.DefaultThreshold) / 2);
            var leechQuery = _context.SrsCardReviews
                .AsNoTracking()
                .Where(scr => scr.UserId == userId && !scr.IsRemoved && scr.Lapses >= listFrom);
            if (languageId.HasValue)
                leechQuery = leechQuery.Where(scr => scr.Word.LanguageId == languageId.Value);

            var leeches = await leechQuery
                .OrderByDescending(scr => scr.Lapses)
                .ThenBy(scr => scr.SrsCardReviewId)
                .Take(20)
                .Select(scr => new LeechCardDto
                {
                    SrsCardReviewId = scr.SrsCardReviewId,
                    WordId = scr.WordId,
                    Term = scr.Word.Term,
                    Translation = scr.Word.Translation != null ? scr.Word.Translation.Translation : "",
                    LapseCount = scr.Lapses,
                    WordStatus = scr.Word.Status,
                    Difficulty = scr.Difficulty,
                    IsSuspended = scr.IsSuspended,
                })
                .ToListAsync(cancellationToken);

            return acc.Build(leeches);
        }

        public async Task<ForecastComputationResult> GetForecastAsync(
            Guid userId,
            int? languageId = null,
            int days = 14,
            int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default,
            TimeZoneInfo? timeZone = null)
        {
            days = Math.Clamp(days, 1, 366);
            var settings = await _context.UserSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

            var now = UtcNow;
            var options = SrsSchedulerSettings.FromUserSettings(settings, timezoneOffsetMinutes, timeZone);
            var today = options.StudyDay(now);
            var endUtc = options.StudyDayStartUtc(today.AddDays(days));

            var query = _context.SrsCardReviews
                .AsNoTracking()
                .Where(scr => scr.UserId == userId
                    && !scr.IsRemoved
                    && !scr.IsSuspended
                    && (scr.IsLearning || scr.LastReviewedAt != null)
                    && scr.NextReviewAt < endUtc);
            if (languageId.HasValue)
                query = query.Where(scr => scr.Word.LanguageId == languageId.Value);

            var cards = await query
                .Select(scr => new ForecastCardInput(
                    scr.IsLearning,
                    scr.Interval,
                    SrsLegacyDueDates.Resolve(options, scr.NextReviewAt, scr.IsLearning, scr.LastReviewedAt, scr.Interval,
                        scr.SchedulingRevision, scr.PortableSourceId != null),
                    scr.BuriedUntil))
                .ToListAsync(cancellationToken);

            return SrsStatsCalculator.BuildForecast(
                cards,
                today,
                days,
                now,
                options.TimezoneOffsetMinutes,
                options.DayStartHour,
                options.TimeZone);
        }

        public async Task<SrsCardInfoDto?> GetCardInfoAsync(
            Guid userId,
            int? cardId = null,
            int? wordId = null,
            int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default,
            TimeZoneInfo? timeZone = null)
        {
            if (!cardId.HasValue && !wordId.HasValue)
                return null;

            var cardQuery = _context.SrsCardReviews
                .AsNoTracking()
                .Where(scr => scr.UserId == userId);

            if (cardId.HasValue)
                cardQuery = cardQuery.Where(scr => scr.SrsCardReviewId == cardId.Value);
            else
                cardQuery = cardQuery.Where(scr => scr.WordId == wordId!.Value);

            var card = await cardQuery
                .Select(scr => new
                {
                    scr.SrsCardReviewId,
                    scr.SchedulingRevision,
                    scr.PortableSourceId,
                    scr.WordId,
                    Term = scr.Word.Term,
                    Translation = scr.Word.Translation != null ? scr.Word.Translation.Translation : "",
                    scr.Word.LanguageId,
                    LanguageName = scr.Word.Language.Name,
                    WordStatus = scr.Word.Status,
                    scr.IsLearning,
                    scr.HasEverGraduated,
                    scr.LastReviewedAt,
                    scr.CreatedAt,
                    scr.NextReviewAt,
                    scr.Interval,
                    scr.Repetitions,
                    scr.Lapses,
                    scr.Stability,
                    scr.Difficulty,
                    scr.IsRemoved,
                    scr.IsSuspended,
                    scr.SuspendReason,
                    scr.BuriedUntil,
                    scr.Flag,
                    scr.Tags,
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (card == null)
                return null;

            var settings = await _context.UserSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

            var now = UtcNow;
            var options = SrsSchedulerSettings.FromUserSettings(settings, timezoneOffsetMinutes, timeZone);
            var fsrs = new FsrsAlgorithm(options.Parameters);

            var state = SrsCardStates.Derive(card.IsLearning, card.HasEverGraduated, card.LastReviewedAt);
            string stateName = state switch
            {
                SrsCardState.New => "new",
                SrsCardState.Learning => "learning",
                SrsCardState.Relearning => "relearning",
                _ => "review",
            };

            double? effStability = card.Stability is { } cs && double.IsFinite(cs) ? cs : null;
            if ((effStability == null || card.Difficulty is not { } cd || !double.IsFinite(cd))
                && state is SrsCardState.Review or SrsCardState.Relearning)
            {
                (effStability, _) = SrsMemoryStateInitializer.EstimateWithoutHistory(card.Interval);
            }

            double? retrievability = null;
            if (effStability is { } s && double.IsFinite(s) && card.LastReviewedAt is { } lastReviewedAt)
            {
                double clampedStability = Math.Max(s, FsrsAlgorithm.StabilityMin);
                int elapsed = Math.Max(0, options.StudyDay(now).DayNumber - options.StudyDay(lastReviewedAt).DayNumber);
                double r = fsrs.Retrievability(elapsed, clampedStability);
                if (double.IsFinite(r))
                    retrievability = Math.Round(r, 4);
            }

            int phraseCount = await _context.SrsPhrases
                .AsNoTracking()
                .CountAsync(sp => sp.UserId == userId && sp.WordId == card.WordId, cancellationToken);

            var logAgg = await _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == userId && l.SrsCardReviewId == card.SrsCardReviewId)
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    TotalCount = g.Count(),
                    FirstReviewedAt = g.Min(l => l.Kind != (int)SrsReviewKind.Reading ? (DateTime?)l.ReviewedAt : null),
                    LatestReviewLogId = g.Max(l => l.SrsReviewLogId),
                    TotalDurationMs = g.Sum(l => l.Kind != (int)SrsReviewKind.Reading ? (long)(l.DurationMs ?? 0) : 0L),
                    TimedCount = g.Count(l => l.Kind != (int)SrsReviewKind.Reading && l.DurationMs != null),
                })
                .FirstOrDefaultAsync(cancellationToken);

            var history = await _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == userId && l.SrsCardReviewId == card.SrsCardReviewId)
                .OrderByDescending(l => l.ReviewedAt)
                .ThenByDescending(l => l.SrsReviewLogId)
                .Take(500)
                .Select(l => new SrsCardReviewHistoryEntryDto
                {
                    SrsReviewLogId = l.SrsReviewLogId,
                    ReviewedAt = l.ReviewedAt,
                    StudyDay = l.StudyDay,
                    Grade = l.Grade,
                    Kind = l.Kind,
                    OldInterval = l.OldInterval,
                    NewInterval = l.NewInterval,
                    OldStability = l.OldStability,
                    OldDifficulty = l.OldDifficulty,
                    DurationMs = l.DurationMs,
                    WordStatusBefore = l.WordStatusBefore,
                    WordStatusAfter = l.WordStatusAfter,
                })
                .ToListAsync(cancellationToken);

            long totalDurationMs = logAgg?.TotalDurationMs ?? 0L;
            int timedCount = logAgg?.TimedCount ?? 0;

            return new SrsCardInfoDto
            {
                SrsCardReviewId = card.SrsCardReviewId,
                SchedulingRevision = card.SchedulingRevision,
                LatestReviewLogId = logAgg?.LatestReviewLogId,
                WordId = card.WordId,
                Term = card.Term,
                Translation = card.Translation,
                LanguageId = card.LanguageId,
                LanguageName = card.LanguageName,
                WordStatus = card.WordStatus,
                State = stateName,
                CreatedAt = card.CreatedAt,
                FirstReviewedAt = logAgg?.FirstReviewedAt,
                LastReviewedAt = card.LastReviewedAt,
                NextReviewAt = SrsLegacyDueDates.Resolve(options, card.NextReviewAt, card.IsLearning, card.LastReviewedAt,
                    card.Interval, card.SchedulingRevision, card.PortableSourceId != null),
                Interval = card.Interval,
                Repetitions = card.Repetitions,
                Lapses = card.Lapses,
                Stability = card.Stability is { } st && double.IsFinite(st) ? st : null,
                Difficulty = card.Difficulty is { } df && double.IsFinite(df) ? df : null,
                Retrievability = retrievability,
                IsRemoved = card.IsRemoved,
                IsSuspended = card.IsSuspended,
                SuspendReason = card.SuspendReason,
                BuriedUntil = card.BuriedUntil is { } b && SrsDay.AsUtc(b) > now ? b : null,
                Flag = card.Flag,
                Tags = card.Tags,
                PhraseCount = phraseCount,
                TotalReviewDurationMs = totalDurationMs,
                TimedReviewCount = timedCount,
                AvgReviewDurationMs = timedCount > 0 ? Math.Round((double)totalDurationMs / timedCount, 1) : null,
                TotalLogCount = logAgg?.TotalCount ?? 0,
                History = history,
            };
        }

        public async Task<SrsStatsSupplement> GetStatsSupplementAsync(
            Guid userId,
            int? languageId = null,
            int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default,
            UserSettings? settings = null,
            DateTime? nowUtc = null,
            TimeZoneInfo? timeZone = null)
        {
            var resolvedSettings = settings ?? await _context.UserSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

            var now = nowUtc is { } n ? SrsDay.AsUtc(n) : UtcNow;
            var options = SrsSchedulerSettings.FromUserSettings(resolvedSettings, timezoneOffsetMinutes, timeZone);
            var today = options.StudyDay(now);
            var todayStartUtc = options.StudyDayStartUtc(today);
            var tomorrowStartUtc = options.StudyDayStartUtc(today.AddDays(1));

            var cardQuery = _context.SrsCardReviews
                .AsNoTracking()
                .Where(c => c.UserId == userId && !c.IsRemoved);
            if (languageId.HasValue)
                cardQuery = cardQuery.Where(c => c.Word.LanguageId == languageId.Value);

            var cardAgg = await cardQuery
                .Select(c => new
                {
                    c.IsSuspended,
                    c.SuspendReason,
                    c.BuriedUntil,
                    WordStatus = c.Word.Status,
                })
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    StatusSuspended = g.Count(c => c.IsSuspended && (
                        c.WordStatus == SrsCardLifecycle.StatusIgnored
                        || c.SuspendReason == SrsSuspendReasons.Ignored
                        || c.SuspendReason == SrsSuspendReasons.Known)),
                    OtherSuspended = g.Count(c => c.IsSuspended
                        && c.WordStatus != SrsCardLifecycle.StatusIgnored
                        && c.SuspendReason != SrsSuspendReasons.Ignored
                        && c.SuspendReason != SrsSuspendReasons.Known),
                    Buried = g.Count(c => !c.IsSuspended && c.BuriedUntil != null && c.BuriedUntil > now),
                })
                .FirstOrDefaultAsync(cancellationToken);

            var logQuery = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == userId && l.Kind != (int)SrsReviewKind.Reading);
            if (languageId.HasValue)
                logQuery = logQuery.Where(l => l.SrsCardReview.Word.LanguageId == languageId.Value);

            var windowStart30d = today.AddDays(-29);
            var windowStart30dUtc = options.StudyDayStartUtc(windowStart30d);

            // Single 30-day scan with conditional aggregation for both today's metrics and 30d duration average.
            var logAgg = await logQuery
                .Where(l =>
                    (l.StudyDay != null && l.StudyDay >= windowStart30d && l.StudyDay <= today)
                    || (l.StudyDay == null && l.ReviewedAt >= windowStart30dUtc && l.ReviewedAt < tomorrowStartUtc))
                .Select(l => new
                {
                    l.StudyDay,
                    l.ReviewedAt,
                    l.DurationMs,
                })
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    TodayCount = g.Count(l => l.StudyDay == today
                        || (l.StudyDay == null && l.ReviewedAt >= todayStartUtc && l.ReviewedAt < tomorrowStartUtc)),
                    TodayDurationMs = g.Sum(l =>
                        (l.StudyDay == today || (l.StudyDay == null && l.ReviewedAt >= todayStartUtc && l.ReviewedAt < tomorrowStartUtc))
                            ? (long)(l.DurationMs ?? 0)
                            : 0L),
                    TodayTimedCount = g.Count(l => l.DurationMs != null
                        && (l.StudyDay == today || (l.StudyDay == null && l.ReviewedAt >= todayStartUtc && l.ReviewedAt < tomorrowStartUtc))),
                    DurationMs30d = g.Sum(l => (long)(l.DurationMs ?? 0)),
                    TimedCount30d = g.Count(l => l.DurationMs != null),
                })
                .FirstOrDefaultAsync(cancellationToken);

            int timed30dCount = logAgg?.TimedCount30d ?? 0;
            double? avgDuration30d = timed30dCount > 0
                ? Math.Round((double)logAgg!.DurationMs30d / timed30dCount, 1)
                : null;

            return new SrsStatsSupplement
            {
                SuspendedCards = cardAgg?.OtherSuspended ?? 0,
                StatusSuspendedCards = cardAgg?.StatusSuspended ?? 0,
                BuriedCards = cardAgg?.Buried ?? 0,
                ReviewsTodayCount = logAgg?.TodayCount ?? 0,
                TodayDurationMs = logAgg?.TodayDurationMs ?? 0L,
                TodayTimedReviewsCount = logAgg?.TodayTimedCount ?? 0,
                AvgReviewDurationMs30d = avgDuration30d,
                TimedReviewsCount30d = timed30dCount,
            };
        }

        public async Task<SrsSimulationResultDto> SimulateWorkloadAsync(
            Guid userId,
            SrsSimulationRequestDto request,
            CancellationToken cancellationToken = default,
            TimeZoneInfo? timeZone = null)
        {
            ArgumentNullException.ThrowIfNull(request);

            var settings = await _context.UserSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);

            var now = UtcNow;
            var options = SrsSchedulerSettings.FromUserSettings(settings, request.TimezoneOffsetMinutes, timeZone);
            var today = options.StudyDay(now);

            var baseCardQuery = _context.SrsCardReviews
                .AsNoTracking()
                .Where(c => c.UserId == userId && !c.IsRemoved && !c.IsSuspended);
            if (request.LanguageId.HasValue)
                baseCardQuery = baseCardQuery.Where(c => c.Word.LanguageId == request.LanguageId.Value);

            var newCardsAvailableByDay = !request.UnlimitedNewCards && request.NewCardsPerDay > 0
                ? await LoadNewCardAvailabilityAsync(baseCardQuery, today, request.Days, options, cancellationToken)
                : null;

            var startedBaseQuery = baseCardQuery
                .Where(c => c.IsLearning || c.LastReviewedAt != null);

            var sampledStarted = new List<SimInputCard>(Math.Min(FsrsSimulator.MaxSimulatedDeckSize, 1024));
            var reservoirRng = new Random(FsrsSimulator.DefaultSeed);
            int totalStartedCount = 0;

            DateTime? lastNextReviewAt = null;
            int lastCardId = 0;
            while (true)
            {
                var q = startedBaseQuery;
                if (lastNextReviewAt is { } prevNextReviewAt)
                {
                    int prevCardId = lastCardId;
                    q = q.Where(c => c.NextReviewAt > prevNextReviewAt
                        || (c.NextReviewAt == prevNextReviewAt && c.SrsCardReviewId > prevCardId));
                }

                var batch = await q
                    .OrderBy(c => c.NextReviewAt)
                    .ThenBy(c => c.SrsCardReviewId)
                    .Take(KeysetBatchSize)
                    .Select(c => new
                    {
                        c.SrsCardReviewId,
                        c.NextReviewAt,
                        Input = new SimInputCard(
                            c.IsLearning,
                            c.HasEverGraduated,
                            c.LastReviewedAt,
                            SrsLegacyDueDates.Resolve(options, c.NextReviewAt, c.IsLearning, c.LastReviewedAt, c.Interval,
                                c.SchedulingRevision, c.PortableSourceId != null),
                            c.Interval,
                            c.Stability,
                            c.Difficulty,
                            c.BuriedUntil)
                    })
                    .ToListAsync(cancellationToken);

                if (batch.Count == 0)
                    break;

                for (int i = 0; i < batch.Count; i++)
                {
                    int index = totalStartedCount++;
                    if (index < FsrsSimulator.MaxSimulatedDeckSize)
                    {
                        sampledStarted.Add(batch[i].Input);
                    }
                    else
                    {
                        int j = reservoirRng.Next(index + 1);
                        if (j < FsrsSimulator.MaxSimulatedDeckSize)
                        {
                            sampledStarted[j] = batch[i].Input;
                        }
                    }
                }

                var last = batch[^1];
                lastNextReviewAt = SrsDay.AsUtc(last.NextReviewAt);
                lastCardId = last.SrsCardReviewId;
                if (batch.Count < KeysetBatchSize)
                    break;
            }

            var recentStart = today.AddDays(-89);
            var recentStartUtc = options.StudyDayStartUtc(recentStart);
            var tomorrowStartUtc = options.StudyDayStartUtc(today.AddDays(1));
            var logQuery = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == userId
                    && l.Kind != (int)SrsReviewKind.Reading
                    && ((l.StudyDay != null && l.StudyDay >= recentStart && l.StudyDay <= today)
                        || (l.StudyDay == null && l.ReviewedAt >= recentStartUtc && l.ReviewedAt < tomorrowStartUtc)));
            if (request.LanguageId.HasValue)
                logQuery = logQuery.Where(l => l.SrsCardReview.Word.LanguageId == request.LanguageId.Value);

            var gradeGroups = await logQuery
                .Select(l => new
                {
                    l.Kind,
                    l.Grade,
                    IsFirstLearn = l.Kind == (int)SrsReviewKind.Learn && !l.OldIsLearning && l.OldLastReviewedAt == null,
                    l.DurationMs,
                })
                .GroupBy(l => new { l.Kind, l.Grade, l.IsFirstLearn })
                .Select(g => new
                {
                    g.Key.Kind,
                    g.Key.Grade,
                    g.Key.IsFirstLearn,
                    Count = g.Count(),
                    DurationSum = g.Sum(x => (long)(x.DurationMs ?? 0)),
                    TimedCount = g.Count(x => x.DurationMs != null),
                })
                .ToListAsync(cancellationToken);

            int passHard = 0, passGood = 0, passEasy = 0;
            int learnAgain = 0, learnHard = 0, learnGood = 0, learnEasy = 0;
            long timedTotalMs = 0;
            int timedCount = 0;

            foreach (var row in gradeGroups)
            {
                timedTotalMs += row.DurationSum;
                timedCount += row.TimedCount;

                if (row.Kind == (int)SrsReviewKind.Review)
                {
                    switch (row.Grade)
                    {
                        case 1: passHard += row.Count; break;
                        case 2: passGood += row.Count; break;
                        case 3: passEasy += row.Count; break;
                    }
                }
                else if (row.Kind == (int)SrsReviewKind.Learn && row.IsFirstLearn)
                {
                    switch (row.Grade)
                    {
                        case 0: learnAgain += row.Count; break;
                        case 1: learnHard += row.Count; break;
                        case 2: learnGood += row.Count; break;
                        case 3: learnEasy += row.Count; break;
                    }
                }
            }

            var gradeProfile = SimGradeProfile.FromCounts(
                passHard, passGood, passEasy, learnAgain, learnHard, learnGood, learnEasy);
            double? avgDurationMs = timedCount > 0 ? (double)timedTotalMs / timedCount : null;

            return FsrsSimulator.Simulate(
                sampledStarted,
                gradeProfile,
                request,
                options.Parameters,
                options.MaximumIntervalDays,
                options.LapseMinimumIntervalDays,
                options.DayStartHour,
                now,
                avgDurationMs,
                cancellationToken,
                untouchedNewCountOverride: 0,
                totalStartedCountOverride: totalStartedCount,
                newCardsAvailableByDay: newCardsAvailableByDay,
                timeZone: timeZone);
        }

        private static async Task<int[]> LoadNewCardAvailabilityAsync(IQueryable<SrsCardReview> cards,
            DateOnly today, int days, SrsSchedulerOptions options, CancellationToken cancellationToken)
        {
            var availability = new int[Math.Clamp(days, 1, 365)];
            var todayStart = options.StudyDayStartUtc(today);
            var horizonEnd = options.StudyDayStartUtc(today.AddDays(availability.Length));
            var todayKey = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var newCards = cards.Where(c => !c.IsLearning && c.LastReviewedAt == null && c.NextReviewAt < horizonEnd &&
                (c.BuriedUntil == null || c.BuriedUntil < horizonEnd));

            // A single SQL grouping works while the rollovers are exactly 24 hours apart.
            // On a transition, classify UTC instants with the same calendar as the simulator.
            if (options.TimeZone != null && Enumerable.Range(1, availability.Length).Any(day =>
                options.StudyDayStartUtc(today.AddDays(day)) != todayStart.AddDays(day)))
            {
                var afterId = 0;
                while (true)
                {
                    var batch = await newCards.Where(card => card.SrsCardReviewId > afterId)
                        .OrderBy(card => card.SrsCardReviewId).Take(KeysetBatchSize)
                        .Select(card => new
                        {
                            card.SrsCardReviewId,
                            AvailableAt = card.BuriedUntil > card.NextReviewAt ? card.BuriedUntil!.Value : card.NextReviewAt,
                        }).ToListAsync(cancellationToken);
                    foreach (var card in batch)
                    {
                        var index = Math.Max(0, options.StudyDay(card.AvailableAt).DayNumber - today.DayNumber);
                        availability[index]++;
                    }
                    if (batch.Count < KeysetBatchSize) return availability;
                    afterId = batch[^1].SrsCardReviewId;
                }
            }

            int offset = (int)(todayKey - todayStart).TotalMinutes;
            var counts = await newCards
                .Select(c => c.BuriedUntil > c.NextReviewAt ? c.BuriedUntil!.Value : c.NextReviewAt)
                .GroupBy(availableAt => availableAt < todayStart ? todayKey : availableAt.AddMinutes(offset).Date)
                .Select(g => new { Day = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);

            foreach (var count in counts)
                availability[DateOnly.FromDateTime(count.Day).DayNumber - today.DayNumber] = count.Count;

            return availability;
        }
    }
}
