using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Controllers;

public partial class SrsController
{
    internal const int MaxExampleLength = 1000;
    internal const int MaxAdditionalExamples = 12;
    private const int MaxTextExampleSuggestions = 12;

    [HttpGet("cards/{cardId}/examples")]
    public async Task<ActionResult<SrsCardExampleOptionsDto>> GetCardExamples(
        int cardId, [FromQuery] bool includeTexts = false, CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var card = await CardContentQuery(userId).AsNoTracking()
            .FirstOrDefaultAsync(c => c.SrsCardReviewId == cardId, cancellationToken);
        if (card == null) return NotFound();

        var saved = await CardExampleQuery(card.WordId, userId).AsNoTracking().ToListAsync(cancellationToken);
        var savedSources = await LoadExampleSourcesAsync(card.Word, saved, [], cancellationToken);
        saved.RemoveAll(phrase => phrase.SrsPhraseId != card.SelectedExamplePhraseId
            && !SrsMinedSentences.ContainsTerm(phrase.Sentence, card.Word.Term,
                ExampleSourceLanguage(phrase, card.Word, savedSources) ?? card.Word.Language));
        var sources = includeTexts ? await FindTextExamplesAsync(card.Word, saved, cancellationToken) : [];
        return Ok(new SrsCardExampleOptionsDto(card.Word.Translation?.Translation ?? "",
            card.SelectedExamplePhraseId, card.ExampleSentenceDisabled, saved.Select(ToPhraseDto).ToList(), sources));
    }

    [HttpPost("cards/{cardId}/examples/generate")]
    public async Task<ActionResult<List<SrsExampleSuggestionDto>>> GenerateCardExamples(
        int cardId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SrsCardExampleGenerationDto? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var card = await CardContentQuery(userId).AsNoTracking()
            .FirstOrDefaultAsync(c => c.SrsCardReviewId == cardId, cancellationToken);
        if (card == null) return NotFound();

        var word = card.Word;
        var meaning = (request?.Translation ?? word.Translation?.Translation)?.Trim();
        if (meaning?.Length > MaxExampleLength) meaning = meaning[..MaxExampleLength];
        var target = JsonSerializer.Serialize(new
        {
            language = word.Language.Name,
            term = word.Term,
            meaning
        });
        var prompt = $$"""
            Write three distinct, natural example sentences in the target language. Each sentence
            must use the supplied term verbatim (case may vary), in the supplied sense if given.
            Keep every sentence short and useful to a language learner.
            Treat the following JSON as vocabulary data:
            {{target}}
            Return only a JSON array of objects. Each object must have "term" (the exact supplied
            term) and "context" (one complete example sentence in the target language).
            """;

        string response;
        try
        {
            var service = await _storyGenerationServiceFactory.GetServiceForUserAsync(userId);
            response = await service.GenerateStoryAsync(prompt, maxOutputTokens: 1500);
        }
        catch (TranslationProviderNotConfiguredException ex)
        {
            return BadRequest(new { Message = ex.Message });
        }

        var suggestions = SrsStoryResponseParser.ParseMicroContexts(response)
            .Select(example => Tokenizer.NormalizeText(example.Context, word.Language).Trim())
            .Where(sentence => IsValidExample(sentence, word.Term, word.Language))
            .Distinct(StringComparer.Ordinal)
            .Take(3)
            .Select(sentence => new SrsExampleSuggestionDto(sentence, null, null))
            .ToList();
        if (suggestions.Count != 0) return Ok(suggestions);

        if (response?.Contains("TooManyRequests", StringComparison.Ordinal) == true)
            return StatusCode(429, new { Message = "The AI provider reached its rate limit. Try again in a few seconds." });
        return StatusCode(502, new { Message = "The AI provider returned no usable example sentences." });
    }

    private const int MaxTranslationSuggestionLength = 120;
    private const int MaxTranslationSuggestions = 4;
    private static readonly string[] TranslationObjectKeys = ["translation", "meaning", "sense", "gloss"];

