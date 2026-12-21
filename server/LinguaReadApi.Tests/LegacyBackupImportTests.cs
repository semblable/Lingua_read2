using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.LegacyBackupImport;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public sealed class LegacyBackupImportTests
{
    [Fact]
    public void StripImageBlocks_RemovesImagesAndPreservesTextBlocks()
    {
        var input = """
            [
              {"type":"title","text":"Chapter 1"},
              {"type":"image","imageUrl":"/epub_assets/old/1/cover.png","altText":"cover"},
              {"type":"paragraph","text":"Hello world"}
            ]
            """;

        var (cleaned, dropped) = LegacyAccountRemapper.StripImageBlocks(input);

        Assert.Equal(1, dropped);
        Assert.NotNull(cleaned);
        Assert.DoesNotContain("cover.png", cleaned);
        Assert.Contains("Chapter 1", cleaned);
        Assert.Contains("Hello world", cleaned);
    }

    [Fact]
    public void StripImageBlocks_ReturnsNullWhenOnlyImagesOrMalformed()
    {
        var onlyImages = """[{"type":"image","imageUrl":"/epub_assets/a/1/x.jpg"}]""";
        var (cleaned, dropped) = LegacyAccountRemapper.StripImageBlocks(onlyImages);
        Assert.Equal(1, dropped);
        Assert.Null(cleaned);

        var (badCleaned, badDropped) = LegacyAccountRemapper.StripImageBlocks("not valid json");
        Assert.Equal(0, badDropped);
        Assert.Null(badCleaned);
    }

    [Fact]
    public async Task FeatureFlagDisabled_Returns404AndOmitsCapability()
    {
        using var fixture = new InMemoryAccountFixture(enabled: false);
        using var client = fixture.Client();

        var session = await fixture.CreateAndSelectProfileAsync(client, "Reader A");
        Assert.DoesNotContain("legacy-backup-import", session.Capabilities ?? []);

        using var previewForm = new MultipartFormDataContent();
        previewForm.Add(new ByteArrayContent("PGDMP"u8.ToArray()), "backupFile", "old.backup");
        using var previewReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/preview", session);
        previewReq.Content = previewForm;
        var previewRes = await client.SendAsync(previewReq);
        Assert.Equal(HttpStatusCode.NotFound, previewRes.StatusCode);

        using var commitReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/commit", session,
            new LegacyBackupCommitRequest(Guid.NewGuid(), "ABC"));
        var commitRes = await client.SendAsync(commitReq);
        Assert.Equal(HttpStatusCode.NotFound, commitRes.StatusCode);

        using var jobReq = fixture.AuthedRequest(HttpMethod.Get, $"/api/legacy-backup-import/jobs/{Guid.NewGuid()}", session);
        var jobRes = await client.SendAsync(jobReq);
        Assert.Equal(HttpStatusCode.NotFound, jobRes.StatusCode);
    }

    [Fact]
    public async Task FeatureFlagEnabled_ExposesCapabilityAndValidatesRequests()
    {
        using var fixture = new InMemoryAccountFixture(enabled: true);
        using var client = fixture.Client();

        var session = await fixture.CreateAndSelectProfileAsync(client, "Reader B");
        Assert.Contains("legacy-backup-import", session.Capabilities ?? []);

        // Missing preview returns 409 preview_expired rather than 404.
        using var commitReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/commit", session,
            new LegacyBackupCommitRequest(Guid.NewGuid(), "DEAD"));
        var commitRes = await client.SendAsync(commitReq);
        Assert.Equal(HttpStatusCode.Conflict, commitRes.StatusCode);

        // Unknown job returns 404 job_not_found.
        using var jobReq = fixture.AuthedRequest(HttpMethod.Get, $"/api/legacy-backup-import/jobs/{Guid.NewGuid()}", session);
        var jobRes = await client.SendAsync(jobReq);
        Assert.Equal(HttpStatusCode.NotFound, jobRes.StatusCode);
    }

    [Fact]
    public async Task Remapper_CopiesStudyData_UpgradesSm2_StripsMediaAndSecrets_AndRemapsIds()
    {
        var targetUserId = Guid.NewGuid();
        var peerUserId = Guid.NewGuid();

        await using var stage = NewInMemoryContext("stage_" + Guid.NewGuid());
        await using var live = NewInMemoryContext("live_" + Guid.NewGuid());

        // Deliberately use different LanguageIds in stage vs live to verify Code-based mapping.
        stage.Languages.Add(new Language { LanguageId = 10, Name = "Spanish", Code = "es" });
        live.Languages.Add(new Language { LanguageId = 42, Name = "Spanish Preset", Code = "ES" });

        live.Users.AddRange(
            new User { Id = targetUserId, UserName = "target", NormalizedUserName = "TARGET" },
            new User { Id = peerUserId, UserName = "peer", NormalizedUserName = "PEER" });
        live.UserSettings.Add(ManualStudySettings.Create(targetUserId, DateTimeOffset.UtcNow));
        live.Books.Add(new Book { UserId = peerUserId, LanguageId = 42, Title = "Peer Book" });
        await live.SaveChangesAsync();

        var now = DateTime.UtcNow;
        stage.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "legacy", NormalizedUserName = "LEGACY" });
        stage.Folders.AddRange(
            new Folder { FolderId = 1, UserId = LocalMode.OwnerId, LanguageId = 10, Name = "Root", ParentFolderId = null, CreatedAt = now },
            new Folder { FolderId = 2, UserId = LocalMode.OwnerId, LanguageId = 10, Name = "Child", ParentFolderId = 1, CreatedAt = now });
        stage.Tags.Add(new Tag { TagId = 3, UserId = LocalMode.OwnerId, Name = "Novels", NormalizedName = "novels" });
        stage.Books.Add(new Book
        {
            BookId = 4, UserId = LocalMode.OwnerId, LanguageId = 10, FolderId = 2,
            Title = "El Quijote", CoverImagePath = "epub_assets/old/4/cover.jpg",
            HardcoverBookId = 999, LastReadTextId = 5, LastReadPartId = 1, CreatedAt = now
        });
        stage.BookTags.Add(new BookTag { BookId = 4, TagId = 3 });
        stage.Texts.AddRange(
            new Text
            {
                TextId = 5, UserId = LocalMode.OwnerId, LanguageId = 10, BookId = 4, FolderId = 2,
                Title = "Cap 1", Content = "hola mundo", PartNumber = 1,
                StructuredContent = """[{"type":"image","imageUrl":"/epub_assets/old/4/i.png"},{"type":"paragraph","text":"hola mundo"}]""",
                IsAudioLesson = true, AudioFilePath = "audio_lessons/old/a.mp3", ImagePath = "epub_assets/old/news/5.jpg",
                WordLinkingTokenizerVersion = 2, WordLinkingStatus = "completed", CreatedAt = now
            },
            new Text
            {
                TextId = 6, UserId = LocalMode.OwnerId, LanguageId = 10, BookId = 4,
                Title = "Cap 2", Content = "hola", PartNumber = 2,
                WordLinkingTokenizerVersion = WordLinker.CurrentTokenizerVersion, WordLinkingStatus = "completed", CreatedAt = now
            });
        stage.Words.Add(new Word { WordId = 7, UserId = LocalMode.OwnerId, LanguageId = 10, Term = "hola", Status = 3, CreatedAt = now });
        stage.WordTranslations.Add(new WordTranslation { WordId = 7, Translation = "hello", CreatedAt = now });
        stage.TextWords.AddRange(
            new TextWord { TextWordId = 8, TextId = 5, WordId = 7, OccurrenceCount = 1, CreatedAt = now },
            new TextWord { TextWordId = 9, TextId = 6, WordId = 7, OccurrenceCount = 1, CreatedAt = now });
        stage.SrsPhrases.Add(new SrsPhrase { SrsPhraseId = 11, UserId = LocalMode.OwnerId, WordId = 7, TextId = 5, Sentence = "hola mundo", TextTitle = "Cap 1", CreatedAt = now });
        stage.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 12, UserId = LocalMode.OwnerId, WordId = 7, SelectedExamplePhraseId = 11,
            Interval = 5, Repetitions = 2, Stability = null, Difficulty = null,
            LastReviewedAt = now.AddDays(-2), NextReviewAt = now.AddDays(3), CreatedAt = now.AddDays(-10)
        });
        stage.SrsReviewLogs.Add(new SrsReviewLog
        {
            SrsReviewLogId = 13, UserId = LocalMode.OwnerId, SrsCardReviewId = 12,
            Grade = 2, ReviewedAt = now.AddDays(-2), OldInterval = 1, OldRepetitions = 1, OldNextReviewAt = now.AddDays(-2)
        });
        var oldTextRev = LessonStudyActivity.Revision("hola mundo", 10, "audio_lessons/old/a.mp3");
        var expectedNewTextRev = LessonStudyActivity.Revision("hola mundo", 42, null);
        stage.SrsSavedSearches.Add(new SrsSavedSearch
        {
            SrsSavedSearchId = 20, UserId = LocalMode.OwnerId, LanguageId = 10, Name = "Default Deck Filter",
            FiltersJson = """{"flag":1}""", DeckId = 0
        });
        stage.LessonStudyEvents.AddRange(
            new LessonStudyEvent
            {
                LessonStudyEventId = 14, UserId = LocalMode.OwnerId, SourceTextId = 5, SourceTitle = "Cap 1",
                LanguageId = 10, SourceRevision = oldTextRev, ClientEventId = "evt-1", Kind = "read",
                PassTenths = 10, CreditedWords = 2, CreatedAt = now
            },
            new LessonStudyEvent
            {
                LessonStudyEventId = 21, UserId = LocalMode.OwnerId, SourceTextId = 5, SourceTitle = "Cap 1",
                LanguageId = 10, SourceRevision = "time-receipt-key-123", ClientEventId = "evt-2", Kind = "time",
                CreditedListeningSeconds = 60, CreatedAt = now
            });
        stage.TextBookmarks.Add(new TextBookmark { UserId = LocalMode.OwnerId, TextId = 5, SentenceIndex = 0, BookmarkedAt = now, UpdatedAt = now });
        var coverageJson = SentenceSourceCoverage.WriteVersions(new Dictionary<string, SentenceSourceCoverage>(StringComparer.Ordinal)
        {
            [oldTextRev] = new SentenceSourceCoverage
            {
                SourceRevision = oldTextRev,
                Ranges = [new SentenceSourceRange(0, 10)],
                Source = new SentenceSourceCoverage.ReadingSource(10, null),
                CreditedWordCount = 2
            }
        });
        stage.UserSentenceProgresses.Add(new UserSentenceProgress
        {
            UserId = LocalMode.OwnerId, TextId = 5, SourceCoverageJson = coverageJson, CreditedWordCount = 2, UpdatedAt = now
        });
        stage.UserGoals.Add(new UserGoal { GoalId = 15, UserId = LocalMode.OwnerId, LanguageId = 10, GoalType = GoalType.WordsRead, TargetValue = 1000, CreatedAt = now });
        stage.UserGoalPeriods.Add(new UserGoalPeriod { PeriodId = 16, GoalId = 15, PeriodStart = new DateOnly(2026, 5, 1), PeriodEnd = new DateOnly(2026, 5, 31), FinalProgress = 500, TargetAtTime = 1000, ClosedAt = now });
        stage.UserLanguageStatistics.Add(new UserLanguageStatistics { UserLanguageStatisticsId = 17, UserId = LocalMode.OwnerId, LanguageId = 10, TotalWordsRead = 250, LastUpdatedAt = now });
        stage.UserSettings.Add(new UserSettings
        {
            UserId = LocalMode.OwnerId, Theme = "dark", TextSize = 20, DefaultLanguageId = 10,
            SrsCurrentStreak = 7, SrsLongestStreak = 14,
            GoogleTranslateApiKey = "CfDJ8secret", DiscordWebhookUrl = "https://discord.com/api/webhooks/secret",
            HardcoverApiToken = "hc-secret", AutoTranslateWords = true
        });
        await stage.SaveChangesAsync();

        var fixups = new StagedFixupReport("20260514_Test", 0, 0, 0, 0);
        var preview = await LegacyAccountRemapper.BuildPreviewAsync(
            live, stage, targetUserId, Guid.NewGuid(), "SHA", DateTimeOffset.UtcNow.AddMinutes(15), fixups, CancellationToken.None);

        Assert.True(preview.CanImport);
        Assert.Empty(preview.Blockers);
        Assert.Single(preview.MappedLanguages);
        Assert.Equal(42, preview.MappedLanguages[0].TargetLanguageId);
        Assert.Equal(1, preview.Fixes.Sm2CardsToUpgrade);
        Assert.Equal(1, preview.Fixes.TextsToRelink);
        Assert.Equal(1, preview.Fixes.DroppedAudioLessons);
        Assert.Equal(1, preview.Fixes.DroppedBookCovers);
        Assert.Equal(1, preview.Fixes.DroppedImageBlocks);
        Assert.True(preview.Fixes.DroppedEncryptedSecrets);

        var channel = new WordLinkingChannel(new AccountRuntime { Mode = AccountMode.Online });
        var statsService = new StatsRecomputeService(
            new ServiceCollection().BuildServiceProvider(),
            NullLogger<StatsRecomputeService>.Instance,
            new MigrationSignal());

        var summary = await LegacyAccountRemapper.ImportAsync(
            live, stage, targetUserId, fixups, channel, statsService, TimeProvider.System, NullLogger.Instance, CancellationToken.None);

        Assert.Equal(1, summary.Counts.Books);
        Assert.Equal(2, summary.Counts.Texts);
        Assert.Equal(1, summary.Counts.Words);
        Assert.Equal(1, summary.Sm2CardsUpgraded);
        Assert.Equal(1, summary.TextsQueuedForRelink);

        // Verify remapped relationships, stripped fields, and untouched peer data.
        var importedFolders = await live.Folders.Where(f => f.UserId == targetUserId).ToListAsync();
        var rootFolder = Assert.Single(importedFolders, f => f.Name == "Root");
        var childFolder = Assert.Single(importedFolders, f => f.Name == "Child");
        Assert.Equal(rootFolder.FolderId, childFolder.ParentFolderId);
        Assert.Equal(42, rootFolder.LanguageId);

        var importedBook = await live.Books.SingleAsync(b => b.UserId == targetUserId);
        Assert.Equal(42, importedBook.LanguageId);
        Assert.Equal(childFolder.FolderId, importedBook.FolderId);
        Assert.Null(importedBook.CoverImagePath);
        Assert.Null(importedBook.HardcoverBookId);
        Assert.NotNull(importedBook.LastReadTextId);

        var importedTexts = await live.Texts.Where(t => t.UserId == targetUserId).OrderBy(t => t.PartNumber).ToListAsync();
        Assert.Equal(importedTexts[0].TextId, importedBook.LastReadTextId);
        Assert.False(importedTexts[0].IsAudioLesson);
        Assert.Null(importedTexts[0].AudioFilePath);
        Assert.Null(importedTexts[0].ImagePath);
        Assert.DoesNotContain("i.png", importedTexts[0].StructuredContent ?? "");
        Assert.Equal("processing", importedTexts[0].WordLinkingStatus);
        Assert.Null(importedTexts[0].WordLinkingTokenizerVersion);
        Assert.Equal("completed", importedTexts[1].WordLinkingStatus);

        // Only the already-v5 text's TextWord was copied; the older text's stale link was skipped.
        var importedTextWord = Assert.Single(await live.TextWords.ToListAsync());
        Assert.Equal(importedTexts[1].TextId, importedTextWord.TextId);

        // SM-2 card was upgraded to FSRS memory state.
        var importedCard = await live.SrsCardReviews.SingleAsync(c => c.UserId == targetUserId);
        Assert.NotNull(importedCard.Stability);
        Assert.NotNull(importedCard.Difficulty);
        Assert.NotNull(importedCard.SelectedExamplePhraseId);

        // Un-FK'd LessonStudyEvent.SourceTextId and text-bound SourceRevision were remapped; Kind == "time" receipt kept.
        var importedEvents = await live.LessonStudyEvents.Where(e => e.UserId == targetUserId).ToListAsync();
        var readEvent = Assert.Single(importedEvents, e => e.Kind == "read");
        Assert.Equal(importedTexts[0].TextId, readEvent.SourceTextId);
        Assert.Equal(expectedNewTextRev, readEvent.SourceRevision);
        var timeEvent = Assert.Single(importedEvents, e => e.Kind == "time");
        Assert.Equal("time-receipt-key-123", timeEvent.SourceRevision);

        // SrsSavedSearch.DeckId == 0 (Default deck) preserved rather than widened to null.
        var importedSearch = await live.SrsSavedSearches.SingleAsync(s => s.UserId == targetUserId);
        Assert.Equal(0, importedSearch.DeckId);
        Assert.Equal(42, importedSearch.LanguageId);

        // UserSentenceProgress.SourceCoverageJson remapped both LanguageId and SourceRevision.
        var importedProgress = await live.UserSentenceProgresses.SingleAsync(p => p.UserId == targetUserId);
        var parsedCoverage = SentenceSourceCoverage.ReadVersions(importedProgress.SourceCoverageJson);
        Assert.True(parsedCoverage.TryGetValue(expectedNewTextRev, out var remappedCov));
        Assert.Equal(expectedNewTextRev, remappedCov!.SourceRevision);
        Assert.Equal(42, remappedCov.Source?.LanguageId);

        // Safe UserSettings merged; secrets & auto-translate stripped.
        var importedSettings = await live.UserSettings.SingleAsync(s => s.UserId == targetUserId);
        Assert.Equal("dark", importedSettings.Theme);
        Assert.Equal(20, importedSettings.TextSize);
        Assert.Equal(42, importedSettings.DefaultLanguageId);
        Assert.Equal(7, importedSettings.SrsCurrentStreak);
        Assert.False(importedSettings.AutoTranslateWords);
        Assert.Null(importedSettings.GoogleTranslateApiKey);
        Assert.Null(importedSettings.DiscordWebhookUrl);
        Assert.Null(importedSettings.HardcoverApiToken);

        // Peer user's data is untouched.
        Assert.Equal("Peer Book", (await live.Books.SingleAsync(b => b.UserId == peerUserId)).Title);

        // Second preview now reports non-empty blocker.
        var secondPreview = await LegacyAccountRemapper.BuildPreviewAsync(
            live, stage, targetUserId, Guid.NewGuid(), "SHA2", DateTimeOffset.UtcNow.AddMinutes(15), fixups, CancellationToken.None);
        Assert.False(secondPreview.CanImport);
        Assert.Contains(secondPreview.Blockers, b => b.Contains("empty account", StringComparison.OrdinalIgnoreCase));
    }

    [PostgresStudyFact]
    public async Task StagedImport_FixesPreFeb2026DuplicateWordTranslationsAndCollidingTags_AndImportsIntoMultiUserDb()
    {
        var adminConn = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
        if (new NpgsqlConnectionStringBuilder(adminConn).Database != "studycheck")
            throw new InvalidOperationException("Use an isolated studycheck database.");

        var sourceDbName = $"lingua_legsrc_{Guid.NewGuid():N}";
        var targetDbName = $"lingua_legdst_{Guid.NewGuid():N}";
        var tempDir = Directory.CreateTempSubdirectory("lingua-legacy-test-");
        var dumpPath = Path.Combine(tempDir.FullName, "old_2025.backup");

        await ExecuteAdminSqlAsync(adminConn, $"""CREATE DATABASE "{sourceDbName}" WITH TEMPLATE template0""");
        await ExecuteAdminSqlAsync(adminConn, $"""CREATE DATABASE "{targetDbName}" WITH TEMPLATE template0""");

        try
        {
            var sourceConn = new NpgsqlConnectionStringBuilder(adminConn) { Database = sourceDbName, Pooling = false }.ConnectionString;
            var targetConn = new NpgsqlConnectionStringBuilder(adminConn) { Database = targetDbName, Pooling = false }.ConnectionString;
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PGDUMP_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGDUMP"),
                ["PGRESTORE_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGRESTORE")
            }).Build();

            // 1. Create a pre-OptimizeDatabaseSchema (2025) legacy DB containing:
            //    - 3 duplicate words where MIN(WordId) has NO translation and 2 duplicates DO (triggers PK_WordTranslations crash without fixup!)
            //    - 2 colliding book tags ("Fiction" and "fiction ") and 1 blank tag ("   ")
            await using (var srcDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(sourceConn).Options))
            {
                await srcDb.Database.MigrateAsync("20250422070243_InitialCreate");
                await srcDb.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Users" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed", "AccessFailedCount", "LockoutEnabled", "PhoneNumberConfirmed", "TwoFactorEnabled", "CreatedAt")
                    VALUES ('a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5', 'default@local', 'DEFAULT@LOCAL', 'default@local', 'DEFAULT@LOCAL', true, 0, false, false, false, NOW());

                    INSERT INTO "Languages" ("LanguageId", "Name", "Code", "IsActiveForTranslation", "WordsRead", "ShowRomanization", "RightToLeft", "ParserType", "CharacterSubstitutions", "WordCharacters", "SplitSentences")
                    VALUES (1, 'Spanish', 'es', true, 0, false, false, 'spacedel', '', 'a-zA-Z', '.!?');

                    INSERT INTO "Books" ("BookId", "Title", "Description", "CreatedAt", "TotalWords", "KnownWords", "LearningWords", "IsFinished", "UserId", "LanguageId")
                    VALUES (1, 'Old Book', 'desc', NOW(), 0, 0, 0, false, 'a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5', 1);

                    INSERT INTO "Texts" ("TextId", "Title", "Content", "CreatedAt", "UserId", "LanguageId", "BookId", "IsAudioLesson")
                    VALUES (1, 'Ch 1', 'Casa casa CASA', NOW(), 'a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5', 1, 1, false);

                    INSERT INTO "Tags" ("TagId", "Name") VALUES (1, 'Fiction'), (2, 'fiction '), (3, '   ');
                    INSERT INTO "BookTags" ("BookId", "TagId") VALUES (1, 1), (1, 2), (1, 3);

                    INSERT INTO "Words" ("WordId", "Term", "Status", "CreatedAt", "LanguageId", "UserId")
                    VALUES
                        (10, 'Casa', 1, NOW(), 1, 'a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5'),
                        (11, 'casa ', 3, NOW(), 1, 'a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5'),
                        (12, 'CASA', 2, NOW(), 1, 'a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5');

                    INSERT INTO "WordTranslations" ("WordId", "Translation", "CreatedAt")
                    VALUES (11, 'house', NOW()), (12, 'house, home', NOW());

                    INSERT INTO "TextWords" ("TextWordId", "TextId", "WordId", "CreatedAt")
                    VALUES (1, 1, 10, NOW()), (2, 1, 11, NOW()), (3, 1, 12, NOW());
                    """);
                await HostBackup.CreateAsync(srcDb, config, dumpPath, CancellationToken.None);
            }

            // 2. Create a modern target DB with a peer user + an empty learner user.
            var learnerId = Guid.NewGuid();
            var peerId = Guid.NewGuid();
            await using var dstDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(targetConn).Options);
            await dstDb.Database.MigrateAsync();
            dstDb.Languages.Add(new Language { LanguageId = 5, Name = "Spanish", Code = "es" });
            dstDb.Users.AddRange(
                new User { Id = learnerId, UserName = "learner", NormalizedUserName = "LEARNER" },
                new User { Id = peerId, UserName = "peer", NormalizedUserName = "PEER" });
            dstDb.UserSettings.Add(ManualStudySettings.Create(learnerId, DateTimeOffset.UtcNow));
            dstDb.Books.Add(new Book { UserId = peerId, LanguageId = 5, Title = "Peer Untouched" });
            await dstDb.SaveChangesAsync();

            // 3. Stage, fix up, migrate, preview, and import.
            await using var staged = await LegacyBackupStager.StageAndUpgradeAsync(targetConn, config, dumpPath, NullLogger.Instance, CancellationToken.None);
            Assert.True(staged.Fixups.DuplicateTranslationsFixed >= 1);
            Assert.Equal(1, staged.Fixups.CollidingTagsMerged);
            Assert.Equal(1, staged.Fixups.BlankTagsRemoved);

            var channel = new WordLinkingChannel(new AccountRuntime { Mode = AccountMode.Online });
            var statsService = new StatsRecomputeService(
                new ServiceCollection().BuildServiceProvider(),
                NullLogger<StatsRecomputeService>.Instance,
                new MigrationSignal());

            var summary = await LegacyAccountRemapper.ImportAsync(
                dstDb, staged.Db, learnerId, staged.Fixups, channel, statsService, TimeProvider.System, NullLogger.Instance, CancellationToken.None);

            Assert.Equal(1, summary.Counts.Books);
            Assert.Equal(1, summary.Counts.Texts);
            Assert.Equal(1, summary.Counts.Tags);
            Assert.Equal(1, summary.Counts.Words);
            Assert.Equal(1, summary.Counts.WordTranslations);

            var word = await dstDb.Words.Include(w => w.Translation).SingleAsync(w => w.UserId == learnerId);
            Assert.Equal(5, word.LanguageId);
            Assert.Equal("house, home", word.Translation.Translation);

            var tag = await dstDb.Tags.SingleAsync(t => t.UserId == learnerId);
            Assert.Equal("fiction", tag.NormalizedName);
            Assert.Single(await dstDb.BookTags.Where(bt => bt.TagId == tag.TagId).ToListAsync());

            Assert.Equal("Peer Untouched", (await dstDb.Books.SingleAsync(b => b.UserId == peerId)).Title);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAdminSqlAsync(adminConn, $"""DROP DATABASE IF EXISTS "{sourceDbName}" WITH (FORCE)""");
            await ExecuteAdminSqlAsync(adminConn, $"""DROP DATABASE IF EXISTS "{targetDbName}" WITH (FORCE)""");
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    [PostgresStudyFact]
    public async Task StagedImport_RejectsBackupWithCustomFunctionInToc()
    {
        var adminConn = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
        if (new NpgsqlConnectionStringBuilder(adminConn).Database != "studycheck")
            throw new InvalidOperationException("Use an isolated studycheck database.");

        var sourceDbName = $"lingua_evilsrc_{Guid.NewGuid():N}";
        var tempDir = Directory.CreateTempSubdirectory("lingua-legacy-evil-");
        var dumpPath = Path.Combine(tempDir.FullName, "evil.backup");

        await ExecuteAdminSqlAsync(adminConn, $"""CREATE DATABASE "{sourceDbName}" WITH TEMPLATE template0""");

        try
        {
            var sourceConn = new NpgsqlConnectionStringBuilder(adminConn) { Database = sourceDbName, Pooling = false }.ConnectionString;
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PGDUMP_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGDUMP"),
                ["PGRESTORE_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGRESTORE")
            }).Build();

            await using (var srcDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(sourceConn).Options))
            {
                await srcDb.Database.MigrateAsync("20250422070243_InitialCreate");
                await srcDb.Database.ExecuteSqlRawAsync("""
                    CREATE FUNCTION public.sneaky_fn() RETURNS integer LANGUAGE sql AS 'SELECT 1';
                    """);
                await HostBackup.CreateAsync(srcDb, config, dumpPath, CancellationToken.None);
            }

            var ex = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                LegacyBackupStager.StageAndUpgradeAsync(adminConn, config, dumpPath, NullLogger.Instance, CancellationToken.None));
            Assert.Equal(400, ex.StatusCode);
            Assert.Equal("unsafe_backup_contents", ex.Code);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAdminSqlAsync(adminConn, $"""DROP DATABASE IF EXISTS "{sourceDbName}" WITH (FORCE)""");
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    private static AppDbContext NewInMemoryContext(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static async Task ExecuteAdminSqlAsync(string adminConn, string sql)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class InMemoryAccountFixture : IDisposable
    {
        private readonly string _dbName = "legacy_import_http_" + Guid.NewGuid().ToString("N");
        private readonly WebApplicationFactory<Program> _factory;

        public InMemoryAccountFixture(bool enabled)
        {
            var installationId = Guid.NewGuid();
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Auth:AccountMode"] = AccountMode.SharedLocal,
                        ["Auth:PublicOrigin"] = "https://localhost:7443",
                        ["Auth:TestInstallationId"] = installationId.ToString("D"),
                        ["Auth:LocalMode"] = "false",
                        ["Auth:LocalProxy"] = "false",
                        ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused",
                        ["LegacyBackupImport:Enabled"] = enabled ? "true" : "false"
                    });
                });
                builder.ConfigureServices(services =>
                {
                    foreach (var descriptor in services.Where(d =>
                        d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        (d.ServiceType.IsGenericType &&
                         d.ServiceType.GetGenericTypeDefinition().Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal))).ToList())
                    {
                        services.Remove(descriptor);
                    }
                    services.AddDbContext<AppDbContext>(options =>
                        options.UseInMemoryDatabase(_dbName)
                            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
                    services.AddSingleton<IStartupFilter, LoopbackFilter>();
                });
            });

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.AccountInstallations.Add(new AccountInstallation
            {
                Slot = AccountInstallation.Singleton,
                Id = installationId,
                Mode = AccountMode.SharedLocal,
                Generation = Guid.NewGuid(),
                Ready = true
            });
            db.SaveChanges();
        }

        public HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7443"),
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        public async Task<AccountStatus> CreateAndSelectProfileAsync(HttpClient client, string name)
        {
            using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/profiles")
            {
                Content = JsonContent.Create(new { displayName = name, password = (string?)null })
            };
            AddBoundaryHeaders(createReq);
            var createRes = await client.SendAsync(createReq);
            createRes.EnsureSuccessStatusCode();
            var profile = (await createRes.Content.ReadFromJsonAsync<ProfileSummary>())!;

            using var selectReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/profiles/select")
            {
                Content = JsonContent.Create(new { profileId = profile.Id, password = (string?)null })
            };
            AddBoundaryHeaders(selectReq);
            var selectRes = await client.SendAsync(selectReq);
            selectRes.EnsureSuccessStatusCode();
            return (await selectRes.Content.ReadFromJsonAsync<AccountStatus>())!;
        }

        public HttpRequestMessage AuthedRequest(HttpMethod method, string path, AccountStatus session, object? body = null)
        {
            var req = new HttpRequestMessage(method, path);
            AddBoundaryHeaders(req);
            req.Headers.Add(AccountSessions.ContextHeader, session.SessionContext!.Value.ToString("D"));
            if (body != null) req.Content = JsonContent.Create(body);
            return req;
        }

        private static void AddBoundaryHeaders(HttpRequestMessage req)
        {
            req.Headers.Add(AccountSessions.ProtocolHeader, AccountSessions.ProtocolVersion);
            req.Headers.Add("Origin", "https://localhost:7443");
            req.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }

        public void Dispose() => _factory.Dispose();
    }

    private sealed class LoopbackFilter : IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            app.Use(inner => async context =>
            {
                context.Connection.RemoteIpAddress ??= System.Net.IPAddress.Loopback;
                await inner(context);
            });
            next(app);
        };
    }
}
