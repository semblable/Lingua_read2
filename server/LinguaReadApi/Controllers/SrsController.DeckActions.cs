using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    public const int MaxBulkCardIds = 500;
    private const int DefaultTermPageSize = 20;
    private const int MaxTermPageSize = 50;

    // GET: api/srs/decks/{languageId}/terms?search=...&onlyWithoutCard=false&page=1&pageSize=20
    [HttpGet("decks/{languageId}/terms")]
    public async Task<ActionResult<SrsDeckSavedTermsPageDto>> GetDeckSavedTerms(
        int languageId,
        [FromQuery] string? search = null,
        [FromQuery] bool onlyWithoutCard = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultTermPageSize,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var languageExists = await _context.Languages
            .AsNoTracking()
            .AnyAsync(l => l.LanguageId == languageId, cancellationToken);
        if (!languageExists) return NotFound();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize <= 0 ? DefaultTermPageSize : pageSize, 1, MaxTermPageSize);

        var query = _context.Words
            .AsNoTracking()
            .Where(w => w.UserId == userId && w.LanguageId == languageId && w.Status > 0);

        if (!string.IsNullOrWhiteSpace(search))
            query = WordsController.WhereTermOrTranslationContains(query, search.Trim());

        if (onlyWithoutCard)
        {
            query = query.Where(w =>
                !_context.SrsCardReviews.Any(c => c.UserId == userId && c.WordId == w.WordId));
        }

        int totalCount = await query.CountAsync(cancellationToken);
        int totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / pageSize);
        long offset = (long)(page - 1) * pageSize;

        var items = offset >= totalCount
            ? []
            : await query
                .OrderBy(w => w.Term)
                .ThenBy(w => w.WordId)
                .Skip((int)offset)
                .Take(pageSize)
                .Select(w => new SrsDeckSavedTermDto
                {
                    WordId = w.WordId,
                    Term = w.Term,
                    Translation = w.Translation != null ? w.Translation.Translation : "",
                    WordStatus = w.Status,
                    SrsCardReviewId = _context.SrsCardReviews
                        .Where(c => c.UserId == userId && c.WordId == w.WordId)
                        .Select(c => (int?)c.SrsCardReviewId)
                        .FirstOrDefault(),
                    CardIsRemoved = _context.SrsCardReviews.Any(c => c.UserId == userId && c.WordId == w.WordId && c.IsRemoved),
                    IsIgnored = w.Status == SrsCardLifecycle.StatusIgnored,
                })
                .ToListAsync(cancellationToken);

        return new SrsDeckSavedTermsPageDto
        {
            LanguageId = languageId,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            Items = items,
        };
    }

    // POST: api/srs/decks/{languageId}/cards?timezoneOffsetMinutes=0
    [HttpPost("decks/{languageId}/cards")]
    [ProducesResponseType(typeof(SrsCreateDeckCardResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(SrsCreateDeckCardResultDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<SrsCreateDeckCardResultDto>> CreateDeckCard(
        int languageId,
        [FromBody] SrsCreateDeckCardDto dto,
        [FromQuery] int timezoneOffsetMinutes = 0,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        bool hasWordId = dto.WordId.HasValue;
        bool hasTerm = !string.IsNullOrWhiteSpace(dto.Term);
        if (hasWordId == hasTerm)
            return BadRequest(new { Message = "Provide either a saved wordId or a new term." });

        if (!SrsTagHelpers.TryValidateTagEdits(dto.Tags, out var normalizedTags, out var tagsError))
            return BadRequest(new { Message = tagsError });

        var language = await _context.Languages
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.LanguageId == languageId, cancellationToken);
        if (language == null) return NotFound();

        var userId = GetUserId();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RunWithPostgresUserLockAsync(
                    userId,
                    () => CreateDeckCardCoreAsync(
                        userId, language, dto, normalizedTags, timezoneOffsetMinutes, cancellationToken));
            }
            catch (DbUpdateConcurrencyException) when (attempt < ReviewSaveAttempts)
            {
                _context.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { Message = "The term changed in another session. Try again." });
            }
            catch (DbUpdateException ex) when (attempt < ReviewSaveAttempts &&
                ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                _context.ChangeTracker.Clear();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Conflict(new { Message = "The term changed in another session. Try again." });
            }
        }
    }

    private async Task<ActionResult<SrsCreateDeckCardResultDto>> CreateDeckCardCoreAsync(
        Guid userId,
        Language language,
        SrsCreateDeckCardDto dto,
        List<string> normalizedTags,
        int timezoneOffsetMinutes,
        CancellationToken cancellationToken)
    {
        if (!await IsValidNamedDeckScopeAsync(userId, language.LanguageId, dto.DeckId, cancellationToken))
            return NotFound(new { Message = "The destination deck was not found in this language." });
        var now = UtcNow;
        var editTime = now.AddTicks(-(now.Ticks % 10));
        var settings = await _context.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);

        if (dto.WordId is int wordId)
        {
            if (!string.IsNullOrWhiteSpace(dto.Translation) || !string.IsNullOrWhiteSpace(dto.ExampleSentence))
                return BadRequest(new { Message = "Translation and example sentence cannot be supplied when adding a card from a saved wordId." });

            var word = await _context.Words
                .Include(w => w.Translation)
                .FirstOrDefaultAsync(
                    w => w.WordId == wordId && w.UserId == userId && w.LanguageId == language.LanguageId,
                    cancellationToken);
            if (word == null)
                return NotFound(new { Message = "Saved term not found in this deck." });

            var existingCard = await _context.SrsCardReviews
                .FirstOrDefaultAsync(c => c.UserId == userId && c.WordId == word.WordId, cancellationToken);
            if (existingCard != null)
            {
                int existingPhrases = await _context.SrsPhrases
                    .CountAsync(sp => sp.UserId == userId && sp.WordId == word.WordId, cancellationToken);
                return Ok(BuildCreateDeckCardResult(
                    existingCard, word, created: false, alreadyExisted: true, wordCreated: false,
                    existingPhrases, settings, timezoneOffsetMinutes, now));
            }

            if (word.Status == SrsCardLifecycle.StatusIgnored)
            {
                return BadRequest(new
                {
                    Message = "Ignored words cannot be added as flashcards. Change the word's status in the reader or Terms page first."
                });
            }

            if (word.Status == SrsCardLifecycle.StatusUnseen)
            {
                var revision = WordsController.AdvanceRevision(WordsController.LatestWordEdit(word), editTime);
                WordsController.ApplyWordEdit(word, dto.WordStatus ?? 1, new(revision, revision, null));
                _context.Entry(word).Property(w => w.LastEditedAt).IsModified = true;
            }

            var createdCard = await SrsCardLifecycle.EnsureMinedCardAsync(_context, word, settings, now);
            if (createdCard == null)
                return BadRequest(new { Message = "Could not create a flashcard for this term." });
            createdCard.NamedDeckId = dto.DeckId is > 0 ? dto.DeckId : null;

            if (normalizedTags.Count > 0)
                createdCard.Tags = SrsTagHelpers.Format(normalizedTags);

            await _context.SaveChangesAsync(cancellationToken);

            int savedPhrases = await _context.SrsPhrases
                .CountAsync(sp => sp.UserId == userId && sp.WordId == word.WordId, cancellationToken);
            return StatusCode(StatusCodes.Status201Created, BuildCreateDeckCardResult(
                createdCard, word, created: true, alreadyExisted: false, wordCreated: false,
                savedPhrases, settings, timezoneOffsetMinutes, now));
        }

        var normalizedTerm = Tokenizer.NormalizeKey(dto.Term!, language);
        if (string.IsNullOrWhiteSpace(normalizedTerm))
            return BadRequest(new { Message = "The term has no characters left after normalization." });
        if (normalizedTerm.Length > 100)
            return BadRequest(new { Message = "Term must be at most 100 characters after normalization." });

        var matchedWords = await WordsController.LoadMatchingWordsAsync(
            _context, userId, language, [normalizedTerm], cancellationToken, includeAllMatches: true);
        Word? matchedWord = null;
        if (matchedWords.Count == 1)
        {
            matchedWord = matchedWords[0];
        }
        else if (matchedWords.Count > 1)
        {
            var matchedWordIds = matchedWords.Select(w => w.WordId).ToList();
            var existingCardWordIds = (await _context.SrsCardReviews
                    .AsNoTracking()
                    .Where(c => c.UserId == userId && matchedWordIds.Contains(c.WordId))
                    .Select(c => c.WordId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            matchedWord = matchedWords
                .OrderByDescending(w => existingCardWordIds.Contains(w.WordId))
                .ThenByDescending(w => string.Equals(w.Term, normalizedTerm, StringComparison.Ordinal))
                .ThenByDescending(w => w.Status > 0)
                .ThenBy(w => w.WordId)
                .First();
        }

        if (matchedWord != null)
        {
            var existingCard = await _context.SrsCardReviews
                .FirstOrDefaultAsync(c => c.UserId == userId && c.WordId == matchedWord.WordId, cancellationToken);
            if (existingCard != null)
            {
                int existingPhrases = await _context.SrsPhrases
                    .CountAsync(sp => sp.UserId == userId && sp.WordId == matchedWord.WordId, cancellationToken);
                return Ok(BuildCreateDeckCardResult(
                    existingCard, matchedWord, created: false, alreadyExisted: true, wordCreated: false,
                    existingPhrases, settings, timezoneOffsetMinutes, now));
            }

            if (matchedWord.Status == SrsCardLifecycle.StatusIgnored)
            {
                return BadRequest(new
                {
                    Message = "Ignored words cannot be added as flashcards. Change the word's status in the reader or Terms page first."
                });
            }
        }

        string? validatedSentence = null;
        if (!string.IsNullOrWhiteSpace(dto.ExampleSentence))
        {
            var candidate = Tokenizer.NormalizeText(dto.ExampleSentence, language).Trim();
            var termForExample = matchedWord?.Term ?? normalizedTerm;
            if (!IsValidExample(candidate, termForExample, language))
            {
                return BadRequest(new
                {
                    Message = $"Enter an example sentence of at most {MaxExampleLength} characters that contains the term."
                });
            }
            validatedSentence = candidate;
        }

        bool wordCreated = matchedWord == null;
        string? normalizedTranslation = string.IsNullOrWhiteSpace(dto.Translation)
            ? null
            : dto.Translation.Trim();

        if (matchedWord == null)
        {
            matchedWord = new Word
            {
                Term = normalizedTerm,
                UserId = userId,
                LanguageId = language.LanguageId,
                CreatedAt = now,
            };
            WordsController.ApplyWordEdit(
                matchedWord,
                dto.WordStatus ?? 1,
                new(editTime, editTime, normalizedTranslation != null ? editTime : null));
            _context.Words.Add(matchedWord);
            if (normalizedTranslation != null)
                WordsController.SetWordTranslation(_context, matchedWord, normalizedTranslation);
        }
        else
        {
            bool updateStatus = matchedWord.Status == SrsCardLifecycle.StatusUnseen;
            bool updateTranslation = normalizedTranslation != null
                && string.IsNullOrWhiteSpace(matchedWord.Translation?.Translation);
            if (updateStatus || updateTranslation)
            {
                var revision = WordsController.AdvanceRevision(WordsController.LatestWordEdit(matchedWord), editTime);
                WordsController.ApplyWordEdit(
                    matchedWord,
                    updateStatus ? (dto.WordStatus ?? 1) : matchedWord.Status,
                    new(revision, updateStatus ? revision : null, updateTranslation ? revision : null));
                _context.Entry(matchedWord).Property(w => w.LastEditedAt).IsModified = true;
                if (updateTranslation)
                    WordsController.SetWordTranslation(_context, matchedWord, normalizedTranslation);
            }
        }

        var card = await SrsCardLifecycle.EnsureMinedCardAsync(_context, matchedWord, settings, now);
        if (card == null)
            return BadRequest(new { Message = "Could not create a flashcard for this term." });
        card.NamedDeckId = dto.DeckId is > 0 ? dto.DeckId : null;

        if (normalizedTags.Count > 0)
            card.Tags = SrsTagHelpers.Format(normalizedTags);

        if (validatedSentence != null)
        {
            bool duplicate = !wordCreated &&
                await SrsMinedSentences.ExistsAsync(_context, matchedWord.WordId, userId, validatedSentence, language, cancellationToken);
            if (!duplicate)
            {
                var phrase = new SrsPhrase
                {
                    WordId = matchedWord.WordId,
                    Word = matchedWord,
                    UserId = userId,
                    Sentence = validatedSentence,
                    CreatedAt = now,
                };
                _context.SrsPhrases.Add(phrase);
                card.SelectedExamplePhrase = phrase;
            }
        }

        await _context.SaveChangesAsync(cancellationToken);

        int phraseCount = wordCreated
            ? (validatedSentence != null ? 1 : 0)
            : await _context.SrsPhrases.CountAsync(sp => sp.UserId == userId && sp.WordId == matchedWord.WordId, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, BuildCreateDeckCardResult(
            card, matchedWord, created: true, alreadyExisted: false, wordCreated: wordCreated,
            phraseCount, settings, timezoneOffsetMinutes, now));
    }

    private SrsCreateDeckCardResultDto BuildCreateDeckCardResult(
        SrsCardReview card,
        Word word,
        bool created,
        bool alreadyExisted,
        bool wordCreated,
        int savedExampleCount,
        UserSettings? settings,
        int timezoneOffsetMinutes,
        DateTime now)
    {
        var day = DayContext(settings, timezoneOffsetMinutes, now);
        var learnAheadUntil = now + SrsSchedulerSettings.LearnAhead;
        var row = BuildDeckCardRowDto(
            card.SrsCardReviewId,
            word.WordId,
            word.Term,
            word.Translation?.Translation ?? "",
            word.Status,
            card.IsLearning,
            card.HasEverGraduated,
            card.LastReviewedAt,
            card.IsSuspended,
            card.SuspendReason,
            card.BuriedUntil,
            SrsLegacyDueDates.Resolve(day.Options, card.NextReviewAt, card.IsLearning, card.LastReviewedAt, card.Interval,
                card.SchedulingRevision, card.PortableSourceId != null),
            card.CreatedAt,
            card.Interval,
            card.Flag,
            card.Tags,
            card.ExampleSentenceDisabled,
            savedExampleCount,
            now,
            learnAheadUntil,
            day.TomorrowStartUtc,
            card.NamedDeckId,
            card.IsRemoved);

        return new SrsCreateDeckCardResultDto
        {
            Created = created,
            AlreadyExisted = alreadyExisted,
            WordCreated = wordCreated,
            Card = row,
        };
    }

    // POST: api/srs/decks/{languageId}/cards/bulk
    [HttpPost("decks/{languageId}/cards/bulk")]
    public async Task<ActionResult<SrsBulkCardActionResultDto>> BulkUpdateDeckCards(
        int languageId,
        [FromBody] SrsBulkCardActionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var operationId = request.OperationId?.Trim() ?? string.Empty;
        if (operationId.Length == 0 || operationId.Length > 64)
            return BadRequest(new { Message = "OperationId must be between 1 and 64 characters." });

        var action = request.Action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (action is not ("add_tags" or "remove_tags" or "suspend" or "resume" or "move" or "remove" or "restore"))
            return BadRequest(new { Message = "Action must be one of: add_tags, remove_tags, suspend, resume, move, remove, restore." });
        if (action == "move" && request.DestinationDeckId is null or < 0)
            return BadRequest(new { Message = "Choose a destination deck." });
        int? destinationDeckId = action == "move" ? request.DestinationDeckId : null;

        if (request.CardIds == null || request.CardIds.Count == 0)
            return BadRequest(new { Message = "Select at least one card." });

        if (request.CardIds.Count > MaxBulkCardIds)
            return BadRequest(new { Message = $"You can update at most {MaxBulkCardIds} cards at once." });

        if (request.CardIds.Any(id => id <= 0))
            return BadRequest(new { Message = "Card IDs must be positive integers." });

        var distinctIds = request.CardIds.Distinct().ToList();

        List<string> normalizedTags = [];
        if (action is "add_tags" or "remove_tags")
        {
            if (request.Tags == null || request.Tags.Count == 0)
                return BadRequest(new { Message = "Provide at least one tag." });
            if (!SrsTagHelpers.TryValidateTagEdits(request.Tags, out normalizedTags, out var tagError))
                return BadRequest(new { Message = tagError });
            if (normalizedTags.Count == 0)
                return BadRequest(new { Message = "Provide at least one tag." });
        }

        string? requestedTagPayload = normalizedTags.Count > 0 ? SrsTagHelpers.Format(normalizedTags) : null;

        var languageExists = await _context.Languages
            .AsNoTracking()
            .AnyAsync(l => l.LanguageId == languageId, cancellationToken);
        if (!languageExists) return NotFound();

        var userId = GetUserId();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RunWithPostgresUserLockAsync(
                    userId,
                    () => BulkUpdateDeckCardsCoreAsync(
                        userId, languageId, operationId, action, distinctIds, normalizedTags, requestedTagPayload,
                        destinationDeckId, cancellationToken));
            }
            catch (DbUpdateConcurrencyException) when (attempt < ReviewSaveAttempts)
            {
                _context.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { Message = "One or more selected cards changed in another session. Try again." });
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                _context.ChangeTracker.Clear();
                var existing = await _context.SrsBulkOperations
                    .AsNoTracking()
                    .Include(o => o.Items)
                    .FirstOrDefaultAsync(o => o.UserId == userId && o.OperationId == operationId, cancellationToken);
                if (existing != null)
                {
                    if (!IsMatchingBulkOperationReplay(existing, languageId, action, requestedTagPayload, destinationDeckId, distinctIds))
                        return Conflict(new { Message = "Operation ID was already used for a different bulk action." });
                    return Ok(ToBulkActionResultDto(existing, replayed: true));
                }
                throw;
            }
        }
    }

    private static bool IsMatchingBulkOperationReplay(
        SrsBulkOperation existing,
        int languageId,
        string action,
        string? requestedTagPayload,
        int? destinationDeckId,
        IReadOnlyCollection<int> distinctIds)
    {
        if (existing.LanguageId != languageId ||
            !string.Equals(existing.Action, action, StringComparison.Ordinal) ||
            !string.Equals(existing.TagPayload, requestedTagPayload, StringComparison.Ordinal) ||
            existing.DestinationDeckId != destinationDeckId ||
            existing.RequestedCount != distinctIds.Count)
        {
            return false;
        }

        var recordedIds = existing.Items.Select(i => i.SrsCardReviewId).ToHashSet();
        if (!string.IsNullOrEmpty(existing.SkippedSummaryJson))
        {
            var skipped = JsonSerializer.Deserialize<List<SrsBulkSkippedCardDto>>(existing.SkippedSummaryJson);
            if (skipped != null)
            {
                foreach (var item in skipped)
                {
                    recordedIds.Add(item.SrsCardReviewId);
                }
            }
        }

        return recordedIds.SetEquals(distinctIds);
    }

    private async Task<ActionResult<SrsBulkCardActionResultDto>> BulkUpdateDeckCardsCoreAsync(
        Guid userId,
        int languageId,
        string operationId,
        string action,
        List<int> distinctIds,
        List<string> normalizedTags,
        string? requestedTagPayload,
        int? destinationDeckId,
        CancellationToken cancellationToken)
    {
        var existingOp = await _context.SrsBulkOperations
            .AsNoTracking()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.UserId == userId && o.OperationId == operationId, cancellationToken);
        if (existingOp != null)
        {
            if (!IsMatchingBulkOperationReplay(existingOp, languageId, action, requestedTagPayload, destinationDeckId, distinctIds))
                return Conflict(new { Message = "Operation ID was already used for a different bulk action." });
            return Ok(ToBulkActionResultDto(existingOp, replayed: true));
        }

        if (!await IsValidNamedDeckScopeAsync(userId, languageId, destinationDeckId, cancellationToken))
            return NotFound(new { Message = "The destination deck was not found in this language." });
        var targetNamedDeckId = destinationDeckId == 0 ? null : destinationDeckId;

        var cards = await _context.SrsCardReviews
            .Include(c => c.Word)
            .Where(c => c.UserId == userId
                && c.Word.UserId == userId
                && c.Word.LanguageId == languageId
                && distinctIds.Contains(c.SrsCardReviewId))
            .ToListAsync(cancellationToken);

        if (cards.Count == 0)
            return NotFound(new { Message = "None of the selected cards were found in this deck." });

        var cardsById = cards.ToDictionary(c => c.SrsCardReviewId);
        var settings = await _context.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
        bool retireKnown = SrsCardLifecycle.KnownCardAction(settings) == SrsCardLifecycle.KnownAction.Suspend;

        var items = new List<SrsBulkOperationItem>();
        var skipped = new List<SrsBulkSkippedCardDto>();

        foreach (var cardId in distinctIds)
        {
            if (!cardsById.TryGetValue(cardId, out var card))
            {
                skipped.Add(new SrsBulkSkippedCardDto
                {
                    SrsCardReviewId = cardId,
                    Term = $"Card #{cardId}",
                    Reason = "not_found",
                });
                continue;
            }

            if (card.IsRemoved && action is not ("remove" or "restore"))
            {
                skipped.Add(new SrsBulkSkippedCardDto
                {
                    SrsCardReviewId = cardId, Term = card.Word.Term, Reason = "card_removed",
                });
                continue;
            }

            switch (action)
            {
                case "remove":
                case "restore":
                {
                    bool remove = action == "remove";
                    if (card.IsRemoved == remove)
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId, Term = card.Word.Term,
                            Reason = remove ? "already_removed" : "already_restored",
                        });
                        continue;
                    }

                    var revision = card.MetadataRevision;
                    card.IsRemoved = remove;
                    if (!remove)
                        SrsCardLifecycle.ApplyStatusRules(card.Word, card, hasSentence: false, settings);
                    card.MetadataRevision++;
                    items.Add(new SrsBulkOperationItem
                    {
                        SrsCardReviewId = cardId, Term = card.Word.Term,
                        RevisionBefore = revision, RevisionAfter = card.MetadataRevision,
                    });
                    break;
                }
                case "move":
                {
                    var originalDeckId = card.NamedDeckId;
                    if (originalDeckId == targetNamedDeckId)
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId, Term = card.Word.Term, Reason = "already_in_deck",
                        });
                        continue;
                    }
                    var revision = card.MetadataRevision;
                    card.NamedDeckId = targetNamedDeckId;
                    card.MetadataRevision++;
                    items.Add(new SrsBulkOperationItem
                    {
                        SrsCardReviewId = cardId, Term = card.Word.Term,
                        RevisionBefore = revision, RevisionAfter = card.MetadataRevision,
                        BeforeNamedDeckId = originalDeckId, AfterNamedDeckId = targetNamedDeckId,
                    });
                    break;
                }
                case "add_tags":
                case "remove_tags":
                {
                    var beforeTags = card.Tags;
                    var canonicalBefore = SrsTagHelpers.Format(SrsTagHelpers.Split(beforeTags));
                    var nextTags = action == "add_tags"
                        ? SrsTagHelpers.ApplyDelta(beforeTags, normalizedTags, null)
                        : SrsTagHelpers.ApplyDelta(beforeTags, null, normalizedTags);
                    if (string.Equals(nextTags, canonicalBefore, StringComparison.Ordinal))
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId,
                            Term = card.Word.Term,
                            Reason = "already_unchanged",
                        });
                        continue;
                    }

                    int revBefore = card.MetadataRevision;
                    card.Tags = nextTags;
                    card.MetadataRevision++;
                    items.Add(new SrsBulkOperationItem
                    {
                        SrsCardReviewId = cardId,
                        Term = card.Word.Term,
                        RevisionBefore = revBefore,
                        RevisionAfter = card.MetadataRevision,
                        BeforeTags = beforeTags,
                        AfterTags = nextTags,
                        BeforeIsSuspended = card.IsSuspended,
                        AfterIsSuspended = card.IsSuspended,
                        BeforeSuspendReason = card.SuspendReason,
                        AfterSuspendReason = card.SuspendReason,
                    });
                    break;
                }
                case "suspend":
                {
                    if (card.Word.Status == SrsCardLifecycle.StatusIgnored ||
                        (card.IsSuspended && card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown))
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId,
                            Term = card.Word.Term,
                            Reason = "status_suspended",
                        });
                        continue;
                    }
                    if (card.IsSuspended)
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId,
                            Term = card.Word.Term,
                            Reason = "already_suspended",
                        });
                        continue;
                    }

                    int revBefore = card.MetadataRevision;
                    var beforeSuspended = card.IsSuspended;
                    var beforeReason = card.SuspendReason;
                    card.IsSuspended = true;
                    card.SuspendReason = (card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown)
                        ? SrsSuspendReasons.Known
                        : SrsSuspendReasons.Manual;
                    card.MetadataRevision++;
                    items.Add(new SrsBulkOperationItem
                    {
                        SrsCardReviewId = cardId,
                        Term = card.Word.Term,
                        RevisionBefore = revBefore,
                        RevisionAfter = card.MetadataRevision,
                        BeforeTags = card.Tags,
                        AfterTags = card.Tags,
                        BeforeIsSuspended = beforeSuspended,
                        AfterIsSuspended = card.IsSuspended,
                        BeforeSuspendReason = beforeReason,
                        AfterSuspendReason = card.SuspendReason,
                    });
                    break;
                }
                case "resume":
                {
                    if (card.Word.Status == SrsCardLifecycle.StatusIgnored ||
                        card.SuspendReason == SrsSuspendReasons.Ignored)
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId,
                            Term = card.Word.Term,
                            Reason = "ignored_word",
                        });
                        continue;
                    }
                    if (card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown)
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId,
                            Term = card.Word.Term,
                            Reason = "known_retired",
                        });
                        continue;
                    }
                    if (!card.IsSuspended)
                    {
                        skipped.Add(new SrsBulkSkippedCardDto
                        {
                            SrsCardReviewId = cardId,
                            Term = card.Word.Term,
                            Reason = "already_active",
                        });
                        continue;
                    }

                    int revBefore = card.MetadataRevision;
                    var beforeSuspended = card.IsSuspended;
                    var beforeReason = card.SuspendReason;
                    card.IsSuspended = false;
                    card.SuspendReason = null;
                    card.MetadataRevision++;
                    items.Add(new SrsBulkOperationItem
                    {
                        SrsCardReviewId = cardId,
                        Term = card.Word.Term,
                        RevisionBefore = revBefore,
                        RevisionAfter = card.MetadataRevision,
                        BeforeTags = card.Tags,
                        AfterTags = card.Tags,
                        BeforeIsSuspended = beforeSuspended,
                        AfterIsSuspended = card.IsSuspended,
                        BeforeSuspendReason = beforeReason,
                        AfterSuspendReason = card.SuspendReason,
                    });
                    break;
                }
            }
        }

        var operation = new SrsBulkOperation
        {
            UserId = userId,
            LanguageId = languageId,
            OperationId = operationId,
            Action = action,
            TagPayload = normalizedTags.Count > 0 ? SrsTagHelpers.Format(normalizedTags) : null,
            DestinationDeckId = destinationDeckId,
            RequestedCount = distinctIds.Count,
            AffectedCount = items.Count,
            SkippedCount = skipped.Count,
            SkippedSummaryJson = skipped.Count > 0 ? JsonSerializer.Serialize(skipped) : null,
            CreatedAt = UtcNow,
            Items = items,
        };
        _context.SrsBulkOperations.Add(operation);

        await _context.SaveChangesAsync(cancellationToken);
        return Ok(ToBulkActionResultDto(operation, replayed: false));
    }

    // POST: api/srs/decks/{languageId}/cards/bulk/{operationId}/undo
    [HttpPost("decks/{languageId}/cards/bulk/{operationId}/undo")]
    public async Task<ActionResult<SrsBulkUndoResultDto>> UndoBulkDeckCards(
        int languageId,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        var trimmedOpId = operationId?.Trim() ?? string.Empty;
        if (trimmedOpId.Length == 0 || trimmedOpId.Length > 64)
            return BadRequest(new { Message = "Invalid operation ID." });

        var languageExists = await _context.Languages
            .AsNoTracking()
            .AnyAsync(l => l.LanguageId == languageId, cancellationToken);
        if (!languageExists) return NotFound();

        var userId = GetUserId();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RunWithPostgresUserLockAsync(
                    userId,
                    () => UndoBulkDeckCardsCoreAsync(userId, languageId, trimmedOpId, cancellationToken));
            }
            catch (DbUpdateConcurrencyException) when (attempt < ReviewSaveAttempts)
            {
                _context.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict(new { Message = "One or more cards changed while undoing. Try again." });
            }
        }
    }

    private async Task<ActionResult<SrsBulkUndoResultDto>> UndoBulkDeckCardsCoreAsync(
        Guid userId,
        int languageId,
        string operationId,
        CancellationToken cancellationToken)
    {
        var operation = await _context.SrsBulkOperations
            .Include(o => o.Items)
            .FirstOrDefaultAsync(
                o => o.UserId == userId && o.LanguageId == languageId && o.OperationId == operationId,
                cancellationToken);
        if (operation == null)
            return NotFound(new { Message = "Bulk operation not found." });

        if (operation.UndoneAt != null)
        {
            var replayedConflicts = string.IsNullOrEmpty(operation.UndoConflictsJson)
                ? new List<SrsBulkUndoConflictDto>()
                : JsonSerializer.Deserialize<List<SrsBulkUndoConflictDto>>(operation.UndoConflictsJson) ?? [];
            var conflictedIds = replayedConflicts.Select(c => c.SrsCardReviewId).ToHashSet();
            var replayedUndoneIds = operation.Items
                .OrderBy(i => i.SrsBulkOperationItemId)
                .Select(i => i.SrsCardReviewId)
                .Where(id => !conflictedIds.Contains(id))
                .ToList();
            return Ok(ToBulkUndoResultDto(operation, alreadyUndone: true, undoneCardIds: replayedUndoneIds));
        }

        var settings = await _context.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
        bool retireKnown = SrsCardLifecycle.KnownCardAction(settings) == SrsCardLifecycle.KnownAction.Suspend;

        var targetIds = operation.Items.Select(i => i.SrsCardReviewId).Distinct().ToList();
        var cardsById = targetIds.Count == 0
            ? new Dictionary<int, SrsCardReview>()
            : await _context.SrsCardReviews
                .Include(c => c.Word)
                .Where(c => c.UserId == userId
                    && c.Word.UserId == userId
                    && c.Word.LanguageId == languageId
                    && targetIds.Contains(c.SrsCardReviewId))
                .ToDictionaryAsync(c => c.SrsCardReviewId, cancellationToken);

        var undoneCardIds = new List<int>();
        var conflicts = new List<SrsBulkUndoConflictDto>();
        bool isTagAction = operation.Action is "add_tags" or "remove_tags";
        bool isMove = operation.Action == "move";
        bool isVisibilityAction = operation.Action is "remove" or "restore";
        bool isSuspensionAction = operation.Action is "suspend" or "resume";
        var originalDeckIds = operation.Items.Where(item => item.BeforeNamedDeckId.HasValue)
            .Select(item => item.BeforeNamedDeckId!.Value).Distinct().ToArray();
        var existingDeckIds = !isMove || originalDeckIds.Length == 0 ? [] : await _context.SrsNamedDecks.AsNoTracking()
            .Where(deck => deck.UserId == userId && deck.LanguageId == languageId && originalDeckIds.Contains(deck.SrsNamedDeckId))
            .Select(deck => deck.SrsNamedDeckId).ToListAsync(cancellationToken);

        foreach (var item in operation.Items.OrderBy(i => i.SrsBulkOperationItemId))
        {
            if (!cardsById.TryGetValue(item.SrsCardReviewId, out var card))
            {
                conflicts.Add(new SrsBulkUndoConflictDto
                {
                    SrsCardReviewId = item.SrsCardReviewId,
                    Term = item.Term,
                    Reason = "card_not_found",
                    Message = "This card no longer exists.",
                });
                continue;
            }

            if (card.MetadataRevision != item.RevisionAfter)
            {
                conflicts.Add(new SrsBulkUndoConflictDto
                {
                    SrsCardReviewId = item.SrsCardReviewId,
                    Term = card.Word.Term,
                    Reason = "card_modified",
                    Message = "This card was modified after the bulk action.",
                });
                continue;
            }

            bool postImageMismatch = operation.Action switch
            {
                "move" => card.NamedDeckId != item.AfterNamedDeckId,
                "add_tags" or "remove_tags" => !string.Equals(card.Tags, item.AfterTags, StringComparison.Ordinal),
                "remove" => !card.IsRemoved,
                "restore" => card.IsRemoved,
                _ => card.IsSuspended != item.AfterIsSuspended ||
                    !string.Equals(card.SuspendReason, item.AfterSuspendReason, StringComparison.Ordinal),
            };
            if (postImageMismatch)
            {
                conflicts.Add(new SrsBulkUndoConflictDto
                {
                    SrsCardReviewId = item.SrsCardReviewId,
                    Term = card.Word.Term,
                    Reason = "card_modified",
                    Message = "This card was modified after the bulk action.",
                });
                continue;
            }

            if (isMove && item.BeforeNamedDeckId is int originalDeckId && !existingDeckIds.Contains(originalDeckId))
            {
                conflicts.Add(new SrsBulkUndoConflictDto
                {
                    SrsCardReviewId = item.SrsCardReviewId, Term = item.Term, Reason = "deck_removed",
                    Message = "The card's original deck was removed.",
                });
                continue;
            }

            if (isSuspensionAction && !item.BeforeIsSuspended && item.AfterIsSuspended)
            {
                if (card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown && item.AfterSuspendReason == SrsSuspendReasons.Known)
                {
                    conflicts.Add(new SrsBulkUndoConflictDto
                    {
                        SrsCardReviewId = item.SrsCardReviewId,
                        Term = card.Word.Term,
                        Reason = "known_retired",
                        Message = "Known cards are retired; change the word's status or update Known-word SRS settings to resume it.",
                    });
                    continue;
                }
                if (card.Word.Status == SrsCardLifecycle.StatusIgnored ||
                    (card.Word.Status == SrsCardLifecycle.StatusKnown && retireKnown))
                {
                    conflicts.Add(new SrsBulkUndoConflictDto
                    {
                        SrsCardReviewId = item.SrsCardReviewId,
                        Term = card.Word.Term,
                        Reason = "word_status_changed",
                        Message = "The word's status now prevents resuming this card.",
                    });
                    continue;
                }
            }

            if (isSuspensionAction && item.BeforeIsSuspended && !item.AfterIsSuspended &&
                ((item.BeforeSuspendReason == SrsSuspendReasons.Known && card.Word.Status != SrsCardLifecycle.StatusKnown) ||
                 (item.BeforeSuspendReason == SrsSuspendReasons.Ignored && card.Word.Status != SrsCardLifecycle.StatusIgnored)))
            {
                conflicts.Add(new SrsBulkUndoConflictDto
                {
                    SrsCardReviewId = item.SrsCardReviewId,
                    Term = card.Word.Term,
                    Reason = "word_status_changed",
                    Message = "The word's status changed after the card was resumed.",
                });
                continue;
            }

            if (isVisibilityAction)
            {
                card.IsRemoved = operation.Action == "restore";
                if (!card.IsRemoved)
                    SrsCardLifecycle.ApplyStatusRules(card.Word, card, hasSentence: false, settings);
            }
            else if (isMove)
            {
                card.NamedDeckId = item.BeforeNamedDeckId;
            }
            else if (isTagAction)
            {
                card.Tags = item.BeforeTags;
            }
            else
            {
                card.IsSuspended = item.BeforeIsSuspended;
                card.SuspendReason = item.BeforeSuspendReason;
            }
            card.MetadataRevision++;
            undoneCardIds.Add(item.SrsCardReviewId);
        }

        operation.UndoneAt = UtcNow;
        operation.UndoneCount = undoneCardIds.Count;
        operation.UndoConflictsJson = conflicts.Count > 0 ? JsonSerializer.Serialize(conflicts) : null;

        await _context.SaveChangesAsync(cancellationToken);
        return Ok(ToBulkUndoResultDto(operation, alreadyUndone: false, undoneCardIds));
    }

    private static SrsBulkCardActionResultDto ToBulkActionResultDto(SrsBulkOperation op, bool replayed)
    {
        var skipped = string.IsNullOrEmpty(op.SkippedSummaryJson)
            ? new List<SrsBulkSkippedCardDto>()
            : JsonSerializer.Deserialize<List<SrsBulkSkippedCardDto>>(op.SkippedSummaryJson) ?? [];
        return new SrsBulkCardActionResultDto
        {
            OperationId = op.OperationId,
            Action = op.Action,
            RequestedCount = op.RequestedCount,
            AffectedCount = op.AffectedCount,
            SkippedCount = op.SkippedCount,
            AffectedCardIds = op.Items.OrderBy(i => i.SrsBulkOperationItemId).Select(i => i.SrsCardReviewId).ToList(),
            Skipped = skipped,
            CanUndo = op.AffectedCount > 0 && op.UndoneAt == null &&
                (op.Action != "suspend" || op.Items.Any(i => i.AfterSuspendReason != SrsSuspendReasons.Known)),
            Replayed = replayed,
        };
    }

    private static SrsBulkUndoResultDto ToBulkUndoResultDto(
        SrsBulkOperation op,
        bool alreadyUndone,
        List<int> undoneCardIds)
    {
        var conflicts = string.IsNullOrEmpty(op.UndoConflictsJson)
            ? new List<SrsBulkUndoConflictDto>()
            : JsonSerializer.Deserialize<List<SrsBulkUndoConflictDto>>(op.UndoConflictsJson) ?? [];
        return new SrsBulkUndoResultDto
        {
            OperationId = op.OperationId,
            Action = op.Action,
            UndoneCount = op.UndoneCount ?? undoneCardIds.Count,
            ConflictCount = conflicts.Count,
            UndoneCardIds = undoneCardIds,
            Conflicts = conflicts,
            AlreadyUndone = alreadyUndone,
        };
    }
}

