using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

public class SrsDeckBrowserTests
{
    private static readonly DateTime FixedNowUtc = new(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc);

    private static AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static SrsController CreateController(
        AppDbContext context,
        Guid userId,
        TimeProvider? clock = null) =>
        new(context, Mock.Of<IStoryGenerationServiceFactory>(), clock ?? new FakeTimeProvider(FixedNowUtc))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "TestAuth"))
                }
            }
        };

    private static WordsController CreateWordsController(AppDbContext context, Guid userId) =>
        new(context, NullLogger<WordsController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "TestAuth"))
                }
            }
        };

    private static T Unwrap<T>(ActionResult<T> result)
    {
        if (result.Value != null) return result.Value;
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        return Assert.IsType<T>(ok.Value);
    }

    [Fact]
    public async Task GetDecks_IsolatesUser_IncludesDeckSettingsWithoutCards_AndSeparatesCounts()
    {
        await using var context = CreateContext();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        context.Users.AddRange(
            new User { Id = userA, UserName = "userA" },
            new User { Id = userB, UserName = "userB" });
        context.Languages.AddRange(
            new Language { LanguageId = 1, Name = "Spanish", Code = "es" },
            new Language { LanguageId = 2, Name = "French", Code = "fr" },
            new Language { LanguageId = 3, Name = "German", Code = "de" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userA,
            SrsMaxNewCards = 1,
            SrsMaxReviews = 2,
            SrsDayStartHour = 4,
        });
        context.SrsDeckSettings.Add(new SrsDeckSettings { UserId = userA, LanguageId = 2 }); // Empty deck with saved options
        context.SrsDeckSettings.Add(new SrsDeckSettings { UserId = userB, LanguageId = 3 }); // Other user's deck

        var words = new[]
        {
            new Word { WordId = 1, UserId = userA, LanguageId = 1, Term = "uno", Status = 1 },
            new Word { WordId = 2, UserId = userA, LanguageId = 1, Term = "dos", Status = 1 },
            new Word { WordId = 3, UserId = userA, LanguageId = 1, Term = "tres", Status = 2 },
            new Word { WordId = 4, UserId = userA, LanguageId = 1, Term = "cuatro", Status = 3 },
            new Word { WordId = 5, UserId = userB, LanguageId = 3, Term = "eins", Status = 1 },
        };
        context.Words.AddRange(words);

        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, UserId = userA, WordId = 1, NextReviewAt = FixedNowUtc.AddDays(-1), CreatedAt = FixedNowUtc.AddDays(-5) },
            new SrsCardReview { SrsCardReviewId = 2, UserId = userA, WordId = 2, NextReviewAt = FixedNowUtc.AddDays(-1), CreatedAt = FixedNowUtc.AddDays(-4) },
            new SrsCardReview { SrsCardReviewId = 3, UserId = userA, WordId = 3, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-2), NextReviewAt = FixedNowUtc.AddHours(-1), Interval = 2, CreatedAt = FixedNowUtc.AddDays(-3) },
            new SrsCardReview { SrsCardReviewId = 4, UserId = userA, WordId = 4, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual, NextReviewAt = FixedNowUtc.AddDays(-1), CreatedAt = FixedNowUtc.AddDays(-2) },
            new SrsCardReview { SrsCardReviewId = 5, UserId = userB, WordId = 5, NextReviewAt = FixedNowUtc.AddDays(-1), CreatedAt = FixedNowUtc.AddDays(-1) });
        await context.SaveChangesAsync();

        var decks = Unwrap(await CreateController(context, userA).GetDecks());

        Assert.Equal(2, decks.Count);
        var french = Assert.Single(decks, d => d.LanguageId == 2);
        Assert.Equal((0, 0, 0), (french.TotalCards, french.DueCount, french.AvailableTodayCount));

        var spanish = Assert.Single(decks, d => d.LanguageId == 1);
        Assert.Equal(4, spanish.TotalCards);
        Assert.Equal(3, spanish.DueCount); // 2 new + 1 review due; suspended excluded
        Assert.Equal(2, spanish.AvailableTodayCount); // capped by MaxNew=1, MaxReviews=2 -> 1 new + 1 review

        // Adding a spent SrsDeckStudyEntry reduces AvailableTodayCount while DueCount stays 3, matching GetStats
        var controller = CreateController(context, userA);
        context.SrsDeckStudyEntries.Add(new SrsDeckStudyEntry
        {
            UserId = userA,
            LanguageId = 1,
            StudyDay = new DateOnly(2026, 11, 15),
            IsNewCard = true,
        });
        await context.SaveChangesAsync();
        var updatedDecks = Unwrap(await controller.GetDecks());
        var updatedSpanish = Assert.Single(updatedDecks, d => d.LanguageId == 1);
        var stats = Unwrap(await controller.GetStats(languageId: 1));
        Assert.Equal(3, updatedSpanish.DueCount);
        Assert.Equal(1, updatedSpanish.AvailableTodayCount);
        Assert.Equal((stats.DueCount, stats.ReviewableCount), (updatedSpanish.DueCount, updatedSpanish.AvailableTodayCount));
    }

    [Fact]
    public async Task GetDeckCards_FiltersAccentedSearch_Stages_Availability_Tags_Flags_Leeches_MissingTranslation_Examples_AndPages()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();

        context.Users.AddRange(
            new User { Id = userId, UserName = "learner" },
            new User { Id = otherUserId, UserName = "other" });
        context.Languages.AddRange(
            new Language { LanguageId = 1, Name = "Portuguese", Code = "pt" },
            new Language { LanguageId = 2, Name = "German", Code = "de" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsDayStartHour = 4,
            SrsMaxNewCards = 1,
            SrsMaxReviews = 1,
        });

        // Study day at 2026-11-15 10:00 UTC (tz=0, dayStart=4) -> TodayStart=04:00, TomorrowStart=2026-11-16 04:00
        var tomorrowStart = new DateTime(2026, 11, 16, 4, 0, 0, DateTimeKind.Utc);

        var words = new[]
        {
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "sanção", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "strassen", Status = 2 },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "futuro", Status = 3 },
            new Word { WordId = 4, UserId = userId, LanguageId = 1, Term = "enterrado", Status = 3 },
            new Word { WordId = 5, UserId = userId, LanguageId = 1, Term = "suspenso", Status = 2 },
            new Word { WordId = 6, UserId = userId, LanguageId = 1, Term = "desativado", Status = 2 },
            new Word { WordId = 7, UserId = userId, LanguageId = 1, Term = "reaprendendo", Status = 2 },
            new Word { WordId = 8, UserId = userId, LanguageId = 1, Term = "novo", Status = 1 },
            new Word { WordId = 9, UserId = userId, LanguageId = 2, Term = "Straße", Status = 2 },
            new Word { WordId = 10, UserId = otherUserId, LanguageId = 1, Term = "sanção", Status = 2 },
        };
        context.Words.AddRange(words);
        context.WordTranslations.AddRange(
            new WordTranslation { WordId = 1, Translation = "penalty" },
            new WordTranslation { WordId = 2, Translation = "   " }, // whitespace counts as missing
            new WordTranslation { WordId = 3, Translation = "Straße walk" },
            new WordTranslation { WordId = 4, Translation = "buried" },
            new WordTranslation { WordId = 5, Translation = "leech card" },
            new WordTranslation { WordId = 6, Translation = "disabled examples" });
        // Word 7 & 8 have no WordTranslation row

        context.SrsPhrases.Add(new SrsPhrase { SrsPhraseId = 1, UserId = userId, WordId = 1, Sentence = "A sanção foi aplicada." });

        context.SrsCardReviews.AddRange(
            // 1: Learning due within 20m learn-ahead, tagged "verb,leech", flag 2, has saved example
            new SrsCardReview
            {
                SrsCardReviewId = 101, UserId = userId, WordId = 1,
                IsLearning = true, HasEverGraduated = false, LastReviewedAt = FixedNowUtc.AddHours(-1),
                NextReviewAt = FixedNowUtc.AddMinutes(15), CreatedAt = FixedNowUtc.AddDays(-8),
                Flag = 2, Tags = "verb,leech",
            },
            // 2: Learning due AFTER 20m learn-ahead -> NOT due, missing translation, no saved example
            new SrsCardReview
            {
                SrsCardReviewId = 102, UserId = userId, WordId = 2,
                IsLearning = true, HasEverGraduated = false, LastReviewedAt = FixedNowUtc.AddHours(-1),
                NextReviewAt = FixedNowUtc.AddMinutes(25), CreatedAt = FixedNowUtc.AddDays(-7),
                Tags = "adverb",
            },
            // 3: Review due today before tomorrowStart (legacy null Stability/Difficulty), translation matches "strasse"
            new SrsCardReview
            {
                SrsCardReviewId = 103, UserId = userId, WordId = 3,
                IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-2),
                NextReviewAt = tomorrowStart.AddMinutes(-1), CreatedAt = FixedNowUtc.AddDays(-6),
                Stability = null, Difficulty = null, Interval = 2,
            },
            // 4: Buried Review card (stage=review AND availability=buried)
            new SrsCardReview
            {
                SrsCardReviewId = 104, UserId = userId, WordId = 4,
                IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-1),
                NextReviewAt = FixedNowUtc.AddHours(-2), BuriedUntil = tomorrowStart,
                CreatedAt = FixedNowUtc.AddDays(-5), Flag = 1,
            },
            // 5: Suspended leech (SuspendReason=leech without tag)
            new SrsCardReview
            {
                SrsCardReviewId = 105, UserId = userId, WordId = 5,
                IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-3),
                NextReviewAt = FixedNowUtc.AddDays(-1), IsSuspended = true, SuspendReason = SrsSuspendReasons.Leech,
                CreatedAt = FixedNowUtc.AddDays(-4),
            },
            // 6: Examples turned off (must NOT match exampleState=none)
            new SrsCardReview
            {
                SrsCardReviewId = 106, UserId = userId, WordId = 6,
                IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-1),
                NextReviewAt = tomorrowStart.AddHours(1), ExampleSentenceDisabled = true,
                CreatedAt = FixedNowUtc.AddDays(-3),
            },
            // 7: Relearning card due now
            new SrsCardReview
            {
                SrsCardReviewId = 107, UserId = userId, WordId = 7,
                IsLearning = true, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddMinutes(-10),
                NextReviewAt = FixedNowUtc.AddMinutes(-1), CreatedAt = FixedNowUtc.AddDays(-2),
            },
            // 8: New card
            new SrsCardReview
            {
                SrsCardReviewId = 108, UserId = userId, WordId = 8,
                IsLearning = false, HasEverGraduated = false, LastReviewedAt = null,
                NextReviewAt = FixedNowUtc, CreatedAt = FixedNowUtc.AddDays(-1),
            },
            // 9: Other language
            new SrsCardReview { SrsCardReviewId = 109, UserId = userId, WordId = 9, NextReviewAt = FixedNowUtc },
            // 10: Other user
            new SrsCardReview { SrsCardReviewId = 110, UserId = otherUserId, WordId = 10, NextReviewAt = FixedNowUtc });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // 1. Accented search: "sancao" finds "sanção", isolated from user2 & language2
        var accentSearch = Unwrap(await controller.GetDeckCards(1, search: "sancao"));
        Assert.Equal([101], accentSearch.Items.Select(i => i.SrsCardReviewId));

        // Search translation: "strasse" finds "Straße walk"
        var strasseSearch = Unwrap(await controller.GetDeckCards(1, search: "strasse"));
        Assert.Equal(new[] { 102, 103 }, strasseSearch.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));

        // 2. Stage + availability separation: buried review card carries both labels
        var buriedReview = Unwrap(await controller.GetDeckCards(1, stage: "review", availability: "buried"));
        var buriedRow = Assert.Single(buriedReview.Items);
        Assert.Equal(104, buriedRow.SrsCardReviewId);
        Assert.Equal("review", buriedRow.Stage);
        Assert.True(buriedRow.IsBuried);
        Assert.False(buriedRow.IsDue);

        // 3. Due classification: 101 (learn-ahead 15m), 103 (< tomorrowStart), 107 (relearning due), 108 (new)
        // 102 is 25m out (>20m learn-ahead), 104 buried, 105 suspended, 106 due tomorrow
        var duePage = Unwrap(await controller.GetDeckCards(1, availability: "due"));
        Assert.Equal(new[] { 101, 103, 107, 108 }, duePage.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));
        Assert.Equal(4, duePage.DueCount);
        Assert.Equal(3, duePage.AvailableTodayCount); // 2 learning (101,107) + 1 review (cap 1); 1 new paused because due review fills SrsMaxReviews=1

        // 4. Exact tag matching ("verb" must not match "adverb") & multi-tag AND
        var verbOnly = Unwrap(await controller.GetDeckCards(1, tags: "VERB"));
        Assert.Equal([101], verbOnly.Items.Select(i => i.SrsCardReviewId));
        var multiTag = Unwrap(await controller.GetDeckCards(1, tags: "verb,leech"));
        Assert.Equal([101], multiTag.Items.Select(i => i.SrsCardReviewId));
        Assert.Equal(["adverb", "leech", "verb"], verbOnly.AvailableTags);

        // 5. Leech, suspended & has_saved filters + unflagged filter
        var leeches = Unwrap(await controller.GetDeckCards(1, leech: true));
        Assert.Equal(new[] { 101, 105 }, leeches.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));
        var suspended = Unwrap(await controller.GetDeckCards(1, availability: "suspended"));
        Assert.Equal([105], suspended.Items.Select(i => i.SrsCardReviewId));
        var hasSaved = Unwrap(await controller.GetDeckCards(1, exampleState: "has_saved"));
        Assert.Equal([101], hasSaved.Items.Select(i => i.SrsCardReviewId));
        var noFlag = Unwrap(await controller.GetDeckCards(1, flag: "none"));
        Assert.Equal(new[] { 102, 103, 105, 106, 107, 108 }, noFlag.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));

        // 6. Missing translation matches null, empty, and whitespace
        var missingTrans = Unwrap(await controller.GetDeckCards(1, missingTranslation: true));
        Assert.Equal(new[] { 102, 107, 108 }, missingTrans.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));

        // 7. Example state: "none" excludes ExampleSentenceDisabled (106) and has_saved (101)
        var noExample = Unwrap(await controller.GetDeckCards(1, exampleState: "none"));
        Assert.Equal(new[] { 102, 103, 104, 105, 107, 108 }, noExample.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));
        var disabledExample = Unwrap(await controller.GetDeckCards(1, exampleState: "disabled"));
        Assert.Equal([106], disabledExample.Items.Select(i => i.SrsCardReviewId));

        // 8. Flag filters
        var anyFlag = Unwrap(await controller.GetDeckCards(1, flag: "any"));
        Assert.Equal(new[] { 101, 104 }, anyFlag.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));
        var flagTwo = Unwrap(await controller.GetDeckCards(1, flag: "2"));
        Assert.Equal([101], flagTwo.Items.Select(i => i.SrsCardReviewId));

        // 9. Stable pagination across pages with card-ID tie-breaker
        var p1 = Unwrap(await controller.GetDeckCards(1, sortBy: "created_asc", page: 1, pageSize: 3));
        var p2 = Unwrap(await controller.GetDeckCards(1, sortBy: "created_asc", page: 2, pageSize: 3));
        var p3 = Unwrap(await controller.GetDeckCards(1, sortBy: "created_asc", page: 3, pageSize: 3));
        Assert.Equal(8, p1.TotalCount);
        Assert.Equal(3, p1.TotalPages);
        Assert.Equal(new[] { 101, 102, 103, 104, 105, 106, 107, 108 },
            p1.Items.Concat(p2.Items).Concat(p3.Items).Select(i => i.SrsCardReviewId).ToArray());

        // 10. Large out-of-range page safely returns empty without overflow & invalid language returns 404
        var overflow = Unwrap(await controller.GetDeckCards(1, page: 999_999_999, pageSize: 50));
        Assert.Empty(overflow.Items);
        Assert.Equal(8, overflow.TotalCount);
        Assert.IsType<NotFoundResult>((await controller.GetDeckCards(999)).Result);
    }

    [Fact]
    public async Task EditsUpdateReaderTranslation_PreserveSchedulingAndLogs_HandleConcurrencyAndTagDeltas()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "gato", Status = 2 });
        context.WordTranslations.Add(new WordTranslation { WordId = 1, Translation = "cat" });
        var dueAt = FixedNowUtc.AddDays(3);
        var card = new SrsCardReview
        {
            SrsCardReviewId = 50, UserId = userId, WordId = 1,
            HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-1),
            NextReviewAt = dueAt, Interval = 4, Stability = 4.5, Difficulty = 5.2,
            Repetitions = 3, Lapses = 1, Tags = "core,leech,temp_tag", Flag = 1,
        };
        context.SrsCardReviews.Add(card);
        context.SrsReviewLogs.Add(new SrsReviewLog
        {
            SrsReviewLogId = 1, UserId = userId, SrsCardReviewId = 50, Grade = 2,
            ReviewedAt = FixedNowUtc.AddDays(-1), OldInterval = 1, NewInterval = 4,
        });
        await context.SaveChangesAsync();

        var srs = CreateController(context, userId);
        var words = CreateWordsController(context, userId);

        // Edit translation & example -> updates Word.Translation in reader, preserves scheduling & logs
        var updated = Unwrap(await srs.UpdateCardContent(50, new SrsCardContentUpdateDto
        {
            Translation = "domestic cat",
            ExpectedTranslation = "cat",
            Example = new SrsCardExampleSelectionDto { Sentence = "El gato duerme." },
            ExpectedExample = new SrsCardExampleBaselineDto(null, false),
        }));
        Assert.Equal("domestic cat", updated.Translation);

        var wordDto = Unwrap(await words.GetWord(1));
        Assert.Equal("domestic cat", wordDto.Translation);

        // Concurrent stale translation fails with 409 Conflict
        var staleResult = await srs.UpdateCardContent(50, new SrsCardContentUpdateDto
        {
            Translation = "kitty",
            ExpectedTranslation = "cat",
        });
        Assert.IsType<ConflictObjectResult>(staleResult.Result);

        // Guarded tag delta preserves existing "leech" tag and rejects mixing with full tags
        Assert.IsType<BadRequestObjectResult>((await srs.UpdateCard(50, new SrsCardPatchDto
        {
            Tags = "a",
            AddTags = ["b"],
        })).Result);

        var patched = Unwrap(await srs.UpdateCard(50, new SrsCardPatchDto
        {
            Flag = 3,
            AddTags = ["animals", "CORE"], // CORE already exists -> preserved without duplicate
            RemoveTags = ["TEMP_TAG", "nonexistent"],
        }));
        Assert.Equal(3, patched.Flag);
        Assert.True(patched.IsLeech);
        Assert.Equal("core,leech,animals", patched.Tags);

        var reloaded = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 50);
        Assert.Equal(dueAt, reloaded.NextReviewAt);
        Assert.Equal(4, reloaded.Interval);
        Assert.Equal(4.5, reloaded.Stability);
        Assert.Equal(5.2, reloaded.Difficulty);
        Assert.Equal(3, reloaded.Repetitions);
        Assert.Equal(1, reloaded.Lapses);
        Assert.Equal(1, await context.SrsReviewLogs.CountAsync(l => l.SrsCardReviewId == 50));
    }

    [Fact]
    public async Task SuspendAndResume_RespectStatusDrivenRules_AndReviewRejectsSuspendedWithCode()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "manual", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "ignored", Status = SrsCardLifecycle.StatusIgnored },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "known", Status = SrsCardLifecycle.StatusKnown },
            new Word { WordId = 4, UserId = userId, LanguageId = 1, Term = "legacy", Status = 3 },
            new Word { WordId = 5, UserId = userId, LanguageId = 1, Term = "leech", Status = 2 },
            new Word { WordId = 6, UserId = userId, LanguageId = 1, Term = "kept_known", Status = SrsCardLifecycle.StatusKnown });
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, UserId = userId, WordId = 1, IsSuspended = false, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 2, UserId = userId, WordId = 2, IsSuspended = true, SuspendReason = SrsSuspendReasons.Ignored, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 3, UserId = userId, WordId = 3, IsSuspended = true, SuspendReason = SrsSuspendReasons.Known, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 4, UserId = userId, WordId = 4, IsSuspended = true, SuspendReason = null, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 5, UserId = userId, WordId = 5, IsSuspended = true, SuspendReason = SrsSuspendReasons.Leech, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 6, UserId = userId, WordId = 6, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual, NextReviewAt = FixedNowUtc });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // SuspendCard preserves existing leech SuspendReason
        Assert.IsType<OkObjectResult>((await controller.SuspendCard(5)).Result);
        Assert.Equal(SrsSuspendReasons.Leech, (await context.SrsCardReviews.FindAsync(5))!.SuspendReason);

        // Suspend active card via browser, then try submitting a review from another tab
        Assert.IsType<OkObjectResult>((await controller.SuspendCard(1)).Result);
        var reviewResult = await controller.SubmitReview(new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 2 });
        var conflict = Assert.IsType<ConflictObjectResult>(reviewResult.Result);
        Assert.Contains("card_suspended", conflict.Value?.ToString() ?? "");
        Assert.Equal(0, await context.SrsReviewLogs.CountAsync());

        // Resume manual, legacy null-reason, leech, and kept-Known (manual suspension) cards
        Assert.IsType<OkObjectResult>(await controller.UnsuspendCard(1));
        Assert.IsType<OkObjectResult>(await controller.UnsuspendCard(4));
        Assert.IsType<OkObjectResult>(await controller.UnsuspendCard(5));
        Assert.IsType<OkObjectResult>(await controller.UnsuspendCard(6));
        Assert.False((await context.SrsCardReviews.FindAsync(1))!.IsSuspended);
        Assert.False((await context.SrsCardReviews.FindAsync(4))!.IsSuspended);
        Assert.False((await context.SrsCardReviews.FindAsync(5))!.IsSuspended);
        Assert.False((await context.SrsCardReviews.FindAsync(6))!.IsSuspended);

        // Status-driven suspensions (Ignored & retired Known) refuse UnsuspendCard
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend,
        });
        await context.SaveChangesAsync();

        Assert.IsType<BadRequestObjectResult>(await controller.UnsuspendCard(2));
        Assert.IsType<BadRequestObjectResult>(await controller.UnsuspendCard(3));
        Assert.IsType<BadRequestObjectResult>((await controller.SuspendCard(2)).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.SuspendCard(3)).Result);

        // Cross-user isolation on single-card mutations returns 404
        var otherController = CreateController(context, Guid.NewGuid());
        Assert.IsType<NotFoundResult>((await otherController.UpdateCard(1, new SrsCardPatchDto { Flag = 2 })).Result);
        Assert.IsType<NotFoundResult>((await otherController.SuspendCard(1)).Result);
        Assert.IsType<NotFoundResult>(await otherController.UnsuspendCard(1));
        Assert.IsType<NotFoundResult>((await otherController.PreviewCardContent(1)).Result);
    }

    [Fact]
    public async Task PreviewCardContent_MatchesReviewMaskingForSegmentedProfile_IsReadOnly_AndHandlesTurnedOffAndMixed()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        var japanese = new Language { LanguageId = 1, Name = "Japanese", Code = "ja", ParserType = "mecab" };
        context.Languages.Add(japanese);
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsCardType = "mixed",
            SrsExampleSentenceDisplay = SrsExampleSentenceDisplay.Front,
        });
        context.SrsDeckSettings.Add(new SrsDeckSettings
        {
            UserId = userId,
            LanguageId = 1,
            ExampleSentenceDisplay = SrsExampleSentenceDisplay.Answer, // Deck override wins
        });

        var word = new Word { WordId = 10, UserId = userId, LanguageId = 1, Term = "食べ", Status = 2 };
        context.Words.Add(word);
        context.WordTranslations.Add(new WordTranslation { WordId = 10, Translation = "eat" });
        context.Texts.Add(new Text
        {
            TextId = 20,
            UserId = userId,
            LanguageId = 1,
            Title = "Story",
            Content = "猫は魚を食べます。",
            SegmentationProfile = JapaneseSegmenter.Profile,
        });
        context.SrsPhrases.Add(new SrsPhrase
        {
            SrsPhraseId = 30,
            UserId = userId,
            WordId = 10,
            TextId = 20,
            TextTitle = "Story",
            Sentence = "猫は魚を食べます。",
            CreatedAt = FixedNowUtc.AddDays(-1),
        });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 40,
            UserId = userId,
            WordId = 10,
            SelectedExamplePhraseId = 30,
            NextReviewAt = FixedNowUtc.AddHours(-1),
            CreatedAt = FixedNowUtc.AddDays(-2),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // 1. Saved card preview matches GetDueCards masking & deck ExampleSentenceDisplay override
        var due = Unwrap(await controller.GetDueCards(languageId: 1));
        var dueCard = Assert.Single(due);
        var savedPreview = Unwrap(await controller.PreviewCardContent(40));
        Assert.Equal("猫は魚を___ます。", savedPreview.ClozeSentence);
        Assert.Equal(dueCard.ClozeSentence, savedPreview.ClozeSentence);
        Assert.Equal("mixed", savedPreview.CardType);
        Assert.Equal(SrsExampleSentenceDisplay.Answer, savedPreview.ExampleSentenceDisplay);
        Assert.False(savedPreview.ExampleSentenceDisabled);
        Assert.False(savedPreview.FallsBackToTranslation);

        // 2. Draft example sourced from segmented text + AdditionalExamples updates cloze without persisting anything
        var manualPreview = Unwrap(await controller.PreviewCardContent(40, new SrsCardPreviewRequestDto
        {
            Translation = "consume",
            Example = new SrsCardExampleSelectionDto { Sentence = "犬も魚を食べます。", TextId = 20 },
            AdditionalExamples = [new SrsCardAdditionalExampleDto("鳥も魚を食べます。", 20)],
        }));
        Assert.Equal("consume", manualPreview.Translation);
        Assert.Equal("犬も魚を___ます。", manualPreview.ClozeSentence);
        Assert.Equal(3, manualPreview.Phrases.Count);
        Assert.Contains(manualPreview.Phrases, p => p.Sentence == "鳥も魚を食べます。");
        Assert.False(manualPreview.FallsBackToTranslation);

        // Selecting existing saved PhraseId works read-only too
        var phraseIdPreview = Unwrap(await controller.PreviewCardContent(40, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto { PhraseId = 30 },
        }));
        Assert.Equal(30, phraseIdPreview.PrimaryExamplePhraseId);
        Assert.Equal("猫は魚を___ます。", phraseIdPreview.ClozeSentence);

        // 3. Turned-off example keeps ExampleSentenceDisabled distinct from FallsBackToTranslation
        var disabledPreview = Unwrap(await controller.PreviewCardContent(40, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto(),
        }));
        Assert.True(disabledPreview.ExampleSentenceDisabled);
        Assert.False(disabledPreview.FallsBackToTranslation);
        Assert.Null(disabledPreview.ClozeSentence);

        // 4. Draft with no matching term returns 400
        var invalidDraft = await controller.PreviewCardContent(40, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto { Sentence = "犬が走る。" },
        });
        Assert.IsType<BadRequestObjectResult>(invalidDraft.Result);

        // 5. Fallback to translation when card has no saved phrase at all
        context.Words.Add(new Word { WordId = 11, UserId = userId, LanguageId = 1, Term = "犬", Status = 2 });
        context.SrsCardReviews.Add(new SrsCardReview { SrsCardReviewId = 41, UserId = userId, WordId = 11, NextReviewAt = FixedNowUtc });
        await context.SaveChangesAsync();
        var fallbackPreview = Unwrap(await controller.PreviewCardContent(41));
        Assert.False(fallbackPreview.ExampleSentenceDisabled);
        Assert.True(fallbackPreview.FallsBackToTranslation);
        Assert.Null(fallbackPreview.ClozeSentence);

        // Verify read-only: persisted rows untouched
        Assert.Equal(1, await context.SrsPhrases.CountAsync());
        Assert.Equal("eat", (await context.WordTranslations.SingleAsync(t => t.WordId == 10)).Translation);
        Assert.Equal(0, await context.SrsReviewLogs.CountAsync());
        Assert.Equal(0, await context.SrsDeckStudyEntries.CountAsync());
    }

    [Fact]
    public async Task UnsuspendAndSuspend_RespectSrsKnownCardActionSetting()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Keep,
        });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "saber", Status = SrsCardLifecycle.StatusKnown },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "conocer", Status = SrsCardLifecycle.StatusKnown });
        context.SrsCardReviews.AddRange(
            new SrsCardReview
            {
                SrsCardReviewId = 1, UserId = userId, WordId = 1,
                IsSuspended = true, SuspendReason = SrsSuspendReasons.Known, NextReviewAt = FixedNowUtc,
            },
            new SrsCardReview
            {
                SrsCardReviewId = 2, UserId = userId, WordId = 2,
                IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual, NextReviewAt = FixedNowUtc,
            });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // Under "keep", even a card with SuspendReason == Known can be unsuspended, and SuspendCard treats it as already suspended.
        Assert.IsType<OkObjectResult>((await controller.SuspendCard(1)).Result);
        Assert.IsType<OkObjectResult>(await controller.UnsuspendCard(1));
        var card1 = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 1);
        Assert.False(card1.IsSuspended);
        Assert.Null(card1.SuspendReason);

        // Switching setting to "suspend" rejects resuming a Known word even if SuspendReason == Manual.
        var settings = await context.UserSettings.SingleAsync(s => s.UserId == userId);
        settings.SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend;
        await context.SaveChangesAsync();

        Assert.IsType<BadRequestObjectResult>(await controller.UnsuspendCard(2));
        Assert.IsType<BadRequestObjectResult>((await controller.SuspendCard(2)).Result);
        var card2 = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 2);
        Assert.True(card2.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Manual, card2.SuspendReason);
    }

    [Fact]
    public void SrsTagHelpers_ValidatesRawCountLimits_AndHandlesNullOrOverlappingDeltas()
    {
        Assert.False(SrsTagHelpers.TryValidateTagEdits(["valid", ""], out _, out _));
        Assert.False(SrsTagHelpers.TryValidateTagEdits(["valid", "   "], out _, out _));
        Assert.False(SrsTagHelpers.TryValidateTagEdits([new string('a', SrsTagHelpers.MaxTagLength + 1)], out _, out _));
        Assert.False(SrsTagHelpers.TryValidateTagEdits(["a,b"], out _, out _));
        Assert.False(SrsTagHelpers.TryValidateTagEdits(["bad\ntag"], out _, out _));
        Assert.False(SrsTagHelpers.TryValidateTagEdits(["bad\0tag"], out _, out _));

        var fiftyUnique = Enumerable.Range(1, SrsTagHelpers.MaxTagEditsPerRequest).Select(i => $"tag_{i}").ToList();
        Assert.True(SrsTagHelpers.TryValidateTagEdits(fiftyUnique, out var normalized50, out var error50));
        Assert.Null(error50);
        Assert.Equal(SrsTagHelpers.MaxTagEditsPerRequest, normalized50.Count);

        // 51 raw items fail even if all are duplicates.
        var fiftyOneDuplicates = Enumerable.Repeat("dup", SrsTagHelpers.MaxTagEditsPerRequest + 1).ToList();
        Assert.False(SrsTagHelpers.TryValidateTagEdits(fiftyOneDuplicates, out _, out _));

        // ApplyDelta safely ignores null/empty removeTags and processes remove before add on overlapping tags.
        var updated = SrsTagHelpers.ApplyDelta("Core,leech", ["core", "new"], [null!, "  ", "CORE"]);
        Assert.Equal("leech,core,new", updated);
    }

    [Fact]
    public async Task UpdateCard_LegacyTags_RejectsInvalidTags_AndClearsOnEmpty()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "casa", Status = 2 });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 10, UserId = userId, WordId = 1, Tags = "noun,leech", Flag = 1, NextReviewAt = FixedNowUtc,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        Assert.IsType<BadRequestObjectResult>((await controller.UpdateCard(10, new SrsCardPatchDto
        {
            Tags = new string('x', SrsTagHelpers.MaxTagLength + 1),
        })).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.UpdateCard(10, new SrsCardPatchDto
        {
            Tags = "valid,bad\ntag",
        })).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.UpdateCard(10, new SrsCardPatchDto
        {
            Tags = string.Join(",", Enumerable.Repeat("dup", SrsTagHelpers.MaxTagEditsPerRequest + 1)),
        })).Result);

        // Persisted tags unchanged after validation failures.
        Assert.Equal("noun,leech", (await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 10)).Tags);

        // Valid replacement normalizes and empty clears to null.
        var replaced = Unwrap(await controller.UpdateCard(10, new SrsCardPatchDto { Tags = " Alpha , beta , ALPHA " }));
        Assert.Equal("Alpha,beta", replaced.Tags);
        Assert.False(replaced.IsLeech);

        var cleared = Unwrap(await controller.UpdateCard(10, new SrsCardPatchDto { Tags = "" }));
        Assert.Null(cleared.Tags);
        Assert.False(cleared.IsLeech);
        Assert.Null((await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 10)).Tags);
    }

    [Fact]
    public async Task GetDeckCards_MatchesLegacyWhitespaceAndTabPaddedTags()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "uno", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "dos", Status = 2 },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "tres", Status = 2 });
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, UserId = userId, WordId = 1, Tags = "verb,  leech", NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 2, UserId = userId, WordId = 2, Tags = "verb,\tleech", NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 3, UserId = userId, WordId = 3, Tags = "  verb \r\n,\t noun  ", NextReviewAt = FixedNowUtc });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        var byTag = Unwrap(await controller.GetDeckCards(1, tags: "leech"));
        Assert.Equal(new[] { 1, 2 }, byTag.Items.Select(i => i.SrsCardReviewId).OrderBy(id => id));

        var byLeech = Unwrap(await controller.GetDeckCards(1, leech: true));
        Assert.Equal(new[] { 1, 2 }, byLeech.Items.Select(i => i.SrsCardReviewId).OrderBy(id => id));

        var byMultiple = Unwrap(await controller.GetDeckCards(1, tags: "verb,noun"));
        Assert.Equal([3], byMultiple.Items.Select(i => i.SrsCardReviewId));
    }

    [Fact]
    public async Task SubmitReview_ReturnsConflictWithCardBuriedCode_WhenCardIsBuried()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "enterrado", Status = 2 });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 1,
            UserId = userId,
            WordId = 1,
            NextReviewAt = FixedNowUtc.AddHours(-1),
            BuriedUntil = FixedNowUtc.AddHours(8),
        });
        await context.SaveChangesAsync();

        var result = await CreateController(context, userId).SubmitReview(new SrsReviewSubmitDto
        {
            SrsCardReviewId = 1,
            Grade = 2,
        });

        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("card_buried", conflict.Value?.ToString() ?? "");
        Assert.Equal(0, await context.SrsReviewLogs.CountAsync());
    }

    [Fact]
    public async Task PreviewCardContent_RejectsCrossUserOrWrongLanguageSources_AndInvalidExampleCombinations()
    {
        await using var context = CreateContext();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        context.Languages.AddRange(
            new Language { LanguageId = 1, Name = "Spanish", Code = "es" },
            new Language { LanguageId = 2, Name = "French", Code = "fr" });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userA, LanguageId = 1, Term = "gato", Status = 2 },
            new Word { WordId = 2, UserId = userB, LanguageId = 1, Term = "perro", Status = 2 });
        context.Texts.AddRange(
            new Text { TextId = 10, UserId = userA, LanguageId = 2, Title = "WrongLang", Content = "gato" },
            new Text { TextId = 11, UserId = userB, LanguageId = 1, Title = "OtherUser", Content = "gato" });
        context.SrsPhrases.Add(new SrsPhrase
        {
            SrsPhraseId = 20, UserId = userB, WordId = 2, Sentence = "El perro corre.", CreatedAt = FixedNowUtc,
        });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 30, UserId = userA, WordId = 1, NextReviewAt = FixedNowUtc,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userA);

        // Wrong-language TextId -> 404
        Assert.IsType<NotFoundObjectResult>((await controller.PreviewCardContent(30, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto { Sentence = "El gato duerme.", TextId = 10 },
        })).Result);

        // Cross-user TextId -> 404
        Assert.IsType<NotFoundObjectResult>((await controller.PreviewCardContent(30, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto { Sentence = "El gato duerme.", TextId = 11 },
        })).Result);

        // Cross-user PhraseId -> 404
        Assert.IsType<NotFoundObjectResult>((await controller.PreviewCardContent(30, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto { PhraseId = 20 },
        })).Result);

        // AdditionalExamples without Example -> 400
        Assert.IsType<BadRequestObjectResult>((await controller.PreviewCardContent(30, new SrsCardPreviewRequestDto
        {
            AdditionalExamples = [new SrsCardAdditionalExampleDto("El gato salta.")],
        })).Result);

        // PhraseId + Sentence together -> 400
        Assert.IsType<BadRequestObjectResult>((await controller.PreviewCardContent(30, new SrsCardPreviewRequestDto
        {
            Example = new SrsCardExampleSelectionDto { PhraseId = 20, Sentence = "El gato duerme." },
        })).Result);

        // Default "translation" cardType never reports FallsBackToTranslation even without an example.
        var translationModePreview = Unwrap(await controller.PreviewCardContent(30));
        Assert.Equal("translation", translationModePreview.CardType);
        Assert.False(translationModePreview.FallsBackToTranslation);
    }
}
