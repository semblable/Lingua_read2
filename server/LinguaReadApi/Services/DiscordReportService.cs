using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services.News;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LinguaReadApi.Services
{
    public class DiscordReportService
    {
        private const int MaxLanguagesPerUser = 8;
        private const int MaxGoalsDisplayed = 5;
        private const int MaxCompletedBooksDisplayed = 3;
        private const int MaxEmbedFieldLength = 1024;
        private const int EmbedColor = 0x6366F1; // indigo-500
        private static readonly TimeSpan ListeningSessionGraceGap = TimeSpan.FromMinutes(5);

        private static readonly string[] ReadingActivityTypeArray =
        {
            "Reading",
            "ManualReading",
            "TextCompleted",
            "LessonCompleted",
            "BookFinished"
        };

        private static readonly string[] ListeningActivityTypeArray =
        {
            "Listening",
            "ManualListening"
        };

        private static readonly HashSet<string> ReadingActivityTypes = new(ReadingActivityTypeArray, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ListeningActivityTypes = new(ListeningActivityTypeArray, StringComparer.OrdinalIgnoreCase);

        private readonly AppDbContext _context;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<DiscordReportService> _logger;
        private readonly bool _externalWritesDisabled;
        private readonly Authorization.AccountRuntime? _accountRuntime;
        private readonly HashSet<string> _allowedRelayHosts;

        public DiscordReportService(
            AppDbContext context,
            IHttpClientFactory httpClientFactory,
            ILogger<DiscordReportService> logger,
            IOptions<ExternalWritesOptions>? externalWrites = null,
            IOptions<DiscordReportOptions>? reportOptions = null,
            Authorization.AccountRuntime? accountRuntime = null)
        {
            _context = context;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _externalWritesDisabled = externalWrites?.Value.Disabled ?? false;
            _accountRuntime = accountRuntime;
            var relayHosts = (reportOptions?.Value.AllowedReportRelayHosts ?? [])
                .Select(h => h.Trim())
                .Select(h =>
                {
                    if (Uri.TryCreate(h.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || h.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? h : $"https://{h}", UriKind.Absolute, out var uri))
                    {
                        return uri.IdnHost;
                    }
                    return h;
                })
                .Where(h => !string.IsNullOrEmpty(h));
            _allowedRelayHosts = new HashSet<string>(relayHosts, StringComparer.OrdinalIgnoreCase);
        }

        public async Task<DiscordReportResult> SendDueWeeklyReportsAsync(
            DiscordReportOptions options,
            DateTime nowUtc,
            bool forceSend,
            CancellationToken cancellationToken)
        {
            var result = new DiscordReportResult();
            if (!options.Enabled || _externalWritesDisabled)
            {
                return result;
            }

            nowUtc = SrsDay.AsUtc(nowUtc);

            var targetsQuery = _context.UserSettings
                .Where(us =>
                    us.DiscordWeeklyReportEnabled &&
                    us.DiscordWebhookUrl != null);
            if (_accountRuntime is { IsNewMode: true } runtime)
            {
                var activeOwners = Authorization.AccountWorkEligibility.ActiveOwners(_context, runtime);
                targetsQuery = targetsQuery.Where(settings => activeOwners.Contains(settings.UserId));
            }
            var targets = await targetsQuery.ToListAsync(cancellationToken);

            result.TargetCount = targets.Count;
            if (targets.Count == 0)
            {
                _logger.LogInformation("No Discord weekly report targets found.");
                return result;
            }

            var validTargets = new List<Models.UserSettings>();
            foreach (var target in targets)
            {
                if (TryNormalizeWebhookUrl(target.DiscordWebhookUrl, out _, out _))
                {
                    validTargets.Add(target);
                }
                else
                {
                    result.SkippedCount++;
                    _logger.LogWarning(
                        "Skipping Discord report for user {UserId} due to invalid or unreadable webhook URL.",
                        target.UserId);
                }
            }

            if (validTargets.Count == 0)
            {
                _logger.LogInformation("No valid Discord webhook URLs found after validation.");
                return result;
            }

            _logger.LogDebug(
                "Processing {Count} valid Discord report targets at {NowUtc}",
                validTargets.Count, nowUtc);

            foreach (var target in validTargets)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var scheduledUtc = GetScheduledUtcForWeek(nowUtc, target);
                    _logger.LogDebug(
                        "User {UserId}: scheduledUtc={ScheduledUtc}, nowUtc={NowUtc}, lastSentAt={LastSentAt}, day={Day}, hour={Hour}, offset={Offset}",
                        target.UserId, scheduledUtc, nowUtc, target.DiscordWeeklyReportLastSentAt,
                        target.DiscordWeeklyReportDayOfWeek, target.DiscordWeeklyReportHourLocal,
                        target.DiscordTimezoneOffsetMinutes);

                    if (!forceSend &&
                        target.DiscordWeeklyReportLastSentAt.HasValue &&
                        SrsDay.AsUtc(target.DiscordWeeklyReportLastSentAt.Value) >= scheduledUtc)
                    {
                        _logger.LogDebug(
                            "User {UserId}: skipped, already sent (lastSentAt={LastSentAt} >= scheduledUtc={ScheduledUtc})",
                            target.UserId, target.DiscordWeeklyReportLastSentAt, scheduledUtc);
                        result.SkippedCount++;
                        continue;
                    }

                    var startUtc = scheduledUtc.AddDays(-7);
                    var endUtc = scheduledUtc;

                    var sendResult = await SendReportForUserAsync(
                        target,
                        startUtc,
                        endUtc,
                        options.DryRun,
                        cancellationToken,
                        isScheduledWeeklyReport: true);

                    result.PreparedCount++;
                    if (sendResult.Sent)
                    {
                        var previousLastSentAt = target.DiscordWeeklyReportLastSentAt;
                        try
                        {
                            target.DiscordWeeklyReportLastSentAt = scheduledUtc;
                            await _context.SaveChangesAsync(cancellationToken);
                            result.SentCount++;
                            _logger.LogInformation(
                                "User {UserId}: report sent, updated lastSentAt to {ScheduledUtc}",
                                target.UserId, scheduledUtc);
                        }
                        catch
                        {
                            target.DiscordWeeklyReportLastSentAt = previousLastSentAt;
                            _context.Entry(target).State = EntityState.Unchanged;
                            throw;
                        }
                    }
                    else if (sendResult.Skipped)
                    {
                        result.SkippedCount++;
                    }
                    else
                    {
                        result.FailedCount++;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.FailedCount++;
                    _logger.LogError(ex, "Failed to process Discord weekly report for user {UserId}.", target.UserId);
                }
            }

            return result;
        }

        public async Task<DiscordReportSendResult> SendReportForUserAsync(
            Models.UserSettings settings,
            DateTime startUtc,
            DateTime endUtc,
            bool dryRun,
            CancellationToken cancellationToken,
            bool isScheduledWeeklyReport = false)
        {
            startUtc = SrsDay.AsUtc(startUtc);
            endUtc = SrsDay.AsUtc(endUtc);

            if (endUtc <= startUtc)
            {
                return DiscordReportSendResult.Failed("Invalid date range.");
            }
            if (!await CanSendReportAsync(settings, isScheduledWeeklyReport, cancellationToken))
                return DiscordReportSendResult.SkippedResult("Discord reports are unavailable for this account.");

            if (string.IsNullOrWhiteSpace(settings.DiscordWebhookUrl))
            {
                return DiscordReportSendResult.Failed("Discord webhook URL is missing.");
            }

            if (!TryNormalizeWebhookUrl(settings.DiscordWebhookUrl, out var normalizedUrl, out var endpointKind))
            {
                return DiscordReportSendResult.Failed("Discord webhook URL is invalid.");
            }

            var reportData = await GatherReportDataAsync(
                settings,
                startUtc,
                endUtc,
                isScheduledWeeklyReport,
                cancellationToken);
            var jsonPayload = BuildReportPayload(reportData, endpointKind);

            if (dryRun)
            {
                _logger.LogInformation("Discord report dry run for user {UserId}.", settings.UserId);
                return DiscordReportSendResult.SkippedResult("Dry run enabled.");
            }

            if (_externalWritesDisabled)
            {
                return DiscordReportSendResult.SkippedResult(ExternalWritesOptions.DisabledMessage);
            }
            if (!await CanSendReportAsync(settings, isScheduledWeeklyReport, cancellationToken))
                return DiscordReportSendResult.SkippedResult("Discord reports are unavailable for this account.");

            var result = await PostWebhookAsync(
                normalizedUrl,
                jsonPayload,
                cancellationToken);

            if (!result.Success)
            {
                return DiscordReportSendResult.Failed(result.ErrorMessage ?? "Failed to send webhook.");
            }

            return DiscordReportSendResult.Success();
        }

        private async Task<bool> CanSendReportAsync(Models.UserSettings settings, bool scheduled, CancellationToken cancellationToken)
        {
            if (_accountRuntime is not { IsNewMode: true } runtime) return true;
            var activeOwners = Authorization.AccountWorkEligibility.ActiveOwners(_context, runtime);
            var current = await _context.UserSettings.AsNoTracking()
                .Where(row => row.UserId == settings.UserId && activeOwners.Contains(row.UserId))
                .Select(row => new { row.DiscordWeeklyReportEnabled, row.DiscordWebhookUrl })
                .SingleOrDefaultAsync(cancellationToken);
            return current != null && (!scheduled || current.DiscordWeeklyReportEnabled) &&
                string.Equals(current.DiscordWebhookUrl, settings.DiscordWebhookUrl, StringComparison.Ordinal);
        }

        private async Task<ReportData> GatherReportDataAsync(
            Models.UserSettings settings,
            DateTime startUtc,
            DateTime endUtc,
            bool isScheduledWeeklyReport,
            CancellationToken cancellationToken)
        {
            var userId = settings.UserId;
            var offset = GetTimezoneOffset(settings);
            var tzOffsetMinutes = (int)offset.TotalMinutes;
            var dayStartHour = SrsDay.ClampDayStartHour(settings.SrsDayStartHour);
            bool isAllTime = startUtc <= DateTime.MinValue.AddDays(1);
            var duration = endUtc - startUtc;
            bool canComputePrevious = !isAllTime && (startUtc - DateTime.MinValue) >= duration;

            var languageNames = await _context.Languages
                .AsNoTracking()
                .ToDictionaryAsync(l => l.LanguageId, l => l.Name, cancellationToken);

            var activitiesQuery = _context.UserActivities
                .AsNoTracking()
                .Where(ua => ua.UserId == userId && ua.Timestamp < endUtc);
            if (!isAllTime)
            {
                activitiesQuery = activitiesQuery.Where(ua => ua.Timestamp >= startUtc);
            }
            var activities = await activitiesQuery.ToListAsync(cancellationToken);

            var srsLogsQuery = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == userId
                    && l.ReviewedAt < endUtc
                    && l.Kind != (int)SrsReviewKind.Reading);
            if (!isAllTime)
            {
                srsLogsQuery = srsLogsQuery.Where(l => l.ReviewedAt >= startUtc);
            }
            var srsLogs = await srsLogsQuery
                .OrderBy(l => l.ReviewedAt)
                .ThenBy(l => l.SrsReviewLogId)
                .Select(l => new SrsReviewProjection(
                    l.SrsCardReviewId,
                    l.Grade,
                    l.Kind,
                    l.OldInterval,
                    l.NewInterval,
                    l.DurationMs,
                    l.ReviewedAt,
                    l.StudyDay,
                    l.SrsCardReview.Word.LanguageId))
                .ToListAsync(cancellationToken);

            long prevWords = 0;
            long prevListeningSeconds = 0;
            int prevSrsReviews = 0;
            if (canComputePrevious)
            {
                var prevStartUtc = SrsDay.AsUtc(startUtc - duration);
                var prevEndUtc = startUtc;

                prevWords = await _context.UserActivities
                    .AsNoTracking()
                    .Where(ua => ua.UserId == userId
                        && ua.Timestamp >= prevStartUtc
                        && ua.Timestamp < prevEndUtc
                        && ReadingActivityTypeArray.Contains(ua.ActivityType))
                    .SumAsync(ua => (long)ua.WordCount, cancellationToken);

                prevListeningSeconds = await _context.UserActivities
                    .AsNoTracking()
                    .Where(ua => ua.UserId == userId
                        && ua.Timestamp >= prevStartUtc
                        && ua.Timestamp < prevEndUtc
                        && ListeningActivityTypeArray.Contains(ua.ActivityType))
                    .SumAsync(ua => (long?)ua.ListeningDurationSeconds ?? 0L, cancellationToken);

                prevSrsReviews = await _context.SrsReviewLogs
                    .AsNoTracking()
                    .CountAsync(l => l.UserId == userId
                        && l.ReviewedAt >= prevStartUtc
                        && l.ReviewedAt < prevEndUtc
                        && l.Kind != (int)SrsReviewKind.Reading, cancellationToken);
            }

            var srsStats = ComputeSrsStats(srsLogs, prevSrsReviews, tzOffsetMinutes, dayStartHour);

            var todaySrs = SrsDay.UserDay(endUtc, tzOffsetMinutes, dayStartHour);
            var tomorrowSrsStartUtc = SrsDay.DayStartUtc(todaySrs.AddDays(1), tzOffsetMinutes, dayStartHour);
            var queueSnapshot = await _context.SrsCardReviews
                .AsNoTracking()
                .Where(c => c.UserId == userId
                    && !c.IsRemoved
                    && !c.IsSuspended
                    && (c.BuriedUntil == null || c.BuriedUntil <= endUtc))
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    TotalActive = g.Count(),
                    DueLearning = g.Count(c => c.IsLearning && c.NextReviewAt <= endUtc),
                    DueReview = g.Count(c => !c.IsLearning && c.LastReviewedAt != null && c.NextReviewAt < tomorrowSrsStartUtc),
                    NewCards = g.Count(c => !c.IsLearning && c.LastReviewedAt == null)
                })
                .FirstOrDefaultAsync(cancellationToken);

            srsStats.TotalActiveCards = queueSnapshot?.TotalActive ?? 0;
            srsStats.DueReviewsCount = (queueSnapshot?.DueLearning ?? 0) + (queueSnapshot?.DueReview ?? 0);
            srsStats.NewCardsCount = queueSnapshot?.NewCards ?? 0;

            var totalKnownWords = await _context.Words
                .AsNoTracking()
                .CountAsync(w => w.UserId == userId && w.Status >= 4 && w.Status <= 5, cancellationToken);

            var newlyKnownQuery = _context.Words
                .AsNoTracking()
                .Where(w => w.UserId == userId && w.Status >= 4 && w.Status <= 5);
            newlyKnownQuery = isAllTime
                ? newlyKnownQuery.Where(w =>
                    (w.LastStatusEditedAt != null && w.LastStatusEditedAt < endUtc)
                    || (w.LastStatusEditedAt == null && w.CreatedAt < endUtc))
                : newlyKnownQuery.Where(w =>
                    (w.LastStatusEditedAt != null && w.LastStatusEditedAt >= startUtc && w.LastStatusEditedAt < endUtc)
                    || (w.LastStatusEditedAt == null && w.CreatedAt >= startUtc && w.CreatedAt < endUtc));

            var newlyKnownByLang = await newlyKnownQuery
                .GroupBy(w => w.LanguageId)
                .Select(g => new { LanguageId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.LanguageId, x => x.Count, cancellationToken);

            var newlySavedQuery = _context.Words
                .AsNoTracking()
                .Where(w => w.UserId == userId && w.Status >= 1 && w.Status <= 5 && w.CreatedAt < endUtc);
            if (!isAllTime)
            {
                newlySavedQuery = newlySavedQuery.Where(w => w.CreatedAt >= startUtc);
            }
            var newlySavedCount = await newlySavedQuery.CountAsync(cancellationToken);

            // Use the latest finished chapter timestamp (matching HardcoverService.ResolveFinishedAt)
            // so merely opening an older finished book doesn't bump Book.LastReadAt into this period.
            var finishedBooksRaw = await _context.Books
                .AsNoTracking()
                .Where(b => b.UserId == userId && b.IsFinished)
                .Select(b => new
                {
                    b.Title,
                    b.LastReadAt,
                    CompletedAt = b.Texts
                        .Where(t => t.IsFinished && t.LastCompletedAt != null)
                        .Max(t => t.LastCompletedAt)
                })
                .ToListAsync(cancellationToken);

            var finishedBooks = finishedBooksRaw
                .Select(b => new
                {
                    b.Title,
                    FinishedAt = b.CompletedAt.HasValue
                        ? SrsDay.AsUtc(b.CompletedAt.Value)
                        : (b.LastReadAt.HasValue ? SrsDay.AsUtc(b.LastReadAt.Value) : (DateTime?)null)
                })
                .Where(b => b.FinishedAt.HasValue
                    && b.FinishedAt.Value < endUtc
                    && (isAllTime || b.FinishedAt.Value >= startUtc))
                .OrderByDescending(b => b.FinishedAt)
                .Select(b => b.Title)
                .ToList();

            var chaptersQuery = _context.Texts
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.BookId != null && t.IsFinished && t.LastCompletedAt != null && t.LastCompletedAt < endUtc);
            if (!isAllTime)
            {
                chaptersQuery = chaptersQuery.Where(t => t.LastCompletedAt >= startUtc);
            }
            var finishedChapters = await chaptersQuery.CountAsync(cancellationToken);

            var standaloneQuery = _context.Texts
                .AsNoTracking()
                .Where(t => t.UserId == userId
                    && t.BookId == null
                    && t.IsFinished
                    && t.LastCompletedAt != null
                    && t.LastCompletedAt < endUtc
                    && t.Tag != "srs-story");
            if (!isAllTime)
            {
                standaloneQuery = standaloneQuery.Where(t => t.LastCompletedAt >= startUtc);
            }
            var finishedStandalone = await standaloneQuery
                .Select(t => t.IsAudioLesson)
                .ToListAsync(cancellationToken);

            var endInclusiveUtc = endUtc > DateTime.MinValue.AddSeconds(1) ? endUtc.AddSeconds(-1) : endUtc;
            var endLocalDate = DateOnly.FromDateTime(endInclusiveUtc.Add(offset));
            var streakAnchorLocalDate = DateOnly.FromDateTime(endUtc.Add(offset));
            var streakDays = await ComputeStudyStreakAsync(userId, endUtc, streakAnchorLocalDate, offset, cancellationToken);

            var goals = await GatherGoalSummariesAsync(
                userId, startUtc, endUtc, isAllTime, isScheduledWeeklyReport, endLocalDate, offset, languageNames, cancellationToken);

            DateTime? earliestUtc = null;
            if (isAllTime)
            {
                DateTime? minActivity = activities.Count > 0 ? activities.Min(a => SrsDay.AsUtc(a.Timestamp)) : null;
                DateTime? minLog = srsLogs.Count > 0 ? srsLogs.Min(l => SrsDay.AsUtc(l.ReviewedAt)) : null;
                earliestUtc = (minActivity, minLog) switch
                {
                    (DateTime a, DateTime b) => a <= b ? a : b,
                    (DateTime a, null) => a,
                    (null, DateTime b) => b,
                    _ => null
                };
            }

            return new ReportData
            {
                StartUtc = startUtc,
                EndUtc = endUtc,
                IsAllTime = isAllTime,
                CanComputePrevious = canComputePrevious,
                Offset = offset,
                EndLocalDate = endLocalDate,
                EarliestUtc = earliestUtc,
                LanguageNames = languageNames,
                Activities = activities,
                PrevWords = prevWords,
                PrevListeningSeconds = prevListeningSeconds,
                SrsLogs = srsLogs,
                Srs = srsStats,
                TotalKnownWords = totalKnownWords,
                NewlyKnownByLanguage = newlyKnownByLang,
                NewlySavedCount = newlySavedCount,
                Completed = new CompletedItemsSummary
                {
                    FinishedBooks = finishedBooks,
                    FinishedChapters = finishedChapters,
                    FinishedLessons = finishedStandalone.Count(isAudio => isAudio),
                    FinishedTexts = finishedStandalone.Count(isAudio => !isAudio)
                },
                StreakDays = streakDays,
                Goals = goals
            };
        }

        private async Task<int> ComputeStudyStreakAsync(
            Guid userId,
            DateTime endUtc,
            DateOnly endLocalDate,
            TimeSpan offset,
            CancellationToken cancellationToken)
        {
            var streakWindowStart = SrsDay.AsUtc(endUtc.AddDays(-366));

            var activityTimestamps = await _context.UserActivities
                .AsNoTracking()
                .Where(ua => ua.UserId == userId
                    && ua.Timestamp >= streakWindowStart
                    && ua.Timestamp < endUtc
                    && ((ReadingActivityTypeArray.Contains(ua.ActivityType) && ua.WordCount > 0)
                        || (ListeningActivityTypeArray.Contains(ua.ActivityType) && (ua.ListeningDurationSeconds ?? 0) > 0)))
                .Select(ua => ua.Timestamp)
                .ToListAsync(cancellationToken);

            var reviewTimestamps = await _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == userId
                    && l.ReviewedAt >= streakWindowStart
                    && l.ReviewedAt < endUtc
                    && l.Kind != (int)SrsReviewKind.Reading)
                .Select(l => l.ReviewedAt)
                .ToListAsync(cancellationToken);

            var studyDays = new HashSet<DateOnly>();
            foreach (var ts in activityTimestamps)
            {
                studyDays.Add(DateOnly.FromDateTime(SrsDay.AsUtc(ts).Add(offset)));
            }
            foreach (var ts in reviewTimestamps)
            {
                studyDays.Add(DateOnly.FromDateTime(SrsDay.AsUtc(ts).Add(offset)));
            }

            var cursor = endLocalDate;
            if (!studyDays.Contains(cursor))
            {
                cursor = cursor.AddDays(-1);
            }

            var streak = 0;
            while (studyDays.Contains(cursor))
            {
                streak++;
                cursor = cursor.AddDays(-1);
            }

            return streak;
        }

        private async Task<List<GoalSummaryItem>> GatherGoalSummariesAsync(
            Guid userId,
            DateTime startUtc,
            DateTime endUtc,
            bool isAllTime,
            bool isScheduledWeeklyReport,
            DateOnly endLocalDate,
            TimeSpan offset,
            Dictionary<int, string> languageNames,
            CancellationToken cancellationToken)
        {
            var goalsQuery = _context.UserGoals
                .AsNoTracking()
                .Where(g => g.UserId == userId && g.ArchivedAt == null);

            goalsQuery = isAllTime
                ? goalsQuery.Where(g => g.Recurrence != GoalRecurrence.None || g.CompletedAt == null || g.CompletedAt < endUtc)
                : goalsQuery.Where(g => g.Recurrence != GoalRecurrence.None || g.CompletedAt == null || (g.CompletedAt >= startUtc && g.CompletedAt < endUtc));

            var goals = await goalsQuery.ToListAsync(cancellationToken);
            if (goals.Count == 0)
            {
                return [];
            }

            var periodMetricCache = new Dictionary<(GoalType Type, int? LangId, DateTime Start, DateTime End), long>();
            var lifetimeMetricCache = new Dictionary<(GoalType Type, int? LangId), long>();

            async Task<long> GetWindowMetricAsync(GoalType type, int? languageId, DateTime winStart, DateTime winEnd)
            {
                var key = (type, languageId, winStart, winEnd);
                if (periodMetricCache.TryGetValue(key, out var cached))
                {
                    return cached;
                }

                long value;
                switch (type)
                {
                    case GoalType.WordsRead:
                    {
                        var q = _context.UserActivities.AsNoTracking()
                            .Where(a => a.UserId == userId
                                && ReadingActivityTypeArray.Contains(a.ActivityType)
                                && a.Timestamp >= winStart
                                && a.Timestamp < winEnd);
                        if (languageId.HasValue) q = q.Where(a => a.LanguageId == languageId.Value);
                        value = await q.SumAsync(a => (long)a.WordCount, cancellationToken);
                        break;
                    }
                    case GoalType.ListeningSeconds:
                    {
                        var q = _context.UserActivities.AsNoTracking()
                            .Where(a => a.UserId == userId
                                && ListeningActivityTypeArray.Contains(a.ActivityType)
                                && a.Timestamp >= winStart
                                && a.Timestamp < winEnd);
                        if (languageId.HasValue) q = q.Where(a => a.LanguageId == languageId.Value);
                        value = await q.SumAsync(a => (long?)a.ListeningDurationSeconds ?? 0L, cancellationToken);
                        break;
                    }
                    case GoalType.WordsKnown:
                    {
                        var q = _context.Words.AsNoTracking()
                            .Where(w => w.UserId == userId
                                && w.Status >= 4 && w.Status <= 5
                                && ((w.LastStatusEditedAt != null && w.LastStatusEditedAt >= winStart && w.LastStatusEditedAt < winEnd)
                                    || (w.LastStatusEditedAt == null && w.CreatedAt >= winStart && w.CreatedAt < winEnd)));
                        if (languageId.HasValue) q = q.Where(w => w.LanguageId == languageId.Value);
                        value = await q.LongCountAsync(cancellationToken);
                        break;
                    }
                    default:
                        value = 0;
                        break;
                }

                periodMetricCache[key] = value;
                return value;
            }

            async Task<long> GetLifetimeMetricAsync(GoalType type, int? languageId)
            {
                var key = (type, languageId);
                if (lifetimeMetricCache.TryGetValue(key, out var cached))
                {
                    return cached;
                }

                long value;
                switch (type)
                {
                    case GoalType.WordsRead:
                    {
                        var q = _context.UserActivities.AsNoTracking()
                            .Where(a => a.UserId == userId && ReadingActivityTypeArray.Contains(a.ActivityType) && a.Timestamp < endUtc);
                        if (languageId.HasValue) q = q.Where(a => a.LanguageId == languageId.Value);
                        value = await q.SumAsync(a => (long)a.WordCount, cancellationToken);
                        break;
                    }
                    case GoalType.ListeningSeconds:
                    {
                        var q = _context.UserActivities.AsNoTracking()
                            .Where(a => a.UserId == userId && ListeningActivityTypeArray.Contains(a.ActivityType) && a.Timestamp < endUtc);
                        if (languageId.HasValue) q = q.Where(a => a.LanguageId == languageId.Value);
                        value = await q.SumAsync(a => (long?)a.ListeningDurationSeconds ?? 0L, cancellationToken);
                        break;
                    }
                    case GoalType.WordsKnown:
                    {
                        var q = _context.Words.AsNoTracking()
                            .Where(w => w.UserId == userId && w.Status >= 4 && w.Status <= 5);
                        if (languageId.HasValue) q = q.Where(w => w.LanguageId == languageId.Value);
                        value = await q.LongCountAsync(cancellationToken);
                        break;
                    }
                    default:
                        value = 0;
                        break;
                }

                lifetimeMetricCache[key] = value;
                return value;
            }

            var summaries = new List<GoalSummaryItem>(goals.Count);
            foreach (var goal in goals)
            {
                long progress;
                if (goal.Recurrence == GoalRecurrence.Weekly)
                {
                    DateTime winStart;
                    DateTime winEnd;
                    if (isScheduledWeeklyReport)
                    {
                        winStart = startUtc;
                        winEnd = endUtc;
                    }
                    else
                    {
                        var periodStart = GoalProgressService.PeriodStartContaining(endLocalDate, GoalRecurrence.Weekly);
                        winStart = SrsDay.AsUtc(periodStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Subtract(offset));
                        winEnd = endUtc;
                    }
                    progress = await GetWindowMetricAsync(goal.GoalType, goal.LanguageId, winStart, winEnd);
                }
                else if (goal.Recurrence == GoalRecurrence.Monthly)
                {
                    var periodStart = new DateOnly(endLocalDate.Year, endLocalDate.Month, 1);
                    var winStart = SrsDay.AsUtc(periodStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).Subtract(offset));
                    progress = await GetWindowMetricAsync(goal.GoalType, goal.LanguageId, winStart, endUtc);
                }
                else
                {
                    var current = await GetLifetimeMetricAsync(goal.GoalType, goal.LanguageId);
                    progress = goal.Mode == GoalMode.Milestone ? current : current - goal.BaselineValue;
                }

                var label = BuildGoalLabel(goal, languageNames);
                summaries.Add(new GoalSummaryItem
                {
                    GoalId = goal.GoalId,
                    Recurrence = goal.Recurrence,
                    GoalType = goal.GoalType,
                    Label = label,
                    Progress = progress,
                    Target = goal.TargetValue
                });
            }

            return summaries
                .OrderBy(g => g.Progress >= g.Target ? 0 : 1)
                .ThenBy(g => g.Recurrence switch
                {
                    GoalRecurrence.Weekly => 0,
                    GoalRecurrence.Monthly => 1,
                    _ => 2
                })
                .ThenBy(g => g.GoalId)
                .ToList();
        }

        private static string BuildGoalLabel(UserGoal goal, Dictionary<int, string> languageNames)
        {
            if (!string.IsNullOrWhiteSpace(goal.Title))
            {
                return goal.Title.Trim();
            }

            var metricLabel = goal.GoalType switch
            {
                GoalType.WordsRead => "Words",
                GoalType.ListeningSeconds => "Listening",
                GoalType.WordsKnown => "Known Words",
                _ => "Goal"
            };

            var prefix = goal.Recurrence switch
            {
                GoalRecurrence.Weekly => "Weekly ",
                GoalRecurrence.Monthly => "Monthly ",
                _ => string.Empty
            };

            var suffix = goal.Recurrence == GoalRecurrence.None ? " Goal" : string.Empty;
            var langSuffix = goal.LanguageId.HasValue && languageNames.TryGetValue(goal.LanguageId.Value, out var name)
                ? $" ({name})"
                : string.Empty;

            return $"{prefix}{metricLabel}{suffix}{langSuffix}";
        }

        private static SrsPeriodStats ComputeSrsStats(
            List<SrsReviewProjection> logs,
            int prevTotalReviews,
            int tzOffsetMinutes,
            int dayStartHour)
        {
            var stats = new SrsPeriodStats
            {
                TotalReviews = logs.Count,
                PreviousTotalReviews = prevTotalReviews,
                ReviewDurationSeconds = (long)Math.Round(logs.Sum(l => (long)(l.DurationMs ?? 0)) / 1000.0)
            };

            var maturedCards = new HashSet<int>();
            var countedFirstReviews = new HashSet<(int CardId, DateOnly Day)>();
            var retentionTotal = 0;
            var retentionPassed = 0;

            foreach (var log in logs)
            {
                stats.ReviewsByLanguage[log.LanguageId] = stats.ReviewsByLanguage.GetValueOrDefault(log.LanguageId) + 1;

                if (log.OldInterval < SrsSchedulerSettings.MatureIntervalDays
                    && log.NewInterval >= SrsSchedulerSettings.MatureIntervalDays)
                {
                    maturedCards.Add(log.SrsCardReviewId);
                }

                if (log.Kind == (int)SrsReviewKind.Review)
                {
                    var logDay = log.StudyDay ?? SrsDay.UserDay(log.ReviewedAt, tzOffsetMinutes, dayStartHour);
                    if (countedFirstReviews.Add((log.SrsCardReviewId, logDay)))
                    {
                        retentionTotal++;
                        if (log.Grade >= 1)
                        {
                            retentionPassed++;
                        }
                    }
                }
            }

            stats.CardsMatured = maturedCards.Count;
            if (retentionTotal > 0)
            {
                stats.TrueRetentionPercent = retentionPassed * 100.0 / retentionTotal;
            }

            return stats;
        }

        private static string BuildReportPayload(
            ReportData data,
            WebhookEndpointKind endpointKind)
        {
            var readingActivities = data.Activities
                .Where(activity => ReadingActivityTypes.Contains(activity.ActivityType))
                .ToList();
            var listeningActivities = data.Activities
                .Where(activity => ListeningActivityTypes.Contains(activity.ActivityType))
                .ToList();

            var totalWords = readingActivities.Sum(activity => (long)activity.WordCount);
            var totalListeningSeconds = listeningActivities.Sum(activity => (long)(activity.ListeningDurationSeconds ?? 0));
            var listeningSessions = CountListeningSessions(
                listeningActivities.Where(activity => (activity.ListeningDurationSeconds ?? 0) > 0));
            var readingSessions = readingActivities.Count(activity => activity.WordCount > 0);
            var totalSessions = readingSessions + listeningSessions;

            var dayTotals = BuildDayTotals(data.Activities, data.SrsLogs, data.Offset);
            var activeDays = dayTotals.Count;
            var totalDays = data.IsAllTime
                ? Math.Max(activeDays, 1)
                : Math.Max(1, (int)Math.Ceiling((data.EndUtc - data.StartUtc).TotalDays));
            var displayActiveDays = data.IsAllTime ? activeDays : Math.Min(activeDays, totalDays);
            var avgDivisor = Math.Max(1, displayActiveDays);

            var topDay = dayTotals
                .OrderByDescending(day => day.Words)
                .ThenByDescending(day => day.Seconds)
                .ThenByDescending(day => day.Reviews)
                .ThenByDescending(day => day.Date)
                .FirstOrDefault();

            var languageTotals = BuildLanguageTotals(
                data.Activities,
                data.Srs.ReviewsByLanguage,
                data.NewlyKnownByLanguage,
                data.LanguageNames);

            var newlyKnownTotal = data.NewlyKnownByLanguage.Values.Sum();
            bool hasAnyActivity = totalWords > 0
                || totalListeningSeconds > 0
                || readingSessions > 0
                || listeningSessions > 0
                || dayTotals.Count > 0
                || data.Srs.TotalReviews > 0
                || newlyKnownTotal > 0
                || data.NewlySavedCount > 0
                || data.Completed.HasAny;

            var endDisplayLocal = data.EndLocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string description;
            if (data.IsAllTime)
            {
                if (data.EarliestUtc is { } earliest && earliest > DateTime.MinValue.AddDays(1))
                {
                    var earliestLocal = DateOnly.FromDateTime(SrsDay.AsUtc(earliest).Add(data.Offset))
                        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    description = $"All time ({earliestLocal} \u2014 {endDisplayLocal})";
                }
                else
                {
                    description = "All time";
                }
            }
            else
            {
                var startDisplayLocal = DateOnly.FromDateTime(data.StartUtc.Add(data.Offset))
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                description = $"{startDisplayLocal} \u2014 {endDisplayLocal}";
            }

            var fields = new List<object>();

            if (!hasAnyActivity)
            {
                fields.Add(new { name = "Status", value = "No activity recorded this period.", inline = false });
                if (data.Srs.DueReviewsCount > 0)
                {
                    var queueMsg = $"{FormatNumber(data.Srs.DueReviewsCount)} {(data.Srs.DueReviewsCount == 1 ? "card" : "cards")} due for review";
                    if (data.Srs.NewCardsCount > 0)
                    {
                        queueMsg += $", {FormatNumber(data.Srs.NewCardsCount)} new waiting";
                    }
                    fields.Add(new { name = "SRS Queue", value = queueMsg, inline = false });
                }
            }
            else
            {
                bool showDelta = data.CanComputePrevious;

                var wordsDelta = FormatDelta(totalWords, data.PrevWords, showDelta);
                var wordsValue = $"{FormatLongNumber(totalWords)}{wordsDelta}";
                if (totalWords > 0 && activeDays > 0)
                {
                    wordsValue += $"\nAvg {FormatLongNumber((long)Math.Round(totalWords / (double)avgDivisor))}/day";
                }
                fields.Add(new { name = "Words Read", value = wordsValue, inline = true });

                var listeningDelta = FormatDelta(totalListeningSeconds, data.PrevListeningSeconds, showDelta);
                var listeningValue = $"{FormatDuration(totalListeningSeconds)}{listeningDelta}";
                if (totalListeningSeconds > 0 && activeDays > 0)
                {
                    listeningValue += $"\nAvg {FormatAverageDuration(totalListeningSeconds, avgDivisor)}/day";
                }
                fields.Add(new { name = "Listening", value = listeningValue, inline = true });

                var consistencyValue = data.IsAllTime
                    ? string.Create(CultureInfo.InvariantCulture, $"{activeDays} active {(activeDays == 1 ? "day" : "days")}")
                    : string.Create(CultureInfo.InvariantCulture, $"{displayActiveDays}/{totalDays} days");
                if (data.StreakDays > 0)
                {
                    consistencyValue += string.Create(CultureInfo.InvariantCulture, $"\nStreak: {data.StreakDays}d");
                }
                fields.Add(new { name = "Consistency", value = consistencyValue, inline = true });

                if (data.Srs.TotalReviews > 0 || data.Srs.TotalActiveCards > 0)
                {
                    var reviewsDelta = FormatDelta(data.Srs.TotalReviews, data.Srs.PreviousTotalReviews, showDelta);
                    var srsParts = new List<string>();
                    if (data.Srs.TrueRetentionPercent.HasValue)
                    {
                        srsParts.Add($"{data.Srs.TrueRetentionPercent.Value.ToString("0.#", CultureInfo.InvariantCulture)}% ret");
                    }
                    if (data.Srs.ReviewDurationSeconds > 0)
                    {
                        srsParts.Add(FormatDuration(data.Srs.ReviewDurationSeconds));
                    }
                    if (data.Srs.CardsMatured > 0)
                    {
                        srsParts.Add(string.Create(CultureInfo.InvariantCulture, $"{data.Srs.CardsMatured} matured"));
                    }
                    var srsValue = $"{FormatNumber(data.Srs.TotalReviews)}{reviewsDelta}";
                    if (srsParts.Count > 0)
                    {
                        srsValue += $"\n{string.Join(" \u00b7 ", srsParts)}";
                    }
                    fields.Add(new { name = "SRS Reviews", value = srsValue, inline = true });
                }

                if (data.TotalKnownWords > 0 || newlyKnownTotal > 0 || data.NewlySavedCount > 0)
                {
                    var vocabSecondLine = $"{FormatNumber(data.TotalKnownWords)} total";
                    if (data.NewlySavedCount > 0)
                    {
                        vocabSecondLine += $" \u00b7 +{FormatNumber(data.NewlySavedCount)} saved";
                    }
                    var vocabValue = $"+{FormatNumber(newlyKnownTotal)} known\n{vocabSecondLine}";
                    fields.Add(new { name = "Vocabulary", value = vocabValue, inline = true });
                }

                if (data.Srs.TotalActiveCards > 0)
                {
                    var queueValue = data.Srs.DueReviewsCount == 0
                        ? "All caught up"
                        : $"{FormatNumber(data.Srs.DueReviewsCount)} due";
                    if (data.Srs.NewCardsCount > 0)
                    {
                        queueValue += $"\n{FormatNumber(data.Srs.NewCardsCount)} new waiting";
                    }
                    fields.Add(new { name = "SRS Queue", value = queueValue, inline = true });
                }

                var highlightParts = new List<string>();
                if (totalSessions > 0)
                {
                    highlightParts.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{totalSessions} {(totalSessions == 1 ? "session" : "sessions")} ({readingSessions} read, {listeningSessions} listened)"));
                }
                if (topDay != null)
                {
                    var topMetrics = new List<string>();
                    if (topDay.Words > 0) topMetrics.Add($"{FormatLongNumber(topDay.Words)} words");
                    if (topDay.Seconds > 0) topMetrics.Add(FormatDuration(topDay.Seconds));
                    if (topDay.Reviews > 0) topMetrics.Add($"{FormatNumber(topDay.Reviews)} {(topDay.Reviews == 1 ? "review" : "reviews")}");
                    if (topMetrics.Count > 0)
                    {
                        var topDateStr = topDay.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        highlightParts.Add($"Top day: {topDateStr} ({string.Join(", ", topMetrics)})");
                    }
                }
                if (highlightParts.Count > 0)
                {
                    fields.Add(new { name = "Highlights", value = TruncateEmbedField(string.Join(" \u00b7 ", highlightParts)), inline = false });
                }

                if (data.Completed.HasAny)
                {
                    var completedLines = new List<string>();
                    if (data.Completed.FinishedBooks.Count > 0)
                    {
                        var shownBooks = data.Completed.FinishedBooks.Take(MaxCompletedBooksDisplayed).ToList();
                        var booksLine = $"Books: {string.Join(", ", shownBooks)}";
                        if (data.Completed.FinishedBooks.Count > MaxCompletedBooksDisplayed)
                        {
                            booksLine += string.Create(
                                CultureInfo.InvariantCulture,
                                $" (+{data.Completed.FinishedBooks.Count - MaxCompletedBooksDisplayed} more)");
                        }
                        completedLines.Add(booksLine);
                    }

                    var countParts = new List<string>();
                    if (data.Completed.FinishedChapters > 0)
                    {
                        countParts.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{data.Completed.FinishedChapters} {(data.Completed.FinishedChapters == 1 ? "chapter" : "chapters")}"));
                    }
                    if (data.Completed.FinishedLessons > 0)
                    {
                        countParts.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{data.Completed.FinishedLessons} {(data.Completed.FinishedLessons == 1 ? "lesson" : "lessons")}"));
                    }
                    if (data.Completed.FinishedTexts > 0)
                    {
                        countParts.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{data.Completed.FinishedTexts} {(data.Completed.FinishedTexts == 1 ? "text" : "texts")}"));
                    }
                    if (countParts.Count > 0)
                    {
                        completedLines.Add($"{string.Join(" \u00b7 ", countParts)} finished");
                    }

                    fields.Add(new { name = "Completed", value = TruncateEmbedField(string.Join("\n", completedLines)), inline = false });
                }

                if (data.Goals.Count > 0)
                {
                    var goalLines = new List<string>();
                    foreach (var goal in data.Goals.Take(MaxGoalsDisplayed))
                    {
                        var icon = goal.Progress >= goal.Target
                            ? "\u2705"
                            : goal.Recurrence != GoalRecurrence.None ? "\u23f3" : "\ud83c\udfaf";
                        var pct = goal.Target > 0
                            ? Math.Max(0L, (long)Math.Round(goal.Progress * 100.0 / goal.Target))
                            : 0L;
                        var progressStr = FormatGoalValue(goal.GoalType, goal.Progress);
                        var targetStr = FormatGoalValue(goal.GoalType, goal.Target);
                        goalLines.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{icon} {goal.Label}: {progressStr} / {targetStr} ({pct}%)"));
                    }
                    if (data.Goals.Count > MaxGoalsDisplayed)
                    {
                        goalLines.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"...and {data.Goals.Count - MaxGoalsDisplayed} more"));
                    }
                    fields.Add(new { name = "Goals", value = TruncateEmbedField(string.Join("\n", goalLines)), inline = false });
                }

                if (languageTotals.Count > 0)
                {
                    var orderedLanguages = languageTotals
                        .OrderByDescending(entry => entry.Value.Words)
                        .ThenByDescending(entry => entry.Value.Seconds)
                        .ThenByDescending(entry => entry.Value.SrsReviews)
                        .ThenByDescending(entry => entry.Value.NewlyKnown)
                        .ThenBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var languageLines = new List<string>();
                    foreach (var entry in orderedLanguages.Take(MaxLanguagesPerUser))
                    {
                        var line = string.Create(
                            CultureInfo.InvariantCulture,
                            $"**{entry.Key}** \u2014 {FormatLongNumber(entry.Value.Words)} words, {FormatDuration(entry.Value.Seconds)}, {entry.Value.TotalSessions} {(entry.Value.TotalSessions == 1 ? "session" : "sessions")}");
                        if (entry.Value.SrsReviews > 0)
                        {
                            line += $", {FormatNumber(entry.Value.SrsReviews)} {(entry.Value.SrsReviews == 1 ? "review" : "reviews")}";
                        }
                        if (entry.Value.NewlyKnown > 0)
                        {
                            line += $", +{FormatNumber(entry.Value.NewlyKnown)} known";
                        }
                        languageLines.Add(line);
                    }

                    if (orderedLanguages.Count > MaxLanguagesPerUser)
                    {
                        languageLines.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"...and {orderedLanguages.Count - MaxLanguagesPerUser} more"));
                    }

                    fields.Add(new { name = "Languages", value = TruncateEmbedField(string.Join("\n", languageLines)), inline = false });
                }
            }

            var embed = new Dictionary<string, object>
            {
                ["color"] = EmbedColor,
                ["title"] = "\ud83d\udcda Activity Report",
                ["description"] = description,
                ["fields"] = fields,
                ["footer"] = new { text = "LinguaRead" },
                ["timestamp"] = data.EndUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            };

            var payload = new Dictionary<string, object>
            {
                ["embeds"] = new[] { embed }
            };

            if (endpointKind == WebhookEndpointKind.ReportRelay)
            {
                var summaryParts = new List<string>
                {
                    $"{FormatLongNumber(totalWords)}{FormatDelta(totalWords, data.PrevWords, data.CanComputePrevious)} words",
                    $"{FormatDuration(totalListeningSeconds)} listening"
                };
                if (data.Srs.TotalReviews > 0)
                {
                    summaryParts.Add($"{FormatNumber(data.Srs.TotalReviews)} reviews");
                }
                if (newlyKnownTotal > 0)
                {
                    summaryParts.Add($"+{FormatNumber(newlyKnownTotal)} known");
                }
                summaryParts.Add(data.IsAllTime
                    ? string.Create(CultureInfo.InvariantCulture, $"{activeDays} active {(activeDays == 1 ? "day" : "days")}")
                    : string.Create(CultureInfo.InvariantCulture, $"{displayActiveDays}/{totalDays} active days"));

                payload["content"] = $"Activity report: {string.Join(", ", summaryParts)}";
            }

            return JsonSerializer.Serialize(payload);
        }

        private async Task<DiscordWebhookPostResult> PostWebhookAsync(
            string webhookUrl,
            string jsonPayload,
            CancellationToken cancellationToken)
        {
            // Backstop: the public send paths return before building a request when external
            // writes are disabled.
            if (_externalWritesDisabled)
            {
                return DiscordWebhookPostResult.Failed(ExternalWritesOptions.DisabledMessage);
            }

            try
            {
                using var client = _httpClientFactory.CreateClient("ReportWebhook");
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(webhookUrl, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    return DiscordWebhookPostResult.SuccessResult();
                }

                _logger.LogWarning(
                    "Discord webhook returned {StatusCode}.",
                    response.StatusCode);
                var statusMessage = string.IsNullOrWhiteSpace(response.ReasonPhrase)
                    ? string.Create(CultureInfo.InvariantCulture, $"Discord webhook returned {(int)response.StatusCode}.")
                    : string.Create(CultureInfo.InvariantCulture, $"Discord webhook returned {(int)response.StatusCode} {response.ReasonPhrase.Trim()}.");
                return DiscordWebhookPostResult.Failed(statusMessage);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException ex)
            {
                _logger.LogError(ex, "Discord webhook request timed out.");
                return DiscordWebhookPostResult.Failed("Discord webhook request timed out.");
            }
            catch (HttpRequestException ex) when (ex.GetBaseException() is NotPublicAddressException)
            {
                _logger.LogWarning(ex, "Discord webhook blocked by public address guard.");
                return DiscordWebhookPostResult.Failed("Discord webhook host is not a public internet address.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send Discord webhook message.");
                return DiscordWebhookPostResult.Failed("Failed to send Discord webhook.");
            }
        }

        private static string FormatDelta(long current, long previous, bool includeDelta)
        {
            if (!includeDelta || previous < 0 || (previous == 0 && current <= 0))
            {
                return string.Empty;
            }

            if (previous == 0)
            {
                return " (new)";
            }

            var pct = (long)Math.Round((current - previous) * 100.0 / previous);
            return pct >= 0
                ? string.Create(CultureInfo.InvariantCulture, $" (+{pct}%)")
                : string.Create(CultureInfo.InvariantCulture, $" ({pct}%)");
        }

        private static string FormatGoalValue(GoalType goalType, long value)
        {
            if (goalType == GoalType.ListeningSeconds)
            {
                return FormatDuration(Math.Max(0L, value));
            }
            return FormatLongNumber(value);
        }

        private static string TruncateEmbedField(string value)
        {
            if (value.Length <= MaxEmbedFieldLength)
            {
                return value;
            }

            var cut = MaxEmbedFieldLength - 3;
            if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
            {
                cut--;
            }

            return value[..cut] + "...";
        }

        private static string FormatDuration(long totalSeconds)
        {
            if (totalSeconds <= 0)
            {
                return "0m";
            }

            if (totalSeconds < 60)
            {
                return "<1m";
            }

            var hours = totalSeconds / 3600;
            var minutes = (totalSeconds % 3600) / 60;

            if (hours > 0)
            {
                return minutes > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{hours}h {minutes}m")
                    : string.Create(CultureInfo.InvariantCulture, $"{hours}h");
            }

            return string.Create(CultureInfo.InvariantCulture, $"{minutes}m");
        }

        private static string FormatNumber(int value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string FormatLongNumber(long value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static string FormatAverageDuration(long totalSeconds, int divisor)
        {
            if (divisor <= 0)
            {
                return "0m";
            }

            var averageSeconds = (long)Math.Round(totalSeconds / (double)divisor, MidpointRounding.AwayFromZero);
            return FormatDuration(averageSeconds);
        }

        private static TimeSpan GetTimezoneOffset(Models.UserSettings settings)
        {
            var offsetMinutes = Math.Clamp(settings.DiscordTimezoneOffsetMinutes, -840, 840);
            return TimeSpan.FromMinutes(offsetMinutes);
        }

        private bool TryNormalizeWebhookUrl(
            string? url,
            out string normalizedUrl,
            out WebhookEndpointKind endpointKind)
        {
            normalizedUrl = string.Empty;
            endpointKind = WebhookEndpointKind.Unknown;
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            var trimmedUrl = url.Trim();
            if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri))
            {
                return false;
            }

            if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            {
                return false;
            }

            if (IsDiscordWebhookUri(uri))
            {
                endpointKind = WebhookEndpointKind.Discord;
                normalizedUrl = uri.AbsoluteUri;
                return true;
            }

            if (_allowedRelayHosts.Contains(uri.IdnHost) && IsReportRelayWebhookUri(uri))
            {
                endpointKind = WebhookEndpointKind.ReportRelay;
                normalizedUrl = uri.AbsoluteUri;
                return true;
            }

            return false;
        }

        private static bool IsDiscordWebhookUri(Uri uri)
        {
            var host = uri.Host.ToLowerInvariant();
            if (host is not ("discord.com" or "www.discord.com" or "discordapp.com" or "www.discordapp.com"))
            {
                return false;
            }

            var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 4)
            {
                return false;
            }

            if (!segments[0].Equals("api", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var webhookIndex = Array.FindIndex(
                segments,
                segment => segment.Equals("webhooks", StringComparison.OrdinalIgnoreCase));
            if (webhookIndex < 1 || webhookIndex + 2 >= segments.Length)
            {
                return false;
            }

            return webhookIndex == 1 ||
                (webhookIndex == 2 && segments[1].StartsWith("v", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsReportRelayWebhookUri(Uri uri)
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length >= 3 &&
                segments[0].Equals("webhook", StringComparison.OrdinalIgnoreCase) &&
                segments[1].Equals("report", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(segments[2]);
        }

        private static List<DayTotals> BuildDayTotals(
            List<Models.UserActivity> activities,
            List<SrsReviewProjection> srsLogs,
            TimeSpan offset)
        {
            var byDate = new Dictionary<DateOnly, DayTotals>();

            DayTotals GetOrCreate(DateOnly date)
            {
                if (!byDate.TryGetValue(date, out var day))
                {
                    day = new DayTotals { Date = date };
                    byDate[date] = day;
                }
                return day;
            }

            foreach (var activity in activities)
            {
                bool isReading = ReadingActivityTypes.Contains(activity.ActivityType);
                bool isListening = ListeningActivityTypes.Contains(activity.ActivityType);
                if (!isReading && !isListening)
                {
                    continue;
                }

                var date = DateOnly.FromDateTime(SrsDay.AsUtc(activity.Timestamp).Add(offset));
                var day = GetOrCreate(date);
                if (isReading)
                {
                    day.Words += activity.WordCount;
                }
                if (isListening)
                {
                    day.Seconds += activity.ListeningDurationSeconds ?? 0;
                }
            }

            foreach (var log in srsLogs)
            {
                var date = DateOnly.FromDateTime(SrsDay.AsUtc(log.ReviewedAt).Add(offset));
                GetOrCreate(date).Reviews++;
            }

            return byDate.Values
                .Where(d => d.Words > 0 || d.Seconds > 0 || d.Reviews > 0)
                .OrderBy(d => d.Date)
                .ToList();
        }

        private static Dictionary<string, LanguageTotals> BuildLanguageTotals(
            List<Models.UserActivity> activities,
            Dictionary<int, int> srsReviewsByLanguage,
            Dictionary<int, int> newlyKnownByLanguage,
            Dictionary<int, string> languageNames)
        {
            var languageTotals = new Dictionary<string, LanguageTotals>(StringComparer.OrdinalIgnoreCase);

            LanguageTotals GetOrCreate(string name)
            {
                if (!languageTotals.TryGetValue(name, out var totals))
                {
                    totals = new LanguageTotals();
                    languageTotals[name] = totals;
                }
                return totals;
            }

            string ResolveLanguageName(int languageId) =>
                languageNames.TryGetValue(languageId, out var name) ? name : "Unknown";

            foreach (var activity in activities)
            {
                bool isReading = ReadingActivityTypes.Contains(activity.ActivityType);
                bool isListening = ListeningActivityTypes.Contains(activity.ActivityType);
                if (!isReading && !isListening)
                {
                    continue;
                }

                var languageName = ResolveLanguageName(activity.LanguageId);
                var totals = GetOrCreate(languageName);

                if (isReading)
                {
                    totals.Words += activity.WordCount;
                    if (activity.WordCount > 0)
                    {
                        totals.ReadingSessions += 1;
                    }
                }

                if (isListening)
                {
                    totals.Seconds += activity.ListeningDurationSeconds ?? 0;
                }
            }

            foreach (var languageGroup in activities
                .Where(activity => ListeningActivityTypes.Contains(activity.ActivityType)
                    && (activity.ListeningDurationSeconds ?? 0) > 0)
                .GroupBy(activity => ResolveLanguageName(activity.LanguageId), StringComparer.OrdinalIgnoreCase))
            {
                languageTotals[languageGroup.Key].ListeningSessions = CountListeningSessions(languageGroup);
            }

            foreach (var (languageId, reviewCount) in srsReviewsByLanguage)
            {
                if (reviewCount <= 0) continue;
                var languageName = ResolveLanguageName(languageId);
                GetOrCreate(languageName).SrsReviews += reviewCount;
            }

            foreach (var (languageId, knownCount) in newlyKnownByLanguage)
            {
                if (knownCount <= 0) continue;
                var languageName = ResolveLanguageName(languageId);
                GetOrCreate(languageName).NewlyKnown += knownCount;
            }

            return languageTotals
                .Where(kvp => kvp.Value.Words > 0
                    || kvp.Value.Seconds > 0
                    || kvp.Value.TotalSessions > 0
                    || kvp.Value.SrsReviews > 0
                    || kvp.Value.NewlyKnown > 0)
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
        }

        private static int CountListeningSessions(IEnumerable<Models.UserActivity> listeningActivities)
        {
            var orderedActivities = listeningActivities
                .OrderBy(activity => activity.Timestamp)
                .ToList();
            if (orderedActivities.Count == 0)
            {
                return 0;
            }

            var sessions = 0;
            DateTime? currentSessionEnd = null;
            foreach (var activity in orderedActivities)
            {
                var durationSeconds = Math.Max(activity.ListeningDurationSeconds ?? 0, 0);
                var activityEnd = activity.Timestamp.AddSeconds(durationSeconds);

                if (!currentSessionEnd.HasValue || activity.Timestamp > currentSessionEnd.Value.Add(ListeningSessionGraceGap))
                {
                    sessions++;
                    currentSessionEnd = activityEnd;
                    continue;
                }

                if (activityEnd > currentSessionEnd.Value)
                {
                    currentSessionEnd = activityEnd;
                }
            }

            return sessions;
        }

        private static DateTime GetScheduledUtcForWeek(DateTime nowUtc, Models.UserSettings settings)
        {
            var scheduledHour = settings.DiscordWeeklyReportHourLocal;
            if (scheduledHour < 0 || scheduledHour > 23)
            {
                scheduledHour = 8;
            }

            if (!Enum.TryParse(settings.DiscordWeeklyReportDayOfWeek, true, out DayOfWeek scheduledDay))
            {
                scheduledDay = DayOfWeek.Monday;
            }

            var offset = GetTimezoneOffset(settings);
            var localNow = nowUtc.Add(offset);
            var daysSinceScheduled = ((int)localNow.DayOfWeek - (int)scheduledDay + 7) % 7;
            var scheduledLocal = localNow.Date.AddDays(-daysSinceScheduled).AddHours(scheduledHour);
            if (scheduledLocal > localNow)
            {
                scheduledLocal = scheduledLocal.AddDays(-7);
            }

            return SrsDay.AsUtc(scheduledLocal.Subtract(offset));
        }

        private sealed record SrsReviewProjection(
            int SrsCardReviewId,
            int Grade,
            int Kind,
            int OldInterval,
            int? NewInterval,
            int? DurationMs,
            DateTime ReviewedAt,
            DateOnly? StudyDay,
            int LanguageId);

        private sealed class ReportData
        {
            public DateTime StartUtc { get; init; }
            public DateTime EndUtc { get; init; }
            public bool IsAllTime { get; init; }
            public bool CanComputePrevious { get; init; }
            public TimeSpan Offset { get; init; }
            public DateOnly EndLocalDate { get; init; }
            public DateTime? EarliestUtc { get; init; }
            public Dictionary<int, string> LanguageNames { get; init; } = new();
            public List<Models.UserActivity> Activities { get; init; } = [];
            public long PrevWords { get; init; }
            public long PrevListeningSeconds { get; init; }
            public List<SrsReviewProjection> SrsLogs { get; init; } = [];
            public SrsPeriodStats Srs { get; init; } = new();
            public int TotalKnownWords { get; init; }
            public Dictionary<int, int> NewlyKnownByLanguage { get; init; } = new();
            public int NewlySavedCount { get; init; }
            public CompletedItemsSummary Completed { get; init; } = new();
            public int StreakDays { get; init; }
            public List<GoalSummaryItem> Goals { get; init; } = [];
        }

        private sealed class SrsPeriodStats
        {
            public int TotalReviews { get; set; }
            public int PreviousTotalReviews { get; set; }
            public long ReviewDurationSeconds { get; set; }
            public int CardsMatured { get; set; }
            public double? TrueRetentionPercent { get; set; }
            public int TotalActiveCards { get; set; }
            public int DueReviewsCount { get; set; }
            public int NewCardsCount { get; set; }
            public Dictionary<int, int> ReviewsByLanguage { get; } = new();
        }

        private sealed class CompletedItemsSummary
        {
            public List<string> FinishedBooks { get; init; } = [];
            public int FinishedChapters { get; init; }
            public int FinishedLessons { get; init; }
            public int FinishedTexts { get; init; }
            public bool HasAny => FinishedBooks.Count > 0 || FinishedChapters > 0 || FinishedLessons > 0 || FinishedTexts > 0;
        }

        private sealed class GoalSummaryItem
        {
            public int GoalId { get; init; }
            public GoalRecurrence Recurrence { get; init; }
            public GoalType GoalType { get; init; }
            public string Label { get; init; } = string.Empty;
            public long Progress { get; init; }
            public long Target { get; init; }
        }

        private class LanguageTotals
        {
            public long Words { get; set; }
            public long Seconds { get; set; }
            public int ReadingSessions { get; set; }
            public int ListeningSessions { get; set; }
            public int SrsReviews { get; set; }
            public int NewlyKnown { get; set; }
            public int TotalSessions => ReadingSessions + ListeningSessions;
        }

        private class DayTotals
        {
            public DateOnly Date { get; set; }
            public long Words { get; set; }
            public long Seconds { get; set; }
            public int Reviews { get; set; }
        }
    }

    public class DiscordReportResult
    {
        public int TargetCount { get; set; }
        public int PreparedCount { get; set; }
        public int SentCount { get; set; }
        public int FailedCount { get; set; }
        public int SkippedCount { get; set; }
    }

    public class DiscordReportSendResult
    {
        private DiscordReportSendResult(bool sent, bool skipped, string? reason)
        {
            Sent = sent;
            Skipped = skipped;
            Reason = reason;
        }

        public bool Sent { get; }
        public bool Skipped { get; }
        public string? Reason { get; }

        public static DiscordReportSendResult Success() => new(true, false, null);
        public static DiscordReportSendResult SkippedResult(string reason) => new(false, true, reason);
        public static DiscordReportSendResult Failed(string reason) => new(false, false, reason);
    }

    internal readonly record struct DiscordWebhookPostResult(bool Success, string? ErrorMessage)
    {
        public static DiscordWebhookPostResult SuccessResult() => new(true, null);
        public static DiscordWebhookPostResult Failed(string errorMessage) => new(false, errorMessage);
    }

    internal enum WebhookEndpointKind
    {
        Unknown = 0,
        Discord = 1,
        ReportRelay = 2
    }
}
