using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    private const int DefaultDeckPageSize = 50;
    private const int MaxDeckPageSize = 100;

    // GET: api/srs/decks?timezoneOffsetMinutes=120
    [HttpGet("decks")]
    public async Task<ActionResult<List<SrsDeckSummaryDto>>> GetDecks(
        [FromQuery] int timezoneOffsetMinutes = 0,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var now = UtcNow;
        var settings = await _context.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
        var day = DayContext(settings, timezoneOffsetMinutes, now);

        var cardTotals = await _context.SrsCardReviews
            .AsNoTracking()
            .Where(scr => scr.UserId == userId && scr.Word.UserId == userId)
            .GroupBy(scr => scr.Word.LanguageId)
            .Select(g => new { LanguageId = g.Key, TotalCards = g.Count() })
            .ToDictionaryAsync(g => g.LanguageId, g => g.TotalCards, cancellationToken);

        var deckSettings = await _context.SrsDeckSettings
            .AsNoTracking()
            .Where(ds => ds.UserId == userId)
            .ToDictionaryAsync(ds => ds.LanguageId, cancellationToken);

        var deckLanguageIds = cardTotals.Keys
            .Concat(deckSettings.Keys)
            .Distinct()
            .ToArray();

        if (deckLanguageIds.Length == 0)
            return new List<SrsDeckSummaryDto>();

        var dueCardsQuery = AvailableDeckCards(userId, now, languageId: null)
            .Where(IsDue(now, day.TomorrowStartUtc));
        var budgets = await LoadDeckBudgetsAsync(
            userId,
            languageId: null,
            settings,
            day,
            dueCardsQuery,
            otherDeckIds: deckLanguageIds,
            preloadedDeckSettings: deckSettings,
            cancellationToken: cancellationToken);

        var languages = await _context.Languages
            .AsNoTracking()
            .Where(l => deckLanguageIds.Contains(l.LanguageId))
            .OrderBy(l => l.Name)
            .ThenBy(l => l.LanguageId)
            .Select(l => new { l.LanguageId, l.Name, l.Code })
            .ToListAsync(cancellationToken);

        return languages.Select(lang =>
        {
            var budget = budgets.GetValueOrDefault(lang.LanguageId);
            int dueCount = budget == null
                ? 0
                : budget.Due.Learning + budget.Due.NewCards + budget.Due.Reviews;
            int availableToday = budget == null
                ? 0
                : budget.Due.Learning + budget.ReviewableReviews + budget.ReviewableNew;
            return new SrsDeckSummaryDto
            {
                LanguageId = lang.LanguageId,
                LanguageName = lang.Name,
                LanguageCode = lang.Code,
                TotalCards = cardTotals.GetValueOrDefault(lang.LanguageId),
                DueCount = dueCount,
                AvailableTodayCount = availableToday,
            };
        }).ToList();
    }

    // GET: api/srs/decks/{languageId}/cards
    [HttpGet("decks/{languageId}/cards")]
    public async Task<ActionResult<SrsDeckCardsPageDto>> GetDeckCards(
        int languageId,
        [FromQuery] string? search = null,
        [FromQuery] string? stage = null,
        [FromQuery] string? availability = null,
        [FromQuery] string? tags = null,
        [FromQuery] string? flag = null,
        [FromQuery] bool leech = false,
        [FromQuery] bool missingTranslation = false,
        [FromQuery] string? exampleState = null,
        [FromQuery] string sortBy = "next_review_asc",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultDeckPageSize,
        [FromQuery] int timezoneOffsetMinutes = 0,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var language = await _context.Languages
            .AsNoTracking()
            .Where(l => l.LanguageId == languageId)
            .Select(l => new { l.LanguageId, l.Name, l.Code })
            .FirstOrDefaultAsync(cancellationToken);
        if (language == null) return NotFound();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize <= 0 ? DefaultDeckPageSize : pageSize, 1, MaxDeckPageSize);

        var now = UtcNow;
        var settings = await _context.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
        var day = DayContext(settings, timezoneOffsetMinutes, now);
        var learnAheadUntil = now + SrsSchedulerSettings.LearnAhead;

        var baseQuery = _context.SrsCardReviews
            .AsNoTracking()
            .Where(scr => scr.UserId == userId
                && scr.Word.UserId == userId
                && scr.Word.LanguageId == languageId);

        var filteredQuery = baseQuery;

        if (!string.IsNullOrWhiteSpace(search))
            filteredQuery = ApplyDeckCardSearch(filteredQuery, search);

        filteredQuery = ApplyDeckStageFilter(filteredQuery, stage);
        filteredQuery = ApplyDeckAvailabilityFilter(filteredQuery, availability, now, learnAheadUntil, day.TomorrowStartUtc);
        filteredQuery = ApplyDeckTagFilter(filteredQuery, tags);
        filteredQuery = ApplyDeckFlagFilter(filteredQuery, flag);

        if (leech)
        {
            const string leechToken = "," + SrsLeeches.Tag + ",";
            filteredQuery = filteredQuery.Where(scr =>
                (scr.IsSuspended && scr.SuspendReason == SrsSuspendReasons.Leech) ||
                (scr.Tags != null &&
                 SrsTagHelpers.NormalizeForMatch(scr.Tags).Contains(leechToken)));
        }

        if (missingTranslation)
        {
            filteredQuery = filteredQuery.Where(scr =>
                scr.Word.Translation == null ||
                scr.Word.Translation.Translation.Trim() == "");
        }

        if (!string.IsNullOrWhiteSpace(exampleState))
        {
            switch (exampleState.Trim().ToLowerInvariant())
            {
                case "none":
                    filteredQuery = filteredQuery.Where(scr =>
                        !scr.ExampleSentenceDisabled &&
                        !_context.SrsPhrases.Any(sp => sp.UserId == userId && sp.WordId == scr.WordId));
                    break;
                case "disabled":
                    filteredQuery = filteredQuery.Where(scr => scr.ExampleSentenceDisabled);
                    break;
                case "has_saved":
                    filteredQuery = filteredQuery.Where(scr =>
                        !scr.ExampleSentenceDisabled &&
                        _context.SrsPhrases.Any(sp => sp.UserId == userId && sp.WordId == scr.WordId));
                    break;
            }
        }

        bool hasFilters = !ReferenceEquals(filteredQuery, baseQuery);
        var orderedQuery = ApplyDeckSort(filteredQuery, sortBy);

        int deckTotalCards = await baseQuery.CountAsync(cancellationToken);
        int totalCount = hasFilters ? await filteredQuery.CountAsync(cancellationToken) : deckTotalCards;
        int totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / pageSize);

        var dueQuery = AvailableDeckCards(userId, now, languageId)
            .Where(IsDue(now, day.TomorrowStartUtc));
        var budgets = await LoadDeckBudgetsAsync(
            userId,
            languageId,
            settings,
            day,
            dueQuery,
            otherDeckIds: [languageId],
            cancellationToken: cancellationToken);
        var budget = budgets.GetValueOrDefault(languageId);
        int dueCount = budget == null ? 0 : budget.Due.Learning + budget.Due.NewCards + budget.Due.Reviews;
        int availableToday = budget == null ? 0 : budget.Due.Learning + budget.ReviewableReviews + budget.ReviewableNew;

        var rawTags = await baseQuery
            .Where(scr => scr.Tags != null && scr.Tags != "")
            .Select(scr => scr.Tags!)
            .Distinct()
            .OrderBy(t => t)
            .ToListAsync(cancellationToken);
        var availableTags = rawTags
            .OrderBy(t => t, StringComparer.Ordinal)
            .SelectMany(SrsTagHelpers.Split)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long offset = (long)(page - 1) * pageSize;
        var projected = offset >= totalCount
            ? []
            : await orderedQuery
                .Skip((int)offset)
                .Take(pageSize)
                .Select(scr => new
                {
                    scr.SrsCardReviewId,
                    scr.WordId,
                    Term = scr.Word.Term,
                    Translation = scr.Word.Translation != null ? scr.Word.Translation.Translation : "",
                    WordStatus = scr.Word.Status,
                    scr.IsLearning,
                    scr.HasEverGraduated,
                    scr.LastReviewedAt,
                    scr.IsSuspended,
                    scr.SuspendReason,
                    scr.BuriedUntil,
                    scr.NextReviewAt,
                    scr.CreatedAt,
                    scr.Interval,
                    scr.Flag,
                    scr.Tags,
                    scr.ExampleSentenceDisabled,
                    SavedExampleCount = _context.SrsPhrases.Count(sp => sp.UserId == userId && sp.WordId == scr.WordId),
                })
                .ToListAsync(cancellationToken);

        var items = projected.Select(row => BuildDeckCardRowDto(
            row.SrsCardReviewId,
            row.WordId,
            row.Term,
            row.Translation,
            row.WordStatus,
            row.IsLearning,
            row.HasEverGraduated,
            row.LastReviewedAt,
            row.IsSuspended,
            row.SuspendReason,
            row.BuriedUntil,
            row.NextReviewAt,
            row.CreatedAt,
            row.Interval,
            row.Flag,
            row.Tags,
            row.ExampleSentenceDisabled,
            row.SavedExampleCount,
            now,
            learnAheadUntil,
            day.TomorrowStartUtc)).ToList();

        return new SrsDeckCardsPageDto
        {
            LanguageId = language.LanguageId,
            LanguageName = language.Name,
            LanguageCode = language.Code,
            DeckTotalCards = deckTotalCards,
            DueCount = dueCount,
            AvailableTodayCount = availableToday,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            AvailableTags = availableTags,
            Items = items,
        };
    }

    private static SrsDeckCardRowDto BuildDeckCardRowDto(
        int cardId,
        int wordId,
        string term,
        string translation,
        int wordStatus,
        bool isLearning,
        bool hasEverGraduated,
        DateTime? lastReviewedAt,
        bool isSuspended,
        string? suspendReason,
        DateTime? buriedUntil,
        DateTime nextReviewAt,
        DateTime createdAt,
        int interval,
        int flag,
        string? tags,
        bool exampleSentenceDisabled,
        int savedExampleCount,
        DateTime now,
        DateTime learnAheadUntil,
        DateTime tomorrowStartUtc)
    {
        var stageEnum = SrsCardStates.Derive(isLearning, hasEverGraduated, lastReviewedAt);
        string stageName = stageEnum switch
        {
            SrsCardState.New => "new",
            SrsCardState.Learning => "learning",
            SrsCardState.Relearning => "relearning",
            _ => "review",
        };
        DateTime? activeBuriedUntil = buriedUntil is { } b && SrsDay.AsUtc(b) > now ? SrsDay.AsUtc(b) : null;
        bool isBuried = !isSuspended && activeBuriedUntil != null;
        var nextReviewUtc = SrsDay.AsUtc(nextReviewAt);
        bool isDue = !isSuspended && !isBuried &&
            ((isLearning && nextReviewUtc <= learnAheadUntil) ||
             (!isLearning && nextReviewUtc < tomorrowStartUtc));
        bool isLeech = (isSuspended && suspendReason == SrsSuspendReasons.Leech)
            || SrsTagHelpers.ContainsTag(tags, SrsLeeches.Tag);

        return new SrsDeckCardRowDto
        {
            SrsCardReviewId = cardId,
            WordId = wordId,
            Term = term,
            Translation = translation,
            WordStatus = wordStatus,
            Stage = stageName,
            IsDue = isDue,
            IsBuried = isBuried,
            IsSuspended = isSuspended,
            SuspendReason = suspendReason,
            BuriedUntil = isBuried ? activeBuriedUntil : null,
            NextReviewAt = nextReviewUtc,
            CreatedAt = SrsDay.AsUtc(createdAt),
            Interval = interval,
            Flag = flag,
            Tags = tags,
            IsLeech = isLeech,
            ExampleSentenceDisabled = exampleSentenceDisabled,
            SavedExampleCount = savedExampleCount,
        };
    }

    private IQueryable<SrsCardReview> AvailableDeckCards(Guid userId, DateTime now, int? languageId)
    {
        var cards = _context.SrsCardReviews
            .AsNoTracking()
            .Where(card => card.UserId == userId && card.Word.UserId == userId && !card.IsSuspended)
            .Where(card => card.BuriedUntil == null || card.BuriedUntil <= now);
        return languageId is int id ? cards.Where(card => card.Word.LanguageId == id) : cards;
    }

    internal static IQueryable<SrsCardReview> ApplyDeckCardSearch(IQueryable<SrsCardReview> query, string search)
    {
        var trimmed = search.Trim();
        if (trimmed.Length == 0) return query;
        return query.Where(scr =>
            SearchText.Fold(scr.Word.Term).Contains(SearchText.Fold(trimmed)) ||
            (scr.Word.Translation != null &&
             SearchText.Fold(scr.Word.Translation.Translation).Contains(SearchText.Fold(trimmed))));
    }

    private static IQueryable<SrsCardReview> ApplyDeckStageFilter(IQueryable<SrsCardReview> query, string? stage)
    {
        if (string.IsNullOrWhiteSpace(stage)) return query;
        var stages = stage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .Where(s => s is "new" or "learning" or "relearning" or "review")
            .ToHashSet();
        if (stages.Count == 0 || stages.Count == 4) return query;

        bool includeNew = stages.Contains("new");
        bool includeLearning = stages.Contains("learning");
        bool includeRelearning = stages.Contains("relearning");
        bool includeReview = stages.Contains("review");

        return query.Where(scr =>
            (includeNew && !scr.IsLearning && scr.LastReviewedAt == null) ||
            (includeLearning && scr.IsLearning && !scr.HasEverGraduated) ||
            (includeRelearning && scr.IsLearning && scr.HasEverGraduated) ||
            (includeReview && !scr.IsLearning && scr.LastReviewedAt != null));
    }

    private static IQueryable<SrsCardReview> ApplyDeckAvailabilityFilter(
        IQueryable<SrsCardReview> query,
        string? availability,
        DateTime now,
        DateTime learnAheadUntil,
        DateTime tomorrowStartUtc)
    {
        if (string.IsNullOrWhiteSpace(availability)) return query;
        return availability.Trim().ToLowerInvariant() switch
        {
            "due" => query.Where(scr =>
                !scr.IsSuspended &&
                (scr.BuriedUntil == null || scr.BuriedUntil <= now) &&
                ((scr.IsLearning && scr.NextReviewAt <= learnAheadUntil) ||
                 (!scr.IsLearning && scr.NextReviewAt < tomorrowStartUtc))),
            "buried" => query.Where(scr =>
                !scr.IsSuspended && scr.BuriedUntil != null && scr.BuriedUntil > now),
            "suspended" => query.Where(scr => scr.IsSuspended),
            _ => query,
        };
    }

    internal static IQueryable<SrsCardReview> ApplyDeckTagFilter(IQueryable<SrsCardReview> query, string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags)) return query;
        var tagList = tags
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct()
            .Take(SrsTagHelpers.MaxTagEditsPerRequest)
            .ToList();
        foreach (var tag in tagList)
        {
            var token = "," + tag + ",";
            query = query.Where(scr =>
                scr.Tags != null &&
                SrsTagHelpers.NormalizeForMatch(scr.Tags).Contains(token));
        }
        return query;
    }

    private static IQueryable<SrsCardReview> ApplyDeckFlagFilter(IQueryable<SrsCardReview> query, string? flag)
    {
        if (string.IsNullOrWhiteSpace(flag)) return query;
        var normalized = flag.Trim().ToLowerInvariant();
        if (normalized == "any")
            return query.Where(scr => scr.Flag > 0);
        if (normalized == "none" || normalized == "0")
            return query.Where(scr => scr.Flag == 0);
        if (int.TryParse(normalized, out var flagValue) && flagValue is >= 1 and <= 4)
            return query.Where(scr => scr.Flag == flagValue);
        return query;
    }

    private static IOrderedQueryable<SrsCardReview> ApplyDeckSort(IQueryable<SrsCardReview> query, string? sortBy) =>
        (sortBy ?? "next_review_asc").Trim().ToLowerInvariant() switch
        {
            "term_asc" => query.OrderBy(scr => scr.Word.Term).ThenBy(scr => scr.SrsCardReviewId),
            "term_desc" => query.OrderByDescending(scr => scr.Word.Term).ThenBy(scr => scr.SrsCardReviewId),
            "created_desc" => query.OrderByDescending(scr => scr.CreatedAt).ThenBy(scr => scr.SrsCardReviewId),
            "created_asc" => query.OrderBy(scr => scr.CreatedAt).ThenBy(scr => scr.SrsCardReviewId),
            "next_review_desc" => query.OrderByDescending(scr => scr.NextReviewAt).ThenBy(scr => scr.SrsCardReviewId),
            _ => query.OrderBy(scr => scr.NextReviewAt).ThenBy(scr => scr.SrsCardReviewId),
        };
}