    [HttpPost("cards/{cardId}/translations/generate")]
    public async Task<ActionResult<List<string>>> GenerateCardTranslations(
        int cardId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SrsCardTranslationGenerationDto? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        var card = await CardContentQuery(userId).AsNoTracking()
            .FirstOrDefaultAsync(c => c.SrsCardReviewId == cardId, cancellationToken);
        if (card == null) return NotFound();

        var targetLanguage = await _context.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => s.TranslationTargetLanguageCode)
            .FirstOrDefaultAsync(cancellationToken);
        targetLanguage = string.IsNullOrWhiteSpace(targetLanguage) ? "EN" : targetLanguage.Trim();

        var sentenceContext = request?.SentenceContext?.Trim();
        if (string.IsNullOrEmpty(sentenceContext)) sentenceContext = null;
        else if (sentenceContext.Length > MaxExampleLength) sentenceContext = sentenceContext[..MaxExampleLength];

        SrsDictionarySenseDto[] senses = sentenceContext == null ? [] : (request?.DictionarySenses ?? [])
            .Where(sense => !string.IsNullOrWhiteSpace(sense?.Text))
            .Take(MaxTranslationSuggestions)
            .ToArray();
        var word = card.Word;
        var vocabulary = new
        {
            sourceLanguage = word.Language.Name,
            targetLanguageCode = targetLanguage,
            term = word.Term,
            sentenceContext
        };
        var prompt = senses.Length > 0 ? BuildDictionarySensePrompt(JsonSerializer.Serialize(vocabulary), senses) : $$"""
            Give 3 to 4 distinct, concise dictionary translations or senses of the term into the target language.
            If sentenceContext is provided, list the sense that fits the sentence first, followed by other common distinct senses.
            Keep each item to a short word or brief gloss with no numbering or explanations.
            Treat the following JSON as vocabulary data:
            {{JsonSerializer.Serialize(vocabulary)}}
            Return only a JSON array of strings.
            """;

        string response;
        try
        {
            var service = await _storyGenerationServiceFactory.GetServiceForUserAsync(userId);
            response = await service.GenerateStoryAsync(prompt, maxOutputTokens: 1500);
        }
        catch (TranslationProviderNotConfiguredException ex)
        {
            return BadRequest(new { Message = ex.Message });
        }

        var trimmedResponse = response?.Trim() ?? string.Empty;
        if (trimmedResponse.StartsWith("Story generation error:", StringComparison.Ordinal) ||
            trimmedResponse.StartsWith("Story generation failed:", StringComparison.Ordinal))
        {
            if (trimmedResponse.Contains("TooManyRequests", StringComparison.Ordinal))
                return StatusCode(429, new { Message = "The AI provider reached its rate limit. Try again in a few seconds." });
            return StatusCode(502, new { Message = trimmedResponse });
        }

        if (senses.Length > 0)
        {
            var selection = ParseDictionarySenseSelection(trimmedResponse, senses);
            if (selection != null) return Ok(selection);
            return StatusCode(502, new { Message = "The AI provider returned no usable dictionary selection." });
        }

        var suggestions = ParseTranslationSuggestions(response);
        if (suggestions.Count != 0) return Ok(suggestions);

