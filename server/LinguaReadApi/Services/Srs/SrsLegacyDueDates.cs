using System;
using System.Linq;
using System.Runtime.CompilerServices;
using LinguaReadApi.Utilities;

namespace LinguaReadApi.Services.Srs;

internal static class SrsLegacyDueDates
{
    private static readonly ConditionalWeakTable<TimeZoneInfo, int[]> ZoneOffsets = new();

    // Older reviews used one offset for both dates. Recover the intended study day only
    // if the stored instant and interval match that calculation in the requested zone.
    public static DateTime Resolve(SrsSchedulerOptions options, DateTime dueUtc, bool isLearning,
        DateTime? lastReviewedAt, int interval, int schedulingRevision, bool imported)
    {
        if (options.TimeZone is not { } zone || isLearning || lastReviewedAt is not { } reviewedAt ||
            interval <= 0 || schedulingRevision != 0 || imported)
            return dueUtc;

        reviewedAt = SrsDay.AsUtc(reviewedAt);
        dueUtc = SrsDay.AsUtc(dueUtc);
        if (options.StudyDayStartUtc(options.StudyDay(dueUtc)) == dueUtc) return dueUtc;

        DateOnly? Match(int offset)
        {
            var oldDueDay = SrsDay.UserDay(dueUtc, offset, options.DayStartHour);
            if (SrsDay.DayStartUtc(oldDueDay, offset, options.DayStartHour) != dueUtc) return null;
            var oldReviewDay = SrsDay.UserDay(reviewedAt, offset, options.DayStartHour);
            return oldDueDay.DayNumber - oldReviewDay.DayNumber == interval ? oldDueDay : null;
        }

        var reviewOffset = (int)zone.GetUtcOffset(reviewedAt).TotalMinutes;
        if (Match(reviewOffset) is { } reviewedDueDay) return options.StudyDayStartUtc(reviewedDueDay);

        // Settings changes also rescheduled cards with the offset at the time of the
        // change, which can differ from the offset when the card was last reviewed.
        foreach (var offset in GetOffsets(zone))
            if (offset != reviewOffset && Match(offset) is { } rescheduledDueDay)
                return options.StudyDayStartUtc(rescheduledDueDay);
        return dueUtc;
    }

    // Only earlier equivalents of tomorrow's boundary can leak into today's queue.
    // Probe these exact instants using the (UserId, NextReviewAt) index.
    public static DateTime[] EarlyCutoffs(SrsSchedulerOptions options, DateOnly tomorrow, DateTime tomorrowStartUtc)
    {
        if (options.TimeZone is not { } zone) return [];

        return GetOffsets(zone)
            .Select(offset => SrsDay.DayStartUtc(tomorrow, offset, options.DayStartHour))
            .Where(instant => instant < tomorrowStartUtc)
            .ToArray();
    }

    private static int[] GetOffsets(TimeZoneInfo zone) => ZoneOffsets.GetValue(zone, static zone =>
        zone.GetAdjustmentRules().SelectMany(rule =>
            {
                var standard = zone.BaseUtcOffset + rule.BaseUtcOffsetDelta;
                return new[] { standard, standard + rule.DaylightDelta };
            })
            .Append(zone.BaseUtcOffset)
            .Select(offset => TimezoneOffset.Clamp((int)offset.TotalMinutes))
            .Distinct()
            .ToArray());
}
