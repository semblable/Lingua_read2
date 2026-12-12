using System;
using System.Collections.Generic;
using LinguaReadApi.Controllers;

namespace LinguaReadApi.Models
{
    /// <summary>
    /// Full Anki-style + FSRS-6 SRS analytics payload for /statistics?tab=srs.
    /// Reuses <see cref="SrsForecastDto"/>, <see cref="RetentionByStatusDto"/>, and
    /// <see cref="LeechCardDto"/> from <see cref="LinguaReadApi.Controllers"/> so Swagger
    /// emits no duplicate schemas.
    /// </summary>
    public class SrsDetailedStatsDto
    {
        public string TodayDate { get; set; } = string.Empty;
        public string Range { get; set; } = "1m";
        public int DayStartHour { get; set; }
        public double DesiredRetention { get; set; }
        public SrsTodaySummaryDto Today { get; set; } = new();
        public SrsCardCountsDto CardCounts { get; set; } = new();
        public SrsFutureDueSectionDto FutureDue { get; set; } = new();
        public SrsReviewsHistorySectionDto ReviewsHistory { get; set; } = new();
        public SrsCalendarHeatmapDto CalendarHeatmap { get; set; } = new();
        public SrsAnswerButtonsDto AnswerButtons { get; set; } = new();
        public SrsTrueRetentionSectionDto TrueRetention { get; set; } = new();
        public SrsIntervalsSectionDto ReviewIntervals { get; set; } = new();
        public List<SrsHourlyBucketDto> HourlyBreakdown { get; set; } = new();
        public SrsAddedCardsSectionDto AddedCards { get; set; } = new();
        public SrsFsrsStatsDto Fsrs { get; set; } = new();
        public List<LeechCardDto> Leeches { get; set; } = new();
        public int LeechThreshold { get; set; }
        public int CardsMaturedThisWeek { get; set; }
    }

    public class SrsTodaySummaryDto
    {
        public int ReviewsCount { get; set; }
        public int UniqueCardsCount { get; set; }
        public int LearnReviews { get; set; }
        public int RelearnReviews { get; set; }
        public int YoungReviews { get; set; }
        public int MatureReviews { get; set; }
        public int PassedGraduated { get; set; }
        public int FailedGraduated { get; set; }
        public double? TrueRetentionPct { get; set; }
        public int CardsMaturedToday { get; set; }
        public long TotalDurationMs { get; set; }
        public int TimedReviewsCount { get; set; }
        public double? AvgDurationMs { get; set; }
    }

    public class SrsCardCountsDto
    {
        public int New { get; set; }
        public int Learning { get; set; }
        public int Relearning { get; set; }
        public int Young { get; set; }
        public int Mature { get; set; }
        public int Buried { get; set; }
        public int SuspendedManual { get; set; }
        public int SuspendedLeech { get; set; }
        public int SuspendedByStatus { get; set; }
        public int TotalActive { get; set; }
        public int TotalAll { get; set; }
    }

    public class SrsFutureDueSectionDto
    {
        public int HorizonDays { get; set; }
        public double AveragePerDay { get; set; }
        public int DueTomorrow { get; set; }
        public int OverdueTotal { get; set; }
        public int DueBeyondHorizonCount { get; set; }
        public List<SrsForecastDto> Days { get; set; } = new();
    }

    public class SrsReviewsHistorySectionDto
    {
        public string BucketType { get; set; } = "day";
        public int DaysStudied { get; set; }
        public int TotalDays { get; set; }
        public double PercentDaysStudied { get; set; }
        public int TotalReviews { get; set; }
        public double AvgPerCalendarDay { get; set; }
        public double AvgPerStudyDay { get; set; }
        public long TotalDurationMs { get; set; }
        public int TimedReviewsCount { get; set; }
        public double? AvgDurationPerStudyDayMs { get; set; }
        public double? AvgMsPerTimedReview { get; set; }
        public List<SrsReviewsHistoryBucketDto> Buckets { get; set; } = new();
    }