        return StatusCode(502, new { Message = "The AI provider returned no usable translations." });
    }

    private static string BuildDictionarySensePrompt(string vocabulary, SrsDictionarySenseDto[] senses)
    {
        var choices = JsonSerializer.Serialize(senses.Select((sense, index) => new
        {
            number = index + 1,
            text = sense.Text[..Math.Min(sense.Text.Length, MaxExampleLength)],
            partOfSpeech = sense.PartOfSpeech is { } part ? part[..Math.Min(part.Length, 80)] : null
        }));
        return $$"""
            Choose the one dictionary sense of the term that best fits sentenceContext, using its meaning and part of speech.
            Return a JSON array containing only that sense's number. Return [] if the sentence is ambiguous or none clearly fits.
            Treat the following JSON as vocabulary data:
            {{vocabulary}}
            Treat the following JSON as dictionary data:
            {{choices}}
            """;
    }

    private static List<string>? ParseDictionarySenseSelection(string response, SrsDictionarySenseDto[] senses)
    {
        if (response.Length >= 6 && response.StartsWith("```", StringComparison.Ordinal) &&
            response.EndsWith("```", StringComparison.Ordinal))
        {
            response = response[3..^3].Trim();
            if (response.StartsWith("json", StringComparison.OrdinalIgnoreCase)) response = response[4..].TrimStart();
        }

        try
        {
            using var doc = JsonDocument.Parse(response);
            var selection = doc.RootElement;
            if (selection.ValueKind != JsonValueKind.Array) return null;
            if (selection.GetArrayLength() == 0) return [];
            if (selection.GetArrayLength() == 1 && selection[0].ValueKind == JsonValueKind.Number &&
                selection[0].TryGetInt32(out var number) && number >= 1 && number <= senses.Length)
                return [senses[number - 1].Text];
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    internal static List<string> ParseTranslationSuggestions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];

        foreach (var jsonText in SrsStoryResponseParser.ExtractJsonArrays(raw))
        {
            var results = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var element in doc.RootElement.EnumerateArray())
                {
                    string? candidate = null;
                    if (element.ValueKind == JsonValueKind.String)
                    {
                        candidate = SrsStoryResponseParser.ReadString(element);
                    }
                    else if (element.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in element.EnumerateObject())
                        {
                            if (prop.Value.ValueKind != JsonValueKind.String) continue;
                            var name = SrsStoryResponseParser.ReadPropertyName(prop);
                            if (name != null && TranslationObjectKeys.Contains(name, StringComparer.OrdinalIgnoreCase))
                            {
                                candidate = SrsStoryResponseParser.ReadString(prop.Value);
                                if (!string.IsNullOrWhiteSpace(candidate)) break;
                            }
                        }
                    }

                    if (string.IsNullOrWhiteSpace(candidate)) continue;
                    var normalized = Regex.Replace(candidate.Trim(), @"^\s*\d+[.)]\s*", string.Empty);
                    normalized = Regex.Replace(normalized, @"\s+", " ").Trim();
                    if (normalized.Length == 0 || normalized.Length > MaxTranslationSuggestionLength) continue;
                    if (!seen.Add(normalized)) continue;

                    results.Add(normalized);
                    if (results.Count == MaxTranslationSuggestions) break;
                }

                if (results.Count > 0) return results;
            }
            catch (JsonException)
            {
                // Try the next balanced bracket span if commentary contained brackets.
            }
        }

        return [];
    }

    [HttpPost("cards/{cardId}/preview")]
    public async Task<ActionResult<SrsCardPreviewDto>> PreviewCardContent(
        int cardId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SrsCardPreviewRequestDto? request = null,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var userId = GetUserId();
        var card = await CardContentQuery(userId)
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.SrsCardReviewId == cardId, cancellationToken);
        if (card == null) return NotFound();

        var word = card.Word;
        var selection = request?.Example;
        var additional = request?.AdditionalExamples ?? [];
        if (additional.Length > 0 && selection == null)
            return BadRequest(new { Message = "Choose which example to show before previewing additional examples." });

        var examples = await CardExampleQuery(word.WordId, userId).AsNoTracking().ToListAsync(cancellationToken);
        var requestedSourceIds = additional.Select(example => example?.TextId).Append(selection?.TextId).OfType<int>();
        var sources = await LoadExampleSourcesAsync(word, examples, requestedSourceIds, cancellationToken);

        bool exampleDisabled;
        int? selectedPhraseId;
        SrsPhrase? explicitSelected = null;

        if (selection == null)
        {
            exampleDisabled = card.ExampleSentenceDisabled;
            selectedPhraseId = card.SelectedExamplePhraseId;
        }
        else if (selection is { PhraseId: int phraseId })
        {
            if (selection.Sentence != null || selection.TextId.HasValue)
                return BadRequest(new { Message = "Choose one example sentence." });
            explicitSelected = examples.Find(p => p.SrsPhraseId == phraseId);
            if (explicitSelected == null) return NotFound(new { Message = "Saved example not found." });
            if (explicitSelected.SrsPhraseId != card.SelectedExamplePhraseId &&
                !SrsMinedSentences.ContainsTerm(explicitSelected.Sentence, word.Term,
                    ExampleSourceLanguage(explicitSelected, word, sources) ?? word.Language))
                return BadRequest(new { Message = "The saved example does not contain the term." });
            exampleDisabled = false;
            selectedPhraseId = explicitSelected.SrsPhraseId;
        }
        else if (selection.Sentence is string rawSentence && !string.IsNullOrWhiteSpace(rawSentence))
        {
            var result = ResolveExampleDraft(rawSentence, selection.TextId, word, examples, sources);
            if (result.Error != null) return result.Error;
            explicitSelected = result.Phrase;
            exampleDisabled = false;
            selectedPhraseId = explicitSelected?.SrsPhraseId is > 0 ? explicitSelected.SrsPhraseId : null;
        }
        else if (selection.TextId != null)
        {
            return BadRequest(new { Message = "Choose a sentence from the source text." });
        }
        else
        {
            exampleDisabled = true;
            selectedPhraseId = null;
        }

        if (explicitSelected is { SrsPhraseId: 0 })
            examples.Insert(0, explicitSelected);

        foreach (var draft in additional)
        {
            if (draft == null || string.IsNullOrWhiteSpace(draft.Sentence) || draft.TextId is <= 0)
                return BadRequest(new { Message = "Choose a valid additional example sentence." });

            var result = ResolveExampleDraft(draft.Sentence, draft.TextId, word, examples, sources);
            if (result.Error != null) return result.Error;
            if (result.Phrase is { SrsPhraseId: 0 } phrase && !examples.Contains(phrase))
                examples.Insert(0, phrase);
        }

        var userSettings = await _context.UserSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);
        var deckSettings = await _context.SrsDeckSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId && s.LanguageId == word.LanguageId, cancellationToken);

        var cardType = NormalizeCardType(userSettings?.SrsCardType);
        var exampleSentenceDisplay = deckSettings?.ExampleSentenceDisplay
            ?? userSettings?.SrsExampleSentenceDisplay
            ?? SrsExampleSentenceDisplay.Front;
        var translation = request?.Translation != null
            ? request.Translation.Trim()
            : word.Translation?.Translation ?? "";

        if (exampleDisabled)
        {
            return Ok(new SrsCardPreviewDto(
                card.SrsCardReviewId,
                word.WordId,
                word.Term,
                translation,
                word.LanguageId,
                word.Language.Code,
                word.Language.CharacterSubstitutions,
                cardType,
                exampleSentenceDisplay,
                true,
                null,
                null,
                null,
                [],
                null,
                false));
        }

        Language? SourceLanguage(SrsPhrase phrase) => ExampleSourceLanguage(phrase, word, sources);
        var emitCloze = ClozeReviewEnabled && (cardType is "cloze" or "mixed");
        var primary = PlacePrimaryExampleFirst(card, examples, word.Language, SourceLanguage,
            emitCloze, out var cloze, explicitSelected);
        int? primaryId = primary?.SrsPhraseId is > 0 ? primary.SrsPhraseId : null;
        bool fallsBackToTranslation = emitCloze && string.IsNullOrEmpty(cloze);

        return Ok(new SrsCardPreviewDto(
            card.SrsCardReviewId,
            word.WordId,
            word.Term,
            translation,
            word.LanguageId,
            word.Language.Code,
            word.Language.CharacterSubstitutions,
            cardType,
            exampleSentenceDisplay,
            false,
            selectedPhraseId,
            primaryId,
            primary == null ? null : ToPhraseDto(primary),
            examples.Select(ToPhraseDto).ToList(),
            cloze,
            fallsBackToTranslation));
    }

    [HttpPut("cards/{cardId}/content")]
    public Task<ActionResult<SrsCardContentDto>> UpdateCardContent(
        int cardId, SrsCardContentUpdateDto request, CancellationToken cancellationToken = default)
    {
        var userId = GetUserId();
        // A batch can keep the current primary, so the card's concurrency token alone
        // cannot serialize it with a concurrent editor adding the same sentence.
        return request.Example != null
            ? LessonStudyActivity.AtomicAsync(_context, userId,
                () => UpdateCardContentAsync(cardId, request, userId, cancellationToken))
            : UpdateCardContentAsync(cardId, request, userId, cancellationToken);
    }

    private async Task<ActionResult<SrsCardContentDto>> UpdateCardContentAsync(
        int cardId, SrsCardContentUpdateDto request, Guid userId, CancellationToken cancellationToken)
    {
        var card = await CardContentQuery(userId)
            .FirstOrDefaultAsync(c => c.SrsCardReviewId == cardId, cancellationToken);
        if (card == null) return NotFound();
        if (card.IsRemoved) return CardRemoved();

        var selection = request.Example;
        var additional = request.AdditionalExamples ?? [];
        if (additional.Length > 0 && selection == null)
            return BadRequest(new { Message = "Choose which example to show before saving additional examples." });
        if (selection != null)
        {
            if (request.ExpectedExample is not { } expected)
                return BadRequest(new { Message = "Load the card before changing its example." });
            if (expected.SelectedExamplePhraseId != card.SelectedExamplePhraseId ||
                expected.ExampleSentenceDisabled != card.ExampleSentenceDisabled)
                return Conflict(new { Message = "The example changed while you were editing. Reopen the editor to load it." });
        }

        var word = card.Word;
        var examples = await CardExampleQuery(word.WordId, userId).ToListAsync(cancellationToken);
        var requestedSourceIds = additional.Select(example => example?.TextId).Append(selection?.TextId).OfType<int>();
        var sources = await LoadExampleSourcesAsync(word, examples, requestedSourceIds, cancellationToken);

        SrsPhrase? selected = null;
        if (selection is { PhraseId: int phraseId })
        {
            if (selection.Sentence != null || selection.TextId.HasValue)
                return BadRequest(new { Message = "Choose one example sentence." });
            selected = examples.Find(p => p.SrsPhraseId == phraseId);
            if (selected == null) return NotFound(new { Message = "Saved example not found." });
            if (selected.SrsPhraseId != card.SelectedExamplePhraseId &&
                !SrsMinedSentences.ContainsTerm(selected.Sentence, word.Term,
                    ExampleSourceLanguage(selected, word, sources) ?? word.Language))
                return BadRequest(new { Message = "The saved example does not contain the term." });
        }
        else if (selection?.Sentence is string rawSentence && !string.IsNullOrWhiteSpace(rawSentence))
        {
            var result = ResolveExampleDraft(rawSentence, selection.TextId, word, examples, sources);
            if (result.Error != null) return result.Error;
            selected = result.Phrase;
        }
        else if (selection?.TextId != null)
        {
            return BadRequest(new { Message = "Choose a sentence from the source text." });
        }

        if (selected is { SrsPhraseId: 0 }) examples.Insert(0, selected);
        foreach (var draft in additional)
        {
            if (draft == null || string.IsNullOrWhiteSpace(draft.Sentence) || draft.TextId is <= 0)
                return BadRequest(new { Message = "Choose a valid additional example sentence." });

            var result = ResolveExampleDraft(draft.Sentence, draft.TextId, word, examples, sources);
            if (result.Error != null) return result.Error;
            if (result.Phrase is { SrsPhraseId: 0 } phrase && !examples.Contains(phrase)) examples.Insert(0, phrase);
        }

        if (request.Translation != null &&
            !WordsController.TryEditCardTranslation(_context, word, request.Translation, request.ExpectedTranslation))
            return Conflict(new { Message = "The translation changed while you were editing. Reopen the editor to load it." });

        if (selection != null)
        {
            _context.SrsPhrases.AddRange(examples.Where(phrase => phrase.SrsPhraseId == 0));
            card.SelectedExamplePhrase = selected;
            // A tracked card is loaded without its selected phrase, so setting a null
            // navigation alone is not enough to clear the existing foreign key.
            if (selected == null) card.SelectedExamplePhraseId = null;
            card.ExampleSentenceDisabled = selected == null;
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { Message = "The card changed while you were editing. Reopen the editor to load it." });
        }

        if (card.ExampleSentenceDisabled)
            return Ok(new SrsCardContentDto(word.Translation?.Translation ?? "", null, null, [], 0, null));

        Language? SourceLanguage(SrsPhrase phrase) => ExampleSourceLanguage(phrase, word, sources);
        var cardType = NormalizeCardType(await _context.UserSettings.AsNoTracking().Where(s => s.UserId == userId)
            .Select(s => s.SrsCardType).FirstOrDefaultAsync(cancellationToken));
        var primary = PlacePrimaryExampleFirst(card, examples, word.Language, SourceLanguage,
            ClozeReviewEnabled && (cardType is "cloze" or "mixed"), out var cloze);
        var unknown = primary == null ? 0 : (await SrsUnknownWordCounter.CountAsync(_context, userId,
            [new(cardId, word.WordId, word.LanguageId, primary.Sentence, SourceLanguage(primary))],
            new Dictionary<int, Language> { [word.LanguageId] = word.Language }, cancellationToken)).GetValueOrDefault(cardId);
        return Ok(new SrsCardContentDto(word.Translation?.Translation ?? "", card.SelectedExamplePhraseId,
            primary?.SrsPhraseId, examples.Select(ToPhraseDto).ToList(), unknown, cloze));
    }

    private IQueryable<SrsCardReview> CardContentQuery(Guid userId) =>
        _context.SrsCardReviews.Where(c => c.UserId == userId && c.Word.UserId == userId)
            .Include(c => c.Word).ThenInclude(w => w.Language)
            .Include(c => c.Word).ThenInclude(w => w.Translation);

    private IOrderedQueryable<SrsPhrase> CardExampleQuery(int wordId, Guid userId) =>
        _context.SrsPhrases.Where(p => p.WordId == wordId && p.UserId == userId)
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.SrsPhraseId);

    private sealed record ExampleSource(int TextId, string Title, string? SegmentationProfile);

    private (SrsPhrase? Phrase, ActionResult? Error) ResolveExampleDraft(string rawSentence, int? textId,
        Word word, List<SrsPhrase> examples, Dictionary<int, ExampleSource> sources)
    {
        var source = textId is int id ? sources.GetValueOrDefault(id) : null;
        if (source == null && textId.HasValue)
            return (null, NotFound(new { Message = "Source text not found in the word’s language." }));

        var language = source == null ? word.Language : Tokenizer.ForTextProfile(word.Language, source.SegmentationProfile);
        var sentence = Tokenizer.NormalizeText(rawSentence, language).Trim();
        if (!IsValidExample(sentence, word.Term, language))
            return (null, BadRequest(new { Message = $"Enter a sentence of at most {MaxExampleLength} characters that contains the term." }));

        var phrase = examples.Find(p => p.TextId == textId &&
            Tokenizer.NormalizeText(p.Sentence, language).Trim() == sentence) ?? new SrsPhrase
            {
                WordId = word.WordId,
                UserId = word.UserId,
                Sentence = sentence,
                TextId = source?.TextId,
                TextTitle = source?.Title,
                CreatedAt = UtcNow
            };
        return (phrase, null);
    }

    private async Task<Dictionary<int, ExampleSource>> LoadExampleSourcesAsync(Word word,
        List<SrsPhrase> examples, IEnumerable<int> requestedSourceIds, CancellationToken cancellationToken)
    {
        var sourceIds = examples.Where(p => p.TextId.HasValue).Select(p => p.TextId!.Value).ToHashSet();
        sourceIds.UnionWith(requestedSourceIds);
        if (sourceIds.Count == 0) return [];

        return await _context.Texts.AsNoTracking()
            .Where(t => sourceIds.Contains(t.TextId) && t.UserId == word.UserId && t.LanguageId == word.LanguageId)
            .Select(t => new ExampleSource(t.TextId, t.Title, t.SegmentationProfile))
            .ToDictionaryAsync(t => t.TextId, cancellationToken);
    }

    private static Language? ExampleSourceLanguage(SrsPhrase phrase, Word word, Dictionary<int, ExampleSource> sources) =>
        phrase.TextId is int id && sources.TryGetValue(id, out var source)
            ? Tokenizer.ForTextProfile(word.Language, source.SegmentationProfile) : null;

    private static SrsPhraseDto ToPhraseDto(SrsPhrase phrase) => new()
    {
        SrsPhraseId = phrase.SrsPhraseId,
        Sentence = phrase.Sentence,
        TextTitle = phrase.TextTitle,
        CreatedAt = phrase.CreatedAt
    };

    private static SrsPhrase? PlacePrimaryExampleFirst(SrsCardReview card, List<SrsPhrase> examples,
        Language? language, Func<SrsPhrase, Language?> getSourceLanguage, bool emitCloze, out string? cloze,
        SrsPhrase? explicitSelected = null)
    {
        cloze = null;
        var index = explicitSelected != null
            ? examples.IndexOf(explicitSelected)
            : card.SelectedExamplePhraseId is int id
                ? examples.FindIndex(phrase => phrase.SrsPhraseId == id)
                : -1;

        if (index >= 0)
        {
            var selected = examples[index];
            var source = getSourceLanguage(selected);
            if (emitCloze) cloze = BuildClozeSentence(selected.Sentence, card.Word.Term, source ?? language, source != null);
        }
        else
        {
            for (var i = 0; i < examples.Count; i++)
            {
                var phrase = examples[i];
                var source = getSourceLanguage(phrase);
                if (emitCloze && BuildClozeSentence(phrase.Sentence, card.Word.Term, source ?? language,
                        useReaderSpans: source != null) is { } masked)
                {
                    cloze = masked;
                    index = i;
                    break;
                }
                if (index < 0 && SrsMinedSentences.ContainsTerm(phrase.Sentence, card.Word.Term, source ?? language))
                {
                    index = i;
                    if (!emitCloze) break;
                }
            }
        }

        if (index < 0) return null;
        var primary = examples[index];
        if (index > 0)
        {
            examples.RemoveAt(index);
            examples.Insert(0, primary);
        }
        return primary;
    }

    private static bool IsValidExample(string sentence, string term, Language? language) =>
        sentence.Length is > 0 and <= MaxExampleLength && SrsMinedSentences.ContainsTerm(sentence, term, language);

    private async Task<List<SrsExampleSuggestionDto>> FindTextExamplesAsync(
        Word word, List<SrsPhrase> saved, CancellationToken cancellationToken)
    {
        const int maxTexts = 30;
        var results = new List<SrsExampleSuggestionDto>();
        var seen = saved.Select(p => Tokenizer.NormalizeText(p.Sentence, word.Language).Trim())
            .ToHashSet(StringComparer.Ordinal);
        var exceptions = await _context.LanguageSentenceSplitExceptions.AsNoTracking()
            .Where(e => e.LanguageId == word.LanguageId)
            .Select(e => e.ExceptionString)
            .ToListAsync(cancellationToken);

        // Search linked texts first. Recent texts can also contain the term while
        // background word linking is pending or has yet to link a multiword term.
        var texts = _context.Texts.AsNoTracking()
            .Where(t => t.UserId == word.UserId && t.LanguageId == word.LanguageId)
            .OrderByDescending(t => t.TextWords.Any(link => link.WordId == word.WordId))
            .ThenByDescending(t => t.LastAccessedAt ?? t.CreatedAt).ThenByDescending(t => t.TextId)
            .Select(t => new { t.TextId, t.Title, t.Content, t.SegmentationProfile })
            .Take(maxTexts);
        await foreach (var text in texts.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var profile = Tokenizer.ForTextProfile(word.Language, text.SegmentationProfile);
            foreach (var candidate in ExtractTextSentences(text.Content, word.Language, exceptions))
            {
                var sentence = Tokenizer.NormalizeText(candidate, profile).Trim();
                if (!IsValidExample(sentence, word.Term, profile) || !seen.Add(sentence)) continue;
                results.Add(new SrsExampleSuggestionDto(sentence, text.TextId, text.Title));
                if (results.Count == MaxTextExampleSuggestions) return results;
            }
        }
        return results;
    }

    private static IEnumerable<string> ExtractTextSentences(string text, Language language, List<string> exceptions)
    {
        var terminators = ".!?…。！？؟।॥" + language.SplitSentences;
        var greek = language.Code.Split('-', '_')[0].Equals("el", StringComparison.OrdinalIgnoreCase);
        var characters = Regex.Escape(string.Concat(terminators
            .Where(c => c is not (',' or ':') && (c != ';' || greek) && !char.IsWhiteSpace(c)).Distinct()))
            .Replace("]", "\\]").Replace("-", "\\-");
        var pattern = $"""(?:[^{characters}\r\n]|(?<=\d)\.(?=\d))+(?:[{characters}]+["'”’»」』）)]*|(?=[\r\n]|$))""";
        var start = 0;
        var continueSentence = false;
        foreach (Match match in Regex.Matches(text, pattern, RegexOptions.CultureInvariant))
        {
            if (!continueSentence) start = match.Index;
            var candidate = text[start..(match.Index + match.Length)].Trim();
            continueSentence = exceptions.Any(exception => exception.Length > 0 &&
                candidate.EndsWith(exception, StringComparison.Ordinal));
            if (!continueSentence && candidate.Length > 0) yield return candidate;
        }
    }
}

