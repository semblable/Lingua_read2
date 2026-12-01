using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Authorization;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Tokenization;
namespace LinguaReadApi.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class TextsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ILogger<TextsController> _logger;
        private readonly IUserActivityService _userActivityService; // Inject activity service
        private readonly WordLinkingChannel _wordLinkingChannel;
        private const int MaxRecentTexts = 5;
        // Most Portuguese headwords already match the reader's lookup key verbatim. Probe
        // other spellings too: this includes phrases, capitals and legacy Unicode forms.
        private const string PortugueseNonCanonicalTerm = "[^a-zàáâãçéêíóôõúü0-9'-]";
        private const int MaxStoredTermLength = 100;
        private static readonly JsonSerializerOptions StructuredContentJsonOptions = new(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly StatsRecomputeService _statsRecompute;

        public TextsController(AppDbContext context, ILogger<TextsController> logger, IUserActivityService userActivityService, WordLinkingChannel wordLinkingChannel, StatsRecomputeService statsRecompute) // Inject services
        {
            _context = context;
            _logger = logger;
            _userActivityService = userActivityService; // Assign service
            _wordLinkingChannel = wordLinkingChannel;
            _statsRecompute = statsRecompute;
        }

        /// <summary>Where uploaded media lives; tests point it at a temp directory. Null is the app's wwwroot.</summary>
        internal string? WebRoot { get; init; }

        // GET: api/texts
        [HttpGet]
        public async Task<ActionResult<IEnumerable<TextDto>>> GetTexts([FromQuery] bool liveCoverage = false)
        {
            var userId = GetUserId();

            // Rank unread items from current vocabulary without rewriting cached text or book stats.
            var texts = await (from t in _context.Texts
                where t.UserId == userId && t.Tag != "srs-story"
                let isFinishedThisPass = t.IsFinished && (t.Book == null || t.Book.RereadStartedAt == null ||
                    t.LastCompletedAt >= t.Book.RereadStartedAt)
                let useLiveCoverage = liveCoverage && (t.WordLinkingStatus == "completed"
                    || (t.WordLinkingStatus == null && t.TextWords.Any()))
                    && !isFinishedThisPass && (t.Book == null || !t.Book.IsFinished)
                let countableWords = t.TextWords.Where(link => link.Word.Status != 6)
                orderby t.CreatedAt descending
                select new TextDto
                {
                    TextId = t.TextId,
                    Title = t.Title,
                    LanguageName = t.Language.Name,
                    CreatedAt = t.CreatedAt,
                    Tag = t.Tag,
                    IsAudioLesson = t.IsAudioLesson,
                    BookId = t.BookId,
                    BookTitle = t.Book != null ? t.Book.Title : null, // Include BookTitle
                    PartNumber = t.PartNumber,
                    BookIsFinished = t.Book != null && t.Book.IsFinished,
                    IsFinished = isFinishedThisPass,
                    FolderId = t.FolderId,
                    SortOrder = t.SortOrder,
                    TotalWords = useLiveCoverage ? countableWords.Sum(link => link.OccurrenceCount) : t.TotalWords,
                    KnownWords = useLiveCoverage
                        ? countableWords.Where(link => link.Word.Status >= 4 && link.Word.Status <= 5).Sum(link => link.OccurrenceCount)
                        : t.KnownWords,
                    WordLinkingStatus = t.WordLinkingStatus,
                    HasNoCountableWords = (useLiveCoverage || (t.TotalWords == 0 && t.WordLinkingStatus == "completed"))
                        && !countableWords.Any(),
                    StatsUpdatedAt = t.StatsUpdatedAt
                })
                .ToListAsync();

            // Fetch audio progress
            var progressDict = await _context.UserAudioLessonProgresses
                .Where(p => p.UserId == userId)
                .ToDictionaryAsync(p => p.TextId, p => p.CurrentPosition);

            foreach (var text in texts)
            {
                if (text.IsAudioLesson && progressDict.TryGetValue(text.TextId, out var progress))
                {
                    text.AudioProgress = progress;
                }
            }

            return texts;
        }

        // GET: api/texts/5
        [HttpGet("{id}")]
        public async Task<ActionResult<TextDetailDto>> GetText(int id)
        {
            var userId = GetUserId();
            var ifNoneMatch = Request.Headers.IfNoneMatch.ToString();
            var (textDto, etag, lastModified, notModified) = await _context.Database.CreateExecutionStrategy()
                .ExecuteAsync(ct => ReadTextDetailAsync(id, userId, ifNoneMatch, ct), HttpContext.RequestAborted);

            if (textDto == null)
                return NotFound();

            Response.Headers.ETag = etag;
            Response.Headers.LastModified = lastModified.ToString("R");
            Response.Headers.CacheControl = "private, no-cache";
            if (notModified)
                return StatusCode(304);

            textDto.StructuredContent = ReadStructuredContent(textDto.StructuredContentRaw, id);

            // Record the open after the read transaction, without loading or rewriting the text body.
            if (!HttpContext.RequestAborted.IsCancellationRequested)
            {
                try
                {
                    var textToUpdate = _context.Texts.Local.FirstOrDefault(t => t.TextId == id)
                        ?? _context.Texts.Attach(new Text { TextId = id, UserId = userId }).Entity;
                    textToUpdate.LastAccessedAt = DateTime.UtcNow;
                    _context.Entry(textToUpdate).Property(x => x.LastAccessedAt).IsModified = true;
                    await _context.SaveChangesAsync(HttpContext.RequestAborted);
                }
                catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Update of LastAccessedAt failed for TextId {TextId}", id);
                }
            }

            return textDto;
        }

        private async Task<(TextDetailDto? Text, string? ETag, DateTimeOffset LastModified, bool NotModified)> ReadTextDetailAsync(
            int id, Guid userId, string ifNoneMatch, CancellationToken cancellationToken)
        {
            // Both reads need the same snapshot if an edit can replace the source and its word links.
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(
                    _context.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable,
                    cancellationToken)
                : null;

            // Fetch the body once, independent of how many words the chapter links to.
            var textDto = await _context.Texts
                .AsNoTracking()
                .Where(t => t.TextId == id && t.UserId == userId)
                .Select(text => new TextDetailDto
                {
                    TextId = text.TextId,
                    Title = text.Title,
                    Content = text.Content,
                    SegmentationProfile = text.SegmentationProfile,
                    LanguageId = text.LanguageId,
                    LanguageCode = text.Language.Code,
                    LanguageName = text.Language.Name,
                    BookId = text.BookId,
                    FolderId = text.FolderId,
                    BookTitle = text.Book != null ? text.Book.Title : null,
                    IsAudioLesson = text.IsAudioLesson,
                    AudioFilePath = text.AudioFilePath,
                    Tag = text.Tag,
                    HasSrtContent = text.SrtContent != null,
                    WordLinkingStatus = text.WordLinkingStatus,
                    StructuredContentRaw = text.StructuredContent,
                    CreatedAt = text.CreatedAt,
                    TotalWords = text.TotalWords,
                    KnownWords = text.KnownWords,
                    StatsUpdatedAt = text.StatsUpdatedAt
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (textDto == null)
                return default;

            // A source edit can change the study revision without bumping StatsUpdatedAt.
            var modified = ToUtc(textDto.StatsUpdatedAt ?? textDto.CreatedAt);
            // Trim sub-second precision so the value round-trips cleanly through HTTP date format.
            var lastModified = DateTimeOffset.FromUnixTimeSeconds(new DateTimeOffset(modified).ToUnixTimeSeconds());
            var metadataFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{modified.Ticks}\n{textDto.Title}\n{textDto.Tag}\n{textDto.WordLinkingStatus}\n{textDto.StructuredContentRaw}\n{textDto.BookId}\n{textDto.BookTitle}\n{textDto.FolderId}\n{textDto.HasSrtContent}\n{textDto.TotalWords}\n{textDto.KnownWords}")))[..16];
            var etagPrefix = $"text-v3-{textDto.TextId}-{lastModified.ToUnixTimeSeconds()}-{textDto.StudyRevision}-{textDto.SegmentationProfile ?? "legacy"}-{metadataFingerprint}-";
            var countUnicodeScalars = _context.Database.IsNpgsql();

            string etag;
            var notModified = false;
            if (MightMatchIfNoneMatchPrefix(ifNoneMatch, etagPrefix))
            {
                var watermark = await ReadLinkedWordsWatermarkAsync(id, userId, cancellationToken);
                etag = $"\"{etagPrefix}{watermark.ToFingerprint()}\"";
                notModified = MatchesIfNoneMatch(ifNoneMatch, etag);
            }
            else
            {
                etag = string.Empty;
            }

            if (!notModified)
            {
                var linkedRows = await _context.TextWords
                    .AsNoTracking()
                    .Where(link => link.TextId == id && link.Word.UserId == userId)
                    .OrderBy(link => link.TextWordId)
                    .Select(link => new LinkedWordRow
                    {
                        TextWordId = link.TextWordId,
                        WordId = link.Word.WordId,
                        Term = link.Word.Term,
                        Status = link.Word.Status,
                        HasTranslation = link.Word.Translation != null,
                        Translation = link.Word.Translation != null ? link.Word.Translation.Translation : null,
                        LastEditedAt = link.Word.LastEditedAt,
                        LastStatusEditedAt = link.Word.LastStatusEditedAt,
                        LastTranslationEditedAt = link.Word.LastTranslationEditedAt,
                        TranslationCreatedAt = link.Word.Translation != null ? (DateTime?)link.Word.Translation.CreatedAt : null,
                        TranslationUpdatedAt = link.Word.Translation != null ? link.Word.Translation.UpdatedAt : null
                    })
                    .ToListAsync(cancellationToken);

                textDto.Words = linkedRows.Select(row => new WordDto
                {
                    WordId = row.WordId,
                    Term = row.Term,
                    Status = row.Status,
                    Translation = row.Translation
                }).ToList();

                var watermark = ComputeLinkedWordsWatermark(linkedRows, countUnicodeScalars);
                etag = $"\"{etagPrefix}{watermark.ToFingerprint()}\"";
            }

            if (transaction != null)
                await transaction.CommitAsync(cancellationToken);

            return (textDto, etag, lastModified, notModified);
        }

        private async Task<LinkedWordsWatermark> ReadLinkedWordsWatermarkAsync(int textId, Guid userId, CancellationToken cancellationToken)
        {
            // Explicit joins keep EF Core from emitting correlated scalar subqueries per aggregate.
            var aggregate = await (
                from link in _context.TextWords.AsNoTracking()
                join word in _context.Words.AsNoTracking() on link.WordId equals word.WordId
                join trans in _context.WordTranslations.AsNoTracking() on word.WordId equals trans.WordId into transGroup
                from trans in transGroup.DefaultIfEmpty()
                where link.TextId == textId && word.UserId == userId
                group new { link, word, trans } by 1 into g
                select new LinkedWordsAggregateRow
                {
                    Count = g.Count(),
                    MaxTextWordId = g.Max(x => x.link.TextWordId),
                    WordIdSum = g.Sum(x => (long)x.link.WordId),
                    StatusSum = g.Sum(x => (long)x.word.Status),
                    TermLengthSum = g.Sum(x => (long)x.word.Term.Length),
                    TranslationCount = g.Sum(x => x.trans != null ? 1 : 0),
                    TranslationLengthSum = g.Sum(x => x.trans != null ? (long)x.trans.Translation.Length : 0L),
                    MaxLastEdited = g.Max(x => x.word.LastEditedAt),
                    MaxLastStatusEdited = g.Max(x => x.word.LastStatusEditedAt),
                    MaxLastTranslationEdited = g.Max(x => x.word.LastTranslationEditedAt),
                    MaxTranslationCreated = g.Max(x => x.trans != null ? (DateTime?)x.trans.CreatedAt : null),
                    MaxTranslationUpdated = g.Max(x => x.trans != null ? x.trans.UpdatedAt : null)
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (aggregate == null)
                return LinkedWordsWatermark.Empty;

            return new LinkedWordsWatermark(
                aggregate.Count,
                aggregate.MaxTextWordId,
                aggregate.WordIdSum,
                aggregate.StatusSum,
                aggregate.TermLengthSum,
                aggregate.TranslationCount,
                aggregate.TranslationLengthSum,
                UtcTicksOrZero(aggregate.MaxLastEdited),
                UtcTicksOrZero(aggregate.MaxLastStatusEdited),
                UtcTicksOrZero(aggregate.MaxLastTranslationEdited),
                UtcTicksOrZero(aggregate.MaxTranslationCreated),
                UtcTicksOrZero(aggregate.MaxTranslationUpdated));
        }

        private static LinkedWordsWatermark ComputeLinkedWordsWatermark(IReadOnlyList<LinkedWordRow> rows, bool countUnicodeScalars)
        {
            if (rows.Count == 0)
                return LinkedWordsWatermark.Empty;

            int maxTextWordId = int.MinValue;
            long wordIdSum = 0;
            long statusSum = 0;
            long termLengthSum = 0;
            int translationCount = 0;
            long translationLengthSum = 0;
            long maxLastEditedTicks = 0;
            long maxLastStatusEditedTicks = 0;
            long maxLastTranslationEditedTicks = 0;
            long maxTranslationCreatedTicks = 0;
            long maxTranslationUpdatedTicks = 0;

            foreach (var row in rows)
            {
                if (row.TextWordId > maxTextWordId)
                    maxTextWordId = row.TextWordId;

                wordIdSum += row.WordId;
                statusSum += row.Status;
                termLengthSum += CountLengthUnits(row.Term, countUnicodeScalars);

                if (row.HasTranslation)
                {
                    translationCount++;
                    translationLengthSum += CountLengthUnits(row.Translation, countUnicodeScalars);
                }

                maxLastEditedTicks = Math.Max(maxLastEditedTicks, UtcTicksOrZero(row.LastEditedAt));
                maxLastStatusEditedTicks = Math.Max(maxLastStatusEditedTicks, UtcTicksOrZero(row.LastStatusEditedAt));
                maxLastTranslationEditedTicks = Math.Max(maxLastTranslationEditedTicks, UtcTicksOrZero(row.LastTranslationEditedAt));
                maxTranslationCreatedTicks = Math.Max(maxTranslationCreatedTicks, UtcTicksOrZero(row.TranslationCreatedAt));
                maxTranslationUpdatedTicks = Math.Max(maxTranslationUpdatedTicks, UtcTicksOrZero(row.TranslationUpdatedAt));
            }

            return new LinkedWordsWatermark(
                rows.Count,
                maxTextWordId,
                wordIdSum,
                statusSum,
                termLengthSum,
                translationCount,
                translationLengthSum,
                maxLastEditedTicks,
                maxLastStatusEditedTicks,
                maxLastTranslationEditedTicks,
                maxTranslationCreatedTicks,
                maxTranslationUpdatedTicks);
        }

        private static int CountLengthUnits(string? value, bool countUnicodeScalars)
        {
            if (string.IsNullOrEmpty(value))
                return 0;
            if (!countUnicodeScalars)
                return value.Length;

            var count = 0;
            foreach (var _ in value.EnumerateRunes())
                count++;
            return count;
        }

        private static DateTime ToUtc(DateTime value) => value.Kind == DateTimeKind.Local
            ? value.ToUniversalTime()
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);

        private static long UtcTicksOrZero(DateTime? dt) => dt.HasValue ? ToUtc(dt.Value).Ticks : 0L;

        private static bool MightMatchIfNoneMatchPrefix(string ifNoneMatch, string etagPrefix)
        {
            if (string.IsNullOrWhiteSpace(ifNoneMatch)) return false;
            foreach (var token in ifNoneMatch.Split(','))
            {
                var candidate = token.Trim();
                if (candidate == "*")
                    return true;

                if (candidate.StartsWith("W/", StringComparison.Ordinal))
                    candidate = candidate[2..];

                if (candidate.Length >= 2 && candidate[0] == '"' && candidate[^1] == '"'
                    && candidate.AsSpan(1, candidate.Length - 2).StartsWith(etagPrefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool MatchesIfNoneMatch(string ifNoneMatch, string etag)
        {
            if (string.IsNullOrWhiteSpace(ifNoneMatch)) return false;
            foreach (var token in ifNoneMatch.Split(','))
            {
                var candidate = token.Trim();
                if (candidate == "*" || candidate == etag || candidate == "W/" + etag)
                    return true;
            }
            return false;
        }

        internal readonly record struct LinkedWordsWatermark(
            int Count,
            int MaxTextWordId,
            long WordIdSum,
            long StatusSum,
            long TermLengthSum,
            int TranslationCount,
            long TranslationLengthSum,
            long MaxLastEditedTicks,
            long MaxLastStatusEditedTicks,
            long MaxLastTranslationEditedTicks,
            long MaxTranslationCreatedTicks,
            long MaxTranslationUpdatedTicks)
        {
            public static LinkedWordsWatermark Empty => new(0, 0, 0L, 0L, 0L, 0, 0L, 0L, 0L, 0L, 0L, 0L);

            public string ToFingerprint()
            {
                var payload = $"{Count}\n{MaxTextWordId}\n{WordIdSum}\n{StatusSum}\n{TermLengthSum}\n{TranslationCount}\n{TranslationLengthSum}\n{MaxLastEditedTicks}\n{MaxLastStatusEditedTicks}\n{MaxLastTranslationEditedTicks}\n{MaxTranslationCreatedTicks}\n{MaxTranslationUpdatedTicks}";
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
            }
        }

        private sealed class LinkedWordsAggregateRow
        {
            public int Count { get; init; }
            public int MaxTextWordId { get; init; }
            public long WordIdSum { get; init; }
            public long StatusSum { get; init; }
            public long TermLengthSum { get; init; }
            public int TranslationCount { get; init; }
            public long TranslationLengthSum { get; init; }
            public DateTime? MaxLastEdited { get; init; }
            public DateTime? MaxLastStatusEdited { get; init; }
            public DateTime? MaxLastTranslationEdited { get; init; }
            public DateTime? MaxTranslationCreated { get; init; }
            public DateTime? MaxTranslationUpdated { get; init; }
        }

        private sealed class LinkedWordRow
        {
            public int TextWordId { get; init; }
            public int WordId { get; init; }
            public string Term { get; init; } = string.Empty;
            public int Status { get; init; }
            public bool HasTranslation { get; init; }
            public string? Translation { get; init; }
            public DateTime? LastEditedAt { get; init; }
            public DateTime? LastStatusEditedAt { get; init; }
            public DateTime? LastTranslationEditedAt { get; init; }
            public DateTime? TranslationCreatedAt { get; init; }
            public DateTime? TranslationUpdatedAt { get; init; }
        }

        [HttpGet("{id}/reader-vocabulary")]
        public async Task<ActionResult<List<WordDto>>> GetReaderVocabulary(int id, [FromQuery] string? revision = null,
            CancellationToken cancellationToken = default)
        {
            var userId = GetUserId();
            var source = await _context.Texts.AsNoTracking()
                .Where(text => text.TextId == id && text.UserId == userId)
                .Select(text => new { text.Language, text.Content, text.StructuredContent, text.SrtContent,
                    text.AudioFilePath, text.LanguageId, text.SegmentationProfile })
                .FirstOrDefaultAsync(cancellationToken);
            if (source == null || !string.IsNullOrEmpty(source.SegmentationProfile)
                || !source.Language.Code.Trim().Replace('_', '-').Split('-', 2)[0].Equals("pt", StringComparison.OrdinalIgnoreCase))
                return NotFound();
            if (revision != null && revision != LessonStudyActivity.Revision(source.Content, source.LanguageId, source.AudioFilePath))
                return Conflict();

            var content = new List<string> { source.Content };
            foreach (var block in ReadStructuredContent(source.StructuredContent, id))
                if (!string.IsNullOrWhiteSpace(block?.Text)) content.Add(block.Text);
            if (!string.IsNullOrWhiteSpace(source.SrtContent))
            {
                var cues = ParseSrtCues(source.SrtContent);
                var cueLines = string.Join("\n", cues.SelectMany(cue => cue));
                if (!string.IsNullOrEmpty(cueLines)) content.Add(cueLines);
                var flowTranscript = JoinPortugueseFlowTranscript(cues);
                if (!string.IsNullOrEmpty(flowTranscript) && !content.Contains(flowTranscript, StringComparer.Ordinal))
                    content.Add(flowTranscript);
            }

            var language = Tokenizer.ForTextProfile(source.Language, source.SegmentationProfile);
            // Sentence mode collapses whitespace before it applies substitutions.
            if (Tokenizer.ParseCharacterSubstitutions(language?.CharacterSubstitutions)
                .Any(pair => pair.Old.Any(char.IsWhiteSpace)))
            {
                var sentenceForms = content.Select(part => Regex.Replace(part, @"\s+", " "))
                    .Except(content, StringComparer.Ordinal).ToArray();
                content.AddRange(sentenceForms);
            }

            // Language substitutions apply to displayed text, while stored-word lookups
            // apply the built-ins only. Use both stages, as the reader does.
            var lookupLanguage = new Language { Code = source.Language.Code };
            var hasFallbackTokenizerDiff = !string.IsNullOrEmpty(language?.CharacterSubstitutions)
                || !string.Equals(language?.WordCharacters?.Trim(), lookupLanguage.WordCharacters?.Trim(), StringComparison.Ordinal);
            var sourceKeysList = content.Select(part => Tokenizer.NormalizeKey(
                Tokenizer.NormalizeText(part, language), lookupLanguage)).ToList();
            if (hasFallbackTokenizerDiff)
            {
                foreach (var part in content)
                {
                    var fallbackKey = Tokenizer.NormalizeKey(part, lookupLanguage);
                    if (!sourceKeysList.Contains(fallbackKey, StringComparer.Ordinal))
                        sourceKeysList.Add(fallbackKey);
                }
            }
            var sourceKeys = sourceKeysList.ToArray();
            var selectionKey = Regex.Replace(string.Join(' ', sourceKeys), @"\s+", " ");
            var terms = new HashSet<string>(StringComparer.Ordinal);
            void CollectTerms(string part, Language? tokenizerLanguage)
            {
                foreach (var token in Tokenizer.Tokenize(part, tokenizerLanguage).Tokens)
                {
                    if (!token.IsWord) continue;
                    var key = Tokenizer.NormalizeKey(token.Text, lookupLanguage);
                    // Bulk translation and grading also check every component of a compound.
                    if (key.Contains('-'))
                    {
                        foreach (var component in key.Split('-', StringSplitOptions.RemoveEmptyEntries))
                        {
                            var componentKey = Tokenizer.NormalizeKey(component, lookupLanguage);
                            if (componentKey.Length != 0) terms.Add(componentKey);
                        }
                    }
                    // A saved phrase may end partway through a word. The reader resumes
                    // tokenization at that point and still needs the remaining word's row.
                    for (int start = Math.Max(0, key.Length - MaxStoredTermLength); start < key.Length; start++)
                    {
                        if (!char.IsLowSurrogate(key[start])) terms.Add(key[start..]);
                    }
                }
            }
            foreach (var part in content)
            {
                CollectTerms(part, language);
                if (hasFallbackTokenizerDiff)
                    CollectTerms(part, lookupLanguage);
            }

            var candidateTerms = terms.ToArray();
            var links = _context.TextWords.Where(link => link.TextId == id).Select(link => link.WordId);
            var candidates = await _context.Words.AsNoTracking()
                .Where(word => word.UserId == userId && word.LanguageId == source.LanguageId)
                .Where(word => candidateTerms.Contains(word.Term) || links.Contains(word.WordId)
                    || Regex.IsMatch(word.Term, PortugueseNonCanonicalTerm))
                .Select(word => new
                {
                    Linked = links.Contains(word.WordId),
                    Word = new WordDto { WordId = word.WordId, Term = word.Term, Status = word.Status,
                        Translation = word.Translation != null ? word.Translation.Translation : null }
                }).ToListAsync(cancellationToken);

            Response.Headers.CacheControl = "private, no-store";
            return candidates.Where(candidate =>
            {
                if (candidate.Linked || terms.Contains(candidate.Word.Term)) return true;
                var key = Tokenizer.NormalizeKey(candidate.Word.Term, lookupLanguage);
                return key.Length != 0 && (terms.Contains(key) || selectionKey.Contains(key, StringComparison.Ordinal)
                    || sourceKeys.Any(part => part.Contains(key, StringComparison.Ordinal)));
            }).Select(candidate => candidate.Word).ToList();
        }

        private List<ReaderContentBlock> ReadStructuredContent(string? raw, int textId)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    return JsonSerializer.Deserialize<List<ReaderContentBlock>>(raw, StructuredContentJsonOptions) ?? new();
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Failed to deserialize structured content for TextId {TextId}", textId);
                }
            }
            return new();
        }

        // GET: api/texts/{id}/srt - Lazy-load SRT content separately from main text payload
        [HttpGet("{id}/srt")]
        public async Task<ActionResult<string>> GetSrtContent(int id)
        {
            var userId = GetUserId();
            var srtContent = await _context.Texts
                .AsNoTracking()
                .Where(t => t.TextId == id && t.UserId == userId)
                .Select(t => t.SrtContent)
                .FirstOrDefaultAsync();

            if (srtContent == null)
                return NotFound();

            return Content(srtContent, "text/plain");
        }

        // GET: api/texts/{id}/word-linking-status - Poll word linking status
        [HttpGet("{id}/word-linking-status")]
        public async Task<ActionResult> GetWordLinkingStatus(int id)
        {
            var userId = GetUserId();
            var status = await _context.Texts
                .AsNoTracking()
                .Where(t => t.TextId == id && t.UserId == userId)
                .Select(t => new { t.WordLinkingStatus })
                .FirstOrDefaultAsync();

            if (status == null)
                return NotFound();

            return Ok(status);
        }

        // GET: api/texts/recent
        [HttpGet("recent")]
        public async Task<ActionResult<IEnumerable<RecentTextDto>>> GetRecentTexts()
        {
            var userId = GetUserId();

            var candidates = _context.Texts.AsNoTracking()
                .Where(t => t.UserId == userId
                         && t.LastAccessedAt != null
                         && (t.Book == null || t.Book.RereadStartedAt == null || t.LastAccessedAt >= t.Book.RereadStartedAt)
                         && t.Tag != "srs-story");
            // Exclude older parts in SQL before limiting metadata to five rows.
            // TextId breaks recency ties consistently within and between books.
            var recentTexts = await candidates
                .Where(t => t.BookId == null || !candidates.Any(other => other.BookId == t.BookId &&
                    (other.LastAccessedAt > t.LastAccessedAt ||
                     (other.LastAccessedAt == t.LastAccessedAt && other.TextId > t.TextId))))
                .OrderByDescending(t => t.LastAccessedAt)
                .ThenByDescending(t => t.TextId)
                .Take(MaxRecentTexts)
                .Select(t => new RecentTextDto
                {
                    TextId = t.TextId,
                    Title = t.Title,
                    LanguageName = t.Language.Name,
                    LastAccessedAt = t.LastAccessedAt ?? DateTime.MinValue,
                    IsAudioLesson = t.IsAudioLesson,
                    BookId = t.BookId,
                    BookTitle = t.Book != null ? t.Book.Title : null,
                    PartNumber = t.PartNumber,
                    TotalWords = t.TotalWords,
                    KnownWords = t.KnownWords,
                    CoverImagePath = t.Book != null ? t.Book.CoverImagePath : t.ImagePath,
                    IsFinished = t.IsFinished && (t.Book == null || t.Book.RereadStartedAt == null ||
                        t.LastCompletedAt >= t.Book.RereadStartedAt)
                })
                .ToListAsync();

            // Enrich only the five visible entries. Opening Home must not call GetText:
            // that endpoint updates LastAccessedAt and would change the resume order.
            var ids = recentTexts.Select(t => t.TextId).ToList();
            var previews = await _context.Texts.AsNoTracking()
                .Where(t => t.UserId == userId && ids.Contains(t.TextId))
                .Select(t => new { t.TextId, t.Content, t.SrtContent })
                .ToDictionaryAsync(t => t.TextId);
            var reading = await _context.UserSentenceProgresses.AsNoTracking()
                .Where(p => p.UserId == userId && ids.Contains(p.TextId))
                .ToDictionaryAsync(p => p.TextId);
            var audio = await _context.UserAudioLessonProgresses.AsNoTracking()
                .Where(p => p.UserId == userId && ids.Contains(p.TextId))
                .ToDictionaryAsync(p => p.TextId);
            foreach (var text in recentTexts)
            {
                if (previews.TryGetValue(text.TextId, out var source))
                {
                    var plainText = System.Net.WebUtility.HtmlDecode(
                        System.Text.RegularExpressions.Regex.Replace(source.Content, "<[^>]*>", " ")).Trim();
                    text.Preview = plainText[..Math.Min(plainText.Length, 320)];
                    // Subtitle end time is an estimate of the lesson length, not media metadata.
                    if (text.IsAudioLesson && !string.IsNullOrWhiteSpace(source.SrtContent))
                    {
                        var ends = System.Text.RegularExpressions.Regex.Matches(source.SrtContent,
                            @"-->\s*(\d{1,3}):(\d{2}):(\d{2})[,.](\d{3})");
                        foreach (System.Text.RegularExpressions.Match end in ends)
                        {
                            var seconds = int.Parse(end.Groups[1].Value) * 3600d
                                + int.Parse(end.Groups[2].Value) * 60d + int.Parse(end.Groups[3].Value)
                                + int.Parse(end.Groups[4].Value) / 1000d;
                            text.AudioDurationSeconds = Math.Max(text.AudioDurationSeconds ?? 0, seconds);
                        }
                    }
                }
                if (reading.TryGetValue(text.TextId, out var read))
                    text.ReadWords = read.CreditedWordCount;
                if (audio.TryGetValue(text.TextId, out var listen))
                    text.AudioPositionSeconds = listen.CurrentPosition;
            }

            return recentTexts;
        }

        // POST: api/texts/admin/relink-all
        // This utility endpoint fixes existing texts that were created without proper word linking
        [Authorize(Policy = AdminOnlyRequirement.PolicyName)] // Shared admin gate; see AdminOnlyPolicy.cs
        [HttpPost("admin/relink-all")]
        public async Task<IActionResult> RelinkAllTextWords()
        {
            var userId = GetUserId();
            _logger.LogInformation("Starting retroactive word linking for user {UserId}", userId);

            var texts = await _context.Texts
                .Where(t => t.UserId == userId)
                .ToListAsync();

            int processedCount = 0;
            int errorCount = 0;

            foreach (var text in texts)
            {
                try
                {
                    await WordLinker.RelinkAsync(_context, text.TextId, text.Content, text.LanguageId, userId);
                    processedCount++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to relink words for text {TextId}", text.TextId);
                    errorCount++;
                }
            }

            return Ok(new {
                message = "Retroactive word linking complete",
                processedCount,
                errorCount
            });
        }

        // POST: api/texts/admin/recompute-stats
        // Trigger the same sweep StatsRecomputeService runs nightly.
        // Safety valve for refreshing book/text "% unknown" stats after
        // a tokenizer-version bump or other out-of-band data change,
        // without waiting for 03:00 UTC.
        [Authorize(Policy = AdminOnlyRequirement.PolicyName)] // Shared admin gate; see AdminOnlyPolicy.cs
        [HttpPost("admin/recompute-stats")]
        public async Task<IActionResult> RecomputeStats(CancellationToken ct)
        {
            _logger.LogInformation("Admin-triggered stats recompute requested.");
            await _statsRecompute.RecomputeAllAsync(ct);
            return Ok(new { message = "Stats recompute complete." });
        }


        // POST: api/texts
        [HttpPost]
        public async Task<ActionResult<TextDto>> CreateText([FromBody] CreateTextDto createTextDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var userId = GetUserId();

            // Check if language exists
            var language = await _context.Languages.FindAsync(createTextDto.LanguageId);
            if (language == null)
            {
                return BadRequest("Invalid language ID");
            }

            if (createTextDto.SegmentationProfile != null &&
                !IsValidSegmentationProfile(createTextDto.SegmentationProfile, language.Code))
            {
                return BadRequest("SegmentationProfile must match the selected language (jieba-v1 for Chinese, tinysegmenter-ja-v1 for Japanese, thai-dict-v1 for Thai).");
            }

            if (createTextDto.FolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, createTextDto.FolderId.Value))
            {
                return BadRequest("Folder not found");
            }

            var text = new Text
            {
                Title = createTextDto.Title,
                Content = createTextDto.Content,
                SegmentationProfile = createTextDto.SegmentationProfile,
                LanguageId = createTextDto.LanguageId,
                UserId = userId,
                FolderId = createTextDto.FolderId,
                SortOrder = await LibrarySortOrder.MaxAsync(_context, userId, createTextDto.FolderId) + 1,
                Tag = createTextDto.Tag, // Assign the tag
                CreatedAt = DateTime.UtcNow,
                LastAccessedAt = null, // Explicitly null on creation
                WordLinkingStatus = "processing"
            };

            _context.Texts.Add(text);
            await _context.SaveChangesAsync();

            // --- Queue word linking to run in background ---
            // Same path books/audio use: keeps large pasted texts from blocking
            // the response. The reader polls word-linking-status and refetches
            // once the background service marks the text "completed".
            await _wordLinkingChannel.Writer.WriteAsync(
                new WordLinkingRequest(text.TextId, text.Content, text.LanguageId, userId));

            var textDto = new TextDto
            {
                TextId = text.TextId,
                Title = text.Title,
                LanguageName = language?.Name ?? "Unknown", // Handle potential null
                CreatedAt = text.CreatedAt,
                Tag = text.Tag,
                IsAudioLesson = text.IsAudioLesson,
                BookId = text.BookId,
                BookTitle = null // No book on direct text creation
            };

            return CreatedAtAction(nameof(GetText), new { id = text.TextId }, textDto);
        }

        // POST: api/texts/audio
        [HttpPost("audio")]
        [Consumes("multipart/form-data")] // Specify content type
        [RequestSizeLimit(5120L * 1024 * 1024)] // 5 GB limit
        [RequestFormLimits(MultipartBodyLengthLimit = 5120L * 1024 * 1024, ValueLengthLimit = int.MaxValue)] // 5 GB limit
        public async Task<ActionResult<TextDto>> CreateAudioLesson([FromForm] CreateAudioLessonDto createAudioLessonDto)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (createAudioLessonDto.AudioFile == null || createAudioLessonDto.AudioFile.Length == 0)
            {
                return BadRequest("Audio file is required.");
            }

            if (createAudioLessonDto.SrtFile == null || createAudioLessonDto.SrtFile.Length == 0)
            {
                return BadRequest("SRT file is required.");
            }

            // Basic validation for file types (can be improved)
            if (!createAudioLessonDto.AudioFile.ContentType.StartsWith("audio/"))
            {
                return BadRequest("Invalid audio file type.");
            }
            // SRT files often don't have a standard MIME type, check extension
            if (!createAudioLessonDto.SrtFile.FileName.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
            {
                 return BadRequest("Invalid SRT file type. Must be .srt");
            }


            var userId = GetUserId();

            // Check if language exists
            var language = await _context.Languages.FindAsync(createAudioLessonDto.LanguageId);
            if (language == null) return BadRequest("Invalid language ID");
            if (createAudioLessonDto.SegmentationProfile != null &&
                !IsValidSegmentationProfile(createAudioLessonDto.SegmentationProfile, language.Code))
            {
                return BadRequest("SegmentationProfile must match the selected language (jieba-v1 for Chinese, tinysegmenter-ja-v1 for Japanese, thai-dict-v1 for Thai).");
            }

            // Checked before the audio is written to disk, so a bad folder leaves no orphaned file.
            if (createAudioLessonDto.FolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, createAudioLessonDto.FolderId.Value))
            {
                return BadRequest("Folder not found");
            }

            string? audioFilePath = null;
            string? srtContent = null;
            string? transcript = null;

            try
            {
                // --- 1. Save Audio File ---
                var audioFileName = $"{Guid.NewGuid()}_{UploadFileName.Get(createAudioLessonDto.AudioFile.FileName)}";
                var userAudioDir = Path.Combine(WebRoot ?? "wwwroot", "audio_lessons", userId.ToString()); // Consider configuration for base path
                Directory.CreateDirectory(userAudioDir); // Ensure directory exists
                var fullAudioPath = Path.Combine(userAudioDir, audioFileName);

                using (var stream = new FileStream(fullAudioPath, FileMode.CreateNew))
                {
                    // Track the file after opening it so a failed copy can remove it.
                    audioFilePath = Path.Combine("audio_lessons", userId.ToString(), audioFileName).Replace("\\", "/");
                    await createAudioLessonDto.AudioFile.CopyToAsync(stream);
                }


                // --- 2. Read and Parse SRT File ---
                using (var reader = new StreamReader(createAudioLessonDto.SrtFile.OpenReadStream()))
                {
                    srtContent = await reader.ReadToEndAsync();
                }
                transcript = ParseSrt(srtContent); // Placeholder for SRT parsing function

                if (string.IsNullOrWhiteSpace(transcript))
                {
                    TryDeleteAudioFile(audioFilePath);
                    return BadRequest("Could not parse transcript from SRT file.");
                }

                // --- 3. Create Text Entity ---
                var text = new Text
                {
                    Title = createAudioLessonDto.Title,
                    Content = transcript, // Use parsed transcript as main content
                    SegmentationProfile = createAudioLessonDto.SegmentationProfile,
                    LanguageId = createAudioLessonDto.LanguageId,
                    UserId = userId,
                    FolderId = createAudioLessonDto.FolderId,
                    SortOrder = await LibrarySortOrder.MaxAsync(_context, userId, createAudioLessonDto.FolderId) + 1,
                    CreatedAt = DateTime.UtcNow,
                    IsAudioLesson = true,
                    AudioFilePath = audioFilePath,
                    SrtContent = srtContent,
                    Tag = createAudioLessonDto.Tag, // Assign the tag
                    LastAccessedAt = null // Explicitly null on creation
                };

                text.WordLinkingStatus = "processing";
                _context.Texts.Add(text);
                await _context.SaveChangesAsync();

                // --- Queue word linking to run in background ---
                await _wordLinkingChannel.Writer.WriteAsync(
                    new WordLinkingRequest(text.TextId, transcript, text.LanguageId, userId));

                // --- 4. Return Response ---

                var textDto = new TextDto
                {
                    TextId = text.TextId,
                    Title = text.Title,
                    LanguageName = language?.Name ?? "Unknown", // Handle potential null language
                    CreatedAt = text.CreatedAt,
                    Tag = text.Tag,
                    IsAudioLesson = text.IsAudioLesson,
                    BookId = text.BookId,
                    BookTitle = null // No book context here
                };

                return CreatedAtAction(nameof(GetText), new { id = text.TextId }, textDto);
            }
            catch (Exception ex) // Basic error handling
            {
                _logger.LogError(ex, "Error creating audio lesson for user {UserId}", userId); // Use structured logging
                // Consider cleanup: delete saved audio file if creation fails halfway
                // Attempt to delete saved file on error
                TryDeleteAudioFile(audioFilePath);
                return StatusCode(500, $"Internal server error: {ex.Message}");
            }
        }

        private void TryDeleteAudioFile(string? relativeAudioPath)
            => BookAssetStorage.DeleteAudioLessonFile(relativeAudioPath, _logger, WebRoot);

        internal static string ParseSrt(string srtContent)
            => string.Join("\n", ParseSrtCues(srtContent).SelectMany(cue => cue));

        private static List<List<string>> ParseSrtCues(string srtContent)
        {
            var lines = srtContent.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            var cues = new List<List<string>>();
            List<string>? currentCue = null;
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) { currentCue = null; continue; }
                if (Regex.IsMatch(line, @"^\s*\d+:\d{2}:\d{2}[,.]\d+\s*-->\s*\d+:\d{2}:\d{2}[,.]\d+"))
                {
                    currentCue = new List<string>();
                    cues.Add(currentCue);
                    continue;
                }
                // Sequence numbers occur before timing lines; inside a cue,
                // numbers such as "1984" are spoken dialogue and must survive.
                if (currentCue != null) currentCue.Add(line.Trim());
            }
            return cues;
        }

        private static string JoinPortugueseFlowTranscript(List<List<string>> cues)
        {
            var sb = new System.Text.StringBuilder();
            string? previous = null;
            foreach (var cue in cues)
            {
                var text = Regex.Replace(string.Join(" ", cue), @"\s+", " ").Trim();
                if (text.Length == 0) continue;
                if (previous != null)
                {
                    var noSpace = Regex.IsMatch(text, @"^[,.;:!?，。！？；：、…\])}»”’」』】]")
                        || Regex.IsMatch(previous, @"[([{«“‘「『【¿¡]$")
                        || (Regex.IsMatch(previous, @"[\p{L}\p{M}][-‐‑]$") && Regex.IsMatch(text, @"^[\p{L}\p{M}]"));
                    if (!noSpace) sb.Append(' ');
                }
                sb.Append(text);
                previous = text;
            }
            return sb.ToString();
        }

        // POST: api/texts/audio/batch
        [HttpPost("audio/batch")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(5120L * 1024 * 1024)] // Increase limit for batch uploads to 5GB
        [RequestFormLimits(MultipartBodyLengthLimit = 5120L * 1024 * 1024, ValueLengthLimit = int.MaxValue)]
        public async Task<ActionResult> CreateAudioLessonsBatch([FromForm] CreateAudioLessonsBatchDto dto, List<IFormFile> files)
        {
            if (files == null || files.Count == 0)
            {
                return BadRequest("No files uploaded.");
            }
             if (!ModelState.IsValid) // Validate DTO
            {
                return BadRequest(ModelState);
            }

            var userId = GetUserId();
            _logger.LogInformation("Starting batch audio lesson creation for user {UserId}. Files received: {FileCount}", userId, files.Count);

            // Check language exists
            var language = await _context.Languages.FindAsync(dto.LanguageId);
            if (language == null) return BadRequest("Invalid language ID provided for the batch.");
            if (dto.SegmentationProfile != null &&
                !IsValidSegmentationProfile(dto.SegmentationProfile, language.Code))
            {
                return BadRequest("SegmentationProfile must match the selected language (jieba-v1 for Chinese, tinysegmenter-ja-v1 for Japanese, thai-dict-v1 for Thai).");
            }

            if (dto.FolderId.HasValue && !await _context.UserOwnsFolderAsync(userId, dto.FolderId.Value))
            {
                return BadRequest("Folder not found.");
            }

            var createdCount = 0;
            var skippedFiles = new List<string>();
            var createdLessons = new List<(Text text, string transcript)>();

            // --- Start: Fuzzy Pairing Logic ---
            var fileInfos = files.Select(f => ParseFileInfo(f)).ToList();

            var mp3Infos = fileInfos.Where(fi => fi.Type == FileType.MP3 && !fi.HasError).ToList();
            var srtInfos = fileInfos.Where(fi => fi.Type == FileType.SRT && !fi.HasError).ToList();
            var availableSrts = new List<FileInfoResult>(srtInfos); // Track unmatched SRTs

            var processedFiles = new HashSet<string>(); // Track original filenames that have been processed (paired or skipped)

            _logger.LogInformation("Attempting fuzzy pairing. MP3s found: {Mp3Count}, SRTs found: {SrtCount}", mp3Infos.Count, srtInfos.Count);

            // Process each MP3 individually and find the best matching SRT
            foreach (var mp3Info in mp3Infos)
            {
                if (processedFiles.Contains(mp3Info.OriginalName))
                    continue;

                processedFiles.Add(mp3Info.OriginalName);

                // Find best matching SRT using longest common prefix
                var bestMatch = FindBestSrtMatch(mp3Info, availableSrts);

                if (bestMatch != null)
                {
                    var srtInfo = bestMatch;
                    availableSrts.Remove(srtInfo); // Remove from available pool
                    processedFiles.Add(srtInfo.OriginalName); // Mark SRT as processed

                    _logger.LogInformation("Processing pair: MP3 '{Mp3Name}' matched with SRT '{SrtName}'",
                        mp3Info.OriginalName, srtInfo.OriginalName);

                    string? audioFilePath = null;
                    try
                    {
                        // --- 1. Save Audio File ---
                        var audioFileName = $"{Guid.NewGuid()}_{UploadFileName.Get(mp3Info.File.FileName)}";
                        var userAudioDir = Path.Combine(WebRoot ?? "wwwroot", "audio_lessons", userId.ToString());
                        Directory.CreateDirectory(userAudioDir);
                        var fullAudioPath = Path.Combine(userAudioDir, audioFileName);

                        using (var stream = new FileStream(fullAudioPath, FileMode.CreateNew))
                        {
                            audioFilePath = Path.Combine("audio_lessons", userId.ToString(), audioFileName).Replace("\\", "/");
                            await mp3Info.File.CopyToAsync(stream);
                        }

                        // --- 2. Read and Parse SRT File ---
                        string srtContent;
                        using (var reader = new StreamReader(srtInfo.File.OpenReadStream()))
                        {
                            srtContent = await reader.ReadToEndAsync();
                        }
                        string transcript = ParseSrt(srtContent);

                        if (string.IsNullOrWhiteSpace(transcript))
                        {
                            _logger.LogWarning("Could not parse transcript from SRT file: {SrtFileName}. Skipping.", srtInfo.OriginalName);
                            skippedFiles.Add($"{mp3Info.OriginalName} / {srtInfo.OriginalName} (Transcript parsing failed)");
                            TryDeleteAudioFile(audioFilePath);
                            continue;
                        }

                        // --- 3. Create Text Entity ---
                        var text = new Text
                        {
                            Title = mp3Info.BaseName, // Use MP3's original base name for title
                            SegmentationProfile = dto.SegmentationProfile,
                            Content = transcript,
                            LanguageId = dto.LanguageId,
                            UserId = userId,
                            FolderId = dto.FolderId,
                            SortOrder = await LibrarySortOrder.MaxAsync(_context, userId, dto.FolderId) + 1,
                            CreatedAt = DateTime.UtcNow,
                            IsAudioLesson = true,
                            AudioFilePath = audioFilePath,
                            SrtContent = srtContent,
                            Tag = dto.Tag,
                            LastAccessedAt = null, // Explicitly null on creation
                            WordLinkingStatus = "processing"
                        };
                        _context.Texts.Add(text);
                        createdLessons.Add((text, transcript));
                        createdCount++;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing pair. MP3: {Mp3Name}, SRT: {SrtName}. Skipping.", mp3Info.OriginalName, srtInfo.OriginalName);
                        skippedFiles.Add($"{mp3Info.OriginalName} / {srtInfo.OriginalName} (Error: {ex.Message})");
                        TryDeleteAudioFile(audioFilePath);
                    }
                }
                else // No matching SRT found
                {
                    _logger.LogWarning("No SRT match found for MP3: {Mp3Name}", mp3Info.OriginalName);
                    skippedFiles.Add($"{mp3Info.OriginalName} (Missing SRT Pair)");
                }
            }

            // Identify any remaining SRTs that weren't processed (missing MP3 pair or format error)
            var unprocessedSrtInfos = fileInfos.Where(fi => fi.Type == FileType.SRT && !processedFiles.Contains(fi.OriginalName)).ToList();
            foreach (var srtInfo in unprocessedSrtInfos)
            {
                 if (srtInfo.HasError)
                 {
                     skippedFiles.Add($"{srtInfo.OriginalName} ({srtInfo.ErrorMessage})");
                 }
                 else
                 {
                     skippedFiles.Add($"{srtInfo.OriginalName} (Missing MP3 Pair)");
                 }
                 processedFiles.Add(srtInfo.OriginalName); // Ensure it's marked processed
            }

             // Add any remaining MP3s (should only be those with format errors, if any added later)
             var unprocessedMp3Infos = fileInfos.Where(fi => fi.Type == FileType.MP3 && !processedFiles.Contains(fi.OriginalName)).ToList();
             foreach (var mp3Info in unprocessedMp3Infos)
             {
                  skippedFiles.Add($"{mp3Info.OriginalName} ({mp3Info.ErrorMessage ?? "Unknown Error"})");
                  processedFiles.Add(mp3Info.OriginalName);
             }


            // --- End: Fuzzy Pairing Logic ---


            // Save all successfully created Text entities at once
            try
            {
                 await _context.SaveChangesAsync();
                 _logger.LogInformation("Attempted to save {CreatedCount} new audio lessons for user {UserId}.", createdCount, userId);

                 // --- Queue word linking for each lesson in background ---
                 foreach (var (t, transcript) in createdLessons)
                 {
                     try
                     {
                         await _wordLinkingChannel.Writer.WriteAsync(
                             new WordLinkingRequest(t.TextId, transcript, t.LanguageId, userId));
                     }
                     catch (Exception wordLinkEx)
                     {
                         _logger.LogError(wordLinkEx, "Failed to queue word linking for lesson {TextId} in batch upload.", t.TextId);
                     }
                 }
            }
            catch (Exception ex)
            {
                 _logger.LogError(ex, "Failed to save batch created audio lessons to database for user {UserId}.", userId);
                 foreach (var (t, _) in createdLessons)
                 {
                     TryDeleteAudioFile(t.AudioFilePath);
                 }
                 return StatusCode(500, "Failed to save created lessons to the database.");
            }


            return Ok(new {
                message = $"Batch processing complete. Created {createdCount} lessons.",
                createdCount = createdCount,
                skippedFiles = skippedFiles
             });
        }

        // --- Start: Fuzzy Parsing Helper ---

        private enum FileType { MP3, SRT, Unknown }

        private class FileInfoResult
        {
            public IFormFile File { get; set; } = null!;
            public string OriginalName { get; set; } = string.Empty;
            public string BaseName { get; set; } = string.Empty;
            public string NormalizedBaseName { get; set; } = string.Empty;
            public FileType Type { get; set; } = FileType.Unknown;
            public bool HasError { get; set; } = false;
            public string? ErrorMessage { get; set; }
        }

        private FileInfoResult ParseFileInfo(IFormFile file)
        {
            var result = new FileInfoResult { File = file, OriginalName = file.FileName };
            try
            {
                var fileName = UploadFileName.Get(file.FileName);
                result.BaseName = Path.GetFileNameWithoutExtension(fileName);
                result.NormalizedBaseName = NormalizeBaseName(result.BaseName);
                var extension = Path.GetExtension(fileName).ToLowerInvariant();

                if (new[] { ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".wav" }.Contains(extension)) result.Type = FileType.MP3;
                else if (extension == ".srt") result.Type = FileType.SRT;
                else
                {
                    result.Type = FileType.Unknown;
                    result.HasError = true;
                    result.ErrorMessage = "Unsupported file type";
                    _logger.LogWarning("Unsupported file type encountered in batch upload: {FileName}", file.FileName);
                }
            }
            catch (ArgumentException ex) // Handle invalid characters in path/filename
            {
                 _logger.LogWarning(ex, "Invalid file name encountered in batch upload: {FileName}", file.FileName);
                 result.HasError = true;
                 result.ErrorMessage = "Invalid file name";
                 result.BaseName = file.FileName; // Use original name if parsing fails
                 result.NormalizedBaseName = NormalizeBaseName(result.BaseName); // Still try to normalize
                 result.Type = FileType.Unknown;
            }
             catch (Exception ex) // Catch unexpected errors during parsing
            {
                 _logger.LogError(ex, "Unexpected error parsing file info for: {FileName}", file.FileName);
                 result.HasError = true;
                 result.ErrorMessage = "Unexpected parsing error";
                 result.BaseName = file.FileName;
                 result.NormalizedBaseName = NormalizeBaseName(result.BaseName);
                 result.Type = FileType.Unknown;
            }
            return result;
        }

        // Normalizes the base name for better matching (lowercase, remove language suffixes and trailing punctuation)
        private string NormalizeBaseName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;

            // 1. Get filename without extension and normalize unicode
            string stem = Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrWhiteSpace(stem)) return string.Empty;
            
            stem = stem.Normalize(System.Text.NormalizationForm.FormKC);

            // 2. Define known language/variant suffixes with flexible separators (longest patterns first)
            var suffixes = new List<string> {
                "__fr", "__en", "__es", "__de", "__it", "__pt", "__ru", "__zh", "__ja", "__ko", // Double underscore
                "_fr", "_en", "_es", "_de", "_it", "_pt", "_ru", "_zh", "_ja", "_ko", // Single underscore
                "-fr", "-en", "-es", "-de", "-it", "-pt", "-ru", "-zh", "-ja", "-ko", // Hyphen
                ".fr", ".en", ".es", ".de", ".it", ".pt", ".ru", ".zh", ".ja", ".ko", // Dot
                " fr", " en", " es", " de", " it", " pt", " ru", " zh", " ja", " ko" // Space
            };

            // 3. Find and remove the longest matching suffix at the end (case-insensitive)
            string? longestMatch = suffixes
                                    .Where(suffix => stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                                    .OrderByDescending(suffix => suffix.Length)
                                    .FirstOrDefault();

            if (longestMatch != null)
            {
                stem = stem.Substring(0, stem.Length - longestMatch.Length);
            }

            // 4. Trim whitespace, collapse repeated spaces, and remove trailing punctuation/whitespace
            stem = stem.Trim();
            stem = System.Text.RegularExpressions.Regex.Replace(stem, @"\s+", " "); // Collapse spaces
            
            // Remove trailing punctuation and spaces iteratively (to handle mixed cases like "name_ ")
            while (System.Text.RegularExpressions.Regex.IsMatch(stem, @"[._\-\s]+$"))
            {
                stem = System.Text.RegularExpressions.Regex.Replace(stem, @"[._\-\s]+$", "");
            }

            // 5. Convert to lowercase
            return stem.ToLowerInvariant();
        }

        // Finds the best matching SRT for an MP3 file using longest common prefix matching
        private FileInfoResult? FindBestSrtMatch(FileInfoResult mp3Info, List<FileInfoResult> availableSrts)
        {
            if (availableSrts == null || availableSrts.Count == 0)
                return null;

            var mp3Normalized = mp3Info.NormalizedBaseName;
            if (string.IsNullOrEmpty(mp3Normalized))
                return null;

            FileInfoResult? bestMatch = null;
            int bestScore = 0;
            
            foreach (var srt in availableSrts)
            {
                var srtNormalized = srt.NormalizedBaseName;
                if (string.IsNullOrEmpty(srtNormalized))
                    continue;

                // Calculate longest common prefix length
                int commonPrefixLength = GetLongestCommonPrefixLength(mp3Normalized, srtNormalized);
                
                // Use score that considers both prefix match and overall similarity
                // Prioritize exact matches or very close matches
                int score = commonPrefixLength;
                
                // Bonus for exact normalized name match
                if (mp3Normalized == srtNormalized)
                {
                    score += 1000;
                }
                
                // Update best match if this is better
                if (score > bestScore)
                {
                    bestScore = score;
                    bestMatch = srt;
                }
            }

            // Only return a match if we have a reasonable match (at least 5 characters or the mp3 name is shorter)
            int minMatchThreshold = Math.Min(5, mp3Normalized.Length);
            if (bestScore < minMatchThreshold)
            {
                _logger.LogDebug("No good SRT match found for MP3 '{Mp3Name}'. Best score was {BestScore}, threshold is {Threshold}",
                    mp3Info.OriginalName, bestScore, minMatchThreshold);
                return null;
            }

            return bestMatch;
        }

        // Helper method to calculate the longest common prefix length between two strings
        private int GetLongestCommonPrefixLength(string a, string b)
        {
            int minLength = Math.Min(a.Length, b.Length);
            int commonLength = 0;
            
            for (int i = 0; i < minLength; i++)
            {
                if (a[i] == b[i])
                    commonLength++;
                else
                    break;
            }
            
            return commonLength;
        }

        // --- End: Fuzzy Parsing Helper ---


        // PUT: api/texts/5
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateText(int id, [FromBody] UpdateTextDto updateTextDto)
        {
            if (id != updateTextDto.TextId)
            {
                return BadRequest("ID mismatch");
            }

            var userId = GetUserId();
            var text = await _context.Texts.FirstOrDefaultAsync(t => t.TextId == id && t.UserId == userId);

            if (text == null)
            {
                return NotFound();
            }

            var languageChanged = updateTextDto.LanguageId.HasValue && updateTextDto.LanguageId.Value != text.LanguageId;
            // Validate before mutating the tracked entity, including the existing
            // profile: changing language must never silently reinterpret its spans.
            if (languageChanged)
            {
                 var language = await _context.Languages.FindAsync(updateTextDto.LanguageId!.Value);
                 if (language == null)
                 {
                     return BadRequest("Invalid LanguageId provided for update.");
                 }
                 if (text.SegmentationProfile != null && !IsValidSegmentationProfile(text.SegmentationProfile, language.Code))
                 {
                     return BadRequest("A profiled text must keep a language compatible with its segmentation profile.");
                 }
            }

            var needsRelinking = text.Content != updateTextDto.Content || languageChanged;
            if (needsRelinking)
            {
                // Content and its boundary-dependent links form one revision.
                // Refetch after AtomicAsync clears tracking, and roll everything
                // back if relinking or any subsequent save fails.
                return await LessonStudyActivity.AtomicAsync<IActionResult>(_context, userId, async () =>
                {
                    var current = await _context.Texts.FirstOrDefaultAsync(t => t.TextId == id && t.UserId == userId);
                    if (current == null) return NotFound();
                    if (!current.IsAudioLesson)
                    {
                        // Even a lesson with no server progress can have reads queued offline.
                        var progress = await _context.UserSentenceProgresses.FindAsync(userId, id)
                            ?? _context.UserSentenceProgresses.Add(new() { UserId = userId, TextId = id }).Entity;
                        var versions = SentenceSourceCoverage.ReadVersions(progress.SourceCoverageJson);
                        SentenceSourceCoverage.BindCurrentSource(versions, progress, current);
                        progress.SourceCoverageJson = SentenceSourceCoverage.WriteVersions(versions);
                    }
                    current.Title = updateTextDto.Title;
                    current.Content = updateTextDto.Content;
                    current.StructuredContent = null;
                    current.Tag = updateTextDto.Tag;
                    if (updateTextDto.LanguageId.HasValue) current.LanguageId = updateTextDto.LanguageId.Value;
                    current.WordLinkingStatus = "processing";
                    await _context.SaveChangesAsync();

                    await WordLinker.RelinkAsync(_context, id, current.Content, current.LanguageId, userId);

                    // Relink may clear tracking when it removes the old links.
                    var linked = await _context.Texts.SingleAsync(t => t.TextId == id && t.UserId == userId);
                    var counts = await _context.TextWords.Where(tw => tw.TextId == id)
                        .Select(tw => new { tw.OccurrenceCount, tw.Word.Status }).ToListAsync();
                    linked.TotalWords = counts.Where(w => w.Status != 6).Sum(w => w.OccurrenceCount);
                    linked.KnownWords = counts.Where(w => w.Status >= 4 && w.Status <= 5).Sum(w => w.OccurrenceCount);
                    linked.StatsUpdatedAt = DateTime.UtcNow;
                    linked.WordLinkingStatus = "completed";
                    await _context.SaveChangesAsync();
                    return NoContent();
                });
            }

            // Metadata edits leave the reader's display blocks and span offsets intact.
            text.Title = updateTextDto.Title;
            text.Tag = updateTextDto.Tag;

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!await TextExists(id, userId))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            return NoContent(); // Standard response for successful PUT
        }


        // DELETE: api/texts/5
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteText(int id)
        {
            var userId = GetUserId();
            var deleted = await LessonStudyActivity.AtomicAsync<(bool Found, bool IsAudioLesson, string? AudioFilePath)>(_context, userId, async () =>
            {
                var text = await _context.Texts.FirstOrDefaultAsync(t => t.TextId == id && t.UserId == userId);
                if (text == null)
                {
                    return (false, false, null);
                }

                var isAudioLesson = text.IsAudioLesson;
                var audioFilePath = text.AudioFilePath;
                _context.Texts.Remove(text);
                await _context.SaveChangesAsync();
                return (true, isAudioLesson, audioFilePath);
            });

            if (!deleted.Found)
            {
                return NotFound();
            }

            // Delete the associated audio file after the commit if it's an audio lesson.
            if (deleted.IsAudioLesson)
            {
                TryDeleteAudioFile(deleted.AudioFilePath);
            }

            // A news article's lead photo; best-effort, after the commit.
            BookAssetStorage.DeleteNewsImages(userId, [id], _logger, WebRoot);

            return NoContent(); // Standard response for successful DELETE
        }

        private Guid GetUserId()
        {
            var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
            {
                throw new UnauthorizedAccessException("User ID not found or invalid in token.");
            }
            return userId;
        }

        private async Task<bool> TextExists(int id, Guid userId)
        {
            return await _context.Texts.AnyAsync(e => e.TextId == id && e.UserId == userId);
        }

        private static bool IsChineseLanguage(string code) =>
            string.Equals(code.Trim().Split('-', '_')[0], "zh", StringComparison.OrdinalIgnoreCase);

        private static bool IsJapaneseLanguage(string code) =>
            string.Equals(code.Trim().Split('-', '_')[0], "ja", StringComparison.OrdinalIgnoreCase);

        private static bool IsThaiLanguage(string code) =>
            string.Equals(code.Trim().Split('-', '_')[0], "th", StringComparison.OrdinalIgnoreCase);

        private static bool IsValidSegmentationProfile(string profile, string languageCode) =>
            (profile == ChineseSegmenter.Profile && IsChineseLanguage(languageCode)) ||
            (profile == JapaneseSegmenter.Profile && IsJapaneseLanguage(languageCode)) ||
            (profile == ThaiSegmenter.Profile && IsThaiLanguage(languageCode));

        // PUT: api/texts/{textId}/complete
        [HttpPut("{textId}/complete")] // Corrected route: combines with controller route "/api/texts"
        public async Task<ActionResult<TextStatsDto>> CompleteText(int textId, [FromQuery] bool skipStats = false,
            [FromQuery] string? clientEventId = null, [FromQuery] bool repeat = false, [FromQuery] string? sourceRevision = null)
        {
            var userId = GetUserId();

            if (!LessonStudyActivity.ValidId(clientEventId) || (repeat && (clientEventId == null || sourceRevision == null)))
                return BadRequest("A repeat needs an action ID and lesson revision.");

            // Retry dedup, same rule and window as the book path (BooksController.CompleteLesson):
            // a second completion of the same text inside this window is the same logical action
            // (double-click, offline queue replay, reload on a flaky link) and must not be credited
            // twice. 10s is too short for a deliberate re-read to fit inside.
            var retryWindow = TimeSpan.FromSeconds(10);

            var strategy = _context.Database.CreateExecutionStrategy();

            return await strategy.ExecuteAsync<ActionResult<TextStatsDto>>(async () =>
            {
                _context.ChangeTracker.Clear();
                var now = DateTime.UtcNow;

                await using var transaction = await _context.Database.BeginTransactionAsync(LessonStudyActivity.LockedIsolation(_context));
                await LessonStudyActivity.LockAsync(_context, userId);

                // Only the columns used below: the full row would drag in StructuredContent/SrtContent.
                var text = await _context.Texts
                    .AsNoTracking()
                    .Where(t => t.TextId == textId && t.UserId == userId)
                    .Select(t => new { t.Content, t.Title, t.AudioFilePath, t.LanguageId, t.Language,
                        t.SegmentationProfile, t.IsAudioLesson, t.IsFinished, t.LastCompletedAt })
                    .FirstOrDefaultAsync();

                if (text == null)
                {
                    return NotFound("Text not found.");
                }

                var previousEvent = clientEventId == null ? null : await _context.LessonStudyEvents
                    .SingleOrDefaultAsync(e => e.UserId == userId && e.ClientEventId == clientEventId);
                if (previousEvent != null && (previousEvent.SourceTextId != textId || previousEvent.Kind != "read"
                    || (sourceRevision != null && previousEvent.SourceRevision != sourceRevision)))
                    return Conflict(new { message = "This action ID belongs to a different study action." });
                if (previousEvent == null && sourceRevision != null && sourceRevision != LessonStudyActivity.Revision(text.Content, text.LanguageId, text.AudioFilePath))
                    return Conflict(new { message = "This lesson changed. Reload it before recording another pass." });

                // --- 1. Calculate Stats ---
                // Running-word counts (sum of TextWord occurrences) so the
                // numbers stay consistent across text/book scope. Known
                // = Status 4-5; status 6 (Ignored) is excluded from all counts.
                // Aggregated per status in SQL (as CompleteLesson does) instead of loading every TextWord+Word.
                var statusCounts = await TextWordCountsByStatus(_context, textId).ToListAsync();
                var totalWordsRunning = statusCounts.Where(s => s.Status != 6).Sum(s => s.Count);
                var knownWordsRunning = statusCounts.Where(s => s.Status >= 4 && s.Status <= 5).Sum(s => s.Count);
                var learningWordsRunning = statusCounts.Where(s => s.Status >= 2 && s.Status < 4).Sum(s => s.Count);

                var stats = new TextStatsDto
                {
                    TotalWords = totalWordsRunning,
                    KnownWords = knownWordsRunning,
                    LearningWords = learningWordsRunning,
                    CompletionPercentage = totalWordsRunning > 0 ? (double)knownWordsRunning / totalWordsRunning * 100 : 0
                };

                // A duplicate of a completion we just processed: report the same stats and write nothing.
                bool isRetry = previousEvent != null || (!repeat && text.LastCompletedAt.HasValue
                    && now - text.LastCompletedAt.Value < retryWindow);
                if (isRetry)
                {
                    if (clientEventId != null && previousEvent == null && !skipStats)
                    {
                        var suppressed = LessonStudyActivity.Record(_context, userId, textId, text.Title, text.LanguageId,
                            text.Content, text.AudioFilePath, clientEventId, "read");
                        suppressed.CountsTowardStatistics = false;
                        suppressed.IsCompletionCheckpoint = false;
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                    }
                    _logger.LogInformation("Ignoring duplicate completion of TextId {TextId} within the retry window.", textId);
                    return Ok(stats);
                }

                // --- 2. Log Activity ---
                // Not wrapped in a catch: this runs inside the transaction, where a failed statement
                // aborts it. Swallowing the error here would only turn it into "current transaction
                // is aborted" at step 3, which the execution strategy doesn't retry. Letting it
                // propagate rolls the whole attempt back; concurrent double-clicks are serialized
                // by the user lock on PostgreSQL (or retried via Serializable on other providers),
                // where the dedup check above answers them.
                if (!skipStats)
                {
                    // Use the same study unit as the sentence reader. Initial sentence credit
                    // is reconciled once, and a later whole-text reread earns its full volume.
                    var countingVersion = WordCountUtility.StudyCountingVersion(text.SegmentationProfile);
                    var words = WordCountUtility.CountStudyWords(text.Content, text.Language, text.SegmentationProfile);
                    var (completionWordCredit, readingVolume) = await LessonStudyActivity.CompletionCreditAsync(_context, userId, textId, text.LanguageId, words, text.IsFinished,
                        countingVersion == WordCountUtility.SegmentationCountingVersion ? WordCountUtility.CountTotalWords(text.Content) : words);
                    var completedRead = LessonStudyActivity.Record(_context, userId, textId, text.Title, text.LanguageId,
                        text.Content, text.AudioFilePath, clientEventId, "read", words: completionWordCredit);
                    completedRead.ReconcilesSentenceCredit = !text.IsFinished;
                    completedRead.CountingVersion = countingVersion;
                    completedRead.ReadingVolumeWords = readingVolume;
                    await _userActivityService.LogTextCompletedActivity(
                        userId,
                        text.LanguageId,
                        textId,
                        completionWordCredit,
                        text.IsAudioLesson,
                        isFirstCompletion: !text.IsFinished);
                    // TODO: Optionally call UpdateUserLanguageStats here or within LogTextCompletedActivity
                    // await _userActivityService.UpdateUserLanguageStats(userId, text.LanguageId);
                }

                // --- 3. Update Text Status & Cached Stats ---
                // Always persist refreshed unique-word stats (drives the
                // "% unknown" indicator in the standalone-text library);
                // also flip IsFinished/Tag if this is a first completion.
                {
                    var textToUpdate = new Text { TextId = textId, UserId = userId };
                    _context.Texts.Attach(textToUpdate);

                    textToUpdate.TotalWords = totalWordsRunning;
                    textToUpdate.KnownWords = knownWordsRunning;
                    textToUpdate.StatsUpdatedAt = now;
                    // Stamps the retry window for the next call. The book path does the same.
                    textToUpdate.LastCompletedAt = now;
                    _context.Entry(textToUpdate).Property(t => t.TotalWords).IsModified = true;
                    _context.Entry(textToUpdate).Property(t => t.KnownWords).IsModified = true;
                    _context.Entry(textToUpdate).Property(t => t.StatsUpdatedAt).IsModified = true;
                    _context.Entry(textToUpdate).Property(t => t.LastCompletedAt).IsModified = true;

                    if (!text.IsFinished)
                    {
                        textToUpdate.IsFinished = true;
                        _context.Entry(textToUpdate).Property(t => t.IsFinished).IsModified = true;

                        // Check for AutoMoveFinishedLessons setting
                        var userSettings = await _context.UserSettings.FindAsync(userId);
                        if (userSettings != null && userSettings.AutoMoveFinishedLessons)
                        {
                            textToUpdate.Tag = "Finished";
                            _context.Entry(textToUpdate).Property(t => t.Tag).IsModified = true;
                        }
                    }

                    await _context.SaveChangesAsync();
                }

                // --- 4. Commit and return stats ---
                // The activity row and the IsFinished flip commit together: a failure after step 2
                // must not leave the text credited but unfinished (which the next call would credit again).
                await transaction.CommitAsync();

                // Use Ok() as we are returning stats. Use NoContent() if not returning anything.
                return Ok(stats);
            });
        }

        internal sealed record TextWordStatusCount(int Status, int Count);

        /// <summary>Running-word counts (sum of OccurrenceCount) of a text's words, one row per word status.</summary>
        internal static IQueryable<TextWordStatusCount> TextWordCountsByStatus(AppDbContext context, int textId) =>
            context.TextWords
                .AsNoTracking()
                .Where(tw => tw.TextId == textId)
                .GroupBy(tw => tw.Word.Status)
                .Select(g => new TextWordStatusCount(g.Key, g.Sum(tw => tw.OccurrenceCount)));

    } // End of Controller Class (Ensure this closing brace exists)

    // DTO Definitions (Place outside or inside controller class as preferred)

    public class TextStatsDto
    {
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int LearningWords { get; set; }
        public double CompletionPercentage { get; set; }
    }

    // DTOs (Data Transfer Objects)

    public class TextDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string? LanguageName { get; set; } // Language name - Can be null if language is missing
        public DateTime CreatedAt { get; set; }
        public string? Tag { get; set; }
        public bool IsAudioLesson { get; set; }
        public int? BookId { get; set; } // Include BookId
        public string? BookTitle { get; set; } // Include BookTitle
        public int? PartNumber { get; set; }
        public bool BookIsFinished { get; set; }
        public bool IsFinished { get; set; }
        public double? AudioProgress { get; set; }
        public int? FolderId { get; set; }
        public int SortOrder { get; set; }
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public string? WordLinkingStatus { get; set; }
        public bool HasNoCountableWords { get; set; }
        public DateTime? StatsUpdatedAt { get; set; }
        public int UnknownWords => Math.Max(TotalWords - KnownWords, 0);
        public double? UnknownWordPercentage =>
            TotalWords > 0 ? Math.Round((double)(TotalWords - KnownWords) / TotalWords * 100, 1) : (double?)null;
    }

    public class TextDetailDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? SegmentationProfile { get; set; }
        public string LanguageName { get; set; } = string.Empty;
        public string LanguageCode { get; set; } = string.Empty; // Added LanguageCode
        public int LanguageId { get; set; }
        public string StudyRevision => LessonStudyActivity.Revision(Content, LanguageId, AudioFilePath);
        public int? BookId { get; set; }
        public int? FolderId { get; set; }
        public string? BookTitle { get; set; } // Added BookTitle
        public DateTime CreatedAt { get; set; }
        public bool IsAudioLesson { get; set; }
        public string? AudioFilePath { get; set; }
        public string? Tag { get; set; }
        public string? SrtContent { get; set; }
        public bool HasSrtContent { get; set; }
        public string? WordLinkingStatus { get; set; }
        public List<ReaderContentBlock> StructuredContent { get; set; } = new List<ReaderContentBlock>();
        public List<WordDto> Words { get; set; } = new List<WordDto>();
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public DateTime? StatsUpdatedAt { get; set; }
        public int UnknownWords => Math.Max(TotalWords - KnownWords, 0);
        public double? UnknownWordPercentage =>
            TotalWords > 0 ? Math.Round((double)(TotalWords - KnownWords) / TotalWords * 100, 1) : (double?)null;
        [JsonIgnore]
        public string? StructuredContentRaw { get; set; }
    }

    public class WordDto
    {
        public int WordId { get; set; }
        public string Term { get; set; } = string.Empty;
        public int Status { get; set; }
        public string? Translation { get; set; }
        public bool IsNew { get; set; }
    }

    public class CreateTextDto
    {
        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;
        [Required]
        public string Content { get; set; } = string.Empty;
        [StringLength(32)]
        public string? SegmentationProfile { get; set; }
        [Required]
        public int LanguageId { get; set; }
        [StringLength(100)]
        public string? Tag { get; set; } // Add Tag property
        // Library folder to file the new text in; null = library root.
        public int? FolderId { get; set; }
    }

    public class CreateAudioLessonDto
    {
        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;
        [Required]
        public int LanguageId { get; set; }
        [Required]
        public IFormFile AudioFile { get; set; } = null!;
        [Required]
        public IFormFile SrtFile { get; set; } = null!;
        [StringLength(32)]
        public string? SegmentationProfile { get; set; }
        [StringLength(100)]
        public string? Tag { get; set; } // Add Tag property
        // Library folder to file the new lesson in; null = library root.
        public int? FolderId { get; set; }
    }

    public class UpdateTextDto
    {
        [Required]
        public int TextId { get; set; }
        [Required]
        [StringLength(200)]
        public string Title { get; set; } = string.Empty;
        [Required]
        public string Content { get; set; } = string.Empty;
        public int? LanguageId { get; set; } // Allow updating language
        [StringLength(100)]
        public string? Tag { get; set; } // Allow updating tag
    }

    // DTO for the new recent texts endpoint
    public class RecentTextDto
    {
        public int TextId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string LanguageName { get; set; } = string.Empty;
        public DateTime LastAccessedAt { get; set; }
        public bool IsAudioLesson { get; set; }
        public int? BookId { get; set; }
        public string? BookTitle { get; set; }
        public int? PartNumber { get; set; } // Include PartNumber for book context
        public int TotalWords { get; set; }
        public int KnownWords { get; set; }
        public int? ReadWords { get; set; }
        public string? Preview { get; set; }
        public string? CoverImagePath { get; set; }
        public bool IsFinished { get; set; }
        public double? AudioPositionSeconds { get; set; }
        public double? AudioDurationSeconds { get; set; }
    }

    public class CreateAudioLessonsBatchDto
    {
        [Required]
        public int LanguageId { get; set; }

        [StringLength(100)]
        public string? Tag { get; set; } // Optional tag for the whole batch
        [StringLength(32)]
        public string? SegmentationProfile { get; set; }
        // Library folder to file the new lessons in; null = library root.
        public int? FolderId { get; set; }
    }
}