public class SrsDeckSavedTermsPageDto
{
    public int LanguageId { get; set; }
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
    public List<SrsDeckSavedTermDto> Items { get; set; } = new();
}

public class SrsDeckSavedTermDto
{
    public int WordId { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Translation { get; set; } = string.Empty;
    public int WordStatus { get; set; }
    public int? SrsCardReviewId { get; set; }
    public bool CardIsRemoved { get; set; }
    public bool IsIgnored { get; set; }
}

public class SrsCreateDeckCardDto
{
    [Range(1, int.MaxValue)]
    public int? WordId { get; set; }
    public int? DeckId { get; set; }

    [StringLength(100)]
    public string? Term { get; set; }

    [StringLength(500)]
    public string? Translation { get; set; }

    [Range(1, 5)]
    public int? WordStatus { get; set; }

    [StringLength(SrsController.MaxExampleLength)]
    public string? ExampleSentence { get; set; }

    public List<string>? Tags { get; set; }
}

public class SrsCreateDeckCardResultDto
{
    public bool Created { get; set; }
    public bool AlreadyExisted { get; set; }
    public bool WordCreated { get; set; }
    public SrsDeckCardRowDto Card { get; set; } = new();
}

public class SrsBulkCardActionRequestDto
{
    [Required]
    [StringLength(64)]
    public string OperationId { get; set; } = string.Empty;

    [Required]
    [StringLength(32)]
    public string Action { get; set; } = string.Empty;

    [Required]
    [MinLength(1)]
    [MaxLength(SrsController.MaxBulkCardIds)]
    public List<int> CardIds { get; set; } = new();

    public List<string>? Tags { get; set; }
    public int? DestinationDeckId { get; set; }
}

public class SrsBulkSkippedCardDto
{
    public int SrsCardReviewId { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class SrsBulkCardActionResultDto
{
    public string OperationId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public int RequestedCount { get; set; }
    public int AffectedCount { get; set; }
    public int SkippedCount { get; set; }
    public List<int> AffectedCardIds { get; set; } = new();
    public List<SrsBulkSkippedCardDto> Skipped { get; set; } = new();
    public bool CanUndo { get; set; }
    public bool Replayed { get; set; }
}

public class SrsBulkUndoConflictDto
{
    public int SrsCardReviewId { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class SrsBulkUndoResultDto
{
    public string OperationId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public int UndoneCount { get; set; }
    public int ConflictCount { get; set; }
    public List<int> UndoneCardIds { get; set; } = new();
    public List<SrsBulkUndoConflictDto> Conflicts { get; set; } = new();
    public bool AlreadyUndone { get; set; }
}