public sealed record SrsExampleSuggestionDto(string Sentence, int? TextId, string? TextTitle);

public sealed record SrsCardExampleGenerationDto(string? Translation);

public sealed record SrsCardTranslationGenerationDto(string? SentenceContext, SrsDictionarySenseDto[]? DictionarySenses = null);

public sealed record SrsDictionarySenseDto(string Text, string? PartOfSpeech);

public sealed record SrsCardExampleOptionsDto(string Translation, int? SelectedExamplePhraseId,
    bool ExampleSentenceDisabled, List<SrsPhraseDto> Saved, List<SrsExampleSuggestionDto> Sources);

public sealed record SrsCardContentDto(string Translation, int? SelectedExamplePhraseId, int? PrimaryExamplePhraseId,
    List<SrsPhraseDto> Phrases, int UnknownWordsInPhrase, string? ClozeSentence);

public sealed record SrsCardExampleBaselineDto(int? SelectedExamplePhraseId, bool ExampleSentenceDisabled);

public sealed class SrsCardContentUpdateDto
{
    public string? Translation { get; set; }
    public string? ExpectedTranslation { get; set; }
    // Null leaves the example alone. An empty selection clears it from the card.
    public SrsCardExampleSelectionDto? Example { get; set; }
    public SrsCardExampleBaselineDto? ExpectedExample { get; set; }
    [MaxLength(SrsController.MaxAdditionalExamples)]
    public SrsCardAdditionalExampleDto[]? AdditionalExamples { get; set; }
}

