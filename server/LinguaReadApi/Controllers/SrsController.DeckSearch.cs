using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Text.Json;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    private const int PracticeCardLimit = 50;
    private const int ClozeCheckBatchSize = 200;

    [HttpGet("decks/{languageId}/searches")]
    public async Task<ActionResult<List<SrsSavedSearchDto>>> GetSavedDeckSearches(int languageId,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var searches = await _context.SrsSavedSearches.AsNoTracking()
            .Where(search => search.UserId == userId && search.LanguageId == languageId)
            .OrderBy(search => search.Name).ThenBy(search => search.SrsSavedSearchId).ToListAsync(cancellationToken);
        return searches.Select(ToSavedSearchDto).ToList();
    }

    [HttpPost("decks/{languageId}/searches")]
    public Task<ActionResult<SrsSavedSearchDto>> SaveDeckSearch(int languageId, SrsSaveSearchDto request,
        CancellationToken cancellationToken = default) =>
        SaveDeckSearchAsync(languageId, null, request, cancellationToken);

    [HttpPut("decks/{languageId}/searches/{searchId}")]
    public Task<ActionResult<SrsSavedSearchDto>> UpdateDeckSearch(int languageId, int searchId,
        SrsSaveSearchDto request, CancellationToken cancellationToken = default) =>
        SaveDeckSearchAsync(languageId, searchId, request, cancellationToken);

    private async Task<ActionResult<SrsSavedSearchDto>> SaveDeckSearchAsync(int languageId, int? searchId,
        SrsSaveSearchDto request, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        if (name.Length is 0 or > 80 || !request.Filters.HasValidLengths())
            return BadRequest(new { Message = "Enter a name of 1–80 characters and shorten the search filters." });
        if (!await _context.Languages.AnyAsync(lang => lang.LanguageId == languageId, cancellationToken))
            return NotFound();
        var userId = GetUserId();
        return await RunWithPostgresUserLockAsync<ActionResult<SrsSavedSearchDto>>(userId, async () =>
        {
            if (!await IsValidNamedDeckScopeAsync(userId, languageId, request.DeckId, cancellationToken))
                return NotFound();
            var searches = _context.SrsSavedSearches.Where(row => row.UserId == userId && row.LanguageId == languageId);
            var nameKey = name.ToLowerInvariant();
            if (await searches.AnyAsync(row => row.SrsSavedSearchId != searchId && row.Name.ToLower() == nameKey, cancellationToken))
                return Conflict(new { Message = "A saved search with that name already exists." });

            SrsSavedSearch? search;
            if (searchId.HasValue)
            {
                search = await searches.FirstOrDefaultAsync(row => row.SrsSavedSearchId == searchId, cancellationToken);
                if (search == null) return NotFound();
            }
            else
            {
                search = new SrsSavedSearch { UserId = userId, LanguageId = languageId };
                _context.SrsSavedSearches.Add(search);
            }
            search.Name = name;
            search.DeckId = request.DeckId;
            search.FiltersJson = JsonSerializer.Serialize(request.Filters);
            await _context.SaveChangesAsync(cancellationToken);
            return Ok(ToSavedSearchDto(search));
        });
    }

    [HttpDelete("decks/{languageId}/searches/{searchId}")]
    public async Task<IActionResult> DeleteSavedDeckSearch(int languageId, int searchId,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        return await RunWithPostgresUserLockAsync<IActionResult>(userId, async () =>
        {
            var search = await _context.SrsSavedSearches.FirstOrDefaultAsync(row => row.UserId == userId &&
                row.LanguageId == languageId && row.SrsSavedSearchId == searchId, cancellationToken);
            if (search == null) return NotFound();
            _context.SrsSavedSearches.Remove(search);
            await _context.SaveChangesAsync(cancellationToken);
            return NoContent();
        });
    }

    [HttpPost("decks/{languageId}/practice")]
    public async Task<ActionResult<SrsDeckPracticeDto>> GetPracticeCards(int languageId, SrsDeckPracticeRequest request,
        [FromQuery] int timezoneOffsetMinutes = 0, CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        if (!request.Filters.HasValidLengths()) return BadRequest(new { Message = "Shorten the search filters." });
        if (!await _context.Languages.AnyAsync(lang => lang.LanguageId == languageId, cancellationToken) ||
            !await IsValidNamedDeckScopeAsync(userId, languageId, request.DeckId, cancellationToken)) return NotFound();

        var now = UtcNow;
        var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(row => row.UserId == userId,
            cancellationToken);
        var deckSettings = await _context.SrsDeckSettings.AsNoTracking().FirstOrDefaultAsync(row => row.UserId == userId &&
            row.LanguageId == languageId, cancellationToken);
        var day = DayContext(settings, timezoneOffsetMinutes, now);
        var cardType = NormalizeCardType(settings?.SrsCardType);
        if (IsRemovedAvailability(request.Filters.Availability)) return new SrsDeckPracticeDto(cardType, []);
        var query = ScopeToNamedDeck(AvailableCards(userId, now, languageId), request.DeckId)
            .Where(card => card.Word.UserId == userId);
        query = await ApplyDeckFiltersAsync(query, userId, request.Filters, day, cancellationToken);
        var cards = await ApplyDeckSort(query, request.Filters.SortBy)
            .Take(PracticeCardLimit).Include(card => card.Word).ThenInclude(word => word.Translation)
            .ToListAsync(cancellationToken);
        if (cards.Count == 0) return new SrsDeckPracticeDto(cardType, []);

        var metadata = await HydrateDueCardMetadataAsync(userId, cards, ClozeReviewEnabled && cardType is "cloze" or "mixed",
            cancellationToken, countUnknownWords: false);
        var scheduler = new SrsScheduler(day.Options);
        return new SrsDeckPracticeDto(cardType, cards.Select(card =>
            MapDueCard(card, metadata, scheduler, now, deckSettings?.ExampleSentenceDisplay)).ToList());
    }

    private static SrsSavedSearchDto ToSavedSearchDto(SrsSavedSearch search) => new(search.SrsSavedSearchId,
        search.Name, search.DeckId, JsonSerializer.Deserialize<SrsDeckSearchFilters>(search.FiltersJson)!);

    private static bool IsRemovedAvailability(string? availability) =>
        string.Equals(availability?.Trim(), "removed", StringComparison.OrdinalIgnoreCase);

    private async Task<IQueryable<SrsCardReview>> ApplyDeckFiltersAsync(IQueryable<SrsCardReview> query, Guid userId,
        SrsDeckSearchFilters filters, SrsDayContext day, CancellationToken cancellationToken,
        Expression<Func<SrsCardReview, bool>>? dueFilter = null)
    {
        if (!string.IsNullOrWhiteSpace(filters.Search)) query = ApplyDeckCardSearch(query, filters.Search);
        query = ApplyDeckStageFilter(query, filters.Stage);
        var now = day.NowUtc;
        query = filters.Availability?.Trim().ToLowerInvariant() switch
        {
            "due" => query.Where(card => !card.IsSuspended && (card.BuriedUntil == null || card.BuriedUntil <= now))
                .Where(dueFilter ?? await DueFilterAsync(userId, day, cancellationToken)),
            "buried" => query.Where(card => !card.IsSuspended && card.BuriedUntil > now),
            "suspended" => query.Where(card => card.IsSuspended),
            _ => query,
        };
        query = ApplyDeckTagFilter(query, filters.Tags);
        query = ApplyDeckFlagFilter(query, filters.Flag);

        if (filters.Leech)
        {
            const string token = "," + SrsLeeches.Tag + ",";
            query = query.Where(card => (card.IsSuspended && card.SuspendReason == SrsSuspendReasons.Leech) ||
                (card.Tags != null && SrsTagHelpers.NormalizeForMatch(card.Tags).Contains(token)));
        }
        if (filters.MissingTranslation)
            query = query.Where(card => card.Word.Translation == null || card.Word.Translation.Translation.Trim() == "");

        switch (filters.ExampleState?.Trim().ToLowerInvariant())
        {
            case "none":
                return query.Where(card => !card.ExampleSentenceDisabled &&
                    !_context.SrsPhrases.Any(phrase => phrase.UserId == userId && phrase.WordId == card.WordId));
            case "disabled":
                return query.Where(card => card.ExampleSentenceDisabled);
            case "has_saved":
                return query.Where(card => !card.ExampleSentenceDisabled &&
                    _context.SrsPhrases.Any(phrase => phrase.UserId == userId && phrase.WordId == card.WordId));
            case "no_usable_cloze":
                query = query.Where(card => !card.ExampleSentenceDisabled);
                var usable = await ResolveCardsWithClozeAsync(query, userId, cancellationToken);
                return query.Where(card => !usable.Contains(card.SrsCardReviewId));
            default:
                return query;
        }
    }

    private async Task<List<int>> ResolveCardsWithClozeAsync(IQueryable<SrsCardReview> candidates, Guid userId,
        CancellationToken cancellationToken)
    {
        var withExamples = candidates.Where(card => _context.SrsPhrases.Any(phrase =>
            phrase.UserId == userId && phrase.WordId == card.WordId)).Include(card => card.Word);
        var result = new List<int>();
        var afterId = 0;
        while (true)
        {
            var batch = await withExamples.Where(card => card.SrsCardReviewId > afterId)
                .OrderBy(card => card.SrsCardReviewId).Take(ClozeCheckBatchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0) return result;

            var metadata = await HydrateDueCardMetadataAsync(userId, batch, emitClozeSentence: true, cancellationToken,
                countUnknownWords: false);
            result.AddRange(metadata.Prompts.Where(prompt => prompt.Value.Cloze != null).Select(prompt => prompt.Key));
            afterId = batch[^1].SrsCardReviewId;
            if (batch.Count < ClozeCheckBatchSize) return result;
        }
    }
}

public record SrsDeckSearchFilters(string? Search = null, string? Stage = null, string? Availability = null,
    string? Tags = null, string? Flag = null, bool Leech = false, bool MissingTranslation = false,
    string? ExampleState = null, string? SortBy = null)
{
    internal bool HasValidLengths() => Search?.Length is null or <= 200 && Tags?.Length is null or <= 2048 &&
        Stage?.Length is null or <= 64 && Availability?.Length is null or <= 32 && Flag?.Length is null or <= 8 &&
        ExampleState?.Length is null or <= 32 && SortBy?.Length is null or <= 32;
}

public record SrsSavedSearchDto(int SearchId, string Name, int? DeckId, SrsDeckSearchFilters Filters);

public class SrsSaveSearchDto
{
    [Required, StringLength(80)]
    public string Name { get; set; } = string.Empty;
    public int? DeckId { get; set; }
    [Required]
    public SrsDeckSearchFilters Filters { get; set; } = new();
}

public class SrsDeckPracticeRequest
{
    public int? DeckId { get; set; }
    [Required]
    public SrsDeckSearchFilters Filters { get; set; } = new();
}

public record SrsDeckPracticeDto(string CardType, List<SrsDueCardDto> Cards);
