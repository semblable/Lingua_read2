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

        var (nullCleaned, nullDropped) = LegacyAccountRemapper.StripImageBlocks("[null]");
        Assert.Equal(0, nullDropped);
        Assert.Null(nullCleaned);
    }

    [Fact]
    public void RemapSentenceCoverage_MergesCollision_HydratesLegacyCreditedIndices_AndSanitizesUnmappedLanguage()
    {
        var sameLangId = 7;
        var audioRev = LessonStudyActivity.Revision("hola mundo", sameLangId, "audio_lessons/a.mp3");
        var plainRev = LessonStudyActivity.Revision("hola mundo", sameLangId, null);
        var historicalMappedRev = LessonStudyActivity.Revision("old draft", 99, null);
        var historicalUnmappedRev = LessonStudyActivity.Revision("orphan draft", 123, null);

        // Build raw JSON where:
        // 1. plainRev and audioRev will collide onto plainRev once audio is stripped (same LanguageId!)
        // 2. plainRev has NO stored "CreditedIndices" property (legacy pre-CreditedIndices row)
        // 3. historicalMappedRev references unused-but-mappable source language 99 -> 44
        // 4. historicalUnmappedRev references truly unmapped source language 123 -> 0
        var rawJson = $$"""
            {
              "{{plainRev}}": {
                "SourceRevision": "{{plainRev}}",
                "Ranges": [{"Start": 0, "End": 5}],
                "LegacyIndices": [0],
                "Source": {"LanguageId": {{sameLangId}}, "SegmentationProfile": null},
                "CreditedWordCount": 3
              },
              "{{audioRev}}": {
                "SourceRevision": "{{audioRev}}",
                "Ranges": [{"Start": 4, "End": 10}, {"Start": 15, "End": 20}],
                "LegacyIndices": [1],
                "CreditedIndices": [1, 2],
                "Source": {"LanguageId": {{sameLangId}}, "SegmentationProfile": "v1"},
                "CreditedWordCount": 4
              },
              "{{historicalMappedRev}}": {
                "SourceRevision": "{{historicalMappedRev}}",
                "Ranges": [{"Start": 0, "End": 4}],
                "LegacyIndices": [],
                "CreditedIndices": [0],
                "Source": {"LanguageId": 99, "SegmentationProfile": null},
                "CreditedWordCount": 2
              },
              "{{historicalUnmappedRev}}": {
                "SourceRevision": "{{historicalUnmappedRev}}",
                "Ranges": [{"Start": 0, "End": 4}],
                "LegacyIndices": [],
                "CreditedIndices": [0],
                "Source": {"LanguageId": 123, "SegmentationProfile": null},
                "CreditedWordCount": 5
              }
            }
            """;

        var textRevisionRemap = new Dictionary<int, (string OldRevision, string NewRevision)>
        {
            [5] = (audioRev, plainRev)
        };
        var allSourceLangMap = new Dictionary<int, int>
        {
            [sameLangId] = sameLangId,
            [99] = 44
        };

        var result = LegacyAccountRemapper.RemapSentenceCoverage(
            rawJson,
            creditedSegmentIndicesJson: "[0, 5]",
            oldTextId: 5,
            textRevisionRemap,
            allSourceLangMap);

        var parsed = SentenceSourceCoverage.ReadVersions(result);
        Assert.Equal(3, parsed.Count);

        // Collision merged: overlapping [0,5] and [4,10] coalesced to [0,10], plus [15,20];
        // LegacyIndices unioned; CreditedIndices hydrated from [0,5] AND unioned with [1,2];
        // CreditedWordCount summed (3 + 4 = 7); latest active Source ("v1") preserved.
        Assert.True(parsed.TryGetValue(plainRev, out var merged));
        Assert.Equal(plainRev, merged!.SourceRevision);
        Assert.Equal(
            [new SentenceSourceRange(0, 10), new SentenceSourceRange(15, 20)],
            merged.Ranges);
        Assert.Equal(new HashSet<int> { 0, 1 }, merged.LegacyIndices);
        Assert.Equal(new HashSet<int> { 0, 1, 2, 5 }, merged.CreditedIndices);
        Assert.True(merged.HasStoredCreditedIndices);
        Assert.Equal(7, merged.CreditedWordCount);
        Assert.Equal(sameLangId, merged.Source?.LanguageId);
        Assert.Equal("v1", merged.Source?.SegmentationProfile);

        // Unused-but-mappable source language 99 was remapped to 44.
        Assert.Equal(44, parsed[historicalMappedRev].Source?.LanguageId);

        // Unmapped historical source language 123 was sanitized to 0 so it never collides with live presets.
        Assert.Equal(0, parsed[historicalUnmappedRev].Source?.LanguageId);
    }

    [Fact]
    public async Task LegacyMode_WithFeatureEnabled_Returns404AndOmitsCapability()
    {
        using var fixture = new LegacyLocalModeFixture(enabled: true);
        using var client = fixture.Client();

        var statusRes = await client.GetAsync("/api/auth/status");
        statusRes.EnsureSuccessStatusCode();
        var statusJson = await statusRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("legacy-backup-import", statusJson, StringComparison.OrdinalIgnoreCase);

        using var previewForm = new MultipartFormDataContent();
        previewForm.Add(new ByteArrayContent("PGDMP"u8.ToArray()), "backupFile", "old.backup");
        var previewRes = await client.PostAsync("/api/legacy-backup-import/preview", previewForm);
        Assert.Equal(HttpStatusCode.NotFound, previewRes.StatusCode);

        var commitRes = await client.PostAsJsonAsync(
            "/api/legacy-backup-import/commit",
            new LegacyBackupCommitRequest(Guid.NewGuid(), "ABC"));
        Assert.Equal(HttpStatusCode.NotFound, commitRes.StatusCode);

        var jobRes = await client.GetAsync($"/api/legacy-backup-import/jobs/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, jobRes.StatusCode);
    }

    [Fact]
    public async Task CrossUserIsolation_RejectsOtherUsersPreviewAndJob()
    {
        using var fixture = new InMemoryAccountFixture(enabled: true);
        using var clientA = fixture.Client();
        using var clientB = fixture.Client();

        var sessionA = await fixture.CreateAndSelectProfileAsync(clientA, "User Alpha");
        var sessionB = await fixture.CreateAndSelectProfileAsync(clientB, "User Beta");

        var tempFile = Path.GetTempFileName();
        try
        {
            var service = fixture.Services.GetRequiredService<LegacyBackupImportService>();
            var previewId = service.SeedPreviewForTesting(
                sessionA.UserId!.Value, tempFile, "AABBCC", DateTimeOffset.UtcNow.AddMinutes(10));

            // User B cannot commit User A's previewId.
            using var commitOtherReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/commit", sessionB,
                new LegacyBackupCommitRequest(previewId, "AABBCC"));
            var commitOtherRes = await clientB.SendAsync(commitOtherReq);
            Assert.Equal(HttpStatusCode.Conflict, commitOtherRes.StatusCode);

            // Hold staging gate briefly so User A's job remains queued/inspectable.
            await service.StageGate.WaitAsync();
            try
            {
                using var commitOwnReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/commit", sessionA,
                    new LegacyBackupCommitRequest(previewId, "AABBCC"));
                var commitOwnRes = await clientA.SendAsync(commitOwnReq);
                Assert.Equal(HttpStatusCode.Accepted, commitOwnRes.StatusCode);
                var job = (await commitOwnRes.Content.ReadFromJsonAsync<LegacyBackupJobResponse>())!;

                // User B cannot read User A's job.
                using var jobOtherReq = fixture.AuthedRequest(HttpMethod.Get, $"/api/legacy-backup-import/jobs/{job.JobId}", sessionB);
                var jobOtherRes = await clientB.SendAsync(jobOtherReq);
                Assert.Equal(HttpStatusCode.NotFound, jobOtherRes.StatusCode);

                // User A can read their own job.
                using var jobOwnReq = fixture.AuthedRequest(HttpMethod.Get, $"/api/legacy-backup-import/jobs/{job.JobId}", sessionA);
                var jobOwnRes = await clientA.SendAsync(jobOwnReq);
                Assert.Equal(HttpStatusCode.OK, jobOwnRes.StatusCode);
            }
            finally
            {
                service.StageGate.Release();
            }
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public async Task StreamingPreview_RejectsOversizedAndNonEmpty_HandlesTrailingSlash_AndBusyDoesNotBurnThrottle()
    {
        using var fixture = new InMemoryAccountFixture(enabled: true, maxUploadBytes: 64);
        using var client = fixture.Client();
        var session = await fixture.CreateAndSelectProfileAsync(client, "Stream Reader");
        var service = fixture.Services.GetRequiredService<LegacyBackupImportService>();

        // 1. Busy staging gate returns 429 import_busy and does NOT consume preview throttle budget.
        await service.StageGate.WaitAsync();
        try
        {
            for (var i = 0; i < 6; i++)
            {
                using var busyForm = new MultipartFormDataContent();
                busyForm.Add(new ByteArrayContent("PGDMP"u8.ToArray()), "backupFile", "tiny.backup");
                using var busyReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/preview", session);
                busyReq.Content = busyForm;
                var busyRes = await client.SendAsync(busyReq);
                Assert.Equal(HttpStatusCode.TooManyRequests, busyRes.StatusCode);
                var busyBody = await busyRes.Content.ReadAsStringAsync();
                Assert.Contains("import_busy", busyBody);
            }
        }
        finally
        {
            service.StageGate.Release();
        }

        // 2. After releasing the gate, preview throttle budget is still intact -> oversized file hits 413 backup_too_large (NOT 429 rate_limited).
        using (var bigForm = new MultipartFormDataContent())
        {
            bigForm.Add(new ByteArrayContent(new byte[128]), "backupFile", "too_big.backup");
            using var bigReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/preview", session);
            bigReq.Content = bigForm;
            var bigRes = await client.SendAsync(bigReq);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, bigRes.StatusCode);
            Assert.Contains("backup_too_large", await bigRes.Content.ReadAsStringAsync());
        }

        // 3. Trailing slash /commit/ is routed to Commit and uses the commit throttle bucket (not preview).
        for (var i = 0; i < 5; i++)
        {
            using var slashReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/commit/", session,
                new LegacyBackupCommitRequest(Guid.NewGuid(), "DEAD"));
            var slashRes = await client.SendAsync(slashReq);
            Assert.Equal(HttpStatusCode.Conflict, slashRes.StatusCode);
        }
        using (var sixthCommitReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/commit/", session,
            new LegacyBackupCommitRequest(Guid.NewGuid(), "DEAD")))
        {
            var sixthCommitRes = await client.SendAsync(sixthCommitReq);
            Assert.Equal(HttpStatusCode.TooManyRequests, sixthCommitRes.StatusCode);
            Assert.Contains("rate_limited", await sixthCommitRes.Content.ReadAsStringAsync());
        }

        // 4. Non-empty account is rejected with 409 account_not_empty before reading/staging.
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
            db.Books.Add(new Book { UserId = session.UserId!.Value, LanguageId = 1, Title = "Already Studying" });
            await db.SaveChangesAsync();
        }
        using (var nonEmptyForm = new MultipartFormDataContent())
        {
            nonEmptyForm.Add(new ByteArrayContent("PGDMP"u8.ToArray()), "backupFile", "old.backup");
            using var nonEmptyReq = fixture.AuthedRequest(HttpMethod.Post, "/api/legacy-backup-import/preview", session);
            nonEmptyReq.Content = nonEmptyForm;
            var nonEmptyRes = await client.SendAsync(nonEmptyReq);
            Assert.Equal(HttpStatusCode.Conflict, nonEmptyRes.StatusCode);
            Assert.Contains("account_not_empty", await nonEmptyRes.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task OnlineMode_SuspendedLearnerOrPausedAccess_RejectedWith403OnPreviewCommitAndMidImport()
    {
        using var fixture = new InMemoryAccountFixture(enabled: true, mode: AccountMode.Online);
        var service = fixture.Services.GetRequiredService<LegacyBackupImportService>();
        var learnerId = Guid.NewGuid();
        var tempFile = Path.GetTempFileName();

        try
        {
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Users.Add(new User { Id = learnerId, UserName = "learner@example.com", NormalizedUserName = "LEARNER@EXAMPLE.COM" });
                db.AccountAccess.Add(new AccountAccess
                {
                    UserId = learnerId,
                    Mode = AccountMode.Online,
                    Role = AccountAccess.Learner,
                    Enabled = false,
                    DisplayName = "Learner"
                });
                await db.SaveChangesAsync();
            }

            // Suspended learner rejected with 403 on PreviewMultipartAsync.
            var suspendedPreviewEx = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                service.PreviewMultipartAsync(learnerId, "bound", Stream.Null, 0, null, CancellationToken.None));
            Assert.Equal(403, suspendedPreviewEx.StatusCode);
            Assert.Equal("account_ineligible", suspendedPreviewEx.Code);

            // Suspended learner rejected with 403 on EnqueueCommitAsync.
            var previewId = service.SeedPreviewForTesting(learnerId, tempFile, "ABC", DateTimeOffset.UtcNow.AddMinutes(10));
            var suspendedCommitEx = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                service.EnqueueCommitAsync(learnerId, previewId, "ABC", CancellationToken.None));
            Assert.Equal(403, suspendedCommitEx.StatusCode);
            Assert.Equal("account_ineligible", suspendedCommitEx.Code);

            // Re-enable learner, pause installation LearnerAccessEnabled -> still rejected with 403.
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (await db.AccountAccess.SingleAsync(a => a.UserId == learnerId)).Enabled = true;
                (await db.AccountInstallations.SingleAsync()).LearnerAccessEnabled = false;
                await db.SaveChangesAsync();
            }
            var pausedEx = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                service.EnqueueCommitAsync(learnerId, previewId, "ABC", CancellationToken.None));
            Assert.Equal(403, pausedEx.StatusCode);
            Assert.Equal("account_ineligible", pausedEx.Code);

            // Re-enable LearnerAccessEnabled, then simulate suspension occurring mid-transaction
            // so the pre-commit verifyEligibilityInTx check catches it!
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                (await db.AccountInstallations.SingleAsync()).LearnerAccessEnabled = true;
                db.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
                db.UserSettings.Add(ManualStudySettings.Create(learnerId, DateTimeOffset.UtcNow));
                await db.SaveChangesAsync();
            }

            await using var stage = NewInMemoryContext("stage_suspend_" + Guid.NewGuid());
            stage.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
            stage.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "legacy", NormalizedUserName = "LEGACY" });
            stage.Books.Add(new Book { BookId = 1, UserId = LocalMode.OwnerId, LanguageId = 1, Title = "Book", CreatedAt = DateTime.UtcNow });
            await stage.SaveChangesAsync();

            using (var scope = fixture.Services.CreateScope())
            {
                var live = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var runtime = scope.ServiceProvider.GetRequiredService<AccountRuntime>();
                var channel = new WordLinkingChannel(runtime);
                var stats = new StatsRecomputeService(
                    new ServiceCollection().BuildServiceProvider(),
                    NullLogger<StatsRecomputeService>.Instance,
                    new MigrationSignal());

                var verifyCalls = 0;
                var midTxEx = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                    LegacyAccountRemapper.ImportAsync(
                        live,
                        stage,
                        learnerId,
                        new StagedFixupReport("20261213202634_UpgradeAccountKeysAndTags", 0, 0, 0, 0),
                        channel,
                        stats,
                        TimeProvider.System,
                        NullLogger.Instance,
                        CancellationToken.None,
                        verifyEligibilityInTx: async (txDb, lockForCommit, token) =>
                        {
                            verifyCalls++;
                            if (lockForCommit)
                            {
                                var access = await txDb.AccountAccess.SingleAsync(a => a.UserId == learnerId, token);
                                access.Enabled = false;
                                await txDb.SaveChangesAsync(token);
                            }
                            await LegacyBackupImportService.VerifyAccountEligibleAsync(txDb, runtime, learnerId, lockForCommit, token);
                        }));
                Assert.Equal(403, midTxEx.StatusCode);
                Assert.Equal("account_ineligible", midTxEx.Code);
                Assert.Equal(2, verifyCalls);
            }
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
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
                    VALUES (1, 1, 11, NOW()), (2, 1, 12, NOW());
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
            await using (var staged = await LegacyBackupStager.StageAndUpgradeAsync(targetConn, config, dumpPath, NullLogger.Instance, CancellationToken.None))
            {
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
            }

            // Confirm zero leaked staging databases or ephemeral roles after DisposeAsync.
            Assert.Equal(0, await CountLeakedStageResourcesAsync(adminConn));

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
            Assert.Equal(0, await CountLeakedStageResourcesAsync(adminConn));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAdminSqlAsync(adminConn, $"""DROP DATABASE IF EXISTS "{sourceDbName}" WITH (FORCE)""");
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }

    [PostgresStudyFact]
    public async Task StagedImport_SkipsAclEntries_RejectsUnsafeCheckConstraints_AndSweepsOrphans()
    {
        var adminConn = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
        if (new NpgsqlConnectionStringBuilder(adminConn).Database != "studycheck")
            throw new InvalidOperationException("Use an isolated studycheck database.");

        var sourceDbName = $"lingua_aclsrc_{Guid.NewGuid():N}";
        var tempDir = Directory.CreateTempSubdirectory("lingua-legacy-acl-");
        var aclDumpPath = Path.Combine(tempDir.FullName, "with_acl.backup");
        var checkDumpPath = Path.Combine(tempDir.FullName, "with_check.backup");
        var tamperedCheckDumpPath = Path.Combine(tempDir.FullName, "tampered_check.backup");

        await ExecuteAdminSqlAsync(adminConn, $"""CREATE DATABASE "{sourceDbName}" WITH TEMPLATE template0""");

        try
        {
            var sourceConn = new NpgsqlConnectionStringBuilder(adminConn) { Database = sourceDbName, Pooling = false }.ConnectionString;
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PGDUMP_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGDUMP"),
                ["PGRESTORE_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGRESTORE")
            }).Build();

            // 1. Post-AddAccountModes single-owner backup with explicit GRANT (produces ACL TOC entry)
            //    AND legitimate CK_Account* constraints -> must succeed cleanly!
            await using (var srcDb = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(sourceConn).Options))
            {
                await srcDb.Database.MigrateAsync();
                await srcDb.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Users" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed", "AccessFailedCount", "LockoutEnabled", "PhoneNumberConfirmed", "TwoFactorEnabled", "CreatedAt")
                    VALUES ('a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5', 'default@local', 'DEFAULT@LOCAL', 'default@local', 'DEFAULT@LOCAL', true, 0, false, false, false, NOW());
                    INSERT INTO "AccountInstallations" ("Slot", "Id", "Mode", "Generation", "Ready", "BootstrapClosed", "IssuanceEnabled", "RedemptionEnabled", "LearnerAccessEnabled", "EmailNormalizationVersion")
                    VALUES (1, '22222222-2222-2222-2222-222222222222', 'legacy-owner', '33333333-3333-3333-3333-333333333333', true, false, false, false, false, 1);
                    GRANT SELECT ON TABLE public."Books" TO PUBLIC;
                    """);
                await HostBackup.CreateAsync(srcDb, config, aclDumpPath, CancellationToken.None);

                await using (var staged = await LegacyBackupStager.StageAndUpgradeAsync(adminConn, config, aclDumpPath, NullLogger.Instance, CancellationToken.None))
                {
                    Assert.Equal("20261213202634_UpgradeAccountKeysAndTags", staged.Fixups.LatestSourceMigration);
                }
                Assert.Equal(0, await CountLeakedStageResourcesAsync(adminConn));

                // 2. Adding an arbitrary CHECK constraint on "Words" must be rejected with 400 unsafe_backup_contents.
                await srcDb.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE public."Words" ADD CONSTRAINT ck_sneaky CHECK ("Status" >= 0);
                    """);
                await HostBackup.CreateAsync(srcDb, config, checkDumpPath, CancellationToken.None);

                var checkEx = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                    LegacyBackupStager.StageAndUpgradeAsync(adminConn, config, checkDumpPath, NullLogger.Instance, CancellationToken.None));
                Assert.Equal(400, checkEx.StatusCode);
                Assert.Equal("unsafe_backup_contents", checkEx.Code);
                Assert.Equal(0, await CountLeakedStageResourcesAsync(adminConn));

                // 3. Replacing an allowlisted CK_Account* constraint name with a function call must ALSO be rejected.
                await srcDb.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE public."Words" DROP CONSTRAINT ck_sneaky;
                    ALTER TABLE public."AccountInstallations" DROP CONSTRAINT "CK_AccountInstallations_Singleton";
                    ALTER TABLE public."AccountInstallations" ADD CONSTRAINT "CK_AccountInstallations_Singleton" CHECK (length("Mode") > 0);
                    """);
                await HostBackup.CreateAsync(srcDb, config, tamperedCheckDumpPath, CancellationToken.None);

                var tamperedEx = await Assert.ThrowsAsync<LegacyBackupImportException>(() =>
                    LegacyBackupStager.StageAndUpgradeAsync(adminConn, config, tamperedCheckDumpPath, NullLogger.Instance, CancellationToken.None));
                Assert.Equal(400, tamperedEx.StatusCode);
                Assert.Equal("unsafe_backup_contents", tamperedEx.Code);
                Assert.Equal(0, await CountLeakedStageResourcesAsync(adminConn));
            }

            // 4. Verify startup orphan sweep cleans up crashed staging DB + role.
            var orphanId = Guid.NewGuid().ToString("N");
            var orphanRole = $"linguaread_stage_{orphanId}";
            var orphanDb = $"linguaread_legacy_import_{orphanId}";
            await ExecuteAdminSqlAsync(adminConn, $"""CREATE ROLE "{orphanRole}" LOGIN NOSUPERUSER""");
            await ExecuteAdminSqlAsync(adminConn, $"""CREATE DATABASE "{orphanDb}" WITH OWNER "{orphanRole}" TEMPLATE template0""");
            Assert.True(await CountLeakedStageResourcesAsync(adminConn) >= 2);

            await LegacyBackupStager.SweepOrphanedStageResourcesAsync(adminConn, NullLogger.Instance, CancellationToken.None);
            Assert.Equal(0, await CountLeakedStageResourcesAsync(adminConn));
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

    private static async Task<int> CountLeakedStageResourcesAsync(string adminConn)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT
                (SELECT COUNT(*) FROM pg_catalog.pg_database WHERE datname LIKE 'linguaread\_legacy\_import\_%' ESCAPE '\') +
                (SELECT COUNT(*) FROM pg_catalog.pg_roles WHERE rolname LIKE 'linguaread\_stage\_%' ESCAPE '\')
            """, conn);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private sealed class InMemoryAccountFixture : IDisposable
    {
        private readonly string _dbName = "legacy_import_http_" + Guid.NewGuid().ToString("N");
        private readonly WebApplicationFactory<Program> _factory;

        public IServiceProvider Services => _factory.Services;

        public InMemoryAccountFixture(bool enabled, long? maxUploadBytes = null, string mode = AccountMode.SharedLocal)
        {
            var installationId = Guid.NewGuid();
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    var settings = new Dictionary<string, string?>
                    {
                        ["Auth:AccountMode"] = mode,
                        ["Auth:PublicOrigin"] = "https://localhost:7443",
                        ["Auth:TestInstallationId"] = installationId.ToString("D"),
                        ["Auth:LocalMode"] = "false",
                        ["Auth:LocalProxy"] = "false",
                        ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused",
                        ["LegacyBackupImport:Enabled"] = enabled ? "true" : "false"
                    };
                    if (maxUploadBytes.HasValue)
                        settings["LegacyBackupImport:MaxUploadBytes"] = maxUploadBytes.Value.ToString();
                    cfg.AddInMemoryCollection(settings);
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
                Mode = mode,
                Generation = Guid.NewGuid(),
                Ready = true,
                LearnerAccessEnabled = true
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

    private sealed class LegacyLocalModeFixture : IDisposable
    {
        private readonly string _dbName = "legacy_local_http_" + Guid.NewGuid().ToString("N");
        private readonly WebApplicationFactory<Program> _factory;

        public LegacyLocalModeFixture(bool enabled)
        {
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Auth:AccountMode"] = "",
                        ["Auth:LocalMode"] = "true",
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
            db.Users.Add(new User
            {
                Id = LocalMode.OwnerId,
                UserName = "default@local",
                NormalizedUserName = "DEFAULT@LOCAL",
                Email = "default@local",
                NormalizedEmail = "DEFAULT@LOCAL"
            });
            db.SaveChanges();
        }

        public HttpClient Client()
        {
            var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost:7443"),
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
            return client;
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
