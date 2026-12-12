using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    private const int PortableVersion = 1;
    private const int MaxPortableCards = 2000;
    private const int MaxPortableExamples = 128;
    private const int MaxPortableHistory = 20000;
    private const int MaxPortableBytes = 16_000_000;
    private const int MaxPortableTotalExamples = 20000;
    private static readonly JsonSerializerOptions PortableJsonOptions = new(JsonSerializerDefaults.Web);

    [HttpGet("decks/{languageId}/export")]
    public async Task<ActionResult<SrsPortableDeckDto>> ExportDeck(int languageId, [FromQuery] int? deckId = null,
        [FromQuery] bool includeProgress = false, CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        if (!_context.Database.IsNpgsql() || _context.Database.CurrentTransaction != null)
            return await ExportDeckSnapshotAsync(userId, languageId, deckId, includeProgress, cancellationToken);

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var package = await ExportDeckSnapshotAsync(userId, languageId, deckId, includeProgress, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return package;
        });
    }

    private async Task<ActionResult<SrsPortableDeckDto>> ExportDeckSnapshotAsync(Guid userId, int languageId, int? deckId,
        bool includeProgress, CancellationToken cancellationToken)
    {
        var language = await _context.Languages.AsNoTracking().FirstOrDefaultAsync(lang => lang.LanguageId == languageId,
            cancellationToken);
        if (language == null || !await IsValidNamedDeckScopeAsync(userId, languageId, deckId, cancellationToken))
            return NotFound();

        var name = deckId switch
        {
            null => language.Name,
            0 => "Default",
            _ => await _context.SrsNamedDecks.AsNoTracking().Where(deck => deck.SrsNamedDeckId == deckId &&
                deck.UserId == userId && deck.LanguageId == languageId).Select(deck => deck.Name).SingleOrDefaultAsync(cancellationToken),
        };
        if (name == null) return NotFound();
        var cards = await ScopeToNamedDeck(DeckCardQuery(userId, languageId), deckId)
            .OrderBy(card => card.SrsCardReviewId).Take(MaxPortableCards + 1)
            .Include(card => card.Word).ThenInclude(word => word.Translation).ToListAsync(cancellationToken);
        if (cards.Count is 0 or > MaxPortableCards)
            return BadRequest(new { Message = $"Choose a deck with 1–{MaxPortableCards} cards." });

        var wordIds = cards.Select(card => card.WordId).ToArray();
        var savedExamples = await _context.SrsPhrases.AsNoTracking().Where(phrase => phrase.UserId == userId && wordIds.Contains(phrase.WordId))
            .OrderBy(phrase => phrase.CreatedAt).ThenBy(phrase => phrase.SrsPhraseId).Take(MaxPortableTotalExamples + 1)
            .ToListAsync(cancellationToken);
        if (savedExamples.Count > MaxPortableTotalExamples)
            return BadRequest(new { Message = "Choose a smaller deck to export its saved examples." });
        var phrases = savedExamples.ToLookup(phrase => phrase.WordId);
        if (phrases.Any(group => group.Count() > MaxPortableExamples))
            return BadRequest(new { Message = $"Packages support up to {MaxPortableExamples} saved examples per card." });

        var logs = new List<SrsReviewLog>();
        var scheduleOptions = new SrsSchedulerOptions();
        if (includeProgress)
        {
            if (RequestTimeZone() is { } zone)
            {
                var settings = await _context.UserSettings.AsNoTracking()
                    .FirstOrDefaultAsync(row => row.UserId == userId, cancellationToken);
                scheduleOptions = SrsSchedulerSettings.FromUserSettings(settings, tzOffsetMinutes: 0, zone);
            }
            var cardIds = cards.Select(card => card.SrsCardReviewId).ToArray();
            logs = await _context.SrsReviewLogs.AsNoTracking().Where(log => log.UserId == userId && cardIds.Contains(log.SrsCardReviewId))
                .OrderBy(log => log.ReviewedAt).ThenBy(log => log.SrsReviewLogId).Take(MaxPortableHistory + 1)
                .ToListAsync(cancellationToken);
            if (logs.Count > MaxPortableHistory)
                return BadRequest(new { Message = $"Export up to {MaxPortableHistory} reviews per package, or export the cards without progress." });
        }
        var history = logs.ToLookup(log => log.SrsCardReviewId);
        var package = new SrsPortableDeckDto
        {
            Version = PortableVersion, Name = name, LanguageCode = language.Code,
            Cards = cards.Select(card => new SrsPortableCardDto
            {
                SourceId = card.PortableSourceId ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{userId:N}/{card.SrsCardReviewId}/{card.CreatedAt.Ticks}"))),
                Term = card.Word.Term, Translation = card.Word.Translation?.Translation,
                Tags = SrsTagHelpers.Split(card.Tags).ToList(), Flag = card.Flag,
                ExamplesDisabled = card.ExampleSentenceDisabled,
                Examples = phrases[card.WordId].Select(phrase => new SrsPortableExampleDto(phrase.Sentence,
                    phrase.TextTitle, phrase.CreatedAt, phrase.SrsPhraseId == card.SelectedExamplePhraseId)).ToList(),
                Progress = includeProgress ? new SrsPortableProgressDto
                {
                    CreatedAt = card.CreatedAt, LastReviewedAt = card.LastReviewedAt,
                    DueAt = SrsLegacyDueDates.Resolve(scheduleOptions, card.NextReviewAt, card.IsLearning,
                        card.LastReviewedAt, card.Interval, card.SchedulingRevision, card.PortableSourceId != null),
                    Interval = card.Interval, Repetitions = card.Repetitions, Lapses = card.Lapses,
                    Stability = card.Stability, Difficulty = card.Difficulty, IsLearning = card.IsLearning,
                    LearningStep = card.CurrentLearningStepIndex, HasGraduated = card.HasEverGraduated,
                    History = history[card.SrsCardReviewId].Select(log => new SrsPortableReviewDto(log.ReviewedAt,
                        log.Grade, log.Kind, log.DurationMs, log.StudyDay, log.NewInterval,
                        log.OldInterval, log.OldIsLearning, log.OldHasEverGraduated, log.OldLastReviewedAt,
                        log.OldStability, log.OldDifficulty, log.WordStatusBefore, log.WordStatusAfter)).ToList(),
                } : null,
            }).ToList(),
        };
        var exportTerms = new HashSet<string>(StringComparer.Ordinal);
        if (package.Cards.Any(card => !ValidPortableContent(card) ||
            !TryAddPortableTerm(card, language, exportTerms, out _)))
            return BadRequest(new { Message = "The deck contains duplicate terms or card content outside the supported package limits." });
        var latestReview = UtcNow.AddMinutes(5);
        if (package.Cards.Any(card => card.Progress != null && !ValidProgress(card.Progress, latestReview)))
            return BadRequest(new { Message = "This deck has unsupported scheduling data. Export it without progress." });
        if (JsonSerializer.SerializeToUtf8Bytes(package, PortableJsonOptions).Length > MaxPortableBytes - 100_000)
            return BadRequest(new { Message = "This package exceeds 16 MB. Choose a smaller deck or export it without review history." });
        return package;
    }

    [HttpPost("decks/{languageId}/import/preview")]
    [RequestSizeLimit(MaxPortableBytes)]
    public Task<ActionResult<SrsPortableImportResultDto>> PreviewDeckImport(int languageId, SrsPortableImportDto request,
        CancellationToken cancellationToken = default) => ImportPortableDeckAsync(languageId, request, apply: false, cancellationToken);

    [HttpPost("decks/{languageId}/import")]
    [RequestSizeLimit(MaxPortableBytes)]
    public Task<ActionResult<SrsPortableImportResultDto>> ImportDeck(int languageId, SrsPortableImportDto request,
        CancellationToken cancellationToken = default) => ImportPortableDeckAsync(languageId, request, apply: true, cancellationToken);

    private async Task<ActionResult<SrsPortableImportResultDto>> ImportPortableDeckAsync(int languageId,
        SrsPortableImportDto request, bool apply, CancellationToken cancellationToken)
    {
        if (request.Package.Version != PortableVersion)
            return BadRequest(new { Message = "This version of the LinguaRead deck package is unsupported." });
        var language = await _context.Languages.AsNoTracking().FirstOrDefaultAsync(lang => lang.LanguageId == languageId,
            cancellationToken);
        if (language == null) return NotFound();
        if (!string.Equals(language.Code, request.Package.LanguageCode, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { Message = "Open the package's language before importing it." });
        if (request.Package.Cards.Count is 0 or > MaxPortableCards || request.Package.Cards.Any(card => card == null))
            return BadRequest(new { Message = $"A package must contain 1–{MaxPortableCards} cards." });

        var terms = new HashSet<string>(StringComparer.Ordinal);
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<(string Term, string SourceId, SrsPortableCardDto Card)>();
        var totalReviews = 0;
        var totalExamples = 0;
        var now = UtcNow;
        foreach (var card in request.Package.Cards)
        {
            var origin = card.SourceId?.ToUpperInvariant() ?? "";
            if (!TryAddPortableTerm(card, language, terms, out var term) || origin.Length != 64 ||
                !origin.All(Uri.IsHexDigit) || !sourceIds.Add(origin) || !ValidPortableContent(card))
                return BadRequest(new { Message = $"The package has an invalid or duplicate card for \"{card.Term}\"." });
            totalExamples += card.Examples.Count;
            if (totalExamples > MaxPortableTotalExamples)
                return BadRequest(new { Message = $"Import at most {MaxPortableTotalExamples} examples per package." });
            if (request.RestoreProgress && card.Progress is { } progress)
            {
                totalReviews += progress.History.Count;
                if (totalReviews > MaxPortableHistory || !ValidProgress(progress, now.AddMinutes(5)))
                    return BadRequest(new { Message = $"The progress for \"{card.Term}\" is invalid, or the package contains too many reviews." });
            }
            entries.Add((term, origin, card));
        }

        var userId = GetUserId();
        try
        {
            return await RunWithPostgresUserLockAsync<ActionResult<SrsPortableImportResultDto>>(userId, async () =>
            {
                if (!await IsValidNamedDeckScopeAsync(userId, languageId, request.DeckId, cancellationToken))
                    return NotFound();
                var matchingWords = await WordsController.LoadMatchingWordsAsync(_context, userId, language,
                    terms.ToList(), cancellationToken, includeAllMatches: true);
                var words = matchingWords.ToLookup(word => Tokenizer.NormalizeKey(word.Term, language), StringComparer.Ordinal);
                var wordIds = matchingWords.Select(word => word.WordId).ToArray();
                var origins = sourceIds.ToArray();
                var existing = await _context.SrsCardReviews.AsNoTracking().Where(card => card.UserId == userId &&
                    (wordIds.Contains(card.WordId) || (card.PortableSourceId != null && origins.Contains(card.PortableSourceId))))
                    .Select(card => new { card.WordId, card.PortableSourceId, card.IsRemoved }).ToListAsync(cancellationToken);
                var alreadyImported = existing.Where(card => card.PortableSourceId != null)
                    .Select(card => card.PortableSourceId!).ToHashSet(StringComparer.Ordinal);
                var cardsByWordId = existing.ToDictionary(card => card.WordId);
                var settings = apply ? await _context.UserSettings.AsNoTracking()
                    .FirstOrDefaultAsync(settings => settings.UserId == userId, cancellationToken) : null;

                var outcomes = new List<SrsPortableImportItemDto>(entries.Count);
                foreach (var (term, origin, source) in entries)
                {
                    var matching = words[term].ToList();
                    var word = matching.Count == 1 ? matching[0] : null;
                    var outcome = alreadyImported.Contains(origin) ? "already_imported"
                        : matching.Count > 1 ? "ambiguous_term"
                        : word != null && cardsByWordId.TryGetValue(word.WordId, out var existingCard)
                            ? (existingCard.IsRemoved ? "removed_card" : "existing_card")
                        : word?.Status == SrsCardLifecycle.StatusIgnored ? "ignored_term"
                        : word == null ? "new_term" : "saved_term";
                    var restoresProgress = (outcome is "new_term" or "saved_term") && request.RestoreProgress && source.Progress != null;
                    outcomes.Add(new SrsPortableImportItemDto(source.Term, outcome, restoresProgress));
                    if (apply && outcome is "new_term" or "saved_term")
                        AddPortableCard(userId, languageId, request.DeckId, term, origin, source, word,
                            restoresProgress ? source.Progress : null, settings, now);
                }

                if (apply) await _context.SaveChangesAsync(cancellationToken);
                int additions = outcomes.Count(row => row.Outcome is "new_term" or "saved_term");
                return Ok(new SrsPortableImportResultDto(additions, outcomes.Count - additions, outcomes));
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { Message = "The deck changed while importing. Preview the package again." });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { Message = "A matching term or card was just created. Preview the package again." });
        }
    }

    private void AddPortableCard(Guid userId, int languageId, int? deckId, string term, string origin,
        SrsPortableCardDto source, Word? word, SrsPortableProgressDto? progress, UserSettings? settings, DateTime now)
    {
        var updateStatus = word == null || word.Status == SrsCardLifecycle.StatusUnseen;
        var definition = source.Translation;
        var updateDefinition = !string.IsNullOrWhiteSpace(definition) && string.IsNullOrWhiteSpace(word?.Translation?.Translation);
        if (word == null)
        {
            word = new Word { UserId = userId, LanguageId = languageId, Term = term, CreatedAt = now };
            _context.Words.Add(word);
        }
        if (updateStatus || updateDefinition)
        {
            var editTime = now.AddTicks(-(now.Ticks % 10));
            var revision = WordsController.AdvanceRevision(WordsController.LatestWordEdit(word), editTime);
            WordsController.ApplyWordEdit(word, updateStatus ? 1 : word.Status,
                new(revision, updateStatus ? revision : null, updateDefinition ? revision : null));
            if (updateDefinition)
                WordsController.SetWordTranslation(_context, word, definition);
        }
        // Use an insert even if a concurrent miner creates this card after the lookup.
        // A unique-key conflict rolls back the import without changing the existing card.
        var card = SrsCardLifecycle.AddMinedCard(_context, word, settings, now);
        card.NamedDeckId = deckId is > 0 ? deckId : null;
        card.PortableSourceId = origin;
        card.Flag = source.Flag;
        card.Tags = SrsTagHelpers.Format(source.Tags);
        card.ExampleSentenceDisabled = source.ExamplesDisabled;
        foreach (var example in source.Examples)
        {
            var phrase = new SrsPhrase
            {
                UserId = userId, Word = word, Sentence = example.Sentence,
                TextTitle = example.SourceTitle, CreatedAt = SrsDay.AsUtc(example.CreatedAt),
            };
            _context.SrsPhrases.Add(phrase);
            if (example.Selected) card.SelectedExamplePhrase = phrase;
        }

        if (progress == null) return;
        card.CreatedAt = SrsDay.AsUtc(progress.CreatedAt);
        card.NextReviewAt = SrsDay.AsUtc(progress.DueAt);
        card.LastReviewedAt = progress.LastReviewedAt.HasValue ? SrsDay.AsUtc(progress.LastReviewedAt.Value) : null;
        card.Interval = progress.Interval;
        card.Repetitions = progress.Repetitions;
        card.Lapses = progress.Lapses;
        card.Stability = progress.Stability;
        card.Difficulty = progress.Difficulty;
        card.IsLearning = progress.IsLearning;
        card.CurrentLearningStepIndex = progress.LearningStep;
        card.HasEverGraduated = progress.HasGraduated;
        _context.SrsReviewLogs.AddRange(progress.History.OrderBy(log => log.ReviewedAt).Select(log => new SrsReviewLog
        {
            UserId = userId, SrsCardReview = card, IsImported = true,
            ReviewedAt = SrsDay.AsUtc(log.ReviewedAt), Grade = log.Grade, Kind = log.Kind,
            DurationMs = log.DurationMs, StudyDay = log.StudyDay, NewInterval = log.NewInterval,
            OldInterval = log.OldInterval, OldIsLearning = log.WasLearning, OldHasEverGraduated = log.HadGraduated,
            OldStability = log.OldStability, OldDifficulty = log.OldDifficulty,
            WordStatusBefore = log.WordStatusBefore, WordStatusAfter = log.WordStatusAfter,
            OldLastReviewedAt = log.PreviousReviewAt.HasValue ? SrsDay.AsUtc(log.PreviousReviewAt.Value) : null,
            OldNextReviewAt = SrsDay.AsUtc(log.ReviewedAt),
        }));
    }

    private static bool ValidPortableContent(SrsPortableCardDto card) =>
        card.Examples != null && card.Examples.Count <= MaxPortableExamples &&
        card.Examples.All(example => example != null && !string.IsNullOrWhiteSpace(example.Sentence) && example.Sentence.Length <= 8000 &&
            example.SourceTitle?.Length is null or <= 200 && ValidPortableDate(example.CreatedAt)) &&
        card.Examples.Count(example => example.Selected) <= 1 &&
        card.Translation?.Length is null or <= 16000 && card.Flag is >= 0 and <= 4 &&
        card.Tags != null && card.Tags.All(tag => tag != null) && SrsTagHelpers.TryValidateTagEdits(card.Tags, out _, out _);

    private static bool TryAddPortableTerm(SrsPortableCardDto card, Language language, HashSet<string> terms, out string term)
    {
        term = Tokenizer.NormalizeKey(card.Term ?? "", language);
        return term.Length is > 0 and <= 100 && terms.Add(term);
    }

    private static bool ValidProgress(SrsPortableProgressDto progress, DateTime latestReview) =>
        ValidPortableDate(progress.CreatedAt) && ValidPortableDate(progress.DueAt) &&
        (progress.LastReviewedAt != null || (!progress.IsLearning && !progress.HasGraduated &&
            progress.Stability == null && progress.Difficulty == null && progress.LearningStep == 0)) &&
        (progress.LastReviewedAt == null || (ValidPortableDate(progress.LastReviewedAt.Value) &&
            SrsDay.AsUtc(progress.LastReviewedAt.Value) <= latestReview)) &&
        progress.Interval is >= 0 and <= 365000 && progress.Repetitions is >= 0 and <= 1000000 &&
        progress.Lapses is >= 0 and <= 1000000 && progress.LearningStep is >= 0 and <= 1000 &&
        progress.Stability is null or (> 0 and <= 365000) && progress.Difficulty is null or (>= 1 and <= 10) &&
        progress.History.All(log => log != null && ValidPortableDate(log.ReviewedAt) &&
            SrsDay.AsUtc(log.ReviewedAt) <= latestReview && log.Grade is >= 0 and <= 3 &&
            log.Kind is >= 0 and <= 3 && log.DurationMs is null or (>= 0 and <= 60000) &&
            (log.PreviousReviewAt == null || ValidPortableDate(log.PreviousReviewAt.Value)) &&
            log.OldStability is null or (> 0 and <= 365000) && log.OldDifficulty is null or (>= 1 and <= 10) &&
            log.WordStatusBefore is null or (>= 0 and <= 6) && log.WordStatusAfter is null or (>= 0 and <= 6) &&
            log.OldInterval is >= 0 and <= 365000 && log.NewInterval is null or (>= 0 and <= 365000));

    private static bool ValidPortableDate(DateTime date) => date.Year is >= 1900 and <= 9998;
}

