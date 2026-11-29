using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace LinguaReadApi.Models
{
    /// <summary>Request payload for forward FSRS workload and retention simulation.</summary>
    public class SrsSimulationRequestDto
    {
        public int? LanguageId { get; set; }

        [Range(1, 365)]
        public int Days { get; set; } = 90;

        [Range(0.70, 0.97)]
        public double DesiredRetention { get; set; } = 0.90;

        [Range(0, 500)]
        public int NewCardsPerDay { get; set; } = 20;

        [Range(1, 2000)]
        public int MaxReviewsPerDay { get; set; } = 200;

        /// <summary>When true, assumes unlimited new-card supply up to NewCardsPerDay; when false, stops once untouched New backlog runs out.</summary>
        public bool UnlimitedNewCards { get; set; } = true;

        public bool IncludeTradeoffCurve { get; set; } = false;

        public int TimezoneOffsetMinutes { get; set; } = 0;
    }

    /// <summary>Single projected day from <see cref="SrsSimulationResultDto"/>.</summary>
    public class SrsSimulationDayDto
    {
        public int DayIndex { get; set; }
        public string Date { get; set; } = string.Empty;
        public int Reviews { get; set; }
        public int NewCards { get; set; }
        public double MemorizedCards { get; set; }
    }

    /// <summary>Retention-target vs workload tradeoff summary point.</summary>
    public class SrsRetentionTradeoffPointDto
    {
        public double DesiredRetention { get; set; }
        public double AvgDailyReviews { get; set; }
        public double EndMemorizedCards { get; set; }
        public double? MinutesPerDayEstimate { get; set; }
    }

    /// <summary>Result payload for forward FSRS workload and retention simulation.</summary>
    public class SrsSimulationResultDto
    {
        public List<SrsSimulationDayDto> DailyProjection { get; set; } = new();
        public double AverageDailyReviews { get; set; }
        public int PeakDailyReviews { get; set; }
        public double EndMemorizedCards { get; set; }
        public double? MinutesPerDayEstimate { get; set; }
        public bool WasSampled { get; set; }
        public bool UsedEmpiricalGrades { get; set; }
        public List<SrsRetentionTradeoffPointDto>? TradeoffCurve { get; set; }
    }
}
