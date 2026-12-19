using System.Threading;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Ai;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using LinguaReadApi.Utilities;
using Npgsql;

namespace LinguaReadApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public partial class SrsController : ControllerBase
    {
        // Controls whether cloze and mixed review modes populate ClozeSentence on due cards.
        private static readonly bool ClozeReviewEnabled = true;
        private const int ReviewSaveAttempts = 3;
        private static readonly SemaphoreSlim SimulationGate = new(2, 2);
        private static readonly MethodInfo NormalizeTagsForMatchMethod =
            typeof(SrsTagHelpers).GetMethod(nameof(SrsTagHelpers.NormalizeForMatch), [typeof(string)])!;
        private static readonly MethodInfo StringContainsMethod =
            typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        private readonly AppDbContext _context;
        private readonly IStoryGenerationServiceFactory _storyGenerationServiceFactory;
        private readonly TimeProvider _clock;
        private readonly SrsAnalyticsService _analytics;
        private readonly ILogger<SrsController>? _logger;

        public SrsController(AppDbContext context, IStoryGenerationServiceFactory storyGenerationServiceFactory,
            TimeProvider? clock = null, SrsAnalyticsService? analyticsService = null,
            ILogger<SrsController>? logger = null)
        {
            _context = context;
            _storyGenerationServiceFactory = storyGenerationServiceFactory;
            _clock = clock ?? TimeProvider.System;
            _analytics = analyticsService ?? new SrsAnalyticsService(context, _clock);
            _logger = logger;
        }

        private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;

        internal static IQueryable<SrsCardReview> ApplyAnyTagFilter(IQueryable<SrsCardReview> query, string? tags)
        {
            if (string.IsNullOrWhiteSpace(tags)) return query;
            var tagList = tags
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(t => t.ToLowerInvariant())
                .Where(t => t.Length > 0)
                .Distinct()
                .Take(SrsTagHelpers.MaxTagEditsPerRequest)
                .ToList();
            if (tagList.Count == 0) return query;

            var param = Expression.Parameter(typeof(SrsCardReview), "scr");
            var tagsProp = Expression.Property(param, nameof(SrsCardReview.Tags));
            var notNull = Expression.NotEqual(tagsProp, Expression.Constant(null, typeof(string)));
            var normalized = Expression.Call(NormalizeTagsForMatchMethod, tagsProp);

            Expression? orChain = null;
            foreach (var tag in tagList)
            {
                var token = "," + tag + ",";
                Expression<Func<string>> tokenExpr = () => token;
                var match = Expression.Call(normalized, StringContainsMethod, tokenExpr.Body);
                orChain = orChain == null ? match : Expression.OrElse(orChain, match);
            }

            var predicate = Expression.Lambda<Func<SrsCardReview, bool>>(
                Expression.AndAlso(notNull, orChain!),
                param);
            return query.Where(predicate);
        }

        [HttpGet("decks/{languageId}/settings")]
        public async Task<ActionResult<SrsDeckSettingsDto>> GetDeckSettings(int languageId,
            [FromQuery] int timezoneOffsetMinutes = 0)
        {
            var userId = GetUserId();
            if (!await _context.Languages.AnyAsync(language => language.LanguageId == languageId)) return NotFound();

            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId);
            var deck = await _context.SrsDeckSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.UserId == userId && s.LanguageId == languageId);
            var day = DayContext(settings, timezoneOffsetMinutes, UtcNow);
            return DeckSettingsDto(settings, deck, day);
        }

        [HttpPut("decks/{languageId}/settings")]
        public async Task<ActionResult<SrsDeckSettingsDto>> UpdateDeckSettings(int languageId,
            [FromBody] SrsDeckSettingsUpdateDto dto, [FromQuery] int timezoneOffsetMinutes = 0)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            var userId = GetUserId();
            if (!await _context.Languages.AnyAsync(language => language.LanguageId == languageId)) return NotFound();

            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId);
            var day = DayContext(settings, timezoneOffsetMinutes, UtcNow);
            bool hasTodayLimit = dto.TodayMaxNewCards.HasValue || dto.TodayMaxReviews.HasValue;
            if (hasTodayLimit && dto.StudyDay != day.Today)
                return Conflict(new { message = "A new SRS day has started. Reopen deck options to set today's limits." });

            var deck = await _context.SrsDeckSettings.FindAsync(userId, languageId);
            if (deck == null)
            {
                deck = new SrsDeckSettings { UserId = userId, LanguageId = languageId };
                _context.SrsDeckSettings.Add(deck);
            }
            else
            {
                _context.Entry(deck).State = EntityState.Modified;
            }

            deck.MaxNewCards = dto.MaxNewCards;
            deck.MaxReviews = dto.MaxReviews;
            deck.NewCardsIgnoreReviewLimit = dto.NewCardsIgnoreReviewLimit;
            deck.ExampleSentenceDisplay = dto.ExampleSentenceDisplay;
            deck.TodayStudyDay = hasTodayLimit ? day.Today : null;
            deck.TodayExpiresAt = hasTodayLimit ? day.TomorrowStartUtc : null;
            deck.TodayMaxNewCards = dto.TodayMaxNewCards;
            deck.TodayMaxReviews = dto.TodayMaxReviews;

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Conflict(new { message = "Deck options were saved in another session. Reopen them to make changes." });
            }

            return DeckSettingsDto(settings, deck, day);
        }

        private static SrsDeckSettingsDto DeckSettingsDto(UserSettings? settings, SrsDeckSettings? deck, SrsDayContext day)
        {
            var defaults = SrsDeckLimits.FromDefaults(settings);
            bool today = deck?.HasTodayLimits(day.Today, day.NowUtc) == true;
            return new SrsDeckSettingsDto
            {
                StudyDay = day.Today,
                DefaultMaxNewCards = defaults.MaxNewCards,
                DefaultMaxReviews = defaults.MaxReviews,
                DefaultNewCardsIgnoreReviewLimit = defaults.NewCardsIgnoreReviewLimit,
                DefaultExampleSentenceDisplay = settings?.SrsExampleSentenceDisplay ?? SrsExampleSentenceDisplay.Front,
                MaxNewCards = deck?.MaxNewCards,
                MaxReviews = deck?.MaxReviews,
                NewCardsIgnoreReviewLimit = deck?.NewCardsIgnoreReviewLimit,
                ExampleSentenceDisplay = deck?.ExampleSentenceDisplay,
                TodayMaxNewCards = today ? deck?.TodayMaxNewCards : null,
                TodayMaxReviews = today ? deck?.TodayMaxReviews : null,
            };
        }

        // GET: api/srs/due?languageId=1&status=1,2&onlyOneTarget=false&limit=20&timezoneOffsetMinutes=120
        [HttpGet("due")]
        public async Task<ActionResult<List<SrsDueCardDto>>> GetDueCards(
            [FromQuery] int? languageId = null,
            [FromQuery] string? status = null,
            [FromQuery] bool onlyOneTarget = false,
            [FromQuery] int? flag = null,
            [FromQuery] string? tags = null,
            [FromQuery] int limit = 50,
            [FromQuery] int timezoneOffsetMinutes = 0,
            [FromQuery] int? deckId = null)
        {
            var userId = GetUserId();
            if (deckId.HasValue && (languageId is not int scopeLanguageId ||
                !await IsValidNamedDeckScopeAsync(userId, scopeLanguageId, deckId, HttpContext.RequestAborted)))
                return NotFound();
            var now = UtcNow;
            limit = Math.Clamp(limit, 1, 200);

            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            var day = DayContext(settings, timezoneOffsetMinutes, now);
            string reviewOrder = string.IsNullOrWhiteSpace(settings?.SrsReviewOrder)
                ? "mix"
                : settings!.SrsReviewOrder;
            string newCardOrder = SrsQueuePolicy.NormalizeNewCardOrder(settings?.SrsNewCardOrder);

            // Card style: translation (default), cloze (mask term in mined sentence), or mixed.
            // Cloze/mixed populate ClozeSentence; translation leaves it null.
            string cardType = NormalizeCardType(settings?.SrsCardType);
            bool emitClozeSentence = ClozeReviewEnabled && (cardType is "cloze" or "mixed");

            // Reserve review slots in each deck before applying session filters.
            var query = AvailableCards(userId, now, languageId).Where(await DueFilterAsync(userId, day));
            var budgets = await LoadDeckBudgetsAsync(userId, languageId, settings, day, query);
            var newLimits = budgets.Where(b => b.Value.ReviewableNew > 0)
                .ToDictionary(b => b.Key, b => b.Value.RemainingNew);
            var reviewLimits = budgets.Where(b => b.Value.ReviewableReviews > 0)
                .ToDictionary(b => b.Key, b => b.Value.RemainingReviews);

            query = ApplyStatusFilter(ScopeToNamedDeck(query, deckId), status);

            if (flag.HasValue && flag.Value > 0)
                query = query.Where(scr => scr.Flag == flag.Value);

            query = ApplyAnyTagFilter(query, tags);

            // 1T requires a saved sentence containing the card's word; pre-filter phraseless cards in SQL
            // so high-frequency words without examples don't exhaust the over-fetch window.
            if (onlyOneTarget)
                query = query.Where(scr => !scr.ExampleSentenceDisabled &&
                    _context.SrsPhrases.Any(sp => sp.UserId == userId && sp.WordId == scr.WordId));

            // The 1T filter drops multi-unknown sentences after fetching, so over-fetch when it's on.
            int overFetch = onlyOneTarget ? 4 : 1;
            int PoolSize(int remaining) => onlyOneTarget
                ? Math.Max(Math.Min(remaining, limit) * overFetch, Math.Min(limit * overFetch, 200))
                : Math.Min(remaining, limit);

            var learningCardsPool = await SelectLearningCardsAsync(query, limit * overFetch);
            var newPoolLimits = newLimits.ToDictionary(entry => entry.Key, entry => PoolSize(entry.Value));
            var newCardsPool = await SelectNewCardsAsync(query, userId, newCardOrder, now, limit * overFetch, newPoolLimits);
            var reviewCardsPool = new List<SrsCardReview>();
            foreach (var (budgetLanguageId, remaining) in reviewLimits)
                reviewCardsPool.AddRange(await SelectReviewCardsAsync(
                    query.Where(card => card.Word.LanguageId == budgetLanguageId), PoolSize(remaining)));

            var allFetchedCards = learningCardsPool.Concat(newCardsPool).Concat(reviewCardsPool).ToList();
            if (!allFetchedCards.Any()) return new List<SrsDueCardDto>();

            var metadata = await HydrateDueCardMetadataAsync(userId, allFetchedCards, emitClozeSentence);
            var scheduler = new SrsScheduler(day.Options);
            bool IsEligible(SrsCardReview card) => !onlyOneTarget || metadata.UnknownCounts.GetValueOrDefault(card.SrsCardReviewId) == 1;
            SrsDueCardDto MapCard(SrsCardReview card) => MapDueCard(
                card,
                metadata,
                scheduler,
                now,
                budgets.GetValueOrDefault(card.Word.LanguageId)?.ExampleSentenceDisplay);

            var validLearningCards = learningCardsPool.Where(IsEligible).ToList();
            var validNewCards = TakeWithinDeckLimits(newCardsPool.Where(IsEligible), card => card.Word.LanguageId, newLimits)
                .Take(limit).ToList();
            var reviewCandidates = reviewCardsPool.Where(IsEligible).OrderBy(card => card.NextReviewAt)
                .ThenBy(card => card.SrsCardReviewId);
            var validReviewCards = TakeWithinDeckLimits(reviewCandidates, card => card.Word.LanguageId, reviewLimits)
                .Take(limit).ToList();

            // Learning cards ignore daily limits and sort first.
            return MergeByReviewOrder(reviewOrder, validLearningCards, validNewCards, validReviewCards)
                .Take(limit)
                .Select(MapCard)
                .ToList();
        }

        // POST: api/srs/review?timezoneOffsetMinutes=120
        [HttpPost("review")]
        public async Task<ActionResult<SrsReviewResultDto>> SubmitReview(
            [FromBody] SrsReviewSubmitDto dto,
            [FromQuery] int timezoneOffsetMinutes = 0)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            return await SubmitReviewAsync(dto, timezoneOffsetMinutes, UtcNow, attempt: 1);
        }

        private Task<T> RunWithPostgresUserLockAsync<T>(Guid userId, Func<Task<T>> action) =>
            _context.Database.IsNpgsql() && _context.Database.CurrentTransaction == null
                ? LessonStudyActivity.AtomicAsync(_context, userId, action)
                : action();

        private async Task<ActionResult<SrsReviewResultDto>> SubmitReviewAsync(
            SrsReviewSubmitDto dto, int timezoneOffsetMinutes, DateTime now, int attempt)
        {
            var userId = GetUserId();

            for (var currentAttempt = attempt; ; currentAttempt++)
            {
                try
                {
                    return await RunWithPostgresUserLockAsync(
                        userId,
                        () => SubmitReviewCoreAsync(userId, dto, timezoneOffsetMinutes, now));
                }
                catch (DbUpdateConcurrencyException) when (currentAttempt < ReviewSaveAttempts)
                {
                    // The whole transaction rolled back. Recompute the grade from
                    // committed state, including its log and daily limits.
                    _context.ChangeTracker.Clear();
                }
                catch (DbUpdateConcurrencyException)
                {
                    return StatusCode(StatusCodes.Status503ServiceUnavailable,
                        new { Message = "Vocabulary changed while saving this review. Try again." });
                }
                catch (DbUpdateException) when (!string.IsNullOrEmpty(dto.ClientEventId))
                {
                    // A concurrent replay of the same event won the unique index; query after rollback.
                    _context.ChangeTracker.Clear();
                    var settings = await _context.UserSettings.FirstOrDefaultAsync(u => u.UserId == userId);
                    var day = DayContext(settings, timezoneOffsetMinutes, now);
                    var scheduler = new SrsScheduler(day.Options);
                    var replay = await FindReplayedReviewAsync(userId, dto, scheduler, now);
                    if (replay.Conflict) return Conflict(new { Message = "Event ID was already used for a different review." });
                    if (replay.Result != null) return Ok(replay.Result);
                    throw;
                }
            }
        }

        private async Task<ActionResult<SrsReviewResultDto>> SubmitReviewCoreAsync(
            Guid userId, SrsReviewSubmitDto dto, int timezoneOffsetMinutes, DateTime now)
        {
            var settings = await _context.UserSettings.FirstOrDefaultAsync(u => u.UserId == userId);
            var day = DayContext(settings, timezoneOffsetMinutes, now);
            var scheduler = new SrsScheduler(day.Options);

            // An offline replay (or a retry whose response was lost) of a review that was
            // already applied: report the stored result instead of grading the card twice.
            if (!string.IsNullOrEmpty(dto.ClientEventId))
            {
                var replay = await FindReplayedReviewAsync(userId, dto, scheduler, now);
                if (replay.Conflict) return Conflict(new { Message = "Event ID was already used for a different review." });
                if (replay.Result != null) return Ok(replay.Result);
            }

            var reviewCard = await _context.SrsCardReviews
                .Where(scr => scr.SrsCardReviewId == dto.SrsCardReviewId && scr.UserId == userId)
                .Select(scr => new { Card = scr, scr.Word.LanguageId })
                .FirstOrDefaultAsync();

            if (reviewCard == null)
                return NotFound("Card not found.");

            var card = reviewCard.Card;
            if (card.IsRemoved) return CardRemoved();
            if ((dto.SchedulingRevision ?? 0) != card.SchedulingRevision)
                return ScheduleChanged();
            if (card.IsSuspended)
                return Conflict(new { Message = "Card is suspended.", Code = "card_suspended" });

            if (card.BuriedUntil.HasValue && card.BuriedUntil.Value > now)
                return Conflict(new { Message = "Card is buried.", Code = "card_buried" });

            // The input time orders the review against explicit word edits. FSRS
            // also needs to keep the card's existing review history in order.
            var requestedReviewAt = dto.ReviewedAt is { } at ? SrsDay.AsUtc(at) : now;
            if (requestedReviewAt > now) requestedReviewAt = now;
            var reviewedAt = requestedReviewAt;
            var lastReviewedAt = card.LastReviewedAt;
            if (lastReviewedAt == null && card.SchedulingRevision != 0)
                lastReviewedAt = await _context.SrsReviewLogs.Where(log => log.SrsCardReviewId == card.SrsCardReviewId)
                    .MaxAsync(log => (DateTime?)log.ReviewedAt);
            if (lastReviewedAt is { } lastReviewed && reviewedAt < lastReviewed) reviewedAt = lastReviewed;

            // SM-2-era cards the backfill hasn't reached yet get their FSRS state from history first.
            await SrsMemoryStateInitializer.EnsureAsync(_context, card, scheduler.Algorithm);
            var before = card.ToSnapshot();
            var outcome = scheduler.Review(before, dto.Grade, reviewedAt);

            var studyDay = day.Options.StudyDay(reviewedAt);
            if (settings != null)
                AdvanceStreak(settings, studyDay);

            var reviewLog = NewReviewLog(userId, card, dto.Grade, reviewedAt, outcome);
            reviewLog.ClientEventId = string.IsNullOrEmpty(dto.ClientEventId) ? null : dto.ClientEventId;
            reviewLog.StudyDay = studyDay;
            reviewLog.DurationMs = dto.DurationMs is >= 0 ? Math.Clamp(dto.DurationMs.Value, 0, 60_000) : null;
            if (before.State is SrsCardState.New or SrsCardState.Review &&
                !await ReviewedOnStudyDayAsync(card, studyDay, day.Options))
            {
                reviewLog.DeckStudyEntry = new SrsDeckStudyEntry
                {
                    UserId = userId,
                    LanguageId = reviewCard.LanguageId,
                    StudyDay = studyDay,
                    IsNewCard = before.State == SrsCardState.New
                };
            }
            _context.SrsReviewLogs.Add(reviewLog);

            card.Apply(outcome.Card);
            bool becameLeech = outcome.IsLapse && SrsLeeches.OnLapse(card, settings);

            // The word's reader status follows the card (word-status sync settings).
            var statusChange = await SyncWordStatusAsync(userId, card, outcome, settings, reviewLog, requestedReviewAt);

            await _context.SaveChangesAsync();

            var result = ToReviewResult(card, reviewLog, scheduler, now);
            result.WordStatusChange = statusChange;
            result.BecameLeech = becameLeech;
            return Ok(result);
        }

        // POST: api/srs/mine
        [HttpPost("mine")]
        public async Task<IActionResult> MineSentence([FromBody] SrsMineDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            var userId = GetUserId();

            // Verify word belongs to this user
            var word = await _context.Words
                .FirstOrDefaultAsync(w => w.WordId == dto.WordId && w.UserId == userId);

            if (word == null)
                return NotFound("Word not found.");

            // Check for duplicate phrase
            var language = await _context.Languages.AsNoTracking()
                .FirstOrDefaultAsync(l => l.LanguageId == word.LanguageId);
            if (await SrsMinedSentences.ExistsAsync(_context, dto.WordId, userId, dto.Sentence, language))
                return Conflict(new { Message = "This sentence has already been mined for this word." });

            // TextId comes from the client and is persisted on the phrase, so it has to be one of
            // the caller's texts in the same language — the word ownership check above says nothing about it.
            string? resolvedTextTitle = dto.TextTitle;
            if (dto.TextId.HasValue)
            {
                var sourceText = await _context.Texts
                    .AsNoTracking()
                    .Where(t => t.TextId == dto.TextId.Value && t.UserId == userId)
                    .Select(t => new { t.LanguageId, t.Title })
                    .FirstOrDefaultAsync();
                if (sourceText == null)
                    return NotFound("Text not found.");
                if (sourceText.LanguageId != word.LanguageId)
                    return BadRequest("Source text must match the word's language.");
                resolvedTextTitle = sourceText.Title;
            }

            // Create the phrase
            var phrase = new SrsPhrase
            {
                WordId = dto.WordId,
                UserId = userId,
                Sentence = dto.Sentence,
                TextId = dto.TextId,
                TextTitle = resolvedTextTitle,
                CreatedAt = UtcNow
            };
            _context.SrsPhrases.Add(phrase);

            // Mining asks for a card, so create one if needed (never for an Ignored word), then
            // apply the status rules to it: a Known word's card is suspended if Known cards are retired.
            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            await SrsCardLifecycle.EnsureMinedCardAsync(_context, word, settings);

            await _context.SaveChangesAsync();

            return Ok(new { Message = "Sentence mined successfully.", SrsPhraseId = phrase.SrsPhraseId });
        }

        // GET: api/srs/last-review
        [HttpGet("last-review")]
        public async Task<ActionResult<SrsReviewLogDto>> GetLastReview()
        {
            var userId = GetUserId();
            // Get the latest review log from the last 15 minutes
            var cutoffTime = UtcNow.AddMinutes(-15);
            var lastReviewLog = await _context.SrsReviewLogs
                .AsNoTracking()
                .Where(log => log.UserId == userId && log.ReviewedAt >= cutoffTime)
                .OrderByDescending(log => log.ReviewedAt)
                .Select(log => new SrsReviewLogDto
                {
                    SrsReviewLogId = log.SrsReviewLogId,
                    SrsCardReviewId = log.SrsCardReviewId,
                    Grade = log.Grade,
                    ReviewedAt = log.ReviewedAt
                })
                .FirstOrDefaultAsync();

            if (lastReviewLog == null) return NotFound();

            return lastReviewLog;
        }

        // POST: api/srs/undo  body: { "srsReviewLogId": 123 } or { "clientEventId": "..." }
        // Reverts that review; the client event id finds a grade that was queued offline and
        // synced since, so the client never got its log id. Without a body (older clients) it
        // reverts the user's most recent review from the last 15 minutes.
        [HttpPost("undo")]
        public async Task<IActionResult> UndoLastReview(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SrsUndoDto? dto = null,
            [FromQuery] int timezoneOffsetMinutes = 0)
        {
            return await UndoLastReviewAsync(dto, timezoneOffsetMinutes, UtcNow, attempt: 1);
        }

        private async Task<IActionResult> UndoLastReviewAsync(SrsUndoDto? dto, int timezoneOffsetMinutes, DateTime now, int attempt)
        {
            var userId = GetUserId();
            var currentDto = dto;
            for (var currentAttempt = attempt; ; currentAttempt++)
            {
                int? resolvedLogId = currentDto?.SrsReviewLogId;
                try
                {
                    return await RunWithPostgresUserLockAsync(
                        userId,
                        () => UndoLastReviewCoreAsync(userId, currentDto, timezoneOffsetMinutes, now, id => resolvedLogId = id));
                }
                catch (DbUpdateConcurrencyException) when (currentAttempt < ReviewSaveAttempts)
                {
                    _context.ChangeTracker.Clear();
                    // A bodyless request may have selected the latest log. A
                    // retry must keep that identity even if a new review exists.
                    if (resolvedLogId.HasValue)
                        currentDto = new SrsUndoDto { SrsReviewLogId = resolvedLogId.Value };
                }
                catch (DbUpdateConcurrencyException)
                {
                    return StatusCode(StatusCodes.Status503ServiceUnavailable,
                        new { Message = "Vocabulary changed while undoing this review. Try again." });
                }
            }
        }

        private async Task<IActionResult> UndoLastReviewCoreAsync(
            Guid userId, SrsUndoDto? dto, int timezoneOffsetMinutes, DateTime now, Action<int> recordLogId)
        {
            var cutoffTime = now.AddMinutes(-15);

            var clientEventId = dto?.ClientEventId;
            var logs = _context.SrsReviewLogs.Include(log => log.DeckStudyEntry).Where(log => log.UserId == userId);
            var lastLog = dto?.SrsReviewLogId is { } logId
                ? await logs.FirstOrDefaultAsync(log => log.SrsReviewLogId == logId)
                : !string.IsNullOrEmpty(clientEventId)
                ? await logs.FirstOrDefaultAsync(log => log.ClientEventId == clientEventId)
                : await logs
                    .Where(log => !log.IsImported && log.ReviewedAt >= cutoffTime && log.Kind != (int)SrsReviewKind.Reading)
                    .OrderByDescending(log => log.ReviewedAt)
                    .ThenByDescending(log => log.SrsReviewLogId)
                    .FirstOrDefaultAsync();

            if (lastLog == null || lastLog.ReviewedAt < cutoffTime)
                return NotFound(new { Message = "No recent review found to undo." });
            if (lastLog.IsImported) return Conflict(new { Message = "Imported review history cannot be undone." });

            recordLogId(lastLog.SrsReviewLogId);

            // Undo restores the state *before* this review, which is only right if nothing
            // reviewed the card after it.
            bool newerReviewExists = await _context.SrsReviewLogs.AnyAsync(log =>
                log.SrsCardReviewId == lastLog.SrsCardReviewId
                && log.SrsReviewLogId != lastLog.SrsReviewLogId
                && (log.ReviewedAt > lastLog.ReviewedAt
                    || (log.ReviewedAt == lastLog.ReviewedAt && log.SrsReviewLogId > lastLog.SrsReviewLogId)));
            if (newerReviewExists)
                return Conflict(new { Message = "This card was reviewed again afterwards; undo that review first." });

            var card = await _context.SrsCardReviews
                .FirstOrDefaultAsync(scr => scr.SrsCardReviewId == lastLog.SrsCardReviewId && scr.UserId == userId);

            if (card == null) return NotFound();
            if (card.IsRemoved) return CardRemoved();
            if (lastLog.SchedulingRevision != card.SchedulingRevision) return ScheduleChanged();

            // Restore state
            var lapsesAfterReview = card.Lapses;
            card.Interval = lastLog.OldInterval;
            card.Repetitions = lastLog.OldRepetitions;
            card.NextReviewAt = lastLog.OldNextReviewAt;
            card.IsLearning = lastLog.OldIsLearning;
            card.CurrentLearningStepIndex = lastLog.OldCurrentLearningStepIndex;
            card.LastReviewedAt = lastLog.OldLastReviewedAt;
            card.HasEverGraduated = lastLog.OldHasEverGraduated;
            card.Stability = lastLog.OldStability;
            card.Difficulty = lastLog.OldDifficulty;
            card.Lapses = lastLog.OldLapses;

            var settings = await _context.UserSettings.FirstOrDefaultAsync(u => u.UserId == userId);

            // A manual save can choose the same status a review assigned. Preserve that
            // decision while still allowing successive undos of review-driven changes.
            int? restoredWordStatus = null;
            if (lastLog.WordStatusBefore is { } statusBefore)
            {
                var word = await _context.Words.FirstOrDefaultAsync(w => w.WordId == card.WordId && w.UserId == userId);
                var statusIntentAt = lastLog.WordStatusIntentAt ?? lastLog.ReviewedAt;
                if (word != null && !((word.LastStatusEditedAt ?? word.LastEditedAt) > now) && !(word.LastManualStatusAt >= statusIntentAt)
                    && (lastLog.WordStatusAfter is not { } statusAfter || word.Status == statusAfter))
                {
                    word.Status = statusBefore;
                    RecordSrsStatusTime(word, now);
                    restoredWordStatus = statusBefore;
                    if (statusBefore != SrsCardLifecycle.StatusKnown) SrsCardLifecycle.LiftStatusSuspension(card);
                    SrsCardLifecycle.ApplyStatusRules(word, card, hasSentence: false, settings);
                }
            }

            // Reading credit never counted toward the streak.
            SrsLeeches.OnUndo(card, lapsesAfterReview, settings);
            if (settings != null && lastLog.Kind != (int)SrsReviewKind.Reading)
            {
                var day = DayContext(settings, timezoneOffsetMinutes, now);
                await RevertStreakAsync(settings, lastLog, day.Options);
            }

            if (lastLog.DeckStudyEntry is { } entry)
                _context.SrsDeckStudyEntries.Remove(entry);
            _context.SrsReviewLogs.Remove(lastLog);

            await _context.SaveChangesAsync();
            return Ok(new { Message = "Undo successful.", card.SrsCardReviewId, lastLog.SrsReviewLogId, RestoredWordStatus = restoredWordStatus });
        }

        // GET: api/srs/forecast?languageId=1&days=14&timezoneOffsetMinutes=120
        [HttpGet("forecast")]
        public async Task<ActionResult<List<SrsForecastDto>>> GetForecast(
            [FromQuery] int? languageId = null,
            [FromQuery] int days = 14,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            var result = await _analytics.GetForecastAsync(userId, languageId, days, timezoneOffsetMinutes, cancellationToken,
                RequestTimeZone());
            return result.Days.Select(p => new SrsForecastDto
            {
                Date = p.Date,
                Count = p.Count,
                OverdueCount = p.OverdueCount,
                LearningCount = p.LearningCount,
                YoungCount = p.YoungCount,
                MatureCount = p.MatureCount,
                CumulativeCount = p.CumulativeCount,
            }).ToList();
        }

        // GET: api/srs/phrases/5
        [HttpGet("phrases/{wordId}")]
        public async Task<ActionResult<List<SrsPhraseDto>>> GetPhrases(int wordId)
        {
            var userId = GetUserId();

            var phrases = await _context.SrsPhrases
                .AsNoTracking()
                .Where(sp => sp.WordId == wordId && sp.UserId == userId)
                .OrderByDescending(sp => sp.CreatedAt)
                .Select(sp => new SrsPhraseDto
                {
                    SrsPhraseId = sp.SrsPhraseId,
                    Sentence = sp.Sentence,
                    TextTitle = sp.TextTitle,
                    CreatedAt = sp.CreatedAt
                })
                .ToListAsync();

            return phrases;
        }

        // DELETE: api/srs/phrases/5
        [HttpDelete("phrases/{phraseId}")]
        public async Task<IActionResult> DeletePhrase(int phraseId)
        {
            var userId = GetUserId();

            var phrase = await _context.SrsPhrases
                .FirstOrDefaultAsync(sp => sp.SrsPhraseId == phraseId && sp.UserId == userId);

            if (phrase == null)
                return NotFound();

            _context.SrsPhrases.Remove(phrase);
            await _context.SaveChangesAsync();

            return NoContent();
        }

        // GET: api/srs/stats?languageId=1&timezoneOffsetMinutes=120
        [HttpGet("stats")]
        public async Task<ActionResult<SrsStatsDto>> GetStats(
            [FromQuery] int? languageId = null,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            var now = UtcNow;

            // Fetch settings for limit info, streak and the user's day boundary
            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
            var day = DayContext(settings, timezoneOffsetMinutes, now);

            var cardQuery = AvailableCards(userId, now, languageId);
            var cardCounts = await cardQuery
                .GroupBy(card => card.Word.LanguageId)
                .Select(g => new
                {
                    LanguageId = g.Key,
                    Total = g.Count(),
                    Learning = g.Count(card => card.IsLearning),
                    New = g.Count(card => !card.IsLearning && card.LastReviewedAt == null),
                    Young = g.Count(card => !card.IsLearning && card.LastReviewedAt != null &&
                        card.Interval < SrsSchedulerSettings.MatureIntervalDays),
                    Mature = g.Count(card => !card.IsLearning && card.LastReviewedAt != null &&
                        card.Interval >= SrsSchedulerSettings.MatureIntervalDays),
                })
                .ToListAsync(cancellationToken);

            var localReviews = _context.SrsReviewLogs.AsNoTracking().Where(log => log.UserId == userId && !log.IsImported);
            var reviewedCardIds = localReviews.Where(log => log.StudyDay == day.Today ||
                (log.StudyDay == null && log.ReviewedAt >= day.TodayStartUtc && log.ReviewedAt < day.TomorrowStartUtc))
                .Select(log => log.SrsCardReviewId);
            // Count each reviewed card once and retain today's work after removal.
            // For legacy cards without a corresponding log, use the last review instant.
            int reviewedToday = await AvailableCards(userId, now, languageId, includeRemoved: true)
                .CountAsync(card => reviewedCardIds.Contains(card.SrsCardReviewId) ||
                (card.PortableSourceId == null && card.LastReviewedAt >= day.TodayStartUtc &&
                    card.LastReviewedAt < day.TomorrowStartUtc &&
                    !localReviews.Any(log => log.SrsCardReviewId == card.SrsCardReviewId && log.ReviewedAt == card.LastReviewedAt)),
                cancellationToken);

            var budgetsByDeck = await LoadDeckBudgetsAsync(userId, languageId, settings, day,
                cardQuery.Where(await DueFilterAsync(userId, day)), cardCounts.Select(c => c.LanguageId),
                cancellationToken: cancellationToken);
            var budgets = budgetsByDeck.Values;
            int dueLearnCount = budgets.Sum(budget => budget.Due.Learning);
            int dueNewCount = budgets.Sum(budget => budget.Due.NewCards);
            int dueReviewCount = budgets.Sum(budget => budget.Due.Reviews);
            int reviewableNewCount = budgets.Sum(budget => budget.ReviewableNew);
            int reviewableReviewCount = budgets.Sum(budget => budget.ReviewableReviews);

            var totalPhrases = await _context.SrsPhrases
                .AsNoTracking()
                .CountAsync(sp => sp.UserId == userId && (!languageId.HasValue || sp.Word.LanguageId == languageId.Value), cancellationToken);

            // True retention (last 30 days): how often graduated cards were remembered when
            // they came due. Learning steps and reading credit are left out, and Hard counts
            // as remembered.
            var thirtyDaysAgo = now.AddDays(-30);
            var reviewLogs = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(log => log.UserId == userId && log.ReviewedAt >= thirtyDaysAgo && log.Kind == (int)SrsReviewKind.Review);
            if (languageId.HasValue)
                reviewLogs = reviewLogs.Where(log => log.SrsCardReview.Word.LanguageId == languageId.Value);
            var recent = await reviewLogs
                .GroupBy(log => 1)
                .Select(g => new { Total = g.Count(), Passed = g.Count(log => log.Grade >= 1) })
                .FirstOrDefaultAsync(cancellationToken);
            double retentionRate = recent is { Total: > 0 }
                ? Math.Round((double)recent.Passed / recent.Total * 100, 1)
                : 0;

            var supplement = await _analytics.GetStatsSupplementAsync(
                userId, languageId, timezoneOffsetMinutes, cancellationToken, settings, now, day.Options.TimeZone);

            return new SrsStatsDto
            {
                DueCount = dueLearnCount + dueNewCount + dueReviewCount,
                ReviewableCount = dueLearnCount + reviewableReviewCount + reviewableNewCount,
                DueLearningCount = dueLearnCount,
                DueReviewCount = dueReviewCount,
                DueNewCount = dueNewCount,
                ReviewableReviewCount = reviewableReviewCount,
                ReviewableNewCount = reviewableNewCount,
                NewCardsPausedByReviewLimit = budgets.Any(budget => budget.NewCardsPausedByReviewLimit),
                TotalCards = cardCounts.Sum(c => c.Total),
                NewCards = cardCounts.Sum(c => c.New),
                LearningCards = cardCounts.Sum(c => c.Learning),
                YoungCards = cardCounts.Sum(c => c.Young),
                MatureCards = cardCounts.Sum(c => c.Mature),
                TotalPhrases = totalPhrases,
                ReviewedToday = reviewedToday,
                MaxNewCards = budgets.Sum(budget => budget.Limits.MaxNewCards),
                MaxReviews = budgets.Sum(budget => budget.Limits.MaxReviews),
                StudiedNewCardsToday = budgets.Sum(budget => budget.Studied.NewCards),
                StudiedReviewsToday = budgets.Sum(budget => budget.Studied.Reviews),
                CurrentStreak = StudyDay(settings) is { } lastStudyDay &&
                    lastStudyDay >= day.Today.AddDays(-1)
                    ? settings?.SrsCurrentStreak ?? 0 : 0,
                LongestStreak = settings?.SrsLongestStreak ?? 0,
                RetentionRate = retentionRate,
                SuspendedCards = supplement.SuspendedCards,
                StatusSuspendedCards = supplement.StatusSuspendedCards,
                BuriedCards = supplement.BuriedCards,
                DesiredRetention = day.Options.DesiredRetention,
                ReviewsTodayCount = supplement.ReviewsTodayCount,
                TodayDurationMs = supplement.TodayDurationMs,
                TodayTimedReviewsCount = supplement.TodayTimedReviewsCount,
                AvgReviewDurationMs30d = supplement.AvgReviewDurationMs30d,
                TimedReviewsCount30d = supplement.TimedReviewsCount30d,
            };
        }

        // POST: api/srs/suspend/{cardId}?timezoneOffsetMinutes=120
        [HttpPost("suspend/{cardId}")]
        public async Task<ActionResult<SrsSuspendResultDto>> SuspendCard(
            int cardId,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SrsSuspendRequestDto? request = null,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            (ActionResult<SrsSuspendResultDto>? earlyResult, int languageId, bool canReplace) outcome;
            try
            {
                outcome = await RunWithPostgresUserLockAsync<(ActionResult<SrsSuspendResultDto>? EarlyResult, int LanguageId, bool CanReplace)>(
                    userId,
                    async () =>
                    {
                        var card = await _context.SrsCardReviews
                            .Include(scr => scr.Word)
                            .FirstOrDefaultAsync(scr => scr.SrsCardReviewId == cardId && scr.UserId == userId && scr.Word.UserId == userId, cancellationToken);
                        if (card == null) return (NotFound(), 0, false);
                        if (card.IsRemoved) return (CardRemoved(), 0, false);

                        var settings = await _context.UserSettings
                            .AsNoTracking()
                            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
                        bool retireKnown = SrsCardLifecycle.KnownCardAction(settings) == SrsCardLifecycle.KnownAction.Suspend;

                        if (card.Word.Status == SrsCardLifecycle.StatusIgnored ||
                            (card.IsSuspended && card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown))
                        {
                            return (BadRequest(new
                            {
                                Message = "This card's suspension follows the word's status in the reader."
                            }), 0, false);
                        }

                        if (card.IsSuspended)
                        {
                            return (Ok(new SrsSuspendResultDto { Message = "Card is already suspended." }), 0, false);
                        }

                        bool replace = request?.ReplaceNew == true && card.GetState() == SrsCardState.New;
                        card.IsSuspended = true;
                        card.SuspendReason = (card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown)
                            ? SrsSuspendReasons.Known
                            : SrsSuspendReasons.Manual;
                        card.MetadataRevision++;
                        await _context.SaveChangesAsync(cancellationToken);
                        return (null, card.Word.LanguageId, replace);
                    });
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { Message = "The card changed in another session. Try again." });
            }

            if (outcome.earlyResult != null) return outcome.earlyResult;
            if (!outcome.canReplace)
                return Ok(new SrsSuspendResultDto { Message = "Card suspended." });

            SrsDueCardDto? replacement = null;
            try
            {
                replacement = await FindReplacementNewCardAsync(
                    userId, outcome.languageId, cardId, request!, timezoneOffsetMinutes, UtcNow, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // The suspension already committed; return null replacement so the client advances cleanly.
                _logger?.LogWarning(ex, "Failed to fetch replacement new card after suspending card {CardId}", cardId);
                replacement = null;
            }

            return Ok(new SrsSuspendResultDto
            {
                Message = "Card suspended.",
                ReplacementCard = replacement
            });
        }

        // POST: api/srs/unsuspend/{cardId}
        [HttpPost("unsuspend/{cardId}")]
        public async Task<IActionResult> UnsuspendCard(int cardId, CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            try
            {
                return await RunWithPostgresUserLockAsync<IActionResult>(
                    userId,
                    async () =>
                    {
                        var card = await _context.SrsCardReviews
                            .Include(scr => scr.Word)
                            .FirstOrDefaultAsync(scr => scr.SrsCardReviewId == cardId && scr.UserId == userId && scr.Word.UserId == userId, cancellationToken);
                        if (card == null) return NotFound();
                        if (card.IsRemoved) return CardRemoved();

                        var settings = await _context.UserSettings
                            .AsNoTracking()
                            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
                        bool retireKnown = SrsCardLifecycle.KnownCardAction(settings) == SrsCardLifecycle.KnownAction.Suspend;

                        // Ignored words never come up in review; changing the word's status lifts that suspension.
                        if (card.Word.Status == SrsCardLifecycle.StatusIgnored)
                            return BadRequest(new { Message = "The word is ignored; change its status in the reader to review it again." });
                        if (card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown)
                            return BadRequest(new { Message = "The word is marked Known and retired from review; change its status in the reader or update Known-word SRS settings to review it again." });
                        if (card.IsSuspended || card.SuspendReason != null)
                        {
                            card.IsSuspended = false;
                            card.SuspendReason = null;
                            card.MetadataRevision++;
                        }
                        await _context.SaveChangesAsync(cancellationToken);
                        return Ok(new { Message = "Card unsuspended." });
                    });
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { Message = "The card changed in another session. Try again." });
            }
        }

        // GET: api/srs/suspended?languageId=1
        // Cards suspended by hand or as leeches, which stay out of review until unsuspended.
        // Cards suspended for their word's status (Ignored, or Known when Known cards are
        // retired) aren't listed: they follow the status, so changing it brings them back.
        [HttpGet("suspended")]
        public async Task<ActionResult<List<SrsSuspendedCardDto>>> GetSuspendedCards(
            [FromQuery] int? languageId = null,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            var settings = await _context.UserSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
            bool retireKnown = SrsCardLifecycle.KnownCardAction(settings) == SrsCardLifecycle.KnownAction.Suspend;

            var query = _context.SrsCardReviews
                .AsNoTracking()
                .Where(scr => scr.UserId == userId
                    && scr.Word.UserId == userId
                    && !scr.IsRemoved
                    && scr.IsSuspended
                    && scr.SuspendReason != SrsSuspendReasons.Ignored
                    && scr.Word.Status != SrsCardLifecycle.StatusIgnored);
            if (retireKnown)
            {
                query = query.Where(scr =>
                    scr.SuspendReason != SrsSuspendReasons.Known
                    && scr.Word.Status != SrsCardLifecycle.StatusKnown);
            }
            if (languageId.HasValue)
                query = query.Where(scr => scr.Word.LanguageId == languageId.Value);

            return await query
                .OrderBy(scr => scr.Word.Term)
                .ThenBy(scr => scr.SrsCardReviewId)
                .Take(200)
                .Select(scr => new SrsSuspendedCardDto
                {
                    SrsCardReviewId = scr.SrsCardReviewId,
                    WordId = scr.WordId,
                    Term = scr.Word.Term,
                    Translation = scr.Word.Translation != null ? scr.Word.Translation.Translation : "",
                    WordStatus = scr.Word.Status,
                    SuspendReason = scr.SuspendReason,
                    Lapses = scr.Lapses,
                })
                .ToListAsync(cancellationToken);
        }

        // POST: api/srs/bury/{cardId}?timezoneOffsetMinutes=120
        [HttpPost("bury/{cardId}")]
        public async Task<IActionResult> BuryCard(int cardId, [FromQuery] int timezoneOffsetMinutes = 0)
        {
            var userId = GetUserId();
            var card = await _context.SrsCardReviews
                .FirstOrDefaultAsync(scr => scr.SrsCardReviewId == cardId && scr.UserId == userId);
            if (card == null) return NotFound();
            if (card.IsRemoved) return CardRemoved();
            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            card.BuriedUntil = DayContext(settings, timezoneOffsetMinutes, UtcNow).TomorrowStartUtc;
            return await SaveCardMetadataAsync(new { Message = "Card buried until tomorrow." });
        }

        // PATCH: api/srs/cards/{cardId}
        [HttpPatch("cards/{cardId}")]
        public async Task<ActionResult<SrsCardPatchResultDto>> UpdateCard(
            int cardId,
            [FromBody] SrsCardPatchDto dto,
            CancellationToken cancellationToken = default)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            bool hasTagDelta = dto.AddTags != null || dto.RemoveTags != null;
            if (dto.Tags != null && hasTagDelta)
                return BadRequest(new { Message = "Specify either tags or addTags/removeTags, not both." });

            List<string> addTags = new();
            List<string> removeTags = new();
            bool replaceTags = dto.Tags != null;
            string? replacementTags = null;
            if (hasTagDelta)
            {
                if (!SrsTagHelpers.TryValidateTagEdits(dto.AddTags, out addTags, out var addError))
                    return BadRequest(new { Message = addError });
                if (!SrsTagHelpers.TryValidateTagEdits(dto.RemoveTags, out removeTags, out var removeError))
                    return BadRequest(new { Message = removeError });
            }
            else if (replaceTags)
            {
                var rawTags = SrsTagHelpers.Split(dto.Tags);
                if (!SrsTagHelpers.TryValidateTagEdits(rawTags, out var normalizedTags, out var tagsError))
                    return BadRequest(new { Message = tagsError });
                replacementTags = SrsTagHelpers.Format(normalizedTags);
            }

            var userId = GetUserId();
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await RunWithPostgresUserLockAsync(
                        userId,
                        () => UpdateCardCoreAsync(
                            cardId, userId, dto.Flag, replaceTags, replacementTags, addTags, removeTags, cancellationToken));
                }
                catch (DbUpdateConcurrencyException) when (attempt < ReviewSaveAttempts)
                {
                    _context.ChangeTracker.Clear();
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Conflict(new { Message = "The card changed in another session. Try again." });
                }
            }
        }

        private async Task<ActionResult<SrsCardPatchResultDto>> UpdateCardCoreAsync(
            int cardId,
            Guid userId,
            int? flag,
            bool replaceTags,
            string? replacementTags,
            IReadOnlyList<string> addTags,
            IReadOnlyList<string> removeTags,
            CancellationToken cancellationToken)
        {
            var card = await _context.SrsCardReviews
                .FirstOrDefaultAsync(scr => scr.SrsCardReviewId == cardId && scr.UserId == userId && scr.Word.UserId == userId, cancellationToken);
            if (card == null) return NotFound();
            if (card.IsRemoved) return CardRemoved();

            var beforeFlag = card.Flag;
            var beforeTags = card.Tags;
            if (flag.HasValue)
                card.Flag = Math.Clamp(flag.Value, 0, 4);
            if (replaceTags)
                card.Tags = replacementTags;
            else if (addTags.Count > 0 || removeTags.Count > 0)
                card.Tags = SrsTagHelpers.ApplyDelta(card.Tags, addTags, removeTags);

            if (card.Flag != beforeFlag || !string.Equals(card.Tags, beforeTags, StringComparison.Ordinal))
                card.MetadataRevision++;

            await _context.SaveChangesAsync(cancellationToken);
            return Ok(ToCardPatchResult(card));
        }

        private static SrsCardPatchResultDto ToCardPatchResult(SrsCardReview card) => new()
        {
            Flag = card.Flag,
            Tags = card.Tags,
            IsLeech = (card.IsSuspended && card.SuspendReason == SrsSuspendReasons.Leech)
                || SrsTagHelpers.ContainsTag(card.Tags, SrsLeeches.Tag),
        };

        private async Task<IActionResult> SaveCardMetadataAsync(object response)
        {
            try
            {
                await _context.SaveChangesAsync();
                return Ok(response);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { Message = "The card changed in another session. Try again." });
            }
        }

        // GET: api/srs/heatmap?days=365&languageId=1&year=2026&timezoneOffsetMinutes=120
        [HttpGet("heatmap")]
        public async Task<ActionResult<List<SrsHeatmapDto>>> GetHeatmap(
            [FromQuery] int days = 365,
            [FromQuery] int? languageId = null,
            [FromQuery] int? year = null,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            days = Math.Clamp(days, 1, 731);
            var settings = await _context.UserSettings.AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
            var day = DayContext(settings, timezoneOffsetMinutes, UtcNow);

            DateOnly startDay;
            DateOnly? endDay = null;
            DateTime startUtc;
            DateTime? endUtc = null;
            if (year.HasValue)
            {
                int clampedYear = Math.Clamp(year.Value, 1970, 2100);
                startDay = new DateOnly(clampedYear, 1, 1);
                endDay = new DateOnly(clampedYear, 12, 31);
                startUtc = day.Options.StudyDayStartUtc(startDay);
                endUtc = day.Options.StudyDayStartUtc(endDay.Value.AddDays(1));
            }
            else
            {
                startDay = day.Today.AddDays(-days);
                startUtc = day.Options.StudyDayStartUtc(startDay);
            }

            var logQuery = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(log => log.UserId == userId && log.Kind != (int)SrsReviewKind.Reading);
            if (languageId.HasValue)
                logQuery = logQuery.Where(log => log.SrsCardReview.Word.LanguageId == languageId.Value);

            if (endDay.HasValue && endUtc.HasValue)
            {
                var windowEndDay = endDay.Value;
                var windowEndUtc = endUtc.Value;
                logQuery = logQuery.Where(log =>
                    (log.StudyDay != null && log.StudyDay >= startDay && log.StudyDay <= windowEndDay)
                    || (log.StudyDay == null && log.ReviewedAt >= startUtc && log.ReviewedAt < windowEndUtc));
            }
            else
            {
                logQuery = logQuery.Where(log =>
                    (log.StudyDay != null && log.StudyDay >= startDay)
                    || (log.StudyDay == null && log.ReviewedAt >= startUtc));
            }

            var reviewRows = await logQuery
                .Select(log => new { log.StudyDay, log.ReviewedAt })
                .ToListAsync(cancellationToken);

            // Keyed by user day (StudyDay when stamped, otherwise derived from ReviewedAt).
            var grouped = reviewRows
                .Select(r => r.StudyDay ?? day.Options.StudyDay(r.ReviewedAt))
                .Where(d => d >= startDay && (!endDay.HasValue || d <= endDay.Value))
                .GroupBy(d => d)
                .OrderBy(g => g.Key)
                .Select(g => new SrsHeatmapDto
                {
                    Date = g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ReviewCount = g.Count()
                })
                .ToList();

            return grouped;
        }

        // GET: api/srs/stats/detailed?languageId=1&range=1m&heatmapYear=2026&timezoneOffsetMinutes=120
        [HttpGet("stats/detailed")]
        public async Task<ActionResult<SrsDetailedStatsDto>> GetDetailedStats(
            [FromQuery] int? languageId = null,
            [FromQuery] string range = "1m",
            [FromQuery] int? heatmapYear = null,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            int? clampedHeatmapYear = heatmapYear is { } y ? Math.Clamp(y, 1970, 2100) : null;
            var detailed = await _analytics.GetDetailedStatsAsync(
                userId, languageId, range, clampedHeatmapYear, timezoneOffsetMinutes, cancellationToken, RequestTimeZone());
            return Ok(detailed);
        }

        // GET: api/srs/cards/{cardId}/info?timezoneOffsetMinutes=120
        [HttpGet("cards/{cardId}/info")]
        public async Task<ActionResult<SrsCardInfoDto>> GetCardInfo(
            int cardId,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            var info = await _analytics.GetCardInfoAsync(userId, cardId: cardId, wordId: null, timezoneOffsetMinutes, cancellationToken,
                RequestTimeZone());
            if (info == null) return NotFound();
            return Ok(info);
        }

        // GET: api/srs/words/{wordId}/card-info?timezoneOffsetMinutes=120
        [HttpGet("words/{wordId}/card-info")]
        public async Task<ActionResult<SrsCardInfoDto>> GetCardInfoByWord(
            int wordId,
            [FromQuery] int timezoneOffsetMinutes = 0,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            var info = await _analytics.GetCardInfoAsync(userId, cardId: null, wordId: wordId, timezoneOffsetMinutes, cancellationToken,
                RequestTimeZone());
            if (info == null) return NotFound();
            return Ok(info);
        }

        // POST: api/srs/stats/simulate
        [HttpPost("stats/simulate")]
        public async Task<ActionResult<SrsSimulationResultDto>> SimulateWorkload(
            [FromBody] SrsSimulationRequestDto request,
            CancellationToken cancellationToken = default)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);

            if (!await SimulationGate.WaitAsync(0, cancellationToken))
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { Message = "Simulation service is busy. Please try again in a moment." });

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                var userId = GetUserId();
                var result = await _analytics.SimulateWorkloadAsync(userId, request, timeoutCts.Token, RequestTimeZone());
                return Ok(result);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new { Message = "Simulation timed out. Try a shorter horizon." });
            }
            finally
            {
                SimulationGate.Release();
            }
        }

        // POST: api/srs/reading-credit/{wordId}?timezoneOffsetMinutes=120
        // Meeting a word while reading counts as a successful (Good) review of its card: once
        // per card per day, only for graduated cards, logged like any other review, but kept
        // out of the daily limits, streak and retention figures. FSRS gives an early review a
        // small boost only, so this can't inflate intervals the way the old flat +10% did.
        [HttpPost("reading-credit/{wordId}")]
        public async Task<IActionResult> ApplyReadingCredit(int wordId, [FromQuery] int timezoneOffsetMinutes = 0)
        {
            var userId = GetUserId();
            try
            {
                return await RunWithPostgresUserLockAsync(userId,
                    () => ApplyReadingCreditCoreAsync(userId, wordId, timezoneOffsetMinutes, UtcNow));
            }
            catch (DbUpdateConcurrencyException)
            {
                return ScheduleChanged();
            }
        }

        private async Task<IActionResult> ApplyReadingCreditCoreAsync(Guid userId, int wordId, int timezoneOffsetMinutes,
            DateTime now)
        {
            var card = await _context.SrsCardReviews
                .FirstOrDefaultAsync(scr => scr.WordId == wordId && scr.UserId == userId);

            if (card == null) return NotFound(new { Message = "No SRS card found for this word." });
            if (card.IsRemoved) return Ok(new { Message = "Card is removed from flashcards.", Applied = false });
            if (card.IsSuspended)
                return Ok(new { Message = "Card is suspended.", Applied = false });

            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            var day = DayContext(settings, timezoneOffsetMinutes, now);
            var scheduler = new SrsScheduler(day.Options);

            if (card.GetState() != SrsCardState.Review)
                return Ok(new { Message = "Card too new for reading credit.", Applied = false });
            if (card.LastReviewedAt >= day.TodayStartUtc)
                return Ok(new { Message = "Card already reviewed today.", Applied = false });

            await SrsMemoryStateInitializer.EnsureAsync(_context, card, scheduler.Algorithm);
            var outcome = scheduler.Review(card.ToSnapshot(), grade: 2, now) with { Kind = SrsReviewKind.Reading };

            _context.SrsReviewLogs.Add(NewReviewLog(userId, card, grade: 2, now, outcome));
            card.Apply(outcome.Card);

            await _context.SaveChangesAsync();
            return Ok(new { Message = "Reading credit applied.", Applied = true, card.Interval, card.NextReviewAt });
        }

        // --- User-day helpers ---

        private sealed record SrsDayContext(SrsSchedulerOptions Options, DateOnly Today, DateTime NowUtc,
            DateTime TodayStartUtc, DateTime TomorrowStartUtc);

        private TimeZoneInfo? RequestTimeZone() =>
            SrsDay.ResolveTimeZone(ControllerContext.HttpContext?.Request.Query["timeZoneId"].ToString());

        private SrsDayContext DayContext(UserSettings? settings, int timezoneOffsetMinutes, DateTime now)
        {
            var options = SrsSchedulerSettings.FromUserSettings(settings, timezoneOffsetMinutes, RequestTimeZone());
            var today = options.StudyDay(now);
            return new SrsDayContext(
                options,
                today,
                now,
                options.StudyDayStartUtc(today),
                options.StudyDayStartUtc(today.AddDays(1)));
        }

        /// <summary>
        /// Cards to review now. A graduated card is due for the whole of the user day it falls
        /// on, from the start of that day (so "1 day" never turns into 2 because of the time
        /// it was last reviewed). Learning cards are due to the minute; those due within the
        /// learn-ahead window are included so the client can show them when nothing else is left.
        /// </summary>
        private async Task<Expression<Func<SrsCardReview, bool>>> DueFilterAsync(Guid userId, SrsDayContext day,
            CancellationToken cancellationToken = default)
        {
            var learnAheadUntil = day.NowUtc + SrsSchedulerSettings.LearnAhead;
            var tomorrow = day.TomorrowStartUtc;
            var earlyCutoffs = SrsLegacyDueDates.EarlyCutoffs(day.Options, day.Today.AddDays(1), tomorrow);
            if (earlyCutoffs.Length > 0)
            {
                var candidates = await _context.SrsCardReviews.AsNoTracking()
                    .Where(card => card.UserId == userId && !card.IsRemoved && !card.IsLearning && card.LastReviewedAt != null &&
                        card.SchedulingRevision == 0 && card.PortableSourceId == null && card.Interval > 0 &&
                        earlyCutoffs.Contains(card.NextReviewAt))
                    .Select(card => new { card.SrsCardReviewId, card.NextReviewAt, card.LastReviewedAt, card.Interval })
                    .ToListAsync(cancellationToken);
                var deferred = candidates.Where(card =>
                    SrsLegacyDueDates.Resolve(day.Options, card.NextReviewAt, false, card.LastReviewedAt, card.Interval, 0, false) >= tomorrow)
                    .Select(card => card.SrsCardReviewId).ToArray();
                if (deferred.Length > 0)
                    return card => (card.IsLearning && card.NextReviewAt <= learnAheadUntil)
                        || (!card.IsLearning && card.NextReviewAt < tomorrow &&
                            !(deferred.Contains(card.SrsCardReviewId) && earlyCutoffs.Contains(card.NextReviewAt) &&
                                card.SchedulingRevision == 0 && card.PortableSourceId == null));
            }

            return card => (card.IsLearning && card.NextReviewAt <= learnAheadUntil)
                || (!card.IsLearning && card.NextReviewAt < tomorrow);
        }

        private IQueryable<SrsCardReview> AvailableCards(Guid userId, DateTime now, int? languageId, bool includeRemoved = false)
        {
            var cards = _context.SrsCardReviews.AsNoTracking()
                .Where(card => card.UserId == userId && (includeRemoved || !card.IsRemoved) && !card.IsSuspended)
                .Where(card => card.BuriedUntil == null || card.BuriedUntil <= now);
            return languageId is int id ? cards.Where(card => card.Word.LanguageId == id) : cards;
        }

        private async Task<Dictionary<int, SrsDeckBudget>> LoadDeckBudgetsAsync(Guid userId, int? languageId,
            UserSettings? settings, SrsDayContext day, IQueryable<SrsCardReview> dueCards,
            IEnumerable<int>? otherDeckIds = null,
            Dictionary<int, SrsDeckSettings>? preloadedDeckSettings = null,
            CancellationToken cancellationToken = default)
        {
            var due = await dueCards.GroupBy(card => card.Word.LanguageId)
                .Select(g => new
                {
                    LanguageId = g.Key,
                    Learning = g.Count(card => card.IsLearning),
                    NewCards = g.Count(card => !card.IsLearning && card.LastReviewedAt == null),
                    Reviews = g.Count(card => !card.IsLearning && card.LastReviewedAt != null)
                })
                .ToDictionaryAsync(g => g.LanguageId, g => new SrsDueCounts(g.Learning, g.NewCards, g.Reviews), cancellationToken);

            // Older reviews predate recorded study days. Use their timestamps and
            // pre-review states to carry existing usage into the deck budgets.
            var legacyUsage = _context.SrsReviewLogs.AsNoTracking()
                .Where(log => log.UserId == userId && !log.IsImported && log.StudyDay == null
                    && log.ReviewedAt >= day.TodayStartUtc && log.ReviewedAt < day.TomorrowStartUtc
                    && log.Kind != (int)SrsReviewKind.Reading && !log.OldIsLearning
                    && (log.OldLastReviewedAt == null || log.OldLastReviewedAt < day.TodayStartUtc))
                .Select(log => new { log.SrsCardReview.Word.LanguageId, IsNewCard = log.OldLastReviewedAt == null });
            var currentUsage = _context.SrsDeckStudyEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId && entry.StudyDay == day.Today)
                .Select(entry => new { entry.LanguageId, entry.IsNewCard });
            var usage = legacyUsage.Concat(currentUsage);
            if (languageId is int requestedDeck)
                usage = usage.Where(entry => entry.LanguageId == requestedDeck);
            var studied = await usage.GroupBy(entry => entry.LanguageId)
                .Select(g => new
                {
                    LanguageId = g.Key,
                    NewCards = g.Count(entry => entry.IsNewCard),
                    Reviews = g.Count(entry => !entry.IsNewCard)
                })
                .ToDictionaryAsync(g => g.LanguageId, g => new SrsStudyCounts(g.NewCards, g.Reviews), cancellationToken);

            var deckIds = languageId is int deckId ? new[] { deckId }
                : due.Keys.Concat(studied.Keys).Concat(otherDeckIds ?? []).Distinct().ToArray();
            if (deckIds.Length == 0) return new();

            var decks = preloadedDeckSettings
                ?? await _context.SrsDeckSettings.AsNoTracking()
                    .Where(deck => deck.UserId == userId && deckIds.Contains(deck.LanguageId))
                    .ToDictionaryAsync(deck => deck.LanguageId, cancellationToken);
            var defaults = SrsDeckLimits.FromDefaults(settings);
            return deckIds.ToDictionary(id => id, id => new SrsDeckBudget(
                defaults.WithOverrides(decks.GetValueOrDefault(id), day.Today, day.NowUtc),
                studied.GetValueOrDefault(id), due.GetValueOrDefault(id),
                decks.GetValueOrDefault(id)?.ExampleSentenceDisplay));
        }

        private static DateOnly? StudyDay(UserSettings? settings) =>
            settings?.SrsDailyStudyDate is { } date ? DateOnly.FromDateTime(date) : null;

        private static DateTime AsStudyDate(DateOnly day) =>
            DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

        private async Task<bool> ReviewedOnStudyDayAsync(SrsCardReview card, DateOnly studyDay, SrsSchedulerOptions options)
        {
            var lastReviewedAt = card.LastReviewedAt;
            if (lastReviewedAt == null && card.SchedulingRevision == 0) return false;

            var start = options.StudyDayStartUtc(studyDay);
            var end = options.StudyDayStartUtc(studyDay.AddDays(1));
            var recordedDays = await _context.SrsReviewLogs.AsNoTracking()
                .Where(log => log.SrsCardReviewId == card.SrsCardReviewId && !log.IsImported &&
                    (log.StudyDay == studyDay || (log.ReviewedAt >= start && log.ReviewedAt < end
                        && (log.StudyDay == null || log.ReviewedAt == lastReviewedAt))))
                .Select(log => new { log.StudyDay, log.Kind })
                .ToListAsync();

            // A legacy/imported card can have a last review timestamp without a log.
            // A stamped log wins over the timestamp when the reviewing device changes zones.
            return recordedDays.Any(log => log.Kind != (int)SrsReviewKind.Reading &&
                    (log.StudyDay == studyDay || log.StudyDay == null))
                || (card.PortableSourceId == null && recordedDays.Count == 0 && lastReviewedAt is { } last && last >= start && last < end);
        }

        private static void AdvanceStreak(UserSettings settings, DateOnly reviewDay)
        {
            var studyDay = StudyDay(settings);

            // A late offline replay can fill older history without moving today's streak backwards.
            if (studyDay is { } current && reviewDay < current) return;

            if (studyDay != reviewDay)
            {
                settings.SrsCurrentStreak = studyDay == reviewDay.AddDays(-1) ? settings.SrsCurrentStreak + 1 : 1;
                settings.SrsLongestStreak = Math.Max(settings.SrsLongestStreak, settings.SrsCurrentStreak);
                settings.SrsDailyStudyDate = AsStudyDate(reviewDay);
            }
            else if (settings.SrsCurrentStreak == 0)
            {
                // Edge case: manual reset or starting today
                settings.SrsCurrentStreak = 1;
                settings.SrsLongestStreak = Math.Max(settings.SrsLongestStreak, 1);
            }
        }

        private async Task RevertStreakAsync(UserSettings settings, SrsReviewLog log, SrsSchedulerOptions options)
        {
            var reviewDay = log.StudyDay ?? options.StudyDay(log.ReviewedAt);
            if (StudyDay(settings) != reviewDay) return;

            // Revert the streak if this undo leaves no other reviews that day
            var dayStartUtc = options.StudyDayStartUtc(reviewDay);
            var nextDayStartUtc = options.StudyDayStartUtc(reviewDay.AddDays(1));
            bool hasOtherReviewsThatDay = await _context.SrsReviewLogs.AnyAsync(l =>
                l.UserId == log.UserId
                && l.SrsReviewLogId != log.SrsReviewLogId
                && !l.IsImported
                && l.Kind != (int)SrsReviewKind.Reading
                && (l.StudyDay == reviewDay ||
                    (l.StudyDay == null && l.ReviewedAt >= dayStartUtc && l.ReviewedAt < nextDayStartUtc)));
            if (hasOtherReviewsThatDay) return;

            var previous = await _context.SrsReviewLogs
                .AsNoTracking()
                .Where(l => l.UserId == log.UserId && !l.IsImported && l.Kind != (int)SrsReviewKind.Reading
                    && (l.StudyDay < reviewDay || (l.StudyDay == null && l.ReviewedAt < dayStartUtc)))
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    RecordedDay = g.Max(l => l.StudyDay),
                    LegacyReviewedAt = g.Max(l => l.StudyDay == null ? l.ReviewedAt : (DateTime?)null)
                })
                .FirstOrDefaultAsync();
            var previousDay = previous?.RecordedDay;
            if (previous?.LegacyReviewedAt is { } legacyReviewedAt)
            {
                var legacyDay = options.StudyDay(legacyReviewedAt);
                if (previousDay == null || legacyDay > previousDay) previousDay = legacyDay;
            }

            // Had a streak going before that day: just decrement. Otherwise it started that day.
            settings.SrsCurrentStreak = previousDay == reviewDay.AddDays(-1)
                ? Math.Max(0, settings.SrsCurrentStreak - 1)
                : 0;
            settings.SrsDailyStudyDate = previousDay is { } p ? AsStudyDate(p) : null;
        }

        /// <summary>
        /// Moves the reviewed word's status per the word-status sync settings (records the old
        /// one on <paramref name="log"/> for undo) and applies the Known card rule. Returns the
        /// change, or null if the status stays.
        /// </summary>
        private async Task<SrsWordStatusChangeDto?> SyncWordStatusAsync(
            Guid userId, SrsCardReview card, SrsReviewOutcome outcome, UserSettings? settings, SrsReviewLog log,
            DateTime requestedReviewAt)
        {
            var word = await _context.Words.FirstOrDefaultAsync(w => w.WordId == card.WordId && w.UserId == userId);
            if (word == null || (word.LastStatusEditedAt ?? word.LastEditedAt) >= requestedReviewAt) return null;

            if (SrsCardLifecycle.StatusAfterReview(word.Status, outcome, settings) is not { } newStatus)
                return null;

            var change = new SrsWordStatusChangeDto { From = word.Status, To = newStatus };
            log.WordStatusBefore = word.Status;
            log.WordStatusAfter = newStatus;
            log.WordStatusIntentAt = requestedReviewAt;
            word.Status = newStatus;
            RecordSrsStatusTime(word, requestedReviewAt);
            SrsCardLifecycle.ApplyStatusRules(word, card, hasSentence: true, settings);
            return change;
        }

        private static void RecordSrsStatusTime(Word word, DateTime intentAt)
        {
            word.LastStatusEditedAt = intentAt;
            // An offline grade can update the status after a newer gloss was saved.
            // Advancing the row revision invalidates that previous conflict snapshot.
            word.LastEditedAt = word.LastEditedAt is { } previous && previous >= intentAt
                ? previous.AddMicroseconds(1) : intentAt;
        }

        /// <summary>A log row capturing <paramref name="card"/>'s state before <paramref name="outcome"/> is applied.</summary>
        private static SrsReviewLog NewReviewLog(Guid userId, SrsCardReview card, int grade, DateTime reviewedAt, SrsReviewOutcome outcome) => new()
        {
            UserId = userId,
            SrsCardReviewId = card.SrsCardReviewId,
            Grade = grade,
            ReviewedAt = reviewedAt,
            SchedulingRevision = card.SchedulingRevision,
            OldInterval = card.Interval,
            OldRepetitions = card.Repetitions,
            OldNextReviewAt = card.NextReviewAt,
            OldIsLearning = card.IsLearning,
            OldCurrentLearningStepIndex = card.CurrentLearningStepIndex,
            OldLastReviewedAt = card.LastReviewedAt,
            OldHasEverGraduated = card.HasEverGraduated,
            OldStability = card.Stability,
            OldDifficulty = card.Difficulty,
            OldLapses = card.Lapses,
            Kind = (int)outcome.Kind,
            NewInterval = outcome.Card.IntervalDays,
        };

        private async Task<(SrsReviewResultDto? Result, bool Conflict)> FindReplayedReviewAsync(
            Guid userId, SrsReviewSubmitDto dto, SrsScheduler scheduler, DateTime now)
        {
            var log = await _context.SrsReviewLogs
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.UserId == userId && l.ClientEventId == dto.ClientEventId);
            if (log == null) return (null, false);
            if (log.SrsCardReviewId != dto.SrsCardReviewId)
                return (null, true);

            var card = await _context.SrsCardReviews
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.SrsCardReviewId == log.SrsCardReviewId && c.UserId == userId);
            return card == null ? (null, true) : (ToReviewResult(card, log, scheduler, now), false);
        }

        private static SrsReviewResultDto ToReviewResult(SrsCardReview card, SrsReviewLog log, SrsScheduler scheduler, DateTime now)
        {
            var snapshot = card.ToSnapshot(estimateMissingState: true);
            return new SrsReviewResultDto
            {
                SrsCardReviewId = card.SrsCardReviewId,
                SrsReviewLogId = log.SrsReviewLogId,
                Interval = card.Interval,
                Repetitions = card.Repetitions,
                NextReviewAt = card.NextReviewAt,
                IsLearning = card.IsLearning,
                CurrentLearningStepIndex = card.CurrentLearningStepIndex,
                HasEverGraduated = card.HasEverGraduated,
                IsSuspended = card.IsSuspended,
                Stability = card.Stability,
                Difficulty = card.Difficulty,
                Lapses = card.Lapses,
                Retrievability = scheduler.Retrievability(snapshot, now),
                NextIntervals = PreviewSeconds(scheduler, snapshot, now),
            };
        }

        private static SrsDueCardDto ToDueCardDto(
            SrsCardReview card,
            IEnumerable<SrsPhrase> phrases,
            int unknownWordsInPhrase,
            int? primaryExamplePhraseId,
            string? clozeSentence,
            SrsScheduler scheduler,
            DateTime now,
            SrsExampleSentenceDisplay? exampleSentenceDisplay)
        {
            var snapshot = card.ToSnapshot(estimateMissingState: true);
            return new SrsDueCardDto
            {
                SrsCardReviewId = card.SrsCardReviewId,
                SchedulingRevision = card.SchedulingRevision,
                WordId = card.WordId,
                Term = card.Word.Term,
                Translation = card.Word.Translation?.Translation ?? "",
                WordStatus = card.Word.Status,
                Interval = card.Interval,
                Repetitions = card.Repetitions,
                IsLearning = card.IsLearning,
                CurrentLearningStepIndex = card.CurrentLearningStepIndex,
                HasEverGraduated = card.HasEverGraduated,
                IsSuspended = card.IsSuspended,
                Flag = card.Flag,
                Tags = card.Tags,
                NextReviewAt = card.NextReviewAt,
                Stability = card.Stability,
                Difficulty = card.Difficulty,
                Lapses = card.Lapses,
                Retrievability = scheduler.Retrievability(snapshot, now),
                NextIntervals = PreviewSeconds(scheduler, snapshot, now),
                SelectedExamplePhraseId = card.SelectedExamplePhraseId,
                PrimaryExamplePhraseId = primaryExamplePhraseId,
                Phrases = phrases.Select(ToPhraseDto).ToList(),
                UnknownWordsInPhrase = unknownWordsInPhrase,
                ExampleSentenceDisplay = exampleSentenceDisplay,
                ClozeSentence = clozeSentence
            };
        }

        private static List<long> PreviewSeconds(SrsScheduler scheduler, SrsCardSnapshot snapshot, DateTime now) =>
            scheduler.PreviewIntervals(snapshot, now).Select(t => (long)Math.Round(t.TotalSeconds)).ToList();

        // GET: api/srs/stories?languageId=1
        [HttpGet("stories")]
        public async Task<ActionResult<List<SrsStoryListDto>>> GetStories([FromQuery] int? languageId = null)
        {
            var userId = GetUserId();

            var query = _context.Texts
                .AsNoTracking()
                .Where(t => t.UserId == userId && t.Tag == "srs-story");

            if (languageId.HasValue)
                query = query.Where(t => t.LanguageId == languageId.Value);

            var stories = await query
                .Include(t => t.Language)
                .OrderByDescending(t => t.CreatedAt)
                .Take(20)
                .Select(t => new SrsStoryListDto
                {
                    TextId = t.TextId,
                    Title = t.Title,
                    LanguageName = t.Language.Name,
                    CreatedAt = t.CreatedAt,
                    ContentPreview = t.Content.Length > 120 ? t.Content.Substring(0, 120) + "…" : t.Content
                })
                .ToListAsync();

            return stories;
        }

        // GET: api/srs/analytics?languageId=1&timezoneOffsetMinutes=120
        [HttpGet("analytics")]
        public async Task<ActionResult<SrsAnalyticsDto>> GetAnalytics(
            [FromQuery] int? languageId = null,
            [FromQuery] int timezoneOffsetMinutes = 0)
        {
            var userId = GetUserId();
            var now = UtcNow;
            var thirtyDaysAgo = now.AddDays(-30);
            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            var dayOptions = DayContext(settings, timezoneOffsetMinutes, now).Options;
            string UserDate(DateTime t) => dayOptions.StudyDay(t)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // Review logs of the last 30 days, filtered and projected in the database
            // (reading credit is not a review).
            var logQuery = _context.SrsReviewLogs
                .AsNoTracking()
                .Where(log => log.UserId == userId && log.ReviewedAt >= thirtyDaysAgo && log.Kind != (int)SrsReviewKind.Reading);
            if (languageId.HasValue)
                logQuery = logQuery.Where(log => log.SrsCardReview.Word.LanguageId == languageId.Value);

            var recentLogs = await logQuery
                .Select(log => new
                {
                    log.SrsCardReviewId,
                    log.ReviewedAt,
                    log.Grade,
                    log.Kind,
                    log.OldInterval,
                    log.NewInterval,
                    WordStatus = log.SrsCardReview.Word.Status,
                })
                .ToListAsync();

            // Retention counts only graduated cards coming due (true retention); Hard is a pass.
            var retentionLogs = recentLogs.Where(log => log.Kind == (int)SrsReviewKind.Review).ToList();
            static double Rate(int passed, int total) => total > 0 ? Math.Round((double)passed / total * 100, 1) : 0;

            // 1. Retention by word status
            var retentionByStatus = retentionLogs
                .GroupBy(log => log.WordStatus)
                .Select(g => new RetentionByStatusDto
                {
                    Status = g.Key,
                    TotalReviews = g.Count(),
                    GoodReviews = g.Count(l => l.Grade >= 1),
                    RetentionRate = Rate(g.Count(l => l.Grade >= 1), g.Count())
                })
                .OrderBy(r => r.Status)
                .ToList();

            // 2. Accuracy trend (daily true retention for the last 30 days)
            var accuracyTrend = retentionLogs
                .GroupBy(log => UserDate(log.ReviewedAt))
                .Select(g => new AccuracyTrendDto
                {
                    Date = g.Key,
                    TotalReviews = g.Count(),
                    GoodReviews = g.Count(l => l.Grade >= 1),
                    RetentionRate = Rate(g.Count(l => l.Grade >= 1), g.Count())
                })
                .OrderBy(a => a.Date)
                .ToList();

            // 3. Grade distribution
            var gradeDistribution = recentLogs
                .GroupBy(log => log.Grade)
                .Select(g => new GradeDistributionDto { Grade = g.Key, Count = g.Count() })
                .OrderBy(g => g.Grade)
                .ToList();

            // 4. Reviews per day (last 30 days)
            var reviewsPerDay = recentLogs
                .GroupBy(log => UserDate(log.ReviewedAt))
                .Select(g => new ReviewsPerDayDto
                {
                    Date = g.Key,
                    Count = g.Count()
                })
                .OrderBy(r => r.Date)
                .ToList();

            // 5. Leeches: cards forgotten again and again, by their lifetime lapse count.
            // Listed from half the leech threshold on, so trouble shows before it trips.
            int leechThreshold = SrsLeeches.Threshold(settings);
            int listFrom = Math.Max(2, (leechThreshold > 0 ? leechThreshold : SrsLeeches.DefaultThreshold) / 2);
            var leechQuery = _context.SrsCardReviews
                .AsNoTracking()
                .Where(scr => scr.UserId == userId && !scr.IsRemoved && scr.Lapses >= listFrom);
            if (languageId.HasValue)
                leechQuery = leechQuery.Where(scr => scr.Word.LanguageId == languageId.Value);
            var leechCards = await leechQuery
                .OrderByDescending(scr => scr.Lapses)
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
                .ToListAsync();

            // 6. Cards that crossed into mature (interval of 21+ days) in the last 7 days
            var weekAgo = now.AddDays(-7);
            var maturedThisWeek = recentLogs
                .Where(log => log.ReviewedAt >= weekAgo
                    && log.OldInterval < SrsSchedulerSettings.MatureIntervalDays
                    && log.NewInterval >= SrsSchedulerSettings.MatureIntervalDays)
                .Select(log => log.SrsCardReviewId)
                .Distinct()
                .Count();

            return new SrsAnalyticsDto
            {
                RetentionByStatus = retentionByStatus,
                AccuracyTrend = accuracyTrend,
                GradeDistribution = gradeDistribution,
                ReviewsPerDay = reviewsPerDay,
                LeechCards = leechCards,
                LeechThreshold = leechThreshold,
                CardsMaturedThisWeek = maturedThisWeek,
                TotalReviewsLast30Days = recentLogs.Count,
                AvgReviewsPerDay = recentLogs.Count > 0 ? Math.Round((double)recentLogs.Count / 30, 1) : 0
            };
        }

        // POST: api/srs/story-generate
        [HttpPost("story-generate")]
        public async Task<ActionResult<SrsStoryGenerateResponse>> GenerateStoryFromDueWords(
            [FromBody] SrsStoryGenerateRequest request,
            [FromQuery] int timezoneOffsetMinutes = 0)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            var userId = GetUserId();
            var now = UtcNow;

            var settings = await _context.UserSettings.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            var day = DayContext(settings, timezoneOffsetMinutes, now);
            string reviewOrder = string.IsNullOrWhiteSpace(settings?.SrsReviewOrder)
                ? "mix"
                : settings!.SrsReviewOrder;
            string newCardOrder = SrsQueuePolicy.NormalizeNewCardOrder(settings?.SrsNewCardOrder);

            var baseQuery = AvailableCards(userId, now, request.LanguageId).Where(await DueFilterAsync(userId, day));
            var budgets = await LoadDeckBudgetsAsync(userId, request.LanguageId, settings, day, baseQuery);
            var budget = budgets[request.LanguageId];
            int remainingNew = budget.RemainingNew;
            int remainingReviews = budget.RemainingReviews;

            if (!string.IsNullOrEmpty(request.Status))
            {
                var statusList = request.Status.Split(',').Select(s => s.Trim()).Where(s => int.TryParse(s, out _)).Select(int.Parse).ToList();
                if (statusList.Any()) baseQuery = baseQuery.Where(scr => statusList.Contains(scr.Word.Status));
            }

            var cardType = (request.CardType ?? "all").Trim().ToLowerInvariant();

            // One micro-context per due card; cap directly at MaxWords (no pool/AI selection step).
            int poolSize = request.MaxWords;

            List<SrsCardReview> newCards = cardType == "review" || budget.ReviewableNew == 0 ? []
                : await SelectNewCardsAsync(baseQuery, userId, newCardOrder, now, Math.Min(poolSize, remainingNew));
            List<SrsCardReview> learningCards = cardType == "new" || budget.Due.Learning == 0 ? []
                : await SelectLearningCardsAsync(baseQuery, poolSize);
            List<SrsCardReview> reviewCards = cardType == "new" || budget.ReviewableReviews == 0 ? []
                : await SelectReviewCardsAsync(baseQuery, Math.Min(poolSize, remainingReviews));
            var allDueCards = MergeByReviewOrder(reviewOrder, learningCards, newCards, reviewCards)
                .Take(poolSize).ToList();

            if (!allDueCards.Any())
                return Ok(new SrsStoryGenerateResponse { MicroContexts = new(), RemainingNewBudget = remainingNew, RemainingReviewBudget = remainingReviews });

            // 3. Build target words list
            var targetWords = allDueCards.Select(card => new SrsStoryWordDto
            {
                SrsCardReviewId = card.SrsCardReviewId,
                SchedulingRevision = card.SchedulingRevision,
                WordId = card.WordId,
                Term = card.Word.Term,
                Translation = card.Word.Translation?.Translation ?? "",
                WordStatus = card.Word.Status,
                Interval = card.Interval,
                Repetitions = card.Repetitions,
                IsLearning = card.IsLearning,
                CurrentLearningStepIndex = card.CurrentLearningStepIndex,
                HasEverGraduated = card.HasEverGraduated
            }).ToList();

            // 4. Build prompt
            var language = await _context.Languages.AsNoTracking()
                .FirstOrDefaultAsync(l => l.LanguageId == request.LanguageId);
            var languageName = language?.Name ?? "the target language";

            // Auto-compute level based on word status mix
            var avgStatus = targetWords.Average(w => w.WordStatus);
            var level = avgStatus <= 2.0 ? "beginner" : avgStatus <= 3.5 ? "intermediate" : "advanced";

            var wordList = string.Join("\n", targetWords.Select(w => $"- {w.Term} ({w.Translation})"));

            // Existing vocabulary prompts use {wordList} to receive the due words.
            var customPrompt = settings?.CustomStoryPrompt;
            var vocabularyPrompt = customPrompt?.Contains("{wordList}", StringComparison.Ordinal) == true
                ? customPrompt
                : null;
            var promptVars = new Dictionary<string, string?>
            {
                ["language"] = languageName,
                ["level"] = level,
                ["wordList"] = wordList
            };
            var prompt = AiTaskConfig.ResolvePromptOrDefault(
                vocabularyPrompt, AiPromptTemplates.VocabularyPractice, promptVars);

            // 5. Generate using user's configured AI provider
            string rawResponse;
            try
            {
                var storyService = await _storyGenerationServiceFactory.GetServiceForUserAsync(userId);
                rawResponse = await storyService.GenerateStoryAsync(prompt, maxOutputTokens: 20000);
            }
            catch (TranslationProviderNotConfiguredException ex)
            {
                return BadRequest(new { message = ex.Message });
            }

            // 6. Parse JSON micro-context array
            var parsed = SrsStoryResponseParser.ParseMicroContexts(rawResponse);

            // Match each parsed entry back to a target card by exact term (case-insensitive).
            // GroupBy + First defends against duplicate-term rows in the user's vocab
            // (same crash class as the one CountUnknownWordsInSentence hit on /api/srs/due).
            var targetByTerm = targetWords
                .GroupBy(t => t.Term.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => g.First());
            var seenWordIds = new HashSet<int>();
            var microContexts = new List<SrsMicroContextDto>();
            foreach (var mc in parsed)
            {
                if (!targetByTerm.TryGetValue(mc.Term.Trim().ToLowerInvariant(), out var tw)) continue;
                if (!seenWordIds.Add(tw.WordId)) continue;
                microContexts.Add(new SrsMicroContextDto
                {
                    SrsCardReviewId = tw.SrsCardReviewId,
                    SchedulingRevision = tw.SchedulingRevision,
                    WordId = tw.WordId,
                    Term = tw.Term,
                    Translation = tw.Translation,
                    Context = mc.Context,
                    UsedForm = string.IsNullOrWhiteSpace(mc.UsedForm) ? tw.Term : mc.UsedForm,
                    WordStatus = tw.WordStatus
                });
            }

            // Nothing usable: the reply wasn't a JSON array of contexts (a provider error, a custom
            // prompt asking for prose), or none of its terms is a due word. Saving it anyway left an
            // empty srs-story text behind, and the empty list didn't tell the user what went wrong.
            if (microContexts.Count == 0)
                return MicroContextFailure(rawResponse);

            // 7. Save concatenated contexts as a Text record so saved-from-lookup words have a TextId.
            var combined = string.Join("\n\n", microContexts.Select(m => $"**{m.Term}** — {m.Context}"));
            var storyTextRecord = new Text
            {
                Title = $"SRS Micro-Contexts — {now:yyyy-MM-dd HH:mm}",
                Content = combined,
                LanguageId = request.LanguageId,
                UserId = userId,
                Tag = "srs-story",
                CreatedAt = now
            };
            _context.Texts.Add(storyTextRecord);
            await _context.SaveChangesAsync();

            return Ok(new SrsStoryGenerateResponse
            {
                MicroContexts = microContexts,
                TextId = storyTextRecord.TextId,
                LanguageCode = language?.Code ?? "",
                RemainingNewBudget = remainingNew,
                RemainingReviewBudget = remainingReviews
            });
        }

        /// <summary>
        /// The error for a micro-context reply with nothing usable in it. Story services return
        /// provider failures as text ("Story generation error: ...") instead of throwing; those
        /// map to 429/502 as in SummarizationController. Anything else is a reply we couldn't read.
        /// </summary>
        private ObjectResult MicroContextFailure(string? rawResponse)
        {
            var reply = rawResponse?.Trim() ?? "";
            if (reply.StartsWith("Story generation error:", StringComparison.Ordinal)
                || reply.StartsWith("Story generation failed:", StringComparison.Ordinal))
            {
                if (reply.Contains("TooManyRequests", StringComparison.Ordinal))
                    return StatusCode(StatusCodes.Status429TooManyRequests, new { Message = "Provider rate limit reached. Try again in a few seconds." });
                return StatusCode(StatusCodes.Status502BadGateway, new { Message = reply });
            }

            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                Message = "The AI reply couldn't be read as micro-contexts for your due words. " +
                          "Try again, or check your AI provider and its story generation prompt in Settings."
            });
        }

        private Guid GetUserId()
        {
            var userIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                throw new UnauthorizedAccessException("User ID not found in token");
            }
            return userId;
        }

        private const int TextWordStatsChunkSizeDefault = 500;
        private const int TextWordStatsChunkSizePostgres = 5000;

        private sealed record DueCardMetadata(
            Dictionary<int, List<SrsPhrase>> PhrasesByWordId,
            Dictionary<int, (int? PhraseId, string? Cloze)> Prompts,
            Dictionary<int, int> UnknownCounts);

        private static IQueryable<SrsCardReview> ApplyStatusFilter(IQueryable<SrsCardReview> query, string? status)
        {
            if (string.IsNullOrEmpty(status)) return query;
            var statusList = status.Split(',').Select(s => s.Trim()).Where(s => int.TryParse(s, out _)).Select(int.Parse).Distinct().ToList();
            return statusList.Any() ? query.Where(scr => statusList.Contains(scr.Word.Status)) : query;
        }

        private async Task<DueCardMetadata> HydrateDueCardMetadataAsync(
            Guid userId,
            List<SrsCardReview> cards,
            bool emitClozeSentence,
            CancellationToken cancellationToken = default,
            SrsUnknownWordCounter? wordCounter = null,
            bool countUnknownWords = true)
        {
            var cardWordIds = cards.Select(c => c.WordId).Distinct().ToList();
            var phrases = await _context.SrsPhrases
                .AsNoTracking()
                .Where(sp => sp.UserId == userId && cardWordIds.Contains(sp.WordId))
                .ToListAsync(cancellationToken);
            var phrasesByWordId = phrases
                .GroupBy(p => p.WordId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.SrsPhraseId).ToList());

            // Read the source profile without loading the lesson body. Manual phrases and
            // examples without their original source can still use the card's language.
            var cardLanguageIds = cards.Select(c => c.Word.LanguageId).Distinct().ToList();
            var cardLanguages = await _context.Languages.AsNoTracking()
                .Where(l => cardLanguageIds.Contains(l.LanguageId))
                .ToDictionaryAsync(l => l.LanguageId, cancellationToken);
            var sourceIds = phrases.Where(p => p.TextId.HasValue).Select(p => p.TextId.GetValueOrDefault()).Distinct().ToList();
            var sources = await _context.Texts.AsNoTracking()
                .Where(t => t.UserId == userId && sourceIds.Contains(t.TextId))
                .Select(t => new { t.TextId, t.LanguageId, t.SegmentationProfile })
                .ToDictionaryAsync(t => t.TextId, cancellationToken);

            Language? MinedSourceLanguage(SrsPhrase phrase, int languageId)
            {
                if (phrase.TextId is not int id || !sources.TryGetValue(id, out var source) || source.LanguageId != languageId)
                    return null;
                return Tokenizer.ForTextProfile(cardLanguages.GetValueOrDefault(languageId), source.SegmentationProfile);
            }

            var examples = new List<SrsUnknownWordCounter.Sentence>();
            var prompts = new Dictionary<int, (int? PhraseId, string? Cloze)>();
            foreach (var card in cards)
            {
                if (card.ExampleSentenceDisabled || !phrasesByWordId.TryGetValue(card.WordId, out var cardPhrases)) continue;
                var languageIdForCard = card.Word.LanguageId;
                var cardLanguage = cardLanguages.GetValueOrDefault(languageIdForCard);
                var primary = PlacePrimaryExampleFirst(card, cardPhrases, cardLanguage,
                    phrase => MinedSourceLanguage(phrase, languageIdForCard), emitClozeSentence, out var cloze);
                if (primary == null) continue;
                prompts[card.SrsCardReviewId] = (primary.SrsPhraseId, cloze);
                if (countUnknownWords)
                    examples.Add(new SrsUnknownWordCounter.Sentence(card.SrsCardReviewId, card.WordId, languageIdForCard,
                        primary.Sentence, MinedSourceLanguage(primary, languageIdForCard)));
            }
            var unknownCounts = countUnknownWords
                ? await (wordCounter ?? new SrsUnknownWordCounter(_context, userId))
                    .CountAsync(examples, cardLanguages, cancellationToken)
                : [];

            return new DueCardMetadata(phrasesByWordId, prompts, unknownCounts);
        }

        private static SrsDueCardDto MapDueCard(
            SrsCardReview card,
            DueCardMetadata metadata,
            SrsScheduler scheduler,
            DateTime now,
            SrsExampleSentenceDisplay? exampleSentenceDisplay)
        {
            var cardPhrases = card.ExampleSentenceDisabled
                ? new List<SrsPhrase>()
                : metadata.PhrasesByWordId.GetValueOrDefault(card.WordId) ?? new List<SrsPhrase>();
            int unknownWordsInBestPhrase = metadata.UnknownCounts.GetValueOrDefault(card.SrsCardReviewId);
            var (phraseId, cloze) = metadata.Prompts.GetValueOrDefault(card.SrsCardReviewId);
            return ToDueCardDto(card, cardPhrases, unknownWordsInBestPhrase,
                phraseId, cloze, scheduler, now, exampleSentenceDisplay);
        }

        private async Task<SrsDueCardDto?> FindReplacementNewCardAsync(
            Guid userId,
            int languageId,
            int suspendedCardId,
            SrsSuspendRequestDto request,
            int timezoneOffsetMinutes,
            DateTime now,
            CancellationToken cancellationToken = default)
        {
            if (!await IsValidNamedDeckScopeAsync(userId, languageId, request.DeckId, cancellationToken)) return null;
            var settings = await _context.UserSettings.AsNoTracking()
                .FirstOrDefaultAsync(u => u.UserId == userId, cancellationToken);
            var day = DayContext(settings, timezoneOffsetMinutes, now);
            var baseQuery = AvailableCards(userId, now, languageId).Where(await DueFilterAsync(userId, day, cancellationToken));
            var budgets = await LoadDeckBudgetsAsync(userId, languageId, settings, day, baseQuery,
                cancellationToken: cancellationToken);
            if (!budgets.TryGetValue(languageId, out var budget) || budget.ReviewableNew <= 0)
                return null;
            baseQuery = ScopeToNamedDeck(baseQuery, request.DeckId);

            var excludedIds = (request.ExcludeCardIds ?? [])
                .Where(id => id > 0 && id != suspendedCardId)
                .Distinct()
                .Take(500)
                .ToList();

            int queuedNewInDeck = excludedIds.Count == 0
                ? 0
                : await baseQuery
                    .Where(scr => excludedIds.Contains(scr.SrsCardReviewId)
                        && !scr.IsLearning && scr.LastReviewedAt == null)
                    .CountAsync(cancellationToken);
            if (queuedNewInDeck >= budget.RemainingNew)
                return null;

            var replacementQuery = baseQuery;
            if (excludedIds.Count > 0)
                replacementQuery = replacementQuery.Where(scr => !excludedIds.Contains(scr.SrsCardReviewId));
            replacementQuery = ApplyStatusFilter(replacementQuery, request.Status);
            string newCardOrder = SrsQueuePolicy.NormalizeNewCardOrder(settings?.SrsNewCardOrder);
            string cardType = NormalizeCardType(settings?.SrsCardType);
            bool emitClozeSentence = ClozeReviewEnabled && (cardType is "cloze" or "mixed");
            var scheduler = new SrsScheduler(day.Options);

            if (!request.OnlyOneTarget)
            {
                var candidates = await SelectNewCardsAsync(replacementQuery, userId, newCardOrder, now, 1,
                    cancellationToken: cancellationToken);
                if (candidates.Count == 0) return null;
                var metadata = await HydrateDueCardMetadataAsync(userId, candidates, emitClozeSentence, cancellationToken);
                return MapDueCard(candidates[0], metadata, scheduler, now, budget.ExampleSentenceDisplay);
            }

            var newWithExamples = replacementQuery.Where(scr => !scr.IsLearning && scr.LastReviewedAt == null &&
                !scr.ExampleSentenceDisabled && _context.SrsPhrases.Any(sp => sp.UserId == userId && sp.WordId == scr.WordId));

            // Rank once, then hydrate in batches. The first eligible example may be deep in the deck.
            var rankedIds = await RankNewCardIdsAsync(newWithExamples, userId, newCardOrder, now, int.MaxValue,
                cancellationToken: cancellationToken);
            var wordCounter = new SrsUnknownWordCounter(_context, userId);
            foreach (var batch in rankedIds.Chunk(200))
            {
                var candidates = await LoadRankedNewCardsAsync(newWithExamples, batch, cancellationToken);
                if (candidates.Count == 0) continue;
                var metadata = await HydrateDueCardMetadataAsync(userId, candidates, emitClozeSentence, cancellationToken, wordCounter);
                var selected = candidates.FirstOrDefault(card => metadata.UnknownCounts.GetValueOrDefault(card.SrsCardReviewId) == 1);
                if (selected != null)
                    return MapDueCard(selected, metadata, scheduler, now, budget.ExampleSentenceDisplay);
            }

            return null;
        }

        private static Task<List<SrsCardReview>> SelectLearningCardsAsync(IQueryable<SrsCardReview> query, int take) =>
            SelectCardsByDueDateAsync(query.Where(card => card.IsLearning), take);

        private static Task<List<SrsCardReview>> SelectReviewCardsAsync(IQueryable<SrsCardReview> query, int take) =>
            SelectCardsByDueDateAsync(query.Where(card => !card.IsLearning && card.LastReviewedAt != null), take);

        private static Task<List<SrsCardReview>> SelectCardsByDueDateAsync(IQueryable<SrsCardReview> query, int take) =>
            query.OrderBy(card => card.NextReviewAt)
                .ThenBy(card => card.SrsCardReviewId)
                .Take(take)
                .Include(card => card.Word)
                    .ThenInclude(word => word.Translation)
                .ToListAsync();

        private static IEnumerable<T> TakeWithinDeckLimits<T>(IEnumerable<T> candidates,
            Func<T, int> languageId, IReadOnlyDictionary<int, int> limits)
        {
            var taken = new Dictionary<int, int>();
            foreach (var card in candidates)
            {
                int deck = languageId(card);
                int count = taken.GetValueOrDefault(deck);
                if (count >= limits.GetValueOrDefault(deck)) continue;
                taken[deck] = count + 1;
                yield return card;
            }
        }

        /// <summary>
        /// Selects up to <paramref name="take"/> untouched new cards from <paramref name="filteredQuery"/>
        /// ordered by <paramref name="newCardOrder"/> (defaulting to frequent words from recent reading).
        /// </summary>
        private async Task<List<SrsCardReview>> SelectNewCardsAsync(
            IQueryable<SrsCardReview> filteredQuery,
            Guid userId,
            string newCardOrder,
            DateTime now,
            int take,
            IReadOnlyDictionary<int, int>? deckLimits = null,
            CancellationToken cancellationToken = default)
        {
            if (take <= 0 || deckLimits is { Count: 0 }) return [];

            var newOnly = filteredQuery
                .Where(scr => !scr.IsLearning && scr.LastReviewedAt == null);
            if (deckLimits != null)
            {
                var allowedDecks = deckLimits.Keys.ToArray();
                newOnly = newOnly.Where(card => allowedDecks.Contains(card.Word.LanguageId));
                if (allowedDecks.Length == 1)
                {
                    take = Math.Min(take, deckLimits[allowedDecks[0]]);
                    deckLimits = null;
                }
            }

            var normalizedOrder = SrsQueuePolicy.NormalizeNewCardOrder(newCardOrder);
            if (normalizedOrder == SrsQueuePolicy.NewCardOrder.Oldest && deckLimits == null)
            {
                return await newOnly
                    .OrderBy(scr => scr.CreatedAt)
                    .ThenBy(scr => scr.SrsCardReviewId)
                    .Take(take)
                    .Include(scr => scr.Word)
                        .ThenInclude(w => w.Translation)
                    .ToListAsync(cancellationToken);
            }

            var rankedIds = await RankNewCardIdsAsync(newOnly, userId, normalizedOrder, now, take, deckLimits, cancellationToken);
            return await LoadRankedNewCardsAsync(newOnly, rankedIds, cancellationToken);
        }

        private async Task<List<int>> RankNewCardIdsAsync(
            IQueryable<SrsCardReview> newOnly, Guid userId, string normalizedOrder, DateTime now, int take,
            IReadOnlyDictionary<int, int>? deckLimits = null, CancellationToken cancellationToken = default)
        {
            if (normalizedOrder == SrsQueuePolicy.NewCardOrder.Oldest && deckLimits == null)
            {
                return await newOnly.OrderBy(card => card.CreatedAt).ThenBy(card => card.SrsCardReviewId)
                    .Select(card => card.SrsCardReviewId).Take(take).ToListAsync(cancellationToken);
            }

            var rawCandidates = await newOnly
                .Select(scr => new
                {
                    scr.SrsCardReviewId,
                    scr.WordId,
                    scr.CreatedAt,
                    scr.Word.LanguageId,
                    WordLastManualStatusAt = scr.Word.LastManualStatusAt
                })
                .ToListAsync(cancellationToken);

            if (rawCandidates.Count == 0) return [];

            // Aggregate running-token occurrences and most recent reading access across the
            // user's real texts (excluding AI-generated srs-story practice texts and unread
            // auto-imported RSS news articles). On PostgreSQL, Contains() compiles to a single
            // ANY(@array) parameter so large batches run in one round-trip.
            int chunkSize = _context.Database.IsNpgsql()
                ? TextWordStatsChunkSizePostgres
                : TextWordStatsChunkSizeDefault;
            var textStats = new Dictionary<int, (int Occurrences, DateTime? LastAccessedAt)>();
            var wordsToRank = normalizedOrder == SrsQueuePolicy.NewCardOrder.Oldest
                ? Enumerable.Empty<int>() : rawCandidates.Select(c => c.WordId).Distinct();
            foreach (var chunk in wordsToRank.Chunk(chunkSize))
            {
                var wordIdBatch = chunk.ToList();
                var batchStats = await _context.TextWords
                    .AsNoTracking()
                    .Where(tw => wordIdBatch.Contains(tw.WordId)
                              && tw.Text != null
                              && tw.Text.UserId == userId
                              && tw.Text.Tag != "srs-story"
                              && !(tw.Text.NewsFeedId != null && tw.Text.LastAccessedAt == null))
                    .GroupBy(tw => tw.WordId)
                    .Select(g => new
                    {
                        WordId = g.Key,
                        Occurrences = g.Sum(tw => tw.OccurrenceCount),
                        LastAccessedAt = g.Max(tw => tw.Text.LastAccessedAt)
                    })
                    .ToListAsync(cancellationToken);

                foreach (var row in batchStats)
                    textStats[row.WordId] = (row.Occurrences, row.LastAccessedAt);
            }

            var candidates = rawCandidates.Select(c =>
            {
                textStats.TryGetValue(c.WordId, out var stat);
                return new SrsQueuePolicy.NewCardCandidate(
                    c.SrsCardReviewId,
                    c.WordId,
                    c.CreatedAt,
                    c.WordLastManualStatusAt,
                    stat.Occurrences,
                    stat.LastAccessedAt);
            });

            var selectedIds = SrsQueuePolicy.OrderNewCardIds(
                candidates, normalizedOrder, now, deckLimits == null ? take : rawCandidates.Count);
            if (deckLimits != null)
            {
                var languageByCard = rawCandidates.ToDictionary(card => card.SrsCardReviewId, card => card.LanguageId);
                selectedIds = TakeWithinDeckLimits(selectedIds, id => languageByCard[id], deckLimits).Take(take).ToList();
            }
            return selectedIds;
        }

        private static async Task<List<SrsCardReview>> LoadRankedNewCardsAsync(
            IQueryable<SrsCardReview> newOnly, IReadOnlyList<int> selectedIds, CancellationToken cancellationToken)
        {
            if (selectedIds.Count == 0) return [];
            // A card may have changed while its occurrence counts were being gathered.
            var selectedCards = await newOnly
                .Where(scr => selectedIds.Contains(scr.SrsCardReviewId))
                .Include(scr => scr.Word)
                    .ThenInclude(w => w.Translation)
                .ToDictionaryAsync(scr => scr.SrsCardReviewId, cancellationToken);

            var ordered = new List<SrsCardReview>(selectedIds.Count);
            foreach (var id in selectedIds)
            {
                if (selectedCards.TryGetValue(id, out var card))
                    ordered.Add(card);
            }
            return ordered;
        }

        private static List<T> MergeByReviewOrder<T>(
            string reviewOrder,
            IReadOnlyList<T> learning,
            IReadOnlyList<T> newCards,
            IReadOnlyList<T> reviews)
        {
            var result = new List<T>(learning.Count + newCards.Count + reviews.Count);
            result.AddRange(learning);
            if (reviewOrder == "new_first")
            {
                result.AddRange(newCards);
                result.AddRange(reviews);
            }
            else if (reviewOrder == "reviews_first")
            {
                result.AddRange(reviews);
                result.AddRange(newCards);
            }
            else // "mix"
            {
                int mixMax = Math.Max(newCards.Count, reviews.Count);
                for (int i = 0; i < mixMax; i++)
                {
                    if (i < newCards.Count) result.Add(newCards[i]);
                    if (i < reviews.Count) result.Add(reviews[i]);
                }
            }
            return result;
        }

        /// <summary>Defensive normalizer for UserSettings.SrsCardType. Falls back to "translation".</summary>
        internal static string NormalizeCardType(string? value)
        {
            var normalized = (value ?? "translation").Trim().ToLowerInvariant();
            return normalized is "translation" or "cloze" or "mixed" ? normalized : "translation";
        }

        /// <summary>
        /// Mask an occurrence of the answer using the vocabulary keys for the card's language.
        /// Mined examples use their source's word boundaries. Manual examples and terms
        /// containing punctuation can match at Unicode word boundaries. Return the reader's
        /// normalized display text, or null when the card needs a translation prompt.
        /// </summary>
        internal static string? BuildClozeSentence(string? sentence, string? term, Language? language = null,
            bool useReaderSpans = false)
        {
            if (string.IsNullOrEmpty(sentence) || string.IsNullOrEmpty(term)) return null;
            const string Mask = "___";
            Tokenizer.TokenizationResult? readerText = useReaderSpans ? Tokenizer.Tokenize(sentence, language) : null;
            sentence = readerText?.Processed ?? Tokenizer.NormalizeText(sentence, language);
            term = Tokenizer.NormalizeText(term, language).Trim();
            var termKey = Tokenizer.KeyFromNormalizedText(term, language);
            if (sentence.Length == 0 || termKey.Length == 0) return null;

            var range = readerText is { } parsed ? FindReaderClozeRange(parsed, term, termKey, language) : null;
            if (range == null)
            {
                // Punctuation such as "e.g." is part of some answers. Match candidates with
                // those same separators, then compare their vocabulary keys in the card's
                // language. The candidate's display length can include vocalization marks.
                var shape = string.Concat(Regex.Matches(term, @"(\w+)|\W+")
                    .Select(part => part.Groups[1].Success ? @"\w+" : Regex.Escape(part.Value)));
                foreach (Match match in Regex.Matches(sentence, $@"(?<!\w)(?=({shape})(?!\w))"))
                {
                    var candidate = match.Groups[1];
                    if (Tokenizer.KeyFromNormalizedText(candidate.Value, language) != termKey) continue;
                    range = (candidate.Index, candidate.Length);
                    break;
                }
            }
            return range is { } found ? string.Concat(sentence.AsSpan(0, found.Start), Mask,
                sentence.AsSpan(found.Start + found.Length)) : null;
        }

        private static (int Start, int Length)? FindReaderClozeRange(Tokenizer.TokenizationResult readerText,
            string term, string termKey, Language? language)
        {
            var words = readerText.Tokens.Where(token => token.IsWord).ToArray();
            var wordEnds = words.Select(word => word.End).ToHashSet();
            var korean = KoreanLookup.IsKoreanLanguageCode(language?.Code);
            foreach (var word in words)
            {
                if (Tokenizer.KeyFromNormalizedText(word.Text, language) == termKey)
                    return (word.Start, word.End - word.Start);
                var end = word.Start + term.Length;
                if (end > readerText.Processed.Length ||
                    Tokenizer.KeyFromNormalizedText(readerText.Processed[word.Start..end], language) != termKey)
                    continue;
                if (wordEnds.Contains(end)) return (word.Start, term.Length);

                // Leave an attached particle visible if the saved answer is literally
                // the start of that Korean word. Different conjugations need a different answer.
                if (korean && end < word.End && KoreanLookup.AnalyzeKoreanCandidates(word.Text)
                    .Any(candidate => candidate.DictionaryValidated && candidate.Lemma == term))
                    return (word.Start, term.Length);
            }
            return null;
        }
    }

    // --- DTOs ---

    public class SrsDueCardDto
    {
        public int SrsCardReviewId { get; set; }
        public int SchedulingRevision { get; set; }
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public int WordStatus { get; set; }
        public int Interval { get; set; }
        public int Repetitions { get; set; }
        public bool IsLearning { get; set; }
        public int CurrentLearningStepIndex { get; set; }
        public bool HasEverGraduated { get; set; }
        public bool IsSuspended { get; set; }
        public DateTime NextReviewAt { get; set; }

        // FSRS memory state. Null for a card that has never been reviewed.
        public double? Stability { get; set; }
        public double? Difficulty { get; set; }
        public double? Retrievability { get; set; }
        public int Lapses { get; set; }

        /// <summary>Interval each grade (Again, Hard, Good, Easy) would give, in seconds.</summary>
        public List<long> NextIntervals { get; set; } = new();
        public int Flag { get; set; }
        public string? Tags { get; set; }
        public int? SelectedExamplePhraseId { get; set; }
        public int? PrimaryExamplePhraseId { get; set; }
        public List<SrsPhraseDto> Phrases { get; set; } = new();
        public int UnknownWordsInPhrase { get; set; }
        public SrsExampleSentenceDisplay? ExampleSentenceDisplay { get; set; }

        // Null when the user's SrsCardType setting is "translation" (default), or when
        // the card has no mined phrase, or when the term doesn't appear in the chosen
        // phrase. Otherwise: the mined sentence with the first case-insensitive
        // occurrence of Term replaced by "___".
        public string? ClozeSentence { get; set; }
    }

    public class SrsPhraseDto
    {
        public int SrsPhraseId { get; set; }
        public string Sentence { get; set; } = string.Empty;
        public string? TextTitle { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class SrsReviewSubmitDto
    {
        [Required]
        public int SrsCardReviewId { get; set; }

        [Required]
        [Range(0, 3)]
        public int Grade { get; set; } // 0=Again, 1=Hard, 2=Good, 3=Easy

        [Range(0, int.MaxValue)]
        public int? SchedulingRevision { get; set; }

        /// <summary>Idempotency key; a replay with the same key returns the first result.</summary>
        [StringLength(64)]
        public string? ClientEventId { get; set; }

        /// <summary>When the review actually happened (offline replays). Defaults to now.</summary>
        public DateTime? ReviewedAt { get; set; }

        /// <summary>
        /// Active foreground review duration in milliseconds (clamped server-side to [0, 60000]).
        /// Intentionally unbounded by [Range] so offline replays never trigger a terminal 400.
        /// </summary>
        public int? DurationMs { get; set; }
    }

    public class SrsReviewResultDto
    {
        public int SrsCardReviewId { get; set; }
        public int SrsReviewLogId { get; set; }
        public int Interval { get; set; }
        public int Repetitions { get; set; }
        public DateTime NextReviewAt { get; set; }
        public bool IsLearning { get; set; }
        public int CurrentLearningStepIndex { get; set; }
        public bool HasEverGraduated { get; set; }
        public double? Stability { get; set; }
        public double? Difficulty { get; set; }
        public double? Retrievability { get; set; }
        public int Lapses { get; set; }
        public List<long> NextIntervals { get; set; } = new();

        public bool IsSuspended { get; set; }

        /// <summary>Set when this review moved the word's reader status (word-status sync).</summary>
        public SrsWordStatusChangeDto? WordStatusChange { get; set; }

        /// <summary>True when this lapse made the card a leech (tagged, and suspended if so configured).</summary>
        public bool BecameLeech { get; set; }
    }

    public class SrsWordStatusChangeDto
    {
        public int From { get; set; }
        public int To { get; set; }
    }

    public class SrsUndoDto
    {
        public int? SrsReviewLogId { get; set; }

        /// <summary>The idempotency key the review was submitted with (used when the log id is unknown).</summary>
        [StringLength(64)]
        public string? ClientEventId { get; set; }
    }

    public class SrsMineDto
    {
        [Required]
        public int WordId { get; set; }

        [Required]
        public string Sentence { get; set; } = string.Empty;

        public int? TextId { get; set; }
        public string? TextTitle { get; set; }
    }

    public class SrsDeckSettingsUpdateDto
    {
        [Range(0, 9999)]
        public int? MaxNewCards { get; set; }

        [Range(1, 9999)]
        public int? MaxReviews { get; set; }

        public bool? NewCardsIgnoreReviewLimit { get; set; }

        public SrsExampleSentenceDisplay? ExampleSentenceDisplay { get; set; }

        [Range(0, 9999)]
        public int? TodayMaxNewCards { get; set; }

        [Range(1, 9999)]
        public int? TodayMaxReviews { get; set; }

        /// <summary>The SRS day returned by GET, required when saving a today-only limit.</summary>
        public DateOnly? StudyDay { get; set; }
    }

    public class SrsDeckSettingsDto
    {
        public DateOnly StudyDay { get; set; }
        public int DefaultMaxNewCards { get; set; }
        public int DefaultMaxReviews { get; set; }
        public bool DefaultNewCardsIgnoreReviewLimit { get; set; }
        public SrsExampleSentenceDisplay DefaultExampleSentenceDisplay { get; set; }
        public int? MaxNewCards { get; set; }
        public int? MaxReviews { get; set; }
        public bool? NewCardsIgnoreReviewLimit { get; set; }
        public SrsExampleSentenceDisplay? ExampleSentenceDisplay { get; set; }
        public int? TodayMaxNewCards { get; set; }
        public int? TodayMaxReviews { get; set; }
    }

    public class SrsStatsDto
    {
        public int DueCount { get; set; }
        public int ReviewableCount { get; set; }
        /// <summary>Learning and relearning cards due now or within the learn-ahead window.</summary>
        public int DueLearningCount { get; set; }
        /// <summary>Total graduated review cards due today before applying the daily review cap.</summary>
        public int DueReviewCount { get; set; }
        /// <summary>Total untouched new cards waiting in the backlog.</summary>
        public int DueNewCount { get; set; }
        /// <summary>Scheduled reviews available today after applying the daily review cap.</summary>
        public int ReviewableReviewCount { get; set; }
        /// <summary>New cards available to introduce today after daily limits and review-limit guardrails.</summary>
        public int ReviewableNewCount { get; set; }
        /// <summary>True when at least one included deck has new cards paused by its review limit.</summary>
        public bool NewCardsPausedByReviewLimit { get; set; }
        public int TotalCards { get; set; }
        public int NewCards { get; set; }
        /// <summary>Cards on a (re)learning step.</summary>
        public int LearningCards { get; set; }
        /// <summary>Graduated cards with an interval under 21 days.</summary>
        public int YoungCards { get; set; }
        public int MatureCards { get; set; }
        public int TotalPhrases { get; set; }
        public int ReviewedToday { get; set; }
        
        /// <summary>Effective new-card limit, summed across included decks when no language is selected.</summary>
        public int MaxNewCards { get; set; }
        /// <summary>Effective review limit, summed across included decks when no language is selected.</summary>
        public int MaxReviews { get; set; }
        public int StudiedNewCardsToday { get; set; }
        public int StudiedReviewsToday { get; set; }

        public int CurrentStreak { get; set; }
        public int LongestStreak { get; set; }
        /// <summary>True retention over 30 days: graduated cards remembered (Hard/Good/Easy) when due.</summary>
        public double RetentionRate { get; set; }

        /// <summary>Manually or leech-suspended cards (excludes status-suspended Ignored/Known).</summary>
        public int SuspendedCards { get; set; }
        /// <summary>Cards suspended because their word is Ignored or retired Known.</summary>
        public int StatusSuspendedCards { get; set; }
        /// <summary>Active non-suspended cards currently buried past now.</summary>
        public int BuriedCards { get; set; }
        public double DesiredRetention { get; set; }
        /// <summary>Total non-Reading review log presses on the current SRS study day.</summary>
        public int ReviewsTodayCount { get; set; }
        public long TodayDurationMs { get; set; }
        public int TodayTimedReviewsCount { get; set; }
        public double? AvgReviewDurationMs30d { get; set; }
        public int TimedReviewsCount30d { get; set; }
    }

    public class SrsReviewLogDto
    {
        public int SrsReviewLogId { get; set; }
        public int SrsCardReviewId { get; set; }
        public int Grade { get; set; }
        public DateTime ReviewedAt { get; set; }
    }

    public class SrsForecastDto
    {
        public string Date { get; set; } = string.Empty;
        public int Count { get; set; }
        public int OverdueCount { get; set; }
        public int LearningCount { get; set; }
        public int YoungCount { get; set; }
        public int MatureCount { get; set; }
        public int CumulativeCount { get; set; }
    }

    public class SrsCardPatchDto
    {
        public int? Flag { get; set; }
        public string? Tags { get; set; }
        public List<string>? AddTags { get; set; }
        public List<string>? RemoveTags { get; set; }
    }

    public class SrsCardPatchResultDto
    {
        public int Flag { get; set; }
        public string? Tags { get; set; }
        public bool IsLeech { get; set; }
    }

    public class SrsHeatmapDto
    {
        public string Date { get; set; } = string.Empty;
        public int ReviewCount { get; set; }
    }

    // --- Analytics DTOs ---
    public class SrsAnalyticsDto
    {
        public List<RetentionByStatusDto> RetentionByStatus { get; set; } = new();
        public List<AccuracyTrendDto> AccuracyTrend { get; set; } = new();
        public List<GradeDistributionDto> GradeDistribution { get; set; } = new();
        public List<ReviewsPerDayDto> ReviewsPerDay { get; set; } = new();
        public List<LeechCardDto> LeechCards { get; set; } = new();
        /// <summary>Lapses that make a card a leech (0 = detection off).</summary>
        public int LeechThreshold { get; set; }
        public int CardsMaturedThisWeek { get; set; }
        public int TotalReviewsLast30Days { get; set; }
        public double AvgReviewsPerDay { get; set; }
    }

    public class RetentionByStatusDto
    {
        public int Status { get; set; }
        public int TotalReviews { get; set; }
        public int GoodReviews { get; set; }
        public double RetentionRate { get; set; }
    }

    public class AccuracyTrendDto
    {
        public string Date { get; set; } = string.Empty;
        public int TotalReviews { get; set; }
        public int GoodReviews { get; set; }
        public double RetentionRate { get; set; }
    }

    public class GradeDistributionDto
    {
        public int Grade { get; set; }
        public int Count { get; set; }
    }

    public class ReviewsPerDayDto
    {
        public string Date { get; set; } = string.Empty;
        public int Count { get; set; }
    }

    public class LeechCardDto
    {
        public int SrsCardReviewId { get; set; }
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public int LapseCount { get; set; }
        public int WordStatus { get; set; }
        public double? Difficulty { get; set; }
        public bool IsSuspended { get; set; }
    }

    public class SrsSuspendRequestDto
    {
        public bool ReplaceNew { get; set; }
        public int? DeckId { get; set; }

        [StringLength(32)]
        public string? Status { get; set; }

        public bool OnlyOneTarget { get; set; }

        [MaxLength(500)]
        public List<int>? ExcludeCardIds { get; set; }
    }

    public class SrsSuspendResultDto
    {
        public string Message { get; set; } = "Card suspended.";
        public SrsDueCardDto? ReplacementCard { get; set; }
    }

    public class SrsSuspendedCardDto
    {
        public int SrsCardReviewId { get; set; }
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public int WordStatus { get; set; }
        // "manual" or "leech" (see SrsSuspendReasons).
        public string? SuspendReason { get; set; }
        public int Lapses { get; set; }
    }

    public class SrsStoryListDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string LanguageName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public string ContentPreview { get; set; } = string.Empty;
    }

    public class SrsStoryGenerateRequest
    {
        [Required]
        public int LanguageId { get; set; }

        [Range(1, 50)]
        public int MaxWords { get; set; } = 15;

        public string? Status { get; set; }

        [StringLength(10)]
        public string? CardType { get; set; } // "new", "review", "all" (default)
    }

    public class SrsStoryGenerateResponse
    {
        public List<SrsMicroContextDto> MicroContexts { get; set; } = new();
        public int TextId { get; set; }
        public string LanguageCode { get; set; } = string.Empty;
        public int RemainingNewBudget { get; set; }
        public int RemainingReviewBudget { get; set; }
    }

    public class SrsStoryWordDto
    {
        public int SrsCardReviewId { get; set; }
        public int SchedulingRevision { get; set; }
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public int WordStatus { get; set; }
        public int Interval { get; set; }
        public int Repetitions { get; set; }
        public bool IsLearning { get; set; }
        public int CurrentLearningStepIndex { get; set; }
        public bool HasEverGraduated { get; set; }
    }

    public class SrsMicroContextDto
    {
        public int SrsCardReviewId { get; set; }
        public int SchedulingRevision { get; set; }
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public string Context { get; set; } = string.Empty;
        /// <summary>
        /// The actual inflected form the AI used inside the context (e.g. "lembrei-me" when
        /// the dictionary term is "lembrar"). Guaranteed by the parser to be a substring of
        /// <see cref="Context"/> (case-insensitive); falls back to <see cref="Term"/> when
        /// the model didn't supply one or the supplied value didn't validate.
        /// </summary>
        public string UsedForm { get; set; } = string.Empty;
        public int WordStatus { get; set; }
    }
}