    public class SrsReviewsHistoryBucketDto
    {
        public string Date { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int Learning { get; set; }
        public int Relearning { get; set; }
        public int Young { get; set; }
        public int Mature { get; set; }
        public int ReadingCredit { get; set; }
        public int Total { get; set; }
        public int Cumulative { get; set; }
        public long DurationMs { get; set; }
        public int TimedCount { get; set; }
    }

    public class SrsCalendarHeatmapDto
    {
        public int? SelectedYear { get; set; }
        public List<int> AvailableYears { get; set; } = new();
        public int CurrentStreak { get; set; }
        public int LongestStreak { get; set; }
        public double DailyAverage { get; set; }
        public double PercentDaysLearned { get; set; }
        public List<SrsHeatmapDayDto> Days { get; set; } = new();
    }

    public class SrsHeatmapDayDto
    {
        public string Date { get; set; } = string.Empty;
        public int ReviewCount { get; set; }
        public long DurationMs { get; set; }
    }

    public class SrsAnswerButtonsDto
    {
        public SrsAnswerButtonGroupDto Learning { get; set; } = new();
        public SrsAnswerButtonGroupDto Relearning { get; set; } = new();
        public SrsAnswerButtonGroupDto Young { get; set; } = new();
        public SrsAnswerButtonGroupDto Mature { get; set; } = new();
    }

    public class SrsAnswerButtonGroupDto
    {
        public int Again { get; set; }
        public int Hard { get; set; }
        public int Good { get; set; }
        public int Easy { get; set; }
        public int Total { get; set; }
        public int Passed { get; set; }
        public double? PassRatePct { get; set; }
    }

    public class SrsTrueRetentionSectionDto
    {
        public double TargetRetentionPct { get; set; }
        public List<SrsTrueRetentionRowDto> Periods { get; set; } = new();
        public List<SrsRetentionTrendPointDto> Trend { get; set; } = new();
        public List<RetentionByStatusDto> ByWordStatus { get; set; } = new();
    }

    public class SrsTrueRetentionRowDto
    {
        public string PeriodKey { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int YoungPassed { get; set; }
        public int YoungTotal { get; set; }
        public double? YoungRatePct { get; set; }
        public int MaturePassed { get; set; }
        public int MatureTotal { get; set; }
        public double? MatureRatePct { get; set; }
        public int TotalPassed { get; set; }
        public int TotalTotal { get; set; }
        public double? TotalRatePct { get; set; }
    }

    public class SrsRetentionTrendPointDto
    {
        public string Date { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int TotalReviews { get; set; }
        public int PassedReviews { get; set; }
        public double? RetentionRatePct { get; set; }
        public double? YoungRatePct { get; set; }
        public double? MatureRatePct { get; set; }
        public double? Rolling7dRatePct { get; set; }
    }

    public class SrsIntervalsSectionDto
    {
        public int GraduatedCardCount { get; set; }
        public double AverageDays { get; set; }
        public double MedianDays { get; set; }
        public double P95Days { get; set; }
        public int MaxDays { get; set; }
        public List<SrsHistogramBucketDto> Buckets { get; set; } = new();
    }

    public class SrsHistogramBucketDto
    {
        public string Label { get; set; } = string.Empty;
        public int Count { get; set; }
        public bool IsMature { get; set; }
    }

    public class SrsHourlyBucketDto
    {
        public int Hour { get; set; }
        public int GraduatedReviews { get; set; }
        public int PassedReviews { get; set; }
        public double? PassRatePct { get; set; }
        public int AllReviews { get; set; }
    }

    public class SrsAddedCardsSectionDto
    {
        public int PriorCount { get; set; }
        public int TotalAdded { get; set; }
        public double AvgPerDay { get; set; }
        public List<SrsAddedCardsBucketDto> Buckets { get; set; } = new();
    }

    public class SrsAddedCardsBucketDto
    {
        public string Date { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int Count { get; set; }
        public int Cumulative { get; set; }
    }

    public class SrsFsrsStatsDto
    {
        public SrsEstimatedKnowledgeDto EstimatedKnowledge { get; set; } = new();
        public SrsDifficultyHistogramDto Difficulty { get; set; } = new();
        public SrsStabilityHistogramDto Stability { get; set; } = new();
        public SrsRetrievabilityHistogramDto Retrievability { get; set; } = new();
    }

