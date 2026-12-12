using System.ComponentModel.DataAnnotations;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    [HttpPost("cards/{cardId}/schedule")]
    public async Task<ActionResult<SrsCardInfoDto>> RepairCardSchedule(int cardId,
        [FromBody] SrsScheduleRepairDto request, [FromQuery] int timezoneOffsetMinutes = 0,
        CancellationToken cancellationToken = default)
    {
        if (request.Action is not ("set_due_date" or "reset_to_new") ||
            (request.Action == "set_due_date") != request.DueDate.HasValue ||
            request.DueDate is { Year: < 1900 or > 9998 })
            return BadRequest(new { Message = "Choose a valid due date or reset the card to new." });

        var userId = GetUserId();
        try
        {
            return await RunWithPostgresUserLockAsync<ActionResult<SrsCardInfoDto>>(userId, async () =>
            {
                var card = await _context.SrsCardReviews.FirstOrDefaultAsync(scr =>
                    scr.SrsCardReviewId == cardId && scr.UserId == userId && scr.Word.UserId == userId,
                    cancellationToken);
                if (card == null) return NotFound();
                if (card.IsRemoved) return CardRemoved();

                var latestLogId = await _context.SrsReviewLogs.Where(log => log.UserId == userId && log.SrsCardReviewId == cardId)
                    .MaxAsync(log => (int?)log.SrsReviewLogId, cancellationToken);

                if (card.SchedulingRevision != request.ExpectedSchedulingRevision ||
                    latestLogId != request.ExpectedLatestReviewLogId ||
                    card.LastReviewedAt != (request.ExpectedLastReviewedAt is { } reviewedAt
                        ? SrsDay.AsUtc(reviewedAt) : null))
                    return ScheduleChanged();

                var now = UtcNow;
                var settings = await _context.UserSettings.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
                var day = DayContext(settings, timezoneOffsetMinutes, now);
                var expectedDue = SrsDay.AsUtc(request.ExpectedNextReviewAt);
                if (card.NextReviewAt != expectedDue &&
                    SrsLegacyDueDates.Resolve(day.Options, card.NextReviewAt, card.IsLearning, card.LastReviewedAt,
                        card.Interval, card.SchedulingRevision, card.PortableSourceId != null) != expectedDue)
                    return ScheduleChanged();

                if (request.DueDate is { } date)
                {
                    card.NextReviewAt = (day.Options with
                    {
                        TimezoneOffsetMinutes = request.DueTimezoneOffsetMinutes ?? day.Options.TimezoneOffsetMinutes,
                    }).StudyDayStartUtc(date);
                }
                else
                {
                    card.NextReviewAt = now;
                    card.LastReviewedAt = null;
                    card.Interval = 0;
                    card.Repetitions = 0;
                    card.Stability = null;
                    card.Difficulty = null;
                    card.Lapses = 0;
                    card.IsLearning = false;
                    card.CurrentLearningStepIndex = 0;
                    card.HasEverGraduated = false;
                }

                card.SchedulingRevision++;
                await _context.SaveChangesAsync(cancellationToken);
                var info = await _analytics.GetCardInfoAsync(userId, cardId, wordId: null,
                    timezoneOffsetMinutes, cancellationToken, RequestTimeZone());
                return Ok(info);
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return ScheduleChanged();
        }
    }

    private ConflictObjectResult ScheduleChanged() => Conflict(new
    {
        Message = "This card's schedule changed. Reload the card before trying again.",
        Code = "card_schedule_changed"
    });

    private ConflictObjectResult CardRemoved() => Conflict(new
    {
        Message = "This card was removed from flashcards. Restore it from the deck browser to study it again.",
        Code = "card_removed"
    });
}

public class SrsScheduleRepairDto
{
    [Required]
    public string Action { get; set; } = string.Empty;
    public DateOnly? DueDate { get; set; }
    public int? DueTimezoneOffsetMinutes { get; set; }
    [Range(0, int.MaxValue)]
    public int ExpectedSchedulingRevision { get; set; }
    [Range(1, int.MaxValue)]
    public int? ExpectedLatestReviewLogId { get; set; }
    public DateTime ExpectedNextReviewAt { get; set; }
    public DateTime? ExpectedLastReviewedAt { get; set; }
}