public class SrsDeckSummaryDto
{
    public int LanguageId { get; set; }
    public string LanguageName { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = string.Empty;
    public int TotalCards { get; set; }
    public int DueCount { get; set; }
    public int AvailableTodayCount { get; set; }
}

public class SrsDeckCardsPageDto
{
    public int LanguageId { get; set; }
    public string LanguageName { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = string.Empty;
    public int DeckTotalCards { get; set; }
    public int DueCount { get; set; }
    public int AvailableTodayCount { get; set; }
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
    public List<string> AvailableTags { get; set; } = new();
    public List<SrsDeckCardRowDto> Items { get; set; } = new();
}

public class SrsDeckCardRowDto
{
    public int SrsCardReviewId { get; set; }
    public int WordId { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Translation { get; set; } = string.Empty;
    public int WordStatus { get; set; }
    public string Stage { get; set; } = "new";
    public bool IsDue { get; set; }
    public bool IsBuried { get; set; }
    public bool IsSuspended { get; set; }
    public string? SuspendReason { get; set; }
    public DateTime? BuriedUntil { get; set; }
    public DateTime NextReviewAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public int Interval { get; set; }
    public int Flag { get; set; }
    public string? Tags { get; set; }
    public bool IsLeech { get; set; }
    public bool ExampleSentenceDisabled { get; set; }
    public int SavedExampleCount { get; set; }
}