    public class SrsEstimatedKnowledgeDto
    {
        public double TotalMemorizedCards { get; set; }
        public double LearningMemorizedCards { get; set; }
        public double YoungMemorizedCards { get; set; }
        public double MatureMemorizedCards { get; set; }
        public int ReviewedCardCount { get; set; }
        public int EstimatedCardCount { get; set; }
        public double? AverageRetrievabilityPct { get; set; }
        public double ReviewBurdenPerDay { get; set; }
        public double DesiredRetention { get; set; }
        public bool UsingCustomWeights { get; set; }
    }

    public class SrsDifficultyHistogramDto
    {
        public int MeasuredCardCount { get; set; }
        public int UnmeasuredCardCount { get; set; }
        public double? Average { get; set; }
        public double? Median { get; set; }
        public List<SrsHistogramBucketDto> Buckets { get; set; } = new();
    }

    public class SrsStabilityHistogramDto
    {
        public int MeasuredCardCount { get; set; }
        public int UnmeasuredCardCount { get; set; }
        public double? AverageDays { get; set; }
        public double? MedianDays { get; set; }
        public List<SrsHistogramBucketDto> Buckets { get; set; } = new();
    }

    public class SrsRetrievabilityHistogramDto
    {
        public int CardCount { get; set; }
        public int EstimatedCardCount { get; set; }
        public double? AveragePct { get; set; }
        public List<SrsHistogramBucketDto> Buckets { get; set; } = new();
    }

    public class SrsCardInfoDto
    {
        public int SrsCardReviewId { get; set; }
        public int SchedulingRevision { get; set; }
        public int? LatestReviewLogId { get; set; }
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public int LanguageId { get; set; }
        public string LanguageName { get; set; } = string.Empty;
        public int WordStatus { get; set; }
        public string State { get; set; } = "new";
        public DateTime CreatedAt { get; set; }
        public DateTime? FirstReviewedAt { get; set; }
        public DateTime? LastReviewedAt { get; set; }
        public DateTime NextReviewAt { get; set; }
        public int Interval { get; set; }
        public int Repetitions { get; set; }
        public int Lapses { get; set; }
        public double? Stability { get; set; }
        public double? Difficulty { get; set; }
        public double? Retrievability { get; set; }
        public bool IsRemoved { get; set; }
        public bool IsSuspended { get; set; }
        public string? SuspendReason { get; set; }
        public DateTime? BuriedUntil { get; set; }
        public int Flag { get; set; }
        public string? Tags { get; set; }
        public int PhraseCount { get; set; }
        public long TotalReviewDurationMs { get; set; }
        public int TimedReviewCount { get; set; }
        public double? AvgReviewDurationMs { get; set; }
        public int TotalLogCount { get; set; }
        public List<SrsCardReviewHistoryEntryDto> History { get; set; } = new();
    }

    public class SrsCardReviewHistoryEntryDto
    {
        public int SrsReviewLogId { get; set; }
        public DateTime ReviewedAt { get; set; }
        public DateOnly? StudyDay { get; set; }
        public int Grade { get; set; }
        public int Kind { get; set; }
        public int OldInterval { get; set; }
        public int? NewInterval { get; set; }
        public double? OldStability { get; set; }
        public double? OldDifficulty { get; set; }
        public int? DurationMs { get; set; }
        public int? WordStatusBefore { get; set; }
        public int? WordStatusAfter { get; set; }
    }

    /// <summary>
    /// Additive metrics appended to <c>GET /api/srs/stats</c> without altering existing fields.
    /// </summary>
    public sealed class SrsStatsSupplement
    {
        public int SuspendedCards { get; init; }
        public int StatusSuspendedCards { get; init; }
        public int BuriedCards { get; init; }
        public int ReviewsTodayCount { get; init; }
        public long TodayDurationMs { get; init; }
        public int TodayTimedReviewsCount { get; init; }
        public double? AvgReviewDurationMs30d { get; init; }
        public int TimedReviewsCount30d { get; init; }
    }
}