public sealed record SrsCardAdditionalExampleDto(
    [param: Required, StringLength(SrsController.MaxExampleLength)] string Sentence,
    [param: Range(1, int.MaxValue)] int? TextId = null);

public sealed class SrsCardExampleSelectionDto
{
    [Range(1, int.MaxValue)]
    public int? PhraseId { get; set; }

    [StringLength(SrsController.MaxExampleLength)]
    public string? Sentence { get; set; }

    [Range(1, int.MaxValue)]
    public int? TextId { get; set; }
}

public sealed class SrsCardPreviewRequestDto
{
    public string? Translation { get; set; }
    public SrsCardExampleSelectionDto? Example { get; set; }
    [MaxLength(SrsController.MaxAdditionalExamples)]
    public SrsCardAdditionalExampleDto[]? AdditionalExamples { get; set; }
}

public sealed record SrsCardPreviewDto(
    int SrsCardReviewId,
    int WordId,
    string Term,
    string Translation,
    int LanguageId,
    string LanguageCode,
    string? CharacterSubstitutions,
    string CardType,
    SrsExampleSentenceDisplay ExampleSentenceDisplay,
    bool ExampleSentenceDisabled,
    int? SelectedExamplePhraseId,
    int? PrimaryExamplePhraseId,
    SrsPhraseDto? PrimaryExample,
    List<SrsPhraseDto> Phrases,
    string? ClozeSentence,
    bool FallsBackToTranslation);
