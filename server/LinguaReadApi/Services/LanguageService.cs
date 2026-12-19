using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace LinguaReadApi.Services
{
    public class LanguageService : ILanguageService
    {
        private readonly AppDbContext _context;
        private readonly IMemoryCache _cache;
        private readonly IWebHostEnvironment? _environment;

        // The full language list (with dictionaries and sentence-split exceptions) is read
        // on every DeepL/Gemini/OpenRouter call — i.e. on every word click in the reader —
        // but only changes through the admin UI. Cache one shared entry; writes below evict
        // it eagerly, and the TTL is a safety net for out-of-band writes (e.g. a database
        // restore through DatabaseAdminService). Cached entities are shared across requests:
        // callers must treat them as read-only.
        private const string LanguagesCacheKey = "LanguageService.AllLanguages";
        private static readonly TimeSpan LanguagesCacheTtl = TimeSpan.FromMinutes(5);

        public LanguageService(AppDbContext context, IMemoryCache cache, IWebHostEnvironment? environment = null)
        {
            _context = context;
            _cache = cache;
            _environment = environment;
        }

        /// <summary>Where uploaded media lives; tests point it at a temp directory. Null is the app's wwwroot.</summary>
        internal string? WebRoot { get; init; }

        private async Task<List<Language>> GetLanguagesCachedAsync()
        {
            var languages = await _cache.GetOrCreateAsync(LanguagesCacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = LanguagesCacheTtl;

                var loaded = await _context.Languages
                                     .Include(l => l.Dictionaries)
                                     .Include(l => l.SentenceSplitExceptions)
                                     .AsSplitQuery()
                                     .AsNoTracking()
                                     .ToListAsync();

                foreach (var lang in loaded)
                {
                    if (lang.Dictionaries != null)
                    {
                        lang.Dictionaries = lang.Dictionaries.OrderBy(d => d.SortOrder).ToList();
                    }
                }

                return loaded;
            });

            return languages!;
        }

        internal void InvalidateLanguagesCache() => _cache.Remove(LanguagesCacheKey);

        public async Task<IEnumerable<Language>> GetAllLanguagesAsync()
        {
            // Shallow copy so callers that reorder/append the list can't corrupt the cache.
            return (await GetLanguagesCachedAsync()).ToList();
        }

        public async Task<Language?> GetLanguageByIdAsync(int id)
        {
            var languages = await GetLanguagesCachedAsync();
            return languages.FirstOrDefault(l => l.LanguageId == id);
        }

        public async Task<Language> CreateLanguageAsync(Language language)
        {
            if (language == null)
            {
                throw new ArgumentNullException(nameof(language));
            }

            // Ensure related collections are initialized if they are null
            language.Dictionaries ??= new List<LanguageDictionary>();
            language.SentenceSplitExceptions ??= new List<LanguageSentenceSplitException>();

            // EF Core will automatically handle inserting the related entities
            _context.Languages.Add(language);
            await _context.SaveChangesAsync();
            InvalidateLanguagesCache();
            return language; // The language object will have its ID populated
        }

        public async Task<bool> UpdateLanguageAsync(int id, Language language)
        {
            if (id != language?.LanguageId)
            {
                // Consider throwing an exception or returning a specific error code
                return false; // ID mismatch
            }

            var existingLanguage = await _context.Languages
                                                 .Include(l => l.Dictionaries)
                                                 .Include(l => l.SentenceSplitExceptions)
                                                 .AsSplitQuery()
                                                 .FirstOrDefaultAsync(l => l.LanguageId == id);

            if (existingLanguage == null)
            {
                return false; // Not found
            }

            // Update scalar properties
            _context.Entry(existingLanguage).CurrentValues.SetValues(language);

            // --- Handle related collections (more complex update logic) ---

            // 1. Dictionaries: Remove old ones not in the new list, update existing, add new ones
            existingLanguage.Dictionaries ??= new List<LanguageDictionary>();
            language.Dictionaries ??= new List<LanguageDictionary>();

            // Remove dictionaries that are no longer present
            var dictionariesToRemove = existingLanguage.Dictionaries
                .Where(ed => !language.Dictionaries.Any(nd => nd.DictionaryId == ed.DictionaryId && ed.DictionaryId != 0))
                .ToList();
            _context.LanguageDictionaries.RemoveRange(dictionariesToRemove);

            // Update existing and add new dictionaries
            foreach (var updatedDict in language.Dictionaries)
            {
                var existingDict = existingLanguage.Dictionaries
                    .FirstOrDefault(ed => ed.DictionaryId == updatedDict.DictionaryId && ed.DictionaryId != 0);

                if (existingDict != null)
                {
                    // Update existing dictionary
                    _context.Entry(existingDict).CurrentValues.SetValues(updatedDict);
                }
                else
                {
                    // Add new dictionary (ensure LanguageId is set correctly)
                    updatedDict.LanguageId = existingLanguage.LanguageId;
                    existingLanguage.Dictionaries.Add(updatedDict);
                    // _context.LanguageDictionaries.Add(updatedDict); // Can add directly to context too
                }
            }


            // 2. Sentence Split Exceptions: Simpler approach - remove all old, add all new
            existingLanguage.SentenceSplitExceptions ??= new List<LanguageSentenceSplitException>();
            language.SentenceSplitExceptions ??= new List<LanguageSentenceSplitException>();

            // Remove all existing exceptions for this language
            _context.LanguageSentenceSplitExceptions.RemoveRange(existingLanguage.SentenceSplitExceptions);

            // Add the new exceptions (ensure LanguageId is set)
            foreach (var newException in language.SentenceSplitExceptions)
            {
                newException.LanguageId = existingLanguage.LanguageId;
                // Ensure we don't try to re-add with an existing ID if client sends one
                newException.ExceptionId = 0;
                existingLanguage.SentenceSplitExceptions.Add(newException);
                // _context.LanguageSentenceSplitExceptions.Add(newException); // Can add directly to context too
            }

            try
            {
                await _context.SaveChangesAsync();
                InvalidateLanguagesCache();
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                // Handle concurrency issues if necessary
                return false;
            }
            catch (DbUpdateException ex)
            {
                // Log the exception details
                Console.WriteLine($"Error updating language: {ex.InnerException?.Message ?? ex.Message}");
                return false;
            }
        }


        public async Task<DeleteLanguageResult> DeleteLanguageAsync(int id)
        {
            var language = await _context.Languages.FindAsync(id);
            if (language == null)
            {
                return DeleteLanguageResult.NotFound();
            }

            var dependencies = new LanguageDeleteDependencies(
                Texts: await _context.Texts.CountAsync(t => t.LanguageId == id),
                Books: await _context.Books.CountAsync(b => b.LanguageId == id),
                Words: await _context.Words.CountAsync(w => w.LanguageId == id),
                UserActivities: await _context.UserActivities.CountAsync(ua => ua.LanguageId == id),
                UserLanguageStatistics: await _context.UserLanguageStatistics.CountAsync(uls => uls.LanguageId == id));

            if (dependencies.HasAny)
            {
                return DeleteLanguageResult.Blocked(dependencies);
            }

            _context.Languages.Remove(language);

            try
            {
                await _context.SaveChangesAsync();
                InvalidateLanguagesCache();
                return DeleteLanguageResult.Deleted();
            }
            catch (DbUpdateException ex)
            {
                Console.WriteLine($"Error deleting language: {ex.InnerException?.Message ?? ex.Message}");
                return DeleteLanguageResult.Blocked(dependencies);
            }
        }

        public async Task<bool> ResetLanguageContentAsync(int languageId, Guid userId)
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            var bookIdsToDelete = new List<int>();
            var audioFilePathsToDelete = new List<string>();
            var standaloneTextIds = new List<int>();

            var reset = await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                var languageExists = await _context.Languages
                    .AsNoTracking()
                    .AnyAsync(l => l.LanguageId == languageId);
                if (!languageExists)
                {
                    return false;
                }

                await using var transaction = await _context.Database.BeginTransactionAsync();
                await LessonStudyActivity.LockAsync(_context, userId);

                // Scoped goals refer to the history being deliberately erased. Keep
                // them as archived records, and let future goals start at zero.
                await _context.UserGoals.Where(g => g.UserId == userId && g.LanguageId == languageId && g.ArchivedAt == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(g => g.ArchivedAt, DateTime.UtcNow));

                // The ExecuteDeleteAsync calls below bypass the change tracker, so nothing can tell
                // afterwards which rows existed. Capture the media identities now and clean the disk
                // up after the commit (preserving them across a lost-commit-ACK retry).
                var books = await _context.Books
                    .Where(b => b.UserId == userId && b.LanguageId == languageId)
                    .Select(b => b.BookId)
                    .ToListAsync();
                if (books.Count > 0) bookIdsToDelete = books;
                var audioPaths = await _context.Texts
                    .Where(t => t.UserId == userId && t.LanguageId == languageId
                             && t.IsAudioLesson && t.AudioFilePath != null)
                    .Select(t => t.AudioFilePath!)
                    .ToListAsync();
                if (audioPaths.Count > 0) audioFilePathsToDelete = audioPaths;
                // Candidates for a news article's lead photo: any text outside a book, since an
                // article whose feed was removed is no longer marked as one.
                var textIds = await _context.Texts
                    .Where(t => t.UserId == userId && t.LanguageId == languageId && t.BookId == null)
                    .Select(t => t.TextId)
                    .ToListAsync();
                if (textIds.Count > 0) standaloneTextIds = textIds;

                // SrsPhrase.WordId is Restrict, so remove phrases tied to this user's words in this language
                // before deleting the words themselves.
                await _context.SrsPhrases
                    .Where(sp => sp.UserId == userId
                                 && _context.Words.Any(w => w.WordId == sp.WordId
                                                            && w.UserId == userId
                                                            && w.LanguageId == languageId))
                    .ExecuteDeleteAsync();

                // Texts first — cascades TextWords, UserSentenceProgress, UserAudioLessonProgress,
                // and nulls SrsPhrase.TextId for phrases in other languages that happened to reference these texts.
                await _context.Texts
                    .Where(t => t.UserId == userId && t.LanguageId == languageId)
                    .ExecuteDeleteAsync();

                // Books — cascades UserBookProgress, AudiobookTracks, and any remaining linked texts.
                await _context.Books
                    .Where(b => b.UserId == userId && b.LanguageId == languageId)
                    .ExecuteDeleteAsync();

                // Words — cascades WordTranslation, SrsCardReview (and SrsReviewLog via SrsCardReview).
                await _context.Words
                    .Where(w => w.UserId == userId && w.LanguageId == languageId)
                    .ExecuteDeleteAsync();

                // Erased listening time must stay erased: record keyed playback
                // identities before the bulk delete so old offline retries are
                // still recognised as duplicates (same as a statistics reset).
                var removedListening = await _context.UserActivities
                    .Where(ua => ua.UserId == userId && ua.LanguageId == languageId
                                 && ua.ActivityType == "Listening" && ua.ClientEventId != null)
                    .AsNoTracking()
                    .ToListAsync();
                await LessonStudyActivity.AddListeningResetReceiptsAsync(_context, userId, removedListening);
                await _context.SaveChangesAsync();

                await _context.UserActivities
                    .Where(ua => ua.UserId == userId && ua.LanguageId == languageId)
                    .ExecuteDeleteAsync();

                await _context.UserLanguageStatistics
                    .Where(uls => uls.UserId == userId && uls.LanguageId == languageId)
                    .ExecuteDeleteAsync();

                // Unlike ordinary lesson deletion, this explicit content reset
                // requests deletion of the language's study history as well.
                // Listening reset receipts are kept: they carry no credit, only
                // the identity that blocks replaying erased time.
                await _context.LessonStudyEvents
                    .Where(e => e.UserId == userId && e.LanguageId == languageId
                                && !(e.Kind == "time" && e.SourceTextId == 0 && !e.CountsTowardStatistics))
                    .ExecuteDeleteAsync();

                // All-language goals still apply. Cap their baseline at the remaining
                // metric so this explicit reset cannot manufacture negative progress.
                var globalGoals = await _context.UserGoals.Where(g => g.UserId == userId && g.LanguageId == null &&
                    g.Mode == GoalMode.Delta && g.ArchivedAt == null && g.CompletedAt == null).ToListAsync();
                var goalProgress = new GoalProgressService(_context);
                foreach (var group in globalGoals.GroupBy(g => g.GoalType))
                {
                    var metric = await goalProgress.SnapshotMetricAsync(userId, group.Key, null);
                    foreach (var goal in group)
                    {
                        goal.BaselineValue = Math.Min(goal.BaselineValue, metric);
                        if (goal.CurrentPeriodBaseline.HasValue) goal.CurrentPeriodBaseline = Math.Min(goal.CurrentPeriodBaseline.Value, metric);
                    }
                }
                await _context.SaveChangesAsync();

                await transaction.CommitAsync();
                return true;
            });

            if (!reset) return false;

            // Best-effort, after the retriable commit: a disk failure must not undo the reset.
            foreach (var bookId in bookIdsToDelete)
            {
                BookAssetStorage.DeleteBookAssets(userId, bookId, webRoot: BookAssetStorage.ResolveWebRoot(WebRoot, _environment));
            }
            foreach (var audioPath in audioFilePathsToDelete)
            {
                BookAssetStorage.DeleteAudioLessonFile(audioPath, webRoot: BookAssetStorage.ResolveWebRoot(WebRoot, _environment));
            }
            BookAssetStorage.DeleteNewsImages(userId, standaloneTextIds, webRoot: WebRoot, environment: _environment);

            return true;
        }

        public async Task<IEnumerable<Language>> GetLanguagesForTranslationAsync()
        {
            var languages = await GetLanguagesCachedAsync();
            // InvariantCulture ≈ the linguistic ORDER BY the database used to do here,
            // so accented language names keep their familiar dropdown position.
            return languages
                .Where(l => l.IsActiveForTranslation)
                .OrderBy(l => l.Name, StringComparer.InvariantCulture)
                .ToList();
        }
    }
}
