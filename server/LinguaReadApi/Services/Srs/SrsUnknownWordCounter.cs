using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Tokenization;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services.Srs
{
    /// <summary>
    /// Counts unknown words in the sentences shown on SRS cards (the "1T" badge and
    /// filter: a 1T sentence's only unknown word is the card's own). Tokenizes with the
    /// reader's <see cref="Tokenizer"/> and looks every sentence up in one vocabulary
    /// query per language, instead of one query per card.
    /// </summary>
    public sealed class SrsUnknownWordCounter
    {
        public sealed record Sentence(int Key, int TargetWordId, int LanguageId, string Text, Language? SourceLanguage = null);

        private readonly AppDbContext _db;
        private readonly Guid _userId;
        private readonly Dictionary<int, VocabularyLookup> _fullVocabularyByLanguage = new();

        private readonly record struct VocabularyEntry(int WordId, string Term, int Status);

        private sealed record VocabularyLookup(
            ILookup<string, VocabularyEntry> ByKey,
            ILookup<string, VocabularyEntry> ByFoldedKey);

        // Keep one counter per request when counting multiple batches for the same user.
        internal SrsUnknownWordCounter(AppDbContext db, Guid userId)
        {
            _db = db;
            _userId = userId;
        }

        /// <summary>
        /// Returns unknown-word counts by <see cref="Sentence.Key"/>. A word counts as
        /// unknown if it is the card's own word, if the user's highest-status row for it is
        /// below Known (5), or if it isn't in the vocabulary and either has a profiled
        /// boundary or is longer than one character. Known (5), Ignored (6), and
        /// unsaved numeric tokens don't count.
        /// </summary>
        /// <param name="languages">The sentences' languages by id when the caller has
        /// already loaded them; looked up otherwise.</param>
        public static Task<Dictionary<int, int>> CountAsync(
            AppDbContext db,
            Guid userId,
            IReadOnlyCollection<Sentence> sentences,
            IReadOnlyDictionary<int, Language>? languages = null,
            CancellationToken cancellationToken = default) =>
            new SrsUnknownWordCounter(db, userId).CountAsync(sentences, languages, cancellationToken);

        internal async Task<Dictionary<int, int>> CountAsync(
            IReadOnlyCollection<Sentence> sentences,
            IReadOnlyDictionary<int, Language>? languages = null,
            CancellationToken cancellationToken = default)
        {
            var counts = new Dictionary<int, int>();
            if (sentences.Count == 0) return counts;

            if (languages == null)
            {
                var languageIds = sentences.Select(s => s.LanguageId).Distinct().ToList();
                languages = await _db.Languages.AsNoTracking()
                    .Where(l => languageIds.Contains(l.LanguageId))
                    .ToDictionaryAsync(l => l.LanguageId, cancellationToken);
            }

            foreach (var group in sentences.GroupBy(s => s.LanguageId))
            {
                var language = languages.GetValueOrDefault(group.Key);
                var keysBySentence = group.ToDictionary(
                    s => s.Key,
                    s => Tokenizer.ExtractLookupKeys(s.Text, s.SourceLanguage ?? language).Distinct().ToList());

                var allKeys = keysBySentence.Values.SelectMany(k => k).Distinct().ToList();
                if (allKeys.Count == 0)
                {
                    foreach (var s in group) counts[s.Key] = 0;
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                // Scoped normalization and fallback headwords cannot be found with
                // lower(Term) alone. Keep the indexed path for other languages.
                var requiresFullVocabulary = Tokenizer.RequiresNormalizedVocabularyLookup(language?.Code)
                    || Tokenizer.RequiresLookupFallback(language?.Code)
                    || allKeys.Any(key => key.StartsWith("'", StringComparison.Ordinal));
                var vocabulary = requiresFullVocabulary ? _fullVocabularyByLanguage.GetValueOrDefault(group.Key) : null;
                if (vocabulary == null)
                {
                    var languageId = group.Key;
                    var query = _db.Words.AsNoTracking().Where(w => w.UserId == _userId && w.LanguageId == languageId);
                    if (!requiresFullVocabulary)
                        query = query.Where(w => allKeys.Contains(w.Term.ToLower()));
                    var rows = await query.Select(w => new VocabularyEntry(w.WordId, w.Term, w.Status))
                        .ToListAsync(cancellationToken);

                    // A lookup allows duplicate vocabulary rows for the same term.
                    vocabulary = new VocabularyLookup(
                        rows.ToLookup(w => Tokenizer.NormalizeKey(w.Term, language)),
                        rows.ToLookup(w => Tokenizer.FoldLookupKey(w.Term, language)));
                    if (requiresFullVocabulary)
                        _fullVocabularyByLanguage.Add(languageId, vocabulary);
                }

                foreach (var sentence in group)
                {
                    var profiled = Tokenizer.IsSupportedSegmentationProfile(sentence.SourceLanguage?.ParserType);
                    int unknown = 0;
                    foreach (var key in keysBySentence[sentence.Key])
                    {
                        var matches = vocabulary.ByKey[key].ToList();
                        if (matches.Count == 0)
                        {
                            foreach (var candidate in Tokenizer.GetLookupCandidates(key, language))
                            {
                                matches = vocabulary.ByKey[candidate].ToList();
                                if (matches.Count == 0) matches = vocabulary.ByFoldedKey[candidate].ToList();
                                if (matches.Count > 0) break;
                            }
                        }
                        if (matches.Count == 0)
                        {
                            if ((profiled || key.Length > 1) && !Tokenizer.IsPureNumericToken(key)) unknown++;
                        }
                        else if (matches.Any(m => m.WordId == sentence.TargetWordId) || matches.Max(m => m.Status) < 5)
                        {
                            unknown++;
                        }
                    }
                    counts[sentence.Key] = unknown;
                }
            }

            return counts;
        }
    }
}