public class SrsPortableDeckDto
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    [Required, StringLength(30)]
    public string LanguageCode { get; set; } = string.Empty;
    [Required]
    public List<SrsPortableCardDto> Cards { get; set; } = [];
}

public class SrsPortableCardDto
{
    [Required, StringLength(64)]
    public string SourceId { get; set; } = string.Empty;
    [Required, StringLength(100)]
    public string Term { get; set; } = string.Empty;
    public string? Translation { get; set; }
    public int Flag { get; set; }
    [Required]
    public List<string> Tags { get; set; } = [];
    public bool ExamplesDisabled { get; set; }
    [Required]
    public List<SrsPortableExampleDto> Examples { get; set; } = [];
    public SrsPortableProgressDto? Progress { get; set; }
}

public record SrsPortableExampleDto(string Sentence, string? SourceTitle, DateTime CreatedAt, bool Selected);

public class SrsPortableProgressDto
{
    public DateTime CreatedAt { get; set; }
    public DateTime DueAt { get; set; }
    public DateTime? LastReviewedAt { get; set; }
    public int Interval { get; set; }
    public int Repetitions { get; set; }
    public int Lapses { get; set; }
    public double? Stability { get; set; }
    public double? Difficulty { get; set; }
    public bool IsLearning { get; set; }
    public int LearningStep { get; set; }
    public bool HasGraduated { get; set; }
    [Required]
    public List<SrsPortableReviewDto> History { get; set; } = [];
}

public record SrsPortableReviewDto(DateTime ReviewedAt, int Grade, int Kind, int? DurationMs, DateOnly? StudyDay,
    int? NewInterval, int OldInterval, bool WasLearning, bool HadGraduated, DateTime? PreviousReviewAt,
    double? OldStability = null, double? OldDifficulty = null, int? WordStatusBefore = null, int? WordStatusAfter = null);

public class SrsPortableImportDto
{
    [Required]
    public SrsPortableDeckDto Package { get; set; } = new();
    public int? DeckId { get; set; }
    public bool RestoreProgress { get; set; }
}

public record SrsPortableImportItemDto(string Term, string Outcome, bool RestoresProgress);
public record SrsPortableImportResultDto(int Additions, int Skipped, List<SrsPortableImportItemDto> Items);
