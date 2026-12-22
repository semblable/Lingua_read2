using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.LegacyBackupImport;

internal static class LegacyAccountRemapper
{
    private const long MaxLiveDatabaseBytes = 10L * 1024 * 1024 * 1024;
    private const int MaxWordsPerAccount = 500_000;
    private const long MaxTextCharsPerAccount = 100_000_000;
    private const int BulkBatchSize = 5_000;

    private static readonly JsonSerializerOptions StructuredContentJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static async Task<bool> IsTargetAccountEmptyAsync(AppDbContext live, Guid targetUserId, CancellationToken ct)
    {
        if (await live.Books.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.Texts.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.Words.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.Folders.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.Tags.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.SrsCardReviews.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.SrsReviewLogs.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.SrsPhrases.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.SrsNamedDecks.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.SrsSavedSearches.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.SrsDeckStudyEntries.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.LessonStudyEvents.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.UserActivities.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.UserGoals.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.UserLanguageStatistics.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.TextBookmarks.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        if (await live.UserSentenceProgresses.AsNoTracking().AnyAsync(x => x.UserId == targetUserId, ct)) return false;
        return true;
    }

    internal static async Task<LegacyBackupPreviewResponse> BuildPreviewAsync(
        AppDbContext live,
        AppDbContext stage,
        Guid targetUserId,
        Guid previewId,
        string sha256,
        DateTimeOffset expiresAt,
        StagedFixupReport fixups,
        CancellationToken ct)
    {
        var sourceOwner = LocalMode.OwnerId;
        var blockers = new List<string>();
        var warnings = new List<string>();

        if (!await IsTargetAccountEmptyAsync(live, targetUserId, ct))
        {
            blockers.Add("This account already contains study data. Legacy backup import is only available for an empty account.");
        }

        var (mappedLanguages, missingLanguages, duplicateTargets, _, _) = await ResolveLanguagesAsync(live, stage, sourceOwner, ct);
        if (missingLanguages.Count > 0)
        {
            var labels = string.Join(", ", missingLanguages.Select(l => $"{l.SourceName} ({l.SourceCode})"));
            blockers.Add($"Missing language presets on this server: {labels}. Ask your administrator to add them before importing.");
        }
        if (duplicateTargets.Count > 0)
        {
            blockers.Add($"Multiple languages in this backup map to the same preset ({string.Join(", ", duplicateTargets)}). Merge or rename duplicate language codes in the backup first.");
        }

        var counts = await ReadCountsAsync(stage, sourceOwner, ct);
        var textChars = await stage.Texts.AsNoTracking()
            .Where(t => t.UserId == sourceOwner)
            .SumAsync(t => (long)t.Content.Length, ct);

        if (counts.Words > MaxWordsPerAccount)
            blockers.Add($"Backup has {counts.Words:N0} words, which exceeds the {MaxWordsPerAccount:N0}-word account limit.");
        if (textChars > MaxTextCharsPerAccount)
            blockers.Add($"Backup has {textChars:N0} text characters, which exceeds the {MaxTextCharsPerAccount:N0}-character account limit.");

        if (live.Database.IsNpgsql())
        {
            var dbSize = await live.Database.SqlQueryRaw<long>(
                """SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(ct);
            if (dbSize >= MaxLiveDatabaseBytes)
                blockers.Add("Server database storage limit has been reached. Contact the administrator before importing.");
        }

        var sm2CardsToUpgrade = await stage.SrsCardReviews.AsNoTracking()
            .CountAsync(c => c.UserId == sourceOwner && !c.IsRemoved && c.LastReviewedAt != null &&
                             (c.Stability == null || c.Difficulty == null), ct);

        var textsToRelink = await stage.Texts.AsNoTracking()
            .CountAsync(t => t.UserId == sourceOwner &&
                             (t.WordLinkingTokenizerVersion == null ||
                              t.WordLinkingTokenizerVersion < WordLinker.CurrentTokenizerVersion ||
                              t.WordLinkingStatus == "processing" ||
                              t.WordLinkingStatus == "failed"), ct);

        var droppedAudioLessons = await stage.Texts.AsNoTracking()
            .CountAsync(t => t.UserId == sourceOwner && (t.IsAudioLesson || t.AudioFilePath != null), ct);
        var droppedBookCovers = await stage.Books.AsNoTracking()
            .CountAsync(b => b.UserId == sourceOwner && b.CoverImagePath != null, ct);
        var droppedNewsPhotos = await stage.Texts.AsNoTracking()
            .CountAsync(t => t.UserId == sourceOwner && t.ImagePath != null, ct);

        var structuredTexts = await stage.Texts.AsNoTracking()
            .Where(t => t.UserId == sourceOwner && t.StructuredContent != null)
            .Select(t => t.StructuredContent!)
            .ToListAsync(ct);
        var droppedImageBlocks = structuredTexts.Sum(raw => StripImageBlocks(raw).DroppedImages);

        var sourceSettings = await stage.UserSettings.AsNoTracking()
            .SingleOrDefaultAsync(s => s.UserId == sourceOwner, ct);
        var hasAiProviders = await stage.UserAiProviders.AsNoTracking()
            .AnyAsync(p => p.UserId == sourceOwner, ct);
        var droppedEncryptedSecrets = hasAiProviders || (sourceSettings != null && (
            !string.IsNullOrEmpty(sourceSettings.AzureTranslatorKey) ||
            !string.IsNullOrEmpty(sourceSettings.DeepLApiKey) ||
            !string.IsNullOrEmpty(sourceSettings.GoogleTranslateApiKey) ||
            !string.IsNullOrEmpty(sourceSettings.WiktionaryAccessToken) ||
            !string.IsNullOrEmpty(sourceSettings.HardcoverApiToken) ||
            !string.IsNullOrEmpty(sourceSettings.DiscordWebhookUrl)));

        if (fixups.DuplicateTranslationsFixed > 0)
            warnings.Add($"Automatically repaired {fixups.DuplicateTranslationsFixed} duplicate word-translation group(s) from an older schema.");
        if (fixups.CollidingTagsMerged > 0)
            warnings.Add($"Automatically merged {fixups.CollidingTagsMerged} book tag(s) whose names collided after trimming/lowercasing.");
        if (fixups.BlankTagsRemoved > 0)
            warnings.Add($"Removed {fixups.BlankTagsRemoved} blank book tag(s).");
        if (sm2CardsToUpgrade > 0)
            warnings.Add($"{sm2CardsToUpgrade:N0} older SM-2 flashcard(s) will be upgraded to FSRS scheduling during import.");
        if (textsToRelink > 0)
            warnings.Add($"{textsToRelink:N0} text(s) from an older tokenizer version will be re-linked in the background after import.");
        if (droppedAudioLessons > 0)
            warnings.Add($"{droppedAudioLessons:N0} audio lesson(s) will be imported as regular text lessons (audio files are not stored in .backup files and audio is unavailable in this mode).");
        if (droppedBookCovers > 0 || droppedImageBlocks > 0 || droppedNewsPhotos > 0)
            warnings.Add("Embedded book covers, EPUB images, and news photos are not included in .backup files and their broken image links will be removed.");
        if (droppedEncryptedSecrets)
            warnings.Add("Saved API keys, AI provider credentials, Hardcover tokens, and webhook URLs are excluded from import.");

        var fixes = new LegacyBackupFixesSummary(
            fixups.DuplicateTranslationsFixed,
            fixups.CollidingTagsMerged,
            fixups.BlankTagsRemoved,
            fixups.LegacyTermsRekeyed,
            sm2CardsToUpgrade,
            textsToRelink,
            droppedAudioLessons,
            droppedBookCovers,
            droppedImageBlocks,
            droppedNewsPhotos,
            droppedEncryptedSecrets);

        return new LegacyBackupPreviewResponse(
            previewId,
            sha256,
            expiresAt,
            blockers.Count == 0,
            fixups.LatestSourceMigration,
            blockers,
            warnings,
            counts,
            mappedLanguages,
            missingLanguages,
            fixes);
    }

    internal static async Task<LegacyBackupImportSummary> ImportAsync(
        AppDbContext live,
        AppDbContext stage,
        Guid targetUserId,
        StagedFixupReport fixups,
        WordLinkingChannel wordLinkingChannel,
        StatsRecomputeService statsRecompute,
        TimeProvider clock,
        ILogger logger,
        CancellationToken ct,
        Func<AppDbContext, bool, CancellationToken, Task>? verifyEligibilityInTx = null)
    {
        var sourceOwner = LocalMode.OwnerId;

        var sourceSettings = await stage.UserSettings.AsNoTracking()
            .SingleOrDefaultAsync(s => s.UserId == sourceOwner, ct);

        var sourceFolders = await stage.Folders.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.FolderId).ToListAsync(ct);
        var sourceTags = await stage.Tags.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.TagId).ToListAsync(ct);
        var sourceBooks = await stage.Books.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.BookId).ToListAsync(ct);
        var sourceBookIds = sourceBooks.Select(b => b.BookId).ToHashSet();
        var sourceBookTags = await stage.BookTags.AsNoTracking()
            .Where(bt => sourceBookIds.Contains(bt.BookId)).ToListAsync(ct);
        var sourceTexts = await stage.Texts.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.TextId).ToListAsync(ct);
        var sourceWords = await stage.Words.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.WordId).ToListAsync(ct);
        var sourceWordIds = sourceWords.Select(w => w.WordId).ToHashSet();
        var sourceWordTranslations = await stage.WordTranslations.AsNoTracking()
            .Where(wt => sourceWordIds.Contains(wt.WordId)).ToListAsync(ct);
        var sourceTextIds = sourceTexts.Select(t => t.TextId).ToHashSet();

        // Only load TextWords for texts already at tokenizer v5 and completed.
        // Older texts will be marked "processing" so WordLinkingBackgroundService cleanly re-links them to v5.
        var textsNeedingRelink = sourceTexts
            .Where(t => t.WordLinkingTokenizerVersion is null ||
                        t.WordLinkingTokenizerVersion < WordLinker.CurrentTokenizerVersion ||
                        t.WordLinkingStatus == "processing" ||
                        t.WordLinkingStatus == "failed")
            .Select(t => t.TextId)
            .ToHashSet();
        var upToDateTextIds = sourceTextIds.Except(textsNeedingRelink).ToHashSet();
        var sourceTextWords = upToDateTextIds.Count == 0
            ? []
            : await stage.TextWords.AsNoTracking()
                .Where(tw => upToDateTextIds.Contains(tw.TextId) && sourceWordIds.Contains(tw.WordId))
                .ToListAsync(ct);

        var sourceNamedDecks = await stage.SrsNamedDecks.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.SrsNamedDeckId).ToListAsync(ct);
        var sourceSavedSearches = await stage.SrsSavedSearches.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.SrsSavedSearchId).ToListAsync(ct);
        var sourceDeckSettings = await stage.SrsDeckSettings.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).ToListAsync(ct);
        var sourcePhrases = await stage.SrsPhrases.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.SrsPhraseId).ToListAsync(ct);
        var sourceCards = await stage.SrsCardReviews.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.SrsCardReviewId).ToListAsync(ct);
        var sourceCardIds = sourceCards.Select(c => c.SrsCardReviewId).ToHashSet();
        var sourceReviewLogs = await stage.SrsReviewLogs.AsNoTracking()
            .Where(x => x.UserId == sourceOwner && sourceCardIds.Contains(x.SrsCardReviewId))
            .OrderBy(x => x.SrsReviewLogId).ToListAsync(ct);
        var sourceDeckStudyEntries = await stage.SrsDeckStudyEntries.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.SrsDeckStudyEntryId).ToListAsync(ct);
        var sourceSentenceProgresses = await stage.UserSentenceProgresses.AsNoTracking()
            .Where(x => x.UserId == sourceOwner && sourceTextIds.Contains(x.TextId)).ToListAsync(ct);
        var sourceBookmarks = await stage.TextBookmarks.AsNoTracking()
            .Where(x => x.UserId == sourceOwner && sourceTextIds.Contains(x.TextId)).ToListAsync(ct);
        var sourceLessonStudyEvents = await stage.LessonStudyEvents.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.LessonStudyEventId).ToListAsync(ct);
        var sourceActivities = await stage.UserActivities.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.ActivityId).ToListAsync(ct);
        var sourceGoals = await stage.UserGoals.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.GoalId).ToListAsync(ct);
        var sourceGoalIds = sourceGoals.Select(g => g.GoalId).ToHashSet();
        var sourceGoalPeriods = await stage.UserGoalPeriods.AsNoTracking()
            .Where(p => sourceGoalIds.Contains(p.GoalId)).OrderBy(p => p.PeriodId).ToListAsync(ct);
        var sourceLangStats = await stage.UserLanguageStatistics.AsNoTracking()
            .Where(x => x.UserId == sourceOwner).OrderBy(x => x.UserLanguageStatisticsId).ToListAsync(ct);
        var hasAiProviders = await stage.UserAiProviders.AsNoTracking()
            .AnyAsync(p => p.UserId == sourceOwner, ct);

        // Run SM-2 -> FSRS conversion on the in-memory staged cards & logs before copying.
        var logsBySourceCard = sourceReviewLogs.ToLookup(l => l.SrsCardReviewId);
        var sm2Upgraded = 0;
        var fsrsOptions = SrsSchedulerSettings.FromUserSettings(sourceSettings, tzOffsetMinutes: 0);
        var fsrsScheduler = new SrsScheduler(fsrsOptions);
        foreach (var card in sourceCards)
        {
            if (card.IsRemoved || card.LastReviewedAt == null || (card.Stability != null && card.Difficulty != null))
                continue;
            try
            {
                if (SrsMemoryStateInitializer.Ensure(card, logsBySourceCard[card.SrsCardReviewId], fsrsScheduler.Algorithm))
                {
                    if (card.SchedulingRevision == 0 && card.PortableSourceId == null)
                        card.Apply(fsrsScheduler.Reschedule(card.ToSnapshot()));
                    sm2Upgraded++;
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not pre-upgrade SM-2 card {CardId} to FSRS during legacy import; keeping existing schedule.", card.SrsCardReviewId);
            }
        }

        // Resolve language mappings against the live server before acquiring the write lock.
        var (_, missingLanguages, duplicateTargets, languageIdMap, allSourceLanguageIdMap) = await ResolveLanguagesAsync(live, stage, sourceOwner, ct);
        if (missingLanguages.Count > 0)
        {
            var labels = string.Join(", ", missingLanguages.Select(l => $"{l.SourceName} ({l.SourceCode})"));
            throw new LegacyBackupImportException(409, "missing_language_presets",
                $"Missing language presets on this server: {labels}. Ask your administrator to add them first.");
        }
        if (duplicateTargets.Count > 0)
        {
            throw new LegacyBackupImportException(409, "colliding_language_presets",
                $"Multiple languages in this backup map to the same preset ({string.Join(", ", duplicateTargets)}).");
        }

        var textChars = sourceTexts.Sum(t => (long)t.Content.Length);
        if (sourceWords.Count > MaxWordsPerAccount)
            throw new LegacyBackupImportException(409, "storage_limit_exceeded", "Backup exceeds the account word limit.");
        if (textChars > MaxTextCharsPerAccount)
            throw new LegacyBackupImportException(409, "storage_limit_exceeded", "Backup exceeds the account text character limit.");

        var droppedAudioLessons = sourceTexts.Count(t => t.IsAudioLesson || t.AudioFilePath != null);
        var droppedBookCovers = sourceBooks.Count(b => b.CoverImagePath != null);
        var droppedNewsPhotos = sourceTexts.Count(t => t.ImagePath != null);
        var droppedImageBlocks = 0;
        var droppedEncryptedSecrets = hasAiProviders || (sourceSettings != null && (
            !string.IsNullOrEmpty(sourceSettings.AzureTranslatorKey) ||
            !string.IsNullOrEmpty(sourceSettings.DeepLApiKey) ||
            !string.IsNullOrEmpty(sourceSettings.GoogleTranslateApiKey) ||
            !string.IsNullOrEmpty(sourceSettings.WiktionaryAccessToken) ||
            !string.IsNullOrEmpty(sourceSettings.HardcoverApiToken) ||
            !string.IsNullOrEmpty(sourceSettings.DiscordWebhookUrl)));

        int MapLanguage(int oldLangId) =>
            languageIdMap.TryGetValue(oldLangId, out var targetLangId)
                ? targetLangId
                : throw new LegacyBackupImportException(409, "missing_language_presets",
                    $"Source language ID {oldLangId} could not be mapped to a preset on this server.");

        int? MapNullableLanguage(int? oldLangId) =>
            oldLangId.HasValue && languageIdMap.TryGetValue(oldLangId.Value, out var targetLangId)
                ? targetLangId
                : null;

        // Precompute old -> new LessonStudyActivity revisions for every text so sentence coverage
        // and text-bound lesson study events stay consistent when LanguageId changes or audio is stripped.
        var textRevisionRemap = new Dictionary<int, (string OldRevision, string NewRevision)>(sourceTexts.Count);
        foreach (var src in sourceTexts)
        {
            var oldRev = LessonStudyActivity.Revision(src.Content, src.LanguageId, src.AudioFilePath);
            var newRev = LessonStudyActivity.Revision(src.Content, MapLanguage(src.LanguageId), null);
            textRevisionRemap[src.TextId] = (oldRev, newRev);
        }

        if (live.Database.IsRelational())
            live.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));

        var firstQueuedText = (TextId: 0, Content: "", LanguageId: 0);

        var counts = await LessonStudyActivity.AtomicAsync(live, targetUserId, async () =>
        {
            // Re-verify eligibility and emptiness inside the user transaction lock.
            if (verifyEligibilityInTx != null)
                await verifyEligibilityInTx(live, false, ct);

            if (!await IsTargetAccountEmptyAsync(live, targetUserId, ct))
            {
                throw new LegacyBackupImportException(409, "account_not_empty",
                    "This account already contains study data. Legacy backup import is only available for an empty account.");
            }

            if (live.Database.IsNpgsql())
            {
                var dbSize = await live.Database.SqlQueryRaw<long>(
                    """SELECT pg_database_size(current_database()) AS "Value" """).SingleAsync(ct);
                if (dbSize >= MaxLiveDatabaseBytes)
                    throw new LegacyBackupImportException(409, "storage_limit_exceeded", "Server database storage limit reached.");
            }

            droppedImageBlocks = 0;
            firstQueuedText = default;
            var now = clock.GetUtcNow();
            var previousAutoDetect = live.ChangeTracker.AutoDetectChangesEnabled;
            live.ChangeTracker.AutoDetectChangesEnabled = false;
            try
            {
                // 1. Folders (2-pass for self-referential ParentFolderId)
                var folderPairs = new List<(Folder Source, Folder Target)>(sourceFolders.Count);
                foreach (var src in sourceFolders)
                {
                    var target = new Folder
                    {
                        UserId = targetUserId,
                        LanguageId = MapNullableLanguage(src.LanguageId),
                        Name = src.Name,
                        ParentFolderId = null,
                        SortOrder = src.SortOrder,
                        Color = src.Color,
                        CreatedAt = Utc(src.CreatedAt)
                    };
                    live.Folders.Add(target);
                    folderPairs.Add((src, target));
                }
                if (folderPairs.Count > 0) await live.SaveChangesAsync(ct);
                var folderIdMap = folderPairs.ToDictionary(p => p.Source.FolderId, p => p.Target.FolderId);

                var updatedParents = false;
                foreach (var (src, target) in folderPairs)
                {
                    if (src.ParentFolderId is { } oldParent &&
                        folderIdMap.TryGetValue(oldParent, out var newParent) &&
                        newParent != target.FolderId)
                    {
                        target.ParentFolderId = newParent;
                        updatedParents = true;
                    }
                }
                if (updatedParents)
                {
                    live.ChangeTracker.DetectChanges();
                    await live.SaveChangesAsync(ct);
                }

                // 2. Tags
                var tagByNorm = new Dictionary<string, Tag>(StringComparer.Ordinal);
                foreach (var src in sourceTags)
                {
                    var cleanName = src.Name.Trim();
                    if (cleanName.Length > 50) cleanName = cleanName[..50].Trim();
                    var norm = Tag.NormalizeName(cleanName);
                    if (norm.Length == 0) continue;

                    if (!tagByNorm.ContainsKey(norm))
                    {
                        var tag = new Tag
                        {
                            UserId = targetUserId,
                            Name = cleanName,
                            NormalizedName = norm
                        };
                        live.Tags.Add(tag);
                        tagByNorm[norm] = tag;
                    }
                }
                if (tagByNorm.Count > 0) await live.SaveChangesAsync(ct);
                var tagIdMap = new Dictionary<int, int>(sourceTags.Count);
                foreach (var src in sourceTags)
                {
                    var cleanName = src.Name.Trim();
                    if (cleanName.Length > 50) cleanName = cleanName[..50].Trim();
                    var norm = Tag.NormalizeName(cleanName);
                    if (norm.Length > 0 && tagByNorm.TryGetValue(norm, out var saved))
                        tagIdMap[src.TagId] = saved.TagId;
                }

                // 3. Books (defer LastReadTextId; strip cover & Hardcover fields)
                var bookPairs = new List<(Book Source, Book Target)>(sourceBooks.Count);
                foreach (var src in sourceBooks)
                {
                    var target = new Book
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        FolderId = src.FolderId.HasValue && folderIdMap.TryGetValue(src.FolderId.Value, out var fId) ? fId : null,
                        Title = src.Title,
                        Description = src.Description,
                        CoverImagePath = null,
                        Author = src.Author,
                        Isbn13 = src.Isbn13,
                        Publisher = src.Publisher,
                        ReleaseDate = Utc(src.ReleaseDate),
                        PageCount = src.PageCount,
                        HardcoverAutoMatchDisabled = false,
                        CreatedAt = Utc(src.CreatedAt),
                        LastReadPartId = src.LastReadPartId,
                        LastReadTextId = null,
                        TotalWords = src.TotalWords,
                        KnownWords = src.KnownWords,
                        LearningWords = src.LearningWords,
                        LastReadAt = Utc(src.LastReadAt),
                        IsFinished = src.IsFinished,
                        RereadStartedAt = Utc(src.RereadStartedAt),
                        FinishUndoJson = null,
                        StatsUpdatedAt = Utc(src.StatsUpdatedAt),
                        SortOrder = src.SortOrder
                    };
                    live.Books.Add(target);
                    bookPairs.Add((src, target));
                }
                if (bookPairs.Count > 0) await live.SaveChangesAsync(ct);
                var bookIdMap = bookPairs.ToDictionary(p => p.Source.BookId, p => p.Target.BookId);

                // 4. BookTags
                var seenBookTags = new HashSet<(int BookId, int TagId)>();
                foreach (var bt in sourceBookTags)
                {
                    if (bookIdMap.TryGetValue(bt.BookId, out var newBookId) &&
                        tagIdMap.TryGetValue(bt.TagId, out var newTagId) &&
                        seenBookTags.Add((newBookId, newTagId)))
                    {
                        live.BookTags.Add(new BookTag { BookId = newBookId, TagId = newTagId });
                    }
                }
                if (seenBookTags.Count > 0) await live.SaveChangesAsync(ct);

                // 5. Texts (batched; strip audio/news/image fields + StructuredContent image blocks)
                var textIdMap = new Dictionary<int, int>(sourceTexts.Count);
                var pendingTexts = new List<(int OldId, Text Target)>(Math.Min(BulkBatchSize, sourceTexts.Count));
                foreach (var src in sourceTexts)
                {
                    var (cleanStructured, droppedImages) = StripImageBlocks(src.StructuredContent);
                    droppedImageBlocks += droppedImages;
                    var relink = textsNeedingRelink.Contains(src.TextId);

                    var target = new Text
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        BookId = src.BookId.HasValue && bookIdMap.TryGetValue(src.BookId.Value, out var bId) ? bId : null,
                        FolderId = src.FolderId.HasValue && folderIdMap.TryGetValue(src.FolderId.Value, out var fId) ? fId : null,
                        Title = src.Title,
                        Content = src.Content,
                        StructuredContent = cleanStructured,
                        SegmentationProfile = src.SegmentationProfile,
                        CreatedAt = Utc(src.CreatedAt),
                        LastAccessedAt = Utc(src.LastAccessedAt),
                        PartNumber = src.PartNumber,
                        Tag = src.Tag,
                        SortOrder = src.SortOrder,
                        NewsFeedId = null,
                        SourceUrl = null,
                        ImagePath = null,
                        IsAudioLesson = false,
                        AudioFilePath = null,
                        SrtContent = null,
                        IsFinished = src.IsFinished,
                        LastCompletedAt = Utc(src.LastCompletedAt),
                        WordLinkingStatus = relink ? "processing" : "completed",
                        TotalWords = relink ? 0 : src.TotalWords,
                        KnownWords = relink ? 0 : src.KnownWords,
                        StatsUpdatedAt = relink ? null : Utc(src.StatsUpdatedAt),
                        WordLinkingTokenizerVersion = relink ? null : src.WordLinkingTokenizerVersion
                    };
                    live.Texts.Add(target);
                    pendingTexts.Add((src.TextId, target));
                    if (pendingTexts.Count >= BulkBatchSize)
                    {
                        await live.SaveChangesAsync(ct);
                        foreach (var (oldId, savedText) in pendingTexts)
                        {
                            textIdMap[oldId] = savedText.TextId;
                            if (firstQueuedText.TextId == 0 && textsNeedingRelink.Contains(oldId))
                                firstQueuedText = (savedText.TextId, savedText.Content, savedText.LanguageId);
                        }
                        pendingTexts.Clear();
                    }
                }
                if (pendingTexts.Count > 0)
                {
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, savedText) in pendingTexts)
                    {
                        textIdMap[oldId] = savedText.TextId;
                        if (firstQueuedText.TextId == 0 && textsNeedingRelink.Contains(oldId))
                            firstQueuedText = (savedText.TextId, savedText.Content, savedText.LanguageId);
                    }
                    pendingTexts.Clear();
                }

                // 6. Deferred Book.LastReadTextId
                var updatedLastRead = false;
                foreach (var (src, target) in bookPairs)
                {
                    if (src.LastReadTextId is { } oldLastText && textIdMap.TryGetValue(oldLastText, out var newLastText))
                    {
                        target.LastReadTextId = newLastText;
                        updatedLastRead = true;
                    }
                }
                if (updatedLastRead)
                {
                    live.ChangeTracker.DetectChanges();
                    await live.SaveChangesAsync(ct);
                }

                // Release all Folders, Tags, Books, BookTags, and Texts from the ChangeTracker
                // to keep RAM bounded even on huge pre-v5 backups.
                var importedBooksCount = bookPairs.Count;
                var importedFoldersCount = folderPairs.Count;
                var importedTagsCount = tagByNorm.Count;
                live.ChangeTracker.Clear();

                // 7. Words (batched with ChangeTracker.Clear per batch)
                var wordIdMap = new Dictionary<int, int>(sourceWords.Count);
                var wordBatch = new List<(int OldId, Word Target)>(BulkBatchSize);
                foreach (var src in sourceWords)
                {
                    var target = new Word
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        Term = src.Term,
                        Status = src.Status,
                        CreatedAt = Utc(src.CreatedAt),
                        LastEditedAt = Utc(src.LastEditedAt),
                        LastStatusEditedAt = Utc(src.LastStatusEditedAt),
                        LastTranslationEditedAt = Utc(src.LastTranslationEditedAt),
                        LastManualStatusAt = Utc(src.LastManualStatusAt)
                    };
                    wordBatch.Add((src.WordId, target));
                    if (wordBatch.Count >= BulkBatchSize)
                    {
                        live.Words.AddRange(wordBatch.Select(x => x.Target));
                        await live.SaveChangesAsync(ct);
                        foreach (var (oldId, saved) in wordBatch) wordIdMap[oldId] = saved.WordId;
                        live.ChangeTracker.Clear();
                        wordBatch.Clear();
                    }
                }
                if (wordBatch.Count > 0)
                {
                    live.Words.AddRange(wordBatch.Select(x => x.Target));
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, saved) in wordBatch) wordIdMap[oldId] = saved.WordId;
                    live.ChangeTracker.Clear();
                    wordBatch.Clear();
                }

                // 8. WordTranslations (batched)
                var insertedTranslations = 0;
                var translationBatch = new List<WordTranslation>(BulkBatchSize);
                foreach (var wt in sourceWordTranslations)
                {
                    if (!wordIdMap.TryGetValue(wt.WordId, out var newWordId)) continue;
                    translationBatch.Add(new WordTranslation
                    {
                        WordId = newWordId,
                        Translation = wt.Translation,
                        CreatedAt = Utc(wt.CreatedAt),
                        UpdatedAt = Utc(wt.UpdatedAt)
                    });
                    insertedTranslations++;
                    if (translationBatch.Count >= BulkBatchSize)
                    {
                        live.WordTranslations.AddRange(translationBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        translationBatch.Clear();
                    }
                }
                if (translationBatch.Count > 0)
                {
                    live.WordTranslations.AddRange(translationBatch);
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                    translationBatch.Clear();
                }

                // 9. TextWords (only for already-v5 completed texts; batched)
                var mergedTextWords = new Dictionary<(int TextId, int WordId), (int Count, DateTime CreatedAt)>(sourceTextWords.Count);
                foreach (var tw in sourceTextWords)
                {
                    if (!textIdMap.TryGetValue(tw.TextId, out var newTextId) ||
                        !wordIdMap.TryGetValue(tw.WordId, out var newWordId))
                        continue;
                    var key = (newTextId, newWordId);
                    if (mergedTextWords.TryGetValue(key, out var cur))
                        mergedTextWords[key] = (cur.Count + Math.Max(1, tw.OccurrenceCount), cur.CreatedAt);
                    else
                        mergedTextWords[key] = (Math.Max(1, tw.OccurrenceCount), Utc(tw.CreatedAt));
                }
                if (mergedTextWords.Count > 0)
                {
                    var twBatch = new List<TextWord>(BulkBatchSize);
                    foreach (var ((newTextId, newWordId), (count, createdAt)) in mergedTextWords)
                    {
                        twBatch.Add(new TextWord
                        {
                            TextId = newTextId,
                            WordId = newWordId,
                            OccurrenceCount = count,
                            CreatedAt = createdAt
                        });
                        if (twBatch.Count >= BulkBatchSize)
                        {
                            live.TextWords.AddRange(twBatch);
                            await live.SaveChangesAsync(ct);
                            live.ChangeTracker.Clear();
                            twBatch.Clear();
                        }
                    }
                    if (twBatch.Count > 0)
                    {
                        live.TextWords.AddRange(twBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        twBatch.Clear();
                    }
                }

                // 10. SrsNamedDecks
                var namedDeckIdMap = new Dictionary<int, int>(sourceNamedDecks.Count);
                var deckPairs = new List<(int OldId, SrsNamedDeck Target)>(sourceNamedDecks.Count);
                foreach (var src in sourceNamedDecks)
                {
                    var target = new SrsNamedDeck
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        Name = src.Name,
                        NormalizedName = src.NormalizedName
                    };
                    live.SrsNamedDecks.Add(target);
                    deckPairs.Add((src.SrsNamedDeckId, target));
                }
                if (deckPairs.Count > 0)
                {
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, saved) in deckPairs) namedDeckIdMap[oldId] = saved.SrsNamedDeckId;
                    live.ChangeTracker.Clear();
                }

                // 11. SrsSavedSearches (preserve DeckId == 0 for Default deck scope!)
                foreach (var src in sourceSavedSearches)
                {
                    var mappedDeckId = src.DeckId == 0
                        ? 0
                        : src.DeckId.HasValue && namedDeckIdMap.TryGetValue(src.DeckId.Value, out var dId)
                            ? dId
                            : (int?)null;
                    live.SrsSavedSearches.Add(new SrsSavedSearch
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        DeckId = mappedDeckId,
                        Name = src.Name,
                        FiltersJson = src.FiltersJson
                    });
                }
                if (sourceSavedSearches.Count > 0)
                {
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                }

                // 12. SrsDeckSettings (upsert in case the learner opened deck settings while empty)
                var existingDeckSettings = await live.SrsDeckSettings
                    .Where(d => d.UserId == targetUserId)
                    .ToDictionaryAsync(d => d.LanguageId, ct);
                foreach (var src in sourceDeckSettings)
                {
                    var targetLangId = MapLanguage(src.LanguageId);
                    if (existingDeckSettings.TryGetValue(targetLangId, out var existing))
                    {
                        existing.MaxNewCards = src.MaxNewCards;
                        existing.MaxReviews = src.MaxReviews;
                        existing.NewCardsIgnoreReviewLimit = src.NewCardsIgnoreReviewLimit;
                        existing.ExampleSentenceDisplay = src.ExampleSentenceDisplay;
                        existing.TodayStudyDay = src.TodayStudyDay;
                        existing.TodayExpiresAt = Utc(src.TodayExpiresAt);
                        existing.TodayMaxNewCards = src.TodayMaxNewCards;
                        existing.TodayMaxReviews = src.TodayMaxReviews;
                    }
                    else
                    {
                        var created = new SrsDeckSettings
                        {
                            UserId = targetUserId,
                            LanguageId = targetLangId,
                            MaxNewCards = src.MaxNewCards,
                            MaxReviews = src.MaxReviews,
                            NewCardsIgnoreReviewLimit = src.NewCardsIgnoreReviewLimit,
                            ExampleSentenceDisplay = src.ExampleSentenceDisplay,
                            TodayStudyDay = src.TodayStudyDay,
                            TodayExpiresAt = Utc(src.TodayExpiresAt),
                            TodayMaxNewCards = src.TodayMaxNewCards,
                            TodayMaxReviews = src.TodayMaxReviews
                        };
                        live.SrsDeckSettings.Add(created);
                        existingDeckSettings[targetLangId] = created;
                    }
                }
                if (sourceDeckSettings.Count > 0)
                {
                    live.ChangeTracker.DetectChanges();
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                }

                // 13. SrsPhrases (inserted before SrsCardReviews for SelectedExamplePhraseId; batched)
                var phraseIdMap = new Dictionary<int, int>(sourcePhrases.Count);
                var phraseBatch = new List<(int OldId, SrsPhrase Target)>(BulkBatchSize);
                foreach (var src in sourcePhrases)
                {
                    if (!wordIdMap.TryGetValue(src.WordId, out var newWordId)) continue;
                    var target = new SrsPhrase
                    {
                        UserId = targetUserId,
                        WordId = newWordId,
                        Sentence = src.Sentence,
                        TextId = src.TextId.HasValue && textIdMap.TryGetValue(src.TextId.Value, out var tId) ? tId : null,
                        TextTitle = src.TextTitle,
                        CreatedAt = Utc(src.CreatedAt)
                    };
                    phraseBatch.Add((src.SrsPhraseId, target));
                    if (phraseBatch.Count >= BulkBatchSize)
                    {
                        live.SrsPhrases.AddRange(phraseBatch.Select(x => x.Target));
                        await live.SaveChangesAsync(ct);
                        foreach (var (oldId, saved) in phraseBatch) phraseIdMap[oldId] = saved.SrsPhraseId;
                        live.ChangeTracker.Clear();
                        phraseBatch.Clear();
                    }
                }
                if (phraseBatch.Count > 0)
                {
                    live.SrsPhrases.AddRange(phraseBatch.Select(x => x.Target));
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, saved) in phraseBatch) phraseIdMap[oldId] = saved.SrsPhraseId;
                    live.ChangeTracker.Clear();
                    phraseBatch.Clear();
                }

                // 14. SrsCardReviews (batched)
                var cardIdMap = new Dictionary<int, int>(sourceCards.Count);
                var seenPortableIds = new HashSet<string>(StringComparer.Ordinal);
                var cardBatch = new List<(int OldId, SrsCardReview Target)>(BulkBatchSize);
                foreach (var src in sourceCards)
                {
                    if (!wordIdMap.TryGetValue(src.WordId, out var newWordId)) continue;
                    var portableId = src.PortableSourceId != null && seenPortableIds.Add(src.PortableSourceId)
                        ? src.PortableSourceId
                        : null;
                    var target = new SrsCardReview
                    {
                        UserId = targetUserId,
                        WordId = newWordId,
                        NamedDeckId = src.NamedDeckId.HasValue && namedDeckIdMap.TryGetValue(src.NamedDeckId.Value, out var dId) ? dId : null,
                        PortableSourceId = portableId,
                        Interval = src.Interval,
                        Repetitions = src.Repetitions,
                        Stability = src.Stability,
                        Difficulty = src.Difficulty,
                        Lapses = src.Lapses,
                        LastReviewedAt = Utc(src.LastReviewedAt),
                        NextReviewAt = Utc(src.NextReviewAt),
                        CreatedAt = Utc(src.CreatedAt),
                        IsLearning = src.IsLearning,
                        CurrentLearningStepIndex = src.CurrentLearningStepIndex,
                        IsRemoved = src.IsRemoved,
                        IsSuspended = src.IsSuspended,
                        SuspendReason = src.SuspendReason,
                        BuriedUntil = Utc(src.BuriedUntil),
                        HasEverGraduated = src.HasEverGraduated,
                        Flag = src.Flag,
                        Tags = src.Tags,
                        SelectedExamplePhraseId = src.SelectedExamplePhraseId.HasValue &&
                            phraseIdMap.TryGetValue(src.SelectedExamplePhraseId.Value, out var pId) ? pId : null,
                        ExampleSentenceDisabled = src.ExampleSentenceDisabled,
                        MetadataRevision = src.MetadataRevision,
                        SchedulingRevision = src.SchedulingRevision
                    };
                    cardBatch.Add((src.SrsCardReviewId, target));
                    if (cardBatch.Count >= BulkBatchSize)
                    {
                        live.SrsCardReviews.AddRange(cardBatch.Select(x => x.Target));
                        await live.SaveChangesAsync(ct);
                        foreach (var (oldId, saved) in cardBatch) cardIdMap[oldId] = saved.SrsCardReviewId;
                        live.ChangeTracker.Clear();
                        cardBatch.Clear();
                    }
                }
                if (cardBatch.Count > 0)
                {
                    live.SrsCardReviews.AddRange(cardBatch.Select(x => x.Target));
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, saved) in cardBatch) cardIdMap[oldId] = saved.SrsCardReviewId;
                    live.ChangeTracker.Clear();
                    cardBatch.Clear();
                }

                // 15. SrsReviewLogs (batched)
                var reviewLogIdMap = new Dictionary<int, int>(sourceReviewLogs.Count);
                var seenReviewEventIds = new HashSet<string>(StringComparer.Ordinal);
                var logBatch = new List<(int OldId, SrsReviewLog Target)>(BulkBatchSize);
                foreach (var src in sourceReviewLogs)
                {
                    if (!cardIdMap.TryGetValue(src.SrsCardReviewId, out var newCardId)) continue;
                    var clientEventId = src.ClientEventId != null && seenReviewEventIds.Add(src.ClientEventId)
                        ? src.ClientEventId
                        : null;
                    var target = new SrsReviewLog
                    {
                        UserId = targetUserId,
                        SrsCardReviewId = newCardId,
                        Grade = src.Grade,
                        ReviewedAt = Utc(src.ReviewedAt),
                        SchedulingRevision = src.SchedulingRevision,
                        IsImported = src.IsImported,
                        StudyDay = src.StudyDay,
                        OldInterval = src.OldInterval,
                        OldRepetitions = src.OldRepetitions,
                        OldNextReviewAt = Utc(src.OldNextReviewAt),
                        OldIsLearning = src.OldIsLearning,
                        OldCurrentLearningStepIndex = src.OldCurrentLearningStepIndex,
                        OldLastReviewedAt = Utc(src.OldLastReviewedAt),
                        OldHasEverGraduated = src.OldHasEverGraduated,
                        OldStability = src.OldStability,
                        OldDifficulty = src.OldDifficulty,
                        OldLapses = src.OldLapses,
                        Kind = src.Kind,
                        NewInterval = src.NewInterval,
                        DurationMs = src.DurationMs,
                        WordStatusBefore = src.WordStatusBefore,
                        WordStatusAfter = src.WordStatusAfter,
                        WordStatusIntentAt = Utc(src.WordStatusIntentAt),
                        ClientEventId = clientEventId
                    };
                    logBatch.Add((src.SrsReviewLogId, target));
                    if (logBatch.Count >= BulkBatchSize)
                    {
                        live.SrsReviewLogs.AddRange(logBatch.Select(x => x.Target));
                        await live.SaveChangesAsync(ct);
                        foreach (var (oldId, saved) in logBatch) reviewLogIdMap[oldId] = saved.SrsReviewLogId;
                        live.ChangeTracker.Clear();
                        logBatch.Clear();
                    }
                }
                if (logBatch.Count > 0)
                {
                    live.SrsReviewLogs.AddRange(logBatch.Select(x => x.Target));
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, saved) in logBatch) reviewLogIdMap[oldId] = saved.SrsReviewLogId;
                    live.ChangeTracker.Clear();
                    logBatch.Clear();
                }

                // 16. SrsDeckStudyEntries (batched)
                var seenStudyLogIds = new HashSet<int>();
                var studyEntryBatch = new List<SrsDeckStudyEntry>(BulkBatchSize);
                foreach (var src in sourceDeckStudyEntries)
                {
                    int? mappedLogId = null;
                    if (src.SrsReviewLogId.HasValue &&
                        reviewLogIdMap.TryGetValue(src.SrsReviewLogId.Value, out var newLogId) &&
                        seenStudyLogIds.Add(newLogId))
                    {
                        mappedLogId = newLogId;
                    }
                    studyEntryBatch.Add(new SrsDeckStudyEntry
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        StudyDay = src.StudyDay,
                        IsNewCard = src.IsNewCard,
                        SrsReviewLogId = mappedLogId
                    });
                    if (studyEntryBatch.Count >= BulkBatchSize)
                    {
                        live.SrsDeckStudyEntries.AddRange(studyEntryBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        studyEntryBatch.Clear();
                    }
                }
                if (studyEntryBatch.Count > 0)
                {
                    live.SrsDeckStudyEntries.AddRange(studyEntryBatch);
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                    studyEntryBatch.Clear();
                }

                // 17. UserSentenceProgresses (remap SourceCoverageJson LanguageId + SourceRevision!)
                var insertedProgress = 0;
                var progressBatch = new List<UserSentenceProgress>(BulkBatchSize);
                foreach (var src in sourceSentenceProgresses)
                {
                    if (!textIdMap.TryGetValue(src.TextId, out var newTextId)) continue;
                    var remappedCoverage = RemapSentenceCoverage(
                        src.SourceCoverageJson,
                        src.CreditedSegmentIndicesJson,
                        src.TextId,
                        textRevisionRemap,
                        allSourceLanguageIdMap);
                    progressBatch.Add(new UserSentenceProgress
                    {
                        UserId = targetUserId,
                        TextId = newTextId,
                        CreditedSegmentIndicesJson = src.CreditedSegmentIndicesJson,
                        SourceCoverageJson = remappedCoverage,
                        CreditedWordCount = src.CreditedWordCount,
                        LastSegmentIndex = src.LastSegmentIndex,
                        UpdatedAt = Utc(src.UpdatedAt)
                    });
                    insertedProgress++;
                    if (progressBatch.Count >= BulkBatchSize)
                    {
                        live.UserSentenceProgresses.AddRange(progressBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        progressBatch.Clear();
                    }
                }
                if (progressBatch.Count > 0)
                {
                    live.UserSentenceProgresses.AddRange(progressBatch);
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                    progressBatch.Clear();
                }

                // 18. TextBookmarks (batched)
                var insertedBookmarks = 0;
                var bookmarkBatch = new List<TextBookmark>(BulkBatchSize);
                foreach (var src in sourceBookmarks)
                {
                    if (!textIdMap.TryGetValue(src.TextId, out var newTextId)) continue;
                    bookmarkBatch.Add(new TextBookmark
                    {
                        UserId = targetUserId,
                        TextId = newTextId,
                        SentenceIndex = src.SentenceIndex,
                        IsActive = src.IsActive,
                        BookmarkedAt = Utc(src.BookmarkedAt),
                        UpdatedAt = Utc(src.UpdatedAt)
                    });
                    insertedBookmarks++;
                    if (bookmarkBatch.Count >= BulkBatchSize)
                    {
                        live.TextBookmarks.AddRange(bookmarkBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        bookmarkBatch.Clear();
                    }
                }
                if (bookmarkBatch.Count > 0)
                {
                    live.TextBookmarks.AddRange(bookmarkBatch);
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                    bookmarkBatch.Clear();
                }

                // 19. LessonStudyEvents (remap un-FK'd SourceTextId and text-bound SourceRevision)
                var seenLessonEventIds = new HashSet<string>(StringComparer.Ordinal);
                var insertedLessonEvents = 0;
                var lessonEventBatch = new List<LessonStudyEvent>(BulkBatchSize);
                foreach (var src in sourceLessonStudyEvents)
                {
                    var eventId = string.IsNullOrEmpty(src.ClientEventId)
                        ? Guid.NewGuid().ToString("D")
                        : src.ClientEventId;
                    if (!seenLessonEventIds.Add(eventId)) continue;

                    var mappedSourceTextId = textIdMap.TryGetValue(src.SourceTextId, out var newTextId) ? newTextId : 0;
                    var sourceRevision = src.SourceRevision;
                    if (src.Kind != "time" &&
                        src.SourceTextId > 0 &&
                        textRevisionRemap.TryGetValue(src.SourceTextId, out var revPair) &&
                        string.Equals(sourceRevision, revPair.OldRevision, StringComparison.Ordinal))
                    {
                        sourceRevision = revPair.NewRevision;
                    }

                    lessonEventBatch.Add(new LessonStudyEvent
                    {
                        UserId = targetUserId,
                        SourceTextId = mappedSourceTextId,
                        SourceTitle = src.SourceTitle,
                        LanguageId = MapLanguage(src.LanguageId),
                        SourceRevision = sourceRevision,
                        ClientEventId = eventId,
                        Kind = src.Kind,
                        PassTenths = src.PassTenths,
                        PlaybackPasses = src.PlaybackPasses,
                        TargetPassTenths = src.TargetPassTenths,
                        ReconcilesSentenceCredit = src.ReconcilesSentenceCredit,
                        CreditedWords = src.CreditedWords,
                        ReadingVolumeWords = src.ReadingVolumeWords,
                        CreditedListeningSeconds = src.CreditedListeningSeconds,
                        CountingVersion = src.CountingVersion,
                        CountsTowardStatistics = src.CountsTowardStatistics,
                        IsCompletionCheckpoint = src.IsCompletionCheckpoint,
                        CreatedAt = Utc(src.CreatedAt)
                    });
                    insertedLessonEvents++;
                    if (lessonEventBatch.Count >= BulkBatchSize)
                    {
                        live.LessonStudyEvents.AddRange(lessonEventBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        lessonEventBatch.Clear();
                    }
                }
                if (lessonEventBatch.Count > 0)
                {
                    live.LessonStudyEvents.AddRange(lessonEventBatch);
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                    lessonEventBatch.Clear();
                }

                // 20. UserActivities (batched)
                var seenActivityEventIds = new HashSet<string>(StringComparer.Ordinal);
                var activityBatch = new List<UserActivity>(BulkBatchSize);
                foreach (var src in sourceActivities)
                {
                    var clientEventId = src.ClientEventId != null && seenActivityEventIds.Add(src.ClientEventId)
                        ? src.ClientEventId
                        : null;
                    activityBatch.Add(new UserActivity
                    {
                        UserId = targetUserId,
                        LanguageId = MapLanguage(src.LanguageId),
                        ActivityType = src.ActivityType,
                        WordCount = src.WordCount,
                        Timestamp = Utc(src.Timestamp),
                        ListeningDurationSeconds = src.ListeningDurationSeconds,
                        ClientEventId = clientEventId
                    });
                    if (activityBatch.Count >= BulkBatchSize)
                    {
                        live.UserActivities.AddRange(activityBatch);
                        await live.SaveChangesAsync(ct);
                        live.ChangeTracker.Clear();
                        activityBatch.Clear();
                    }
                }
                if (activityBatch.Count > 0)
                {
                    live.UserActivities.AddRange(activityBatch);
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                    activityBatch.Clear();
                }

                // 21. UserGoals & 22. UserGoalPeriods
                var goalPairs = new List<(int OldId, UserGoal Target)>(sourceGoals.Count);
                foreach (var src in sourceGoals)
                {
                    var target = new UserGoal
                    {
                        UserId = targetUserId,
                        LanguageId = MapNullableLanguage(src.LanguageId),
                        GoalType = src.GoalType,
                        Mode = src.Mode,
                        Recurrence = src.Recurrence,
                        TargetValue = src.TargetValue,
                        BaselineValue = src.BaselineValue,
                        CurrentPeriodStart = src.CurrentPeriodStart,
                        CurrentPeriodBaseline = src.CurrentPeriodBaseline,
                        Deadline = src.Deadline,
                        CreatedAt = Utc(src.CreatedAt),
                        CreatedTzOffsetMin = src.CreatedTzOffsetMin,
                        CompletedAt = Utc(src.CompletedAt),
                        ArchivedAt = Utc(src.ArchivedAt),
                        Title = src.Title
                    };
                    live.UserGoals.Add(target);
                    goalPairs.Add((src.GoalId, target));
                }
                var goalIdMap = new Dictionary<int, int>(sourceGoals.Count);
                if (goalPairs.Count > 0)
                {
                    await live.SaveChangesAsync(ct);
                    foreach (var (oldId, saved) in goalPairs) goalIdMap[oldId] = saved.GoalId;
                    live.ChangeTracker.Clear();
                }

                var seenGoalPeriods = new HashSet<(int GoalId, DateOnly PeriodEnd)>();
                foreach (var src in sourceGoalPeriods)
                {
                    if (!goalIdMap.TryGetValue(src.GoalId, out var newGoalId) ||
                        !seenGoalPeriods.Add((newGoalId, src.PeriodEnd)))
                        continue;
                    live.UserGoalPeriods.Add(new UserGoalPeriod
                    {
                        GoalId = newGoalId,
                        PeriodStart = src.PeriodStart,
                        PeriodEnd = src.PeriodEnd,
                        FinalProgress = src.FinalProgress,
                        TargetAtTime = src.TargetAtTime,
                        Completed = src.Completed,
                        ClosedAt = Utc(src.ClosedAt)
                    });
                }
                if (seenGoalPeriods.Count > 0)
                {
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                }

                // 23. UserLanguageStatistics
                var mergedStats = new Dictionary<int, UserLanguageStatistics>();
                foreach (var src in sourceLangStats)
                {
                    var targetLangId = MapLanguage(src.LanguageId);
                    if (mergedStats.TryGetValue(targetLangId, out var cur))
                    {
                        cur.TotalWordsRead += src.TotalWordsRead;
                        cur.TotalTextsCompleted += src.TotalTextsCompleted;
                        cur.TotalTextCompletions += src.TotalTextCompletions;
                        cur.TotalBooksCompleted += src.TotalBooksCompleted;
                        cur.TotalSecondsListened += src.TotalSecondsListened;
                        if (Utc(src.LastUpdatedAt) > cur.LastUpdatedAt)
                            cur.LastUpdatedAt = Utc(src.LastUpdatedAt);
                    }
                    else
                    {
                        var stat = new UserLanguageStatistics
                        {
                            UserId = targetUserId,
                            LanguageId = targetLangId,
                            TotalWordsRead = src.TotalWordsRead,
                            TotalTextsCompleted = src.TotalTextsCompleted,
                            TotalTextCompletions = src.TotalTextCompletions,
                            TotalBooksCompleted = src.TotalBooksCompleted,
                            TotalSecondsListened = src.TotalSecondsListened,
                            LastUpdatedAt = Utc(src.LastUpdatedAt)
                        };
                        mergedStats[targetLangId] = stat;
                        live.UserLanguageStatistics.Add(stat);
                    }
                }
                if (mergedStats.Count > 0)
                {
                    await live.SaveChangesAsync(ct);
                    live.ChangeTracker.Clear();
                }

                // 24. UserSettings (safe study preferences + SRS streaks ONLY — never secrets/integrations/audio)
                if (sourceSettings != null)
                {
                    var targetSettings = await live.UserSettings.FindAsync([targetUserId], ct);
                    if (targetSettings == null)
                    {
                        targetSettings = ManualStudySettings.Create(targetUserId, now);
                        live.UserSettings.Add(targetSettings);
                    }
                    CopySafeUserSettings(sourceSettings, targetSettings, languageIdMap, now);
                    live.ChangeTracker.DetectChanges();
                    await live.SaveChangesAsync(ct);
                }

                AccountLifecycle.Audit(live, targetUserId, targetUserId, "legacy-backup-import", now);
                await live.SaveChangesAsync(ct);

                var importedCounts = new LegacyBackupCounts(
                    importedBooksCount,
                    textIdMap.Count,
                    wordIdMap.Count,
                    insertedTranslations,
                    cardIdMap.Count,
                    reviewLogIdMap.Count,
                    phraseIdMap.Count,
                    deckPairs.Count,
                    sourceSavedSearches.Count,
                    sourceDeckSettings.Count,
                    sourceDeckStudyEntries.Count,
                    importedFoldersCount,
                    importedTagsCount,
                    goalPairs.Count,
                    seenGoalPeriods.Count,
                    sourceActivities.Count,
                    insertedLessonEvents,
                    insertedBookmarks,
                    insertedProgress,
                    mergedStats.Count);

                // Restore AutoDetectChangesEnabled before running the final pre-commit eligibility check.
                live.ChangeTracker.AutoDetectChangesEnabled = previousAutoDetect;
                if (verifyEligibilityInTx != null)
                    await verifyEligibilityInTx(live, true, ct);

                return importedCounts;
            }
            finally
            {
                live.ChangeTracker.AutoDetectChangesEnabled = previousAutoDetect;
            }
        });

        // Wake the background word-linker if any imported texts need tokenizer v5 re-linking.
        if (textsNeedingRelink.Count > 0 && firstQueuedText.TextId > 0)
        {
            wordLinkingChannel.Writer.TryWrite(new WordLinkingRequest(
                firstQueuedText.TextId,
                firstQueuedText.Content,
                firstQueuedText.LanguageId,
                targetUserId));
        }

        // Recompute cached book/text stats immediately for already-linked v5 texts.
        if (upToDateTextIds.Count > 0)
        {
            try
            {
                await statsRecompute.RecomputeAllAsync(ct, targetUserId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Post-import stats recompute failed for user {UserId}.", targetUserId);
            }
        }

        var fixesSummary = new LegacyBackupFixesSummary(
            fixups.DuplicateTranslationsFixed,
            fixups.CollidingTagsMerged,
            fixups.BlankTagsRemoved,
            fixups.LegacyTermsRekeyed,
            sm2Upgraded,
            textsNeedingRelink.Count,
            droppedAudioLessons,
            droppedBookCovers,
            droppedImageBlocks,
            droppedNewsPhotos,
            droppedEncryptedSecrets);

        return new LegacyBackupImportSummary(counts, fixesSummary, sm2Upgraded, textsNeedingRelink.Count);
    }

    internal static string? RemapSentenceCoverage(
        string? rawJson,
        string? creditedSegmentIndicesJson,
        int oldTextId,
        Dictionary<int, (string OldRevision, string NewRevision)> textRevisionRemap,
        IReadOnlyDictionary<int, int> allSourceLanguageIdMap)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return rawJson;
        var versions = SentenceSourceCoverage.ReadVersions(rawJson);
        if (versions.Count == 0) return rawJson;

        var hasTextRev = textRevisionRemap.TryGetValue(oldTextId, out var revPair);
        HashSet<int>? fallbackCreditedIndices = null;
        var remapped = new Dictionary<string, SentenceSourceCoverage>(versions.Count, StringComparer.Ordinal);
        foreach (var (key, entry) in versions)
        {
            var isRemappedCurrent = hasTextRev && string.Equals(key, revPair.OldRevision, StringComparison.Ordinal);
            var nextRev = hasTextRev && string.Equals(entry.SourceRevision, revPair.OldRevision, StringComparison.Ordinal)
                ? revPair.NewRevision
                : entry.SourceRevision;
            var nextKey = isRemappedCurrent ? revPair.NewRevision : key;

            SentenceSourceCoverage.ReadingSource? nextSource = null;
            if (entry.Source != null)
            {
                nextSource = allSourceLanguageIdMap.TryGetValue(entry.Source.LanguageId, out var mappedLang)
                    ? entry.Source with { LanguageId = mappedLang }
                    : entry.Source with { LanguageId = 0 };
            }

            var creditedIndices = new HashSet<int>(entry.CreditedIndices);
            if (!entry.HasStoredCreditedIndices)
            {
                fallbackCreditedIndices ??= SentenceSourceCoverage.ReadCreditedIndices(creditedSegmentIndicesJson);
                creditedIndices.UnionWith(fallbackCreditedIndices);
            }

            if (remapped.TryGetValue(nextKey, out var existing))
            {
                foreach (var range in entry.Ranges)
                    existing.Mark(range);
                existing.LegacyIndices.UnionWith(entry.LegacyIndices);
                existing.CreditedIndices.UnionWith(creditedIndices);
                existing.CreditedWordCount += entry.CreditedWordCount;
                if (nextSource != null && (isRemappedCurrent || existing.Source == null))
                    existing.Source = nextSource;
            }
            else
            {
                var created = new SentenceSourceCoverage
                {
                    SourceRevision = nextRev,
                    Ranges = [],
                    LegacyIndices = [.. entry.LegacyIndices],
                    CreditedIndices = creditedIndices,
                    HasStoredCreditedIndices = true,
                    Source = nextSource,
                    CreditedWordCount = entry.CreditedWordCount
                };
                foreach (var range in entry.Ranges)
                    created.Mark(range);
                remapped[nextKey] = created;
            }
        }
        return SentenceSourceCoverage.WriteVersions(remapped);
    }

    private static async Task<(
        List<LegacyBackupMappedLanguage> Mapped,
        List<LegacyBackupMissingLanguage> Missing,
        List<string> DuplicateTargetCodes,
        Dictionary<int, int> IdMap,
        Dictionary<int, int> AllSourceLanguageIdMap)> ResolveLanguagesAsync(
        AppDbContext live, AppDbContext stage, Guid sourceOwner, CancellationToken ct)
    {
        var sourceLanguages = await stage.Languages.AsNoTracking().ToDictionaryAsync(l => l.LanguageId, ct);
        var targetLanguages = await live.Languages.AsNoTracking().ToListAsync(ct);
        var targetByCode = targetLanguages
            .GroupBy(l => l.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => l.LanguageId).First(), StringComparer.OrdinalIgnoreCase);

        var wordCounts = await stage.Words.AsNoTracking()
            .Where(x => x.UserId == sourceOwner)
            .GroupBy(x => x.LanguageId)
            .Select(g => new { LanguageId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.LanguageId, x => x.Count, ct);
        var textCounts = await stage.Texts.AsNoTracking()
            .Where(x => x.UserId == sourceOwner)
            .GroupBy(x => x.LanguageId)
            .Select(g => new { LanguageId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.LanguageId, x => x.Count, ct);
        var bookCounts = await stage.Books.AsNoTracking()
            .Where(x => x.UserId == sourceOwner)
            .GroupBy(x => x.LanguageId)
            .Select(g => new { LanguageId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.LanguageId, x => x.Count, ct);

        var usedIds = new HashSet<int>();
        usedIds.UnionWith(wordCounts.Keys);
        usedIds.UnionWith(textCounts.Keys);
        usedIds.UnionWith(bookCounts.Keys);
        usedIds.UnionWith(await stage.Folders.AsNoTracking().Where(x => x.UserId == sourceOwner && x.LanguageId != null).Select(x => x.LanguageId!.Value).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.SrsNamedDecks.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.SrsSavedSearches.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.SrsDeckSettings.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.SrsDeckStudyEntries.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.LessonStudyEvents.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.UserActivities.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.UserGoals.AsNoTracking().Where(x => x.UserId == sourceOwner && x.LanguageId != null).Select(x => x.LanguageId!.Value).Distinct().ToListAsync(ct));
        usedIds.UnionWith(await stage.UserLanguageStatistics.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.LanguageId).Distinct().ToListAsync(ct));

        var mapped = new List<LegacyBackupMappedLanguage>();
        var missing = new List<LegacyBackupMissingLanguage>();
        var duplicateTargets = new List<string>();
        var seenTargets = new HashSet<int>();
        var idMap = new Dictionary<int, int>();

        var defaultLangId = await stage.UserSettings.AsNoTracking()
            .Where(s => s.UserId == sourceOwner)
            .Select(s => (int?)s.DefaultLanguageId)
            .SingleOrDefaultAsync(ct);
        if (defaultLangId is > 0 &&
            sourceLanguages.TryGetValue(defaultLangId.Value, out var defSrc) &&
            targetByCode.TryGetValue(defSrc.Code.Trim(), out var defTarget))
        {
            idMap[defaultLangId.Value] = defTarget.LanguageId;
        }

        foreach (var oldId in usedIds.OrderBy(id => id))
        {
            var words = wordCounts.GetValueOrDefault(oldId);
            var texts = textCounts.GetValueOrDefault(oldId);
            var books = bookCounts.GetValueOrDefault(oldId);

            if (!sourceLanguages.TryGetValue(oldId, out var srcLang))
            {
                missing.Add(new LegacyBackupMissingLanguage(oldId, $"id-{oldId}", $"Unknown language #{oldId}", words, texts, books));
                continue;
            }

            if (targetByCode.TryGetValue(srcLang.Code.Trim(), out var targetLang))
            {
                if (!seenTargets.Add(targetLang.LanguageId) && !duplicateTargets.Contains(targetLang.Code))
                    duplicateTargets.Add(targetLang.Code);
                idMap[oldId] = targetLang.LanguageId;
                mapped.Add(new LegacyBackupMappedLanguage(
                    oldId, srcLang.Code, srcLang.Name,
                    targetLang.LanguageId, targetLang.Code, targetLang.Name,
                    words, texts, books));
            }
            else
            {
                missing.Add(new LegacyBackupMissingLanguage(
                    oldId, srcLang.Code, srcLang.Name, words, texts, books));
            }
        }

        var allSourceLanguageIdMap = new Dictionary<int, int>(idMap);
        foreach (var (srcId, srcLang) in sourceLanguages)
        {
            if (!allSourceLanguageIdMap.ContainsKey(srcId) &&
                targetByCode.TryGetValue(srcLang.Code.Trim(), out var targetLang))
            {
                allSourceLanguageIdMap[srcId] = targetLang.LanguageId;
            }
        }

        return (mapped, missing, duplicateTargets, idMap, allSourceLanguageIdMap);
    }

    private static async Task<LegacyBackupCounts> ReadCountsAsync(AppDbContext stage, Guid sourceOwner, CancellationToken ct)
    {
        var bookIds = await stage.Books.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.BookId).ToListAsync(ct);
        var textIds = await stage.Texts.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.TextId).ToListAsync(ct);
        var wordIds = await stage.Words.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.WordId).ToListAsync(ct);
        var cardIds = await stage.SrsCardReviews.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.SrsCardReviewId).ToListAsync(ct);
        var goalIds = await stage.UserGoals.AsNoTracking().Where(x => x.UserId == sourceOwner).Select(x => x.GoalId).ToListAsync(ct);

        return new LegacyBackupCounts(
            Books: bookIds.Count,
            Texts: textIds.Count,
            Words: wordIds.Count,
            WordTranslations: wordIds.Count == 0 ? 0 : await stage.WordTranslations.AsNoTracking().CountAsync(x => wordIds.Contains(x.WordId), ct),
            SrsCards: cardIds.Count,
            SrsReviewLogs: cardIds.Count == 0 ? 0 : await stage.SrsReviewLogs.AsNoTracking().CountAsync(x => x.UserId == sourceOwner && cardIds.Contains(x.SrsCardReviewId), ct),
            SrsPhrases: await stage.SrsPhrases.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            SrsNamedDecks: await stage.SrsNamedDecks.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            SrsSavedSearches: await stage.SrsSavedSearches.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            SrsDeckSettings: await stage.SrsDeckSettings.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            SrsDeckStudyEntries: await stage.SrsDeckStudyEntries.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            Folders: await stage.Folders.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            Tags: await stage.Tags.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            Goals: goalIds.Count,
            GoalPeriods: goalIds.Count == 0 ? 0 : await stage.UserGoalPeriods.AsNoTracking().CountAsync(x => goalIds.Contains(x.GoalId), ct),
            Activities: await stage.UserActivities.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            LessonStudyEvents: await stage.LessonStudyEvents.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct),
            Bookmarks: textIds.Count == 0 ? 0 : await stage.TextBookmarks.AsNoTracking().CountAsync(x => x.UserId == sourceOwner && textIds.Contains(x.TextId), ct),
            SentenceProgresses: textIds.Count == 0 ? 0 : await stage.UserSentenceProgresses.AsNoTracking().CountAsync(x => x.UserId == sourceOwner && textIds.Contains(x.TextId), ct),
            LanguageStatistics: await stage.UserLanguageStatistics.AsNoTracking().CountAsync(x => x.UserId == sourceOwner, ct));
    }

    internal static (string? Cleaned, int DroppedImages) StripImageBlocks(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, 0);
        try
        {
            var blocks = JsonSerializer.Deserialize<List<ReaderContentBlock>>(raw, StructuredContentJsonOptions);
            if (blocks == null) return (null, 0);

            var kept = new List<ReaderContentBlock>(blocks.Count);
            var dropped = 0;
            var sawNull = false;
            foreach (var block in blocks)
            {
                if (block == null)
                {
                    sawNull = true;
                    continue;
                }
                if (string.Equals(block.Type, ReaderContentBlockTypes.Image, StringComparison.OrdinalIgnoreCase))
                {
                    dropped++;
                    continue;
                }
                kept.Add(block);
            }

            if (kept.Count == 0) return (null, dropped);
            if (dropped == 0 && !sawNull) return (raw, 0);
            return (JsonSerializer.Serialize(kept, StructuredContentJsonOptions), dropped);
        }
        catch (JsonException)
        {
            return (null, 0);
        }
    }

    private static void CopySafeUserSettings(
        UserSettings source, UserSettings target, Dictionary<int, int> languageIdMap, DateTimeOffset now)
    {
        // Mirrors StudySettingsFields.Names + SRS streaks; keeps external/audio/auto-translate disabled.
        target.Theme = source.Theme;
        target.TextSize = source.TextSize;
        target.TextFont = source.TextFont;
        target.ReadingUiMode = source.ReadingUiMode;
        target.ReaderContentWidth = source.ReaderContentWidth;
        target.ReadingDensity = source.ReadingDensity;
        target.LineSpacing = source.LineSpacing;
        target.ParagraphSpacing = source.ParagraphSpacing;
        target.ShowWordInfoPanel = source.ShowWordInfoPanel;
        target.TooltipOnlyForSavedWords = source.TooltipOnlyForSavedWords;
        target.ReaderParagraphIndent = source.ReaderParagraphIndent;
        target.ReaderTextAlignment = source.ReaderTextAlignment;
        target.LeftPanelWidth = source.LeftPanelWidth;
        target.HighlightKnownWords = source.HighlightKnownWords;
        target.ReaderCharacterShortcutsEnabled = source.ReaderCharacterShortcutsEnabled;
        target.ReaderStatusMarkersEnabled = source.ReaderStatusMarkersEnabled;
        target.SentenceMode = source.SentenceMode;
        if (source.DefaultLanguageId > 0 && languageIdMap.TryGetValue(source.DefaultLanguageId, out var mappedDefault))
            target.DefaultLanguageId = mappedDefault;
        target.TranslationTargetLanguageCode = source.TranslationTargetLanguageCode;
        target.AutoAdvanceToNextLesson = source.AutoAdvanceToNextLesson;
        target.AutoMoveFinishedLessons = source.AutoMoveFinishedLessons;
        target.ShowProgressStats = source.ShowProgressStats;
        target.ShowDesktopLessonControls = source.ShowDesktopLessonControls;
        target.SrsMaxNewCards = source.SrsMaxNewCards;
        target.SrsMaxReviews = source.SrsMaxReviews;
        target.SrsReviewOrder = source.SrsReviewOrder;
        target.SrsNewCardOrder = source.SrsNewCardOrder;
        target.SrsNewCardsIgnoreReviewLimit = source.SrsNewCardsIgnoreReviewLimit;
        target.SrsLearningStepMinutes = source.SrsLearningStepMinutes;
        target.SrsRelearningStepMinutes = source.SrsRelearningStepMinutes;
        target.SrsMaxIntervalDays = source.SrsMaxIntervalDays;
        target.SrsLapseMinimumIntervalDays = source.SrsLapseMinimumIntervalDays;
        target.SrsCardType = source.SrsCardType;
        target.SrsAutoCaptureExampleSentence = source.SrsAutoCaptureExampleSentence;
        target.SrsExampleSentenceDisplay = source.SrsExampleSentenceDisplay;
        target.SrsDesiredRetention = source.SrsDesiredRetention;
        target.SrsDayStartHour = source.SrsDayStartHour;
        target.SrsFsrsWeights = source.SrsFsrsWeights;
        target.SrsAutoCreateCards = source.SrsAutoCreateCards;
        target.SrsStatusSyncMode = source.SrsStatusSyncMode;
        target.SrsStatusLevel3Days = source.SrsStatusLevel3Days;
        target.SrsStatusLevel4Days = source.SrsStatusLevel4Days;
        target.SrsAutoKnownDays = source.SrsAutoKnownDays;
        target.SrsKnownCardAction = source.SrsKnownCardAction;
        target.SrsLeechThreshold = source.SrsLeechThreshold;
        target.SrsLeechAction = source.SrsLeechAction;
        target.SrsCurrentStreak = source.SrsCurrentStreak;
        target.SrsLongestStreak = source.SrsLongestStreak;
        target.SrsDailyStudyDate = Utc(source.SrsDailyStudyDate);
        target.AutoTranslateWords = false;
        target.AutoTranslateOnOpen = false;
        target.SentenceTtsEnabled = false;
        target.UpdatedAt = now.UtcDateTime;
    }

    private static DateTime Utc(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };

    private static DateTime? Utc(DateTime? dt) => dt.HasValue ? Utc(dt.Value) : null;
}
