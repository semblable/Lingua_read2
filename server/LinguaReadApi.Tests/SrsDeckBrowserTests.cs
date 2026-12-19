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

    [Theory]
    [InlineData(false, 6, 2, SrsSuspendReasons.Ignored, null, SrsCardLifecycle.KnownAction.Keep)]
    [InlineData(false, 2, 6, null, SrsSuspendReasons.Ignored, SrsCardLifecycle.KnownAction.Keep)]
    [InlineData(false, 2, 6, SrsSuspendReasons.Manual, SrsSuspendReasons.Manual, SrsCardLifecycle.KnownAction.Keep)]
    [InlineData(true, 6, 2, SrsSuspendReasons.Ignored, null, SrsCardLifecycle.KnownAction.Keep)]
    [InlineData(true, 2, 6, null, SrsSuspendReasons.Ignored, SrsCardLifecycle.KnownAction.Keep)]
    [InlineData(true, 2, 6, SrsSuspendReasons.Leech, SrsSuspendReasons.Leech, SrsCardLifecycle.KnownAction.Keep)]
    [InlineData(false, 2, 5, null, SrsSuspendReasons.Known, SrsCardLifecycle.KnownAction.Suspend)]
    [InlineData(true, 5, 2, SrsSuspendReasons.Known, null, SrsCardLifecycle.KnownAction.Suspend)]
    public async Task RestoreAndUndoRemoval_ReconcileSuspensionAfterWordEdit(
        bool undoRemoval, int initialStatus, int editedStatus, string? initialReason, string? restoredReason, string knownCardAction)
    {
        using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings { UserId = userId, SrsKnownCardAction = knownCardAction });
        var word = new Word { UserId = userId, LanguageId = 1, Term = "casa", Status = initialStatus };
        var card = new SrsCardReview
        {
            UserId = userId, Word = word, CreatedAt = FixedNowUtc, NextReviewAt = FixedNowUtc,
            IsSuspended = initialReason != null, SuspendReason = initialReason,
        };
        context.SrsCardReviews.Add(card);
        await context.SaveChangesAsync();
        var decks = CreateController(context, userId);
        var words = CreateWordsController(context, userId);

        var removed = Unwrap(await decks.BulkUpdateDeckCards(1, new()
        {
            OperationId = "remove", Action = "remove", CardIds = [card.SrsCardReviewId],
        }));
        Assert.Equal(1, removed.AffectedCount);
        Assert.IsType<NoContentResult>(await words.UpdateWord(word.WordId, new UpdateWordDto { Status = editedStatus }));
        Assert.True(card.IsRemoved);
        Assert.Equal(initialReason, card.SuspendReason);
        Assert.Empty(Unwrap(await decks.GetDueCards(languageId: 1)));

        if (undoRemoval)
        {
            var undone = Unwrap(await decks.UndoBulkDeckCards(1, "remove"));
            Assert.Equal(1, undone.UndoneCount);
        }
        else
        {
            var restored = Unwrap(await decks.BulkUpdateDeckCards(1, new()
            {
                OperationId = "restore", Action = "restore", CardIds = [card.SrsCardReviewId],
            }));
            Assert.Equal(1, restored.AffectedCount);
        }

        var info = Unwrap(await decks.GetCardInfo(card.SrsCardReviewId));
        Assert.False(info.IsRemoved);
        Assert.Equal(editedStatus, info.WordStatus);
        Assert.Equal(restoredReason, info.SuspendReason);
        Assert.Equal(restoredReason != null, info.IsSuspended);
        var dueIds = Unwrap(await decks.GetDueCards(languageId: 1)).Select(c => c.SrsCardReviewId);
        Assert.Equal(restoredReason == null ? [card.SrsCardReviewId] : Array.Empty<int>(), dueIds);
    }

    [Fact]
    public async Task ScheduleRepair_PreservesHistoryAndBudget_AndRejectsStaleReviewsAndUndo()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "learner" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings { UserId = userId, SrsDayStartHour = 4 });
        context.Words.Add(new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "lago", Status = 1 });
        var card = new SrsCardReview { SrsCardReviewId = 10, UserId = userId, WordId = 1, NextReviewAt = FixedNowUtc };
        context.SrsCardReviews.Add(card);
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);
        var initialReview = new SrsReviewSubmitDto { SrsCardReviewId = 10, Grade = 3, ClientEventId = "initial" };
        var originalLogId = Unwrap(await controller.SubmitReview(initialReview)).SrsReviewLogId;
        var originalToday = Unwrap(await controller.GetStats(languageId: 1));
        Assert.Equal(1, originalToday.ReviewedToday);
        var memory = card.Stability;
        var originalDate = card.NextReviewAt;
        var dueDateRepair = new SrsScheduleRepairDto
        {
            Action = "set_due_date",
            DueDate = new DateOnly(2026, 11, 16),
            DueTimezoneOffsetMinutes = 60,
            ExpectedLatestReviewLogId = originalLogId,
            ExpectedNextReviewAt = originalDate,
            ExpectedLastReviewedAt = card.LastReviewedAt,
        };
        dueDateRepair.ExpectedLatestReviewLogId = null;
        Assert.IsType<ConflictObjectResult>((await controller.RepairCardSchedule(10, dueDateRepair)).Result);
        dueDateRepair.ExpectedLatestReviewLogId = originalLogId;
        var rescheduled = Unwrap(await controller.RepairCardSchedule(10, dueDateRepair, timezoneOffsetMinutes: 120));
        Assert.Equal(1, rescheduled.SchedulingRevision);
        Assert.Equal(new DateTime(2026, 11, 16, 3, 0, 0, DateTimeKind.Utc), card.NextReviewAt);
        Assert.Equal(memory, card.Stability);
        Assert.IsType<ConflictObjectResult>((await controller.RepairCardSchedule(10, dueDateRepair)).Result);
        Assert.Equal(originalLogId, Unwrap(await controller.SubmitReview(initialReview)).SrsReviewLogId);
        Assert.IsType<ConflictObjectResult>(await controller.UndoLastReview(new SrsUndoDto { SrsReviewLogId = originalLogId }));

        var originalWordStatus = rescheduled.WordStatus;
        var reset = Unwrap(await controller.RepairCardSchedule(10, new SrsScheduleRepairDto
        {
            Action = "reset_to_new",
            ExpectedSchedulingRevision = 1,
            ExpectedLatestReviewLogId = originalLogId,
            ExpectedNextReviewAt = card.NextReviewAt,
            ExpectedLastReviewedAt = card.LastReviewedAt,
        }));
        Assert.Equal(2, reset.SchedulingRevision);
        Assert.Equal("new", reset.State);
        Assert.Equal(FixedNowUtc, reset.NextReviewAt);
        Assert.Null(reset.Stability);
        Assert.Equal(originalWordStatus, reset.WordStatus);
        Assert.Single(reset.History);
        Assert.Single(await context.SrsDeckStudyEntries.ToListAsync());
        var resetToday = Unwrap(await controller.GetStats(languageId: 1));
        Assert.Equal(originalToday.ReviewedToday, resetToday.ReviewedToday);
        Assert.Equal(originalToday.StudiedNewCardsToday, resetToday.StudiedNewCardsToday);

        var queuedBeforeReset = new SrsReviewSubmitDto { SrsCardReviewId = 10, Grade = 2, SchedulingRevision = 1 };
        Assert.IsType<ConflictObjectResult>((await controller.SubmitReview(queuedBeforeReset)).Result);
        Assert.Single(await context.SrsReviewLogs.ToListAsync());
        queuedBeforeReset.SchedulingRevision = 2;
        Unwrap(await controller.SubmitReview(queuedBeforeReset));
        Assert.Equal(2, await context.SrsReviewLogs.CountAsync());
        Assert.Single(await context.SrsDeckStudyEntries.ToListAsync());
        Assert.Equal(1, Unwrap(await controller.GetStats(languageId: 1)).ReviewedToday);
    }

    [Fact]
    public async Task RepairedSpringForwardDueDates_AgreeAcrossReviewDeckFiltersForecastAndSimulator()
    {
        await using var context = CreateContext();
        var now = new DateTime(2027, 3, 27, 11, 0, 0, DateTimeKind.Utc);
        var clock = new FakeTimeProvider(now);
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "learner" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings { UserId = userId, SrsDayStartHour = 4 });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "casa", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "lago", Status = 1 });
        var reviewed = new SrsCardReview
        {
            SrsCardReviewId = 1, WordId = 1, UserId = userId, NextReviewAt = now, CreatedAt = now.AddDays(-5),
            LastReviewedAt = now.AddDays(-2), HasEverGraduated = true, Interval = 2, Stability = 2.5, Difficulty = 4,
        };
        var fresh = new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, NextReviewAt = now, CreatedAt = now };
        context.SrsCardReviews.AddRange(reviewed, fresh);
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId, clock);
        controller.Request.QueryString = QueryString.Create("timeZoneId", "Europe/Warsaw");
        var rollover = new DateTime(2027, 3, 28, 2, 0, 0, DateTimeKind.Utc);
        foreach (var card in new[] { reviewed, fresh })
        {
            var result = Unwrap(await controller.RepairCardSchedule(card.SrsCardReviewId, new()
            {
                Action = "set_due_date", DueDate = new DateOnly(2027, 3, 28),
                ExpectedNextReviewAt = card.NextReviewAt, ExpectedLastReviewedAt = card.LastReviewedAt,
            }, timezoneOffsetMinutes: 60));
            Assert.Equal(rollover, result.NextReviewAt);
        }

        Assert.Empty(Unwrap(await controller.GetDueCards(languageId: 1, timezoneOffsetMinutes: 60)));
        Assert.Equal(0, Unwrap(await controller.GetStats(languageId: 1, timezoneOffsetMinutes: 60)).DueCount);
        Assert.Equal(0, Assert.Single(Unwrap(await controller.GetDecks(timezoneOffsetMinutes: 60))).DueCount);
        Assert.Empty(Unwrap(await controller.GetDeckCards(1, availability: "due", timezoneOffsetMinutes: 60)).Items);
        Assert.Empty(Unwrap(await controller.GetPracticeCards(1, new() { Filters = new(Availability: "due") }, 60)).Cards);
        var forecast = Unwrap(await controller.GetForecast(1, days: 2, timezoneOffsetMinutes: 60));
        Assert.Equal(new[] { 0, 1 }, forecast.Select(day => day.Count));
        var sim = Unwrap(await controller.SimulateWorkload(new()
        {
            LanguageId = 1, Days = 2, NewCardsPerDay = 1, MaxReviewsPerDay = 10,
            UnlimitedNewCards = false, TimezoneOffsetMinutes = 60,
        }));
        Assert.Equal(new[] { 0, 1 }, sim.DailyProjection.Select(day => day.Reviews));
        Assert.Equal(new[] { 0, 1 }, sim.DailyProjection.Select(day => day.NewCards));

        clock.SetUtcNow(rollover.AddSeconds(-1));
        Assert.Empty(Unwrap(await controller.GetDueCards(languageId: 1, timezoneOffsetMinutes: 120)));
        clock.SetUtcNow(rollover);
        Assert.Equal(2, Unwrap(await controller.GetDueCards(languageId: 1, timezoneOffsetMinutes: 120)).Count);
    }

    [Fact]
    public async Task NamedDeck_MoveAndUndoPreserveSchedule_AndReviewUsesLanguageLimits()
    {
        await using var context = CreateContext();
        var userId = await SeedFollowupDeck(context);
        var controller = CreateController(context, userId);
        var named = Unwrap(await controller.CreateNamedDeck(1, new() { Name = "Travel" }));
        var otherUser = Guid.NewGuid();
        context.Users.Add(new User { Id = otherUser, UserName = "another" });
        await context.SaveChangesAsync();
        var foreign = Unwrap(await CreateController(context, otherUser).CreateNamedDeck(1, new() { Name = "Travel" }));
        var card = await context.SrsCardReviews.FindAsync(1);
        var next = card!.NextReviewAt;

        var move = new SrsBulkCardActionRequestDto { Action = "move", CardIds = [1], OperationId = "move", DestinationDeckId = named.DeckId };
        Assert.Equal(1, Unwrap(await controller.BulkUpdateDeckCards(1, move)).AffectedCount);
        Assert.True(Unwrap(await controller.BulkUpdateDeckCards(1, move)).Replayed);
        Assert.IsType<NotFoundObjectResult>((await controller.BulkUpdateDeckCards(1,
            new() { Action = "move", CardIds = [1], OperationId = "foreign", DestinationDeckId = foreign.DeckId })).Result);
        var scoped = Unwrap(await controller.GetDeckCards(1, deckId: named.DeckId));
        Assert.Equal(1, scoped.TotalCount);
        Assert.Equal(named.DeckId, Assert.Single(scoped.Items).DeckId);
        Assert.Equal(1, Assert.Single(Unwrap(await controller.GetDueCards(languageId: 1, deckId: named.DeckId))).SrsCardReviewId);
        Assert.DoesNotContain(Unwrap(await controller.GetDueCards(languageId: 1, deckId: 0)), row => row.SrsCardReviewId == 1);
        Assert.Equal(next, card.NextReviewAt);

        Assert.Equal(1, Unwrap(await controller.UndoBulkDeckCards(1, "move")).UndoneCount);
        Assert.Null(card.NamedDeckId);
        move.OperationId = "another-move";
        Unwrap(await controller.BulkUpdateDeckCards(1, move));
        var search = Unwrap(await controller.SaveDeckSearch(1, new() { Name = "Travel words", DeckId = named.DeckId }));
        Assert.True(search.SearchId > 0);
        Assert.IsType<NoContentResult>(await controller.DeleteNamedDeck(1, named.DeckId));
        Assert.Null(card.NamedDeckId);
        Assert.Empty(Unwrap(await controller.GetSavedDeckSearches(1)));
        Assert.Equal(next, card.NextReviewAt);
        Assert.Equal(1, await context.SrsCardReviews.CountAsync(row => row.SrsCardReviewId == 1));
    }

    [Fact]
    public async Task SavedSearchAndExactClozeFilterUseCurrentResults_AndPracticeLeavesStudyStateAlone()
    {
        await using var context = CreateContext();
        var userId = await SeedFollowupDeck(context);
        var controller = CreateController(context, userId);
        var filters = new SrsDeckSearchFilters(ExampleState: "no_usable_cloze", SortBy: "term_asc");
        var saved = Unwrap(await controller.SaveDeckSearch(1, new() { Name = "Needs a cloze", Filters = filters }));
        Assert.Equal(filters, Assert.Single(Unwrap(await controller.GetSavedDeckSearches(1))).Filters);
        var firstPage = Unwrap(await controller.GetDeckCards(1, exampleState: saved.Filters.ExampleState, sortBy: "term_asc", pageSize: 1));
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Equal("lago", Assert.Single(firstPage.Items).Term);
        var secondPage = Unwrap(await controller.GetDeckCards(1, exampleState: filters.ExampleState, sortBy: "term_asc", pageSize: 1, page: 2));
        Assert.Equal("sol", Assert.Single(secondPage.Items).Term);

        var futureCard = await context.SrsCardReviews.FindAsync(2);
        var due = futureCard!.NextReviewAt;
        var practice = Unwrap(await controller.GetPracticeCards(1, new() { Filters = filters }));
        Assert.Equal(2, Assert.Single(practice.Cards).SrsCardReviewId);
        Assert.Equal(due, futureCard.NextReviewAt);
        Assert.Null(futureCard.Stability);
        Assert.Empty(await context.SrsReviewLogs.ToListAsync());
        Assert.Empty(await context.SrsDeckStudyEntries.ToListAsync());

        context.SrsPhrases.Add(new SrsPhrase { UserId = userId, WordId = 2, Sentence = "El lago es enorme." });
        await context.SaveChangesAsync();
        Assert.Empty(Unwrap(await controller.GetPracticeCards(1, new() { Filters = saved.Filters })).Cards);
    }

    [Fact]
    public async Task PortableDeck_RoundTripsExamplesAndOptionalProgress_WithoutReplacingOrDoubleImporting()
    {
        await using var context = CreateContext();
        var source = await SeedFollowupDeck(context);
        var receiver = Guid.NewGuid();
        var newCardsOnly = Guid.NewGuid();
        context.Users.AddRange(new User { Id = receiver, UserName = "receives" }, new User { Id = newCardsOnly, UserName = "new" });
        await context.SaveChangesAsync();
        var origin = CreateController(context, source);
        Unwrap(await origin.SubmitReview(new() { SrsCardReviewId = 1, Grade = 3 }));
        var sourceCard = (await context.SrsCardReviews.FindAsync(1))!;
        var package = Unwrap(await origin.ExportDeck(1, includeProgress: true));
        Assert.Equal(1, package.Version);
        Assert.All(Unwrap(await origin.ExportDeck(1)).Cards, card => Assert.Null(card.Progress));
        var target = CreateController(context, receiver);
        var named = Unwrap(await target.CreateNamedDeck(1, new() { Name = "Imported" }));
        var payload = new SrsPortableImportDto { Package = package, DeckId = named.DeckId, RestoreProgress = true };
        var supportedProgress = package.Cards[0].Progress;
        package.Cards[0].Progress = new SrsPortableProgressDto
        {
            CreatedAt = FixedNowUtc, DueAt = FixedNowUtc, IsLearning = true, HasGraduated = true,
        };
        Assert.IsType<BadRequestObjectResult>((await target.PreviewDeckImport(1, payload)).Result);
        package.Cards[0].Progress = supportedProgress;
        Assert.Equal(4, Unwrap(await target.PreviewDeckImport(1, payload)).Additions);
        Assert.Empty(await context.SrsCardReviews.Where(card => card.UserId == receiver).ToListAsync());
        Assert.Equal(4, Unwrap(await target.ImportDeck(1, payload)).Additions);
        Assert.Equal(0, Unwrap(await target.ImportDeck(1, payload)).Additions);
        var movedCard = await context.SrsCardReviews.Include(card => card.Word)
            .SingleAsync(card => card.UserId == receiver && card.Word.Term == "casa");
        Assert.Equal(named.DeckId, movedCard.NamedDeckId);
        Assert.Equal(sourceCard.NextReviewAt, movedCard.NextReviewAt);
        Assert.Equal(sourceCard.Stability, movedCard.Stability);
        Assert.True((await context.SrsReviewLogs.SingleAsync(log => log.UserId == receiver)).IsImported);
        Assert.Empty(await context.SrsDeckStudyEntries.Where(entry => entry.UserId == receiver).ToListAsync());
        Assert.Contains(await context.SrsPhrases.Where(phrase => phrase.UserId == receiver).ToListAsync(), phrase => phrase.Sentence.Contains("casa"));

        var noProgress = Unwrap(await CreateController(context, newCardsOnly).ImportDeck(1, new() { Package = package }));
        Assert.Equal(4, noProgress.Additions);
        Assert.All(await context.SrsCardReviews.Where(card => card.UserId == newCardsOnly).ToListAsync(),
            card => Assert.Null(card.LastReviewedAt));
        Assert.Empty(await context.SrsReviewLogs.Where(log => log.UserId == newCardsOnly).ToListAsync());
    }

    [Fact]
    public async Task PortableDeck_FillsMissingDefinitionsWhileKeepingSavedDefinitions()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId });
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        var unseen = new Word { UserId = userId, LanguageId = 1, Term = "casa", Status = 0 };
        var blank = new Word { UserId = userId, LanguageId = 1, Term = "lago", Status = 2,
            Translation = new WordTranslation { Translation = " " } };
        var defined = new Word { UserId = userId, LanguageId = 1, Term = "sol", Status = 3,
            Translation = new WordTranslation { Translation = "saved definition" } };
        context.Words.AddRange(unseen, blank, defined);
        await context.SaveChangesAsync();

        var request = new SrsPortableImportDto { Package = new()
        {
            Version = 1, LanguageCode = "es",
            Cards =
            [
                new() { Term = "casa", SourceId = new string('A', 64), Translation = "house" },
                new() { Term = "lago", SourceId = new string('B', 64), Translation = "lake" },
                new() { Term = "sol", SourceId = new string('C', 64), Translation = "sun" },
            ],
        } };
        var controller = CreateController(context, userId);
        Assert.Equal(3, Unwrap(await controller.PreviewDeckImport(1, request)).Additions);
        Assert.Null(unseen.Translation);
        Assert.Equal(3, Unwrap(await controller.ImportDeck(1, request)).Additions);
        Assert.Equal(0, Unwrap(await controller.ImportDeck(1, request)).Additions);
        Assert.NotNull(unseen.Translation);
        Assert.Equal("house", unseen.Translation.Translation);
        Assert.Equal(1, unseen.Status);
        Assert.Equal(unseen.LastStatusEditedAt, unseen.LastTranslationEditedAt);
        Assert.Equal("lake", blank.Translation.Translation);
        Assert.Equal(2, blank.Status);
        Assert.NotNull(blank.LastTranslationEditedAt);
        Assert.Equal("saved definition", defined.Translation.Translation);
        Assert.Null(defined.LastTranslationEditedAt);
    }

    private static async Task<Guid> SeedFollowupDeck(AppDbContext context)
    {
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "learner" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings { UserId = userId, SrsMaxNewCards = 1, SrsCardType = "cloze" });
        string[] terms = ["casa", "lago", "sol", "árbol"];
        for (int i = 0; i < terms.Length; i++)
        {
            context.Words.Add(new Word { WordId = i + 1, UserId = userId, LanguageId = 1, Term = terms[i], Status = 1 });
            context.SrsCardReviews.Add(new SrsCardReview
            {
                SrsCardReviewId = i + 1, UserId = userId, WordId = i + 1,
                CreatedAt = FixedNowUtc.AddDays(-1), NextReviewAt = i == 1 ? FixedNowUtc.AddDays(10) : FixedNowUtc,
                IsSuspended = i == 2, ExampleSentenceDisabled = i == 3,
            });
        }
        context.SrsPhrases.AddRange(new SrsPhrase { UserId = userId, WordId = 1, Sentence = "La casa es bonita." },
            new SrsPhrase { UserId = userId, WordId = 2, Sentence = "Ella camina." });
        await context.SaveChangesAsync();
        return userId;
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
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "conocer", Status = SrsCardLifecycle.StatusKnown },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "entender", Status = SrsCardLifecycle.StatusKnown },
            new Word { WordId = 4, UserId = userId, LanguageId = 1, Term = "comprender", Status = SrsCardLifecycle.StatusKnown },
            new Word { WordId = 5, UserId = userId, LanguageId = 1, Term = "aprender", Status = 2 },
            new Word { WordId = 6, UserId = userId, LanguageId = 1, Term = "recordar", Status = SrsCardLifecycle.StatusKnown });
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
            },
            new SrsCardReview
            {
                SrsCardReviewId = 3, UserId = userId, WordId = 3,
                IsSuspended = false, NextReviewAt = FixedNowUtc,
            },
            new SrsCardReview
            {
                SrsCardReviewId = 4, UserId = userId, WordId = 4,
                IsSuspended = false, NextReviewAt = FixedNowUtc,
            },
            new SrsCardReview
            {
                SrsCardReviewId = 5, UserId = userId, WordId = 5,
                IsSuspended = false, NextReviewAt = FixedNowUtc,
            },
            new SrsCardReview
            {
                SrsCardReviewId = 6, UserId = userId, WordId = 6,
                IsSuspended = false, NextReviewAt = FixedNowUtc,
            });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // Under "keep", even a card with SuspendReason == Known can be unsuspended, and SuspendCard treats it as already suspended.
        Assert.IsType<OkObjectResult>((await controller.SuspendCard(1)).Result);
        Assert.IsType<OkObjectResult>(await controller.UnsuspendCard(1));
        var card1 = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 1);
        Assert.False(card1.IsSuspended);
        Assert.Null(card1.SuspendReason);

        // Switching setting to "suspend" rejects resuming a Known word or suspending an already-suspended Known word,
        // while retiring active Known cards as SuspendReason.Known.
        var settings = await context.UserSettings.SingleAsync(s => s.UserId == userId);
        settings.SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend;
        await context.SaveChangesAsync();

        Assert.IsType<BadRequestObjectResult>(await controller.UnsuspendCard(2));
        Assert.IsType<BadRequestObjectResult>((await controller.SuspendCard(2)).Result);
        var card2 = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 2);
        Assert.True(card2.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Manual, card2.SuspendReason);

        Assert.IsType<OkObjectResult>((await controller.SuspendCard(3)).Result);
        var card3 = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 3);
        Assert.True(card3.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Known, card3.SuspendReason);

        var bulkKnownSuspend = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-suspend-active-known",
            Action = "suspend",
            CardIds = [2, 4],
        }));
        Assert.Equal([4], bulkKnownSuspend.AffectedCardIds);
        Assert.False(bulkKnownSuspend.CanUndo);
        var skippedKnown = Assert.Single(bulkKnownSuspend.Skipped);
        Assert.Equal(2, skippedKnown.SrsCardReviewId);
        Assert.Equal("status_suspended", skippedKnown.Reason);
        var card4 = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 4);
        Assert.True(card4.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Known, card4.SuspendReason);

        // Mixed bulk suspend (Learning card 5 + active Known card 6): CanUndo is true, Undo reverts card 5 and reports known_retired on card 6.
        var mixedSuspend = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-suspend-mixed-known",
            Action = "suspend",
            CardIds = [5, 6],
        }));
        Assert.Equal([5, 6], mixedSuspend.AffectedCardIds);
        Assert.True(mixedSuspend.CanUndo);
        Assert.Equal(SrsSuspendReasons.Manual, context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 5).SuspendReason);
        Assert.Equal(SrsSuspendReasons.Known, context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 6).SuspendReason);

        var undoMixed = Unwrap(await controller.UndoBulkDeckCards(1, "op-suspend-mixed-known"));
        Assert.Equal([5], undoMixed.UndoneCardIds);
        var conflict6 = Assert.Single(undoMixed.Conflicts);
        Assert.Equal(6, conflict6.SrsCardReviewId);
        Assert.Equal("known_retired", conflict6.Reason);
        Assert.False(context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 5).IsSuspended);
        Assert.True(context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 6).IsSuspended);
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

    [Fact]
    public async Task GetSuspendedCards_AlignsWithKnownCardAction_AndHidesManualKnownWhenRetired()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend,
        });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "aprendida", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "conocida", Status = 5 },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "manual_conocida", Status = 5 },
            new Word { WordId = 4, UserId = userId, LanguageId = 1, Term = "ignorada", Status = 6 });
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 10, UserId = userId, WordId = 1, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual },
            new SrsCardReview { SrsCardReviewId = 11, UserId = userId, WordId = 2, IsSuspended = true, SuspendReason = SrsSuspendReasons.Known },
            new SrsCardReview { SrsCardReviewId = 12, UserId = userId, WordId = 3, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual },
            new SrsCardReview { SrsCardReviewId = 13, UserId = userId, WordId = 4, IsSuspended = true, SuspendReason = SrsSuspendReasons.Ignored });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var retiredList = Unwrap(await controller.GetSuspendedCards());
        Assert.Equal([10], retiredList.Select(c => c.SrsCardReviewId));

        // Switching to keep lets both Known-word cards appear for resumption, while Ignored stays hidden.
        context.UserSettings.Single(s => s.UserId == userId).SrsKnownCardAction = SrsCardLifecycle.KnownAction.Keep;
        await context.SaveChangesAsync();

        var keptList = Unwrap(await controller.GetSuspendedCards());
        Assert.Equal([10, 11, 12], keptList.Select(c => c.SrsCardReviewId).OrderBy(id => id));
    }

    [Fact]
    public void SrsTagHelpers_NormalizeForMatch_TrimsFormFeedAndVerticalTab()
    {
        Assert.Equal(",verb,leech,", SrsTagHelpers.NormalizeForMatch("\f verb \v , \t leech \f"));
        Assert.Equal(",,", SrsTagHelpers.NormalizeForMatch(" \f\v\t\r\n "));
    }

    [Fact]
    public async Task GetDeckSavedTerms_IsolatesUserAndLanguage_ExcludesStatusZero_AndFiltersSearchAndCardPresence()
    {
        await using var context = CreateContext();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        context.Languages.AddRange(
            new Language { LanguageId = 1, Name = "Portuguese", Code = "pt" },
            new Language { LanguageId = 2, Name = "Spanish", Code = "es" });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userA, LanguageId = 1, Term = "sanção", Status = 2 },
            new Word { WordId = 2, UserId = userA, LanguageId = 1, Term = "coração", Status = 1 },
            new Word { WordId = 3, UserId = userA, LanguageId = 1, Term = "oculto", Status = 0 },
            new Word { WordId = 4, UserId = userA, LanguageId = 1, Term = "ignorado", Status = 6 },
            new Word { WordId = 5, UserId = userA, LanguageId = 2, Term = "sanção", Status = 2 },
            new Word { WordId = 6, UserId = userB, LanguageId = 1, Term = "sanção", Status = 2 });
        context.WordTranslations.AddRange(
            new WordTranslation { WordId = 1, Translation = "penalty" },
            new WordTranslation { WordId = 2, Translation = "heart" });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 50, UserId = userA, WordId = 1, NextReviewAt = FixedNowUtc,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userA);

        Assert.IsType<NotFoundResult>((await controller.GetDeckSavedTerms(999)).Result);

        var allTerms = Unwrap(await controller.GetDeckSavedTerms(1));
        Assert.Equal([2, 4, 1], allTerms.Items.Select(i => i.WordId));
        var withCard = Assert.Single(allTerms.Items, i => i.WordId == 1);
        Assert.Equal(50, withCard.SrsCardReviewId);
        var ignored = Assert.Single(allTerms.Items, i => i.WordId == 4);
        Assert.True(ignored.IsIgnored);
        Assert.Null(ignored.SrsCardReviewId);

        var onlyWithoutCard = Unwrap(await controller.GetDeckSavedTerms(1, onlyWithoutCard: true));
        Assert.Equal([2, 4], onlyWithoutCard.Items.Select(i => i.WordId));

        var searched = Unwrap(await controller.GetDeckSavedTerms(1, search: "sancao"));
        Assert.Equal([1], searched.Items.Select(i => i.WordId));
    }

    [Fact]
    public async Task CreateDeckCard_AddsFromSavedTerm_OpensExisting_AndCreatesNewTermWithExampleAndTags()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsAutoCreateCards = SrsCardLifecycle.AutoCreate.Never,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend,
        });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "casa", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "sabido", Status = 5 },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "ignorado", Status = 6 },
            new Word { WordId = 4, UserId = userId, LanguageId = 1, Term = "libro", Status = 2 });
        context.WordTranslations.AddRange(
            new WordTranslation { WordId = 1, Translation = "house" },
            new WordTranslation { WordId = 4, Translation = "existing translation" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // Mutually exclusive validation and bad example validation leave no orphan words.
        Assert.IsType<BadRequestObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            WordId = 1,
            Term = "casa",
        })).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            Term = "nuevo",
            ExampleSentence = "No contiene la palabra.",
        })).Result);
        Assert.False(await context.Words.AnyAsync(w => w.Term == "nuevo"));

        // Ignored word cannot get a flashcard.
        Assert.IsType<BadRequestObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            WordId = 3,
        })).Result);

        // Add from saved term works even with AutoCreate = Never.
        var fromSavedRes = Assert.IsType<ObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            WordId = 1,
            Tags = ["noun", "core"],
        })).Result);
        Assert.Equal(201, fromSavedRes.StatusCode);
        var fromSaved = Assert.IsType<SrsCreateDeckCardResultDto>(fromSavedRes.Value);
        Assert.True(fromSaved.Created);
        Assert.False(fromSaved.AlreadyExisted);
        Assert.False(fromSaved.WordCreated);
        Assert.Equal("casa", fromSaved.Card.Term);
        Assert.Equal("noun,core", fromSaved.Card.Tags);

        // Known word respects KnownAction.Suspend on creation.
        var fromKnownRes = Assert.IsType<ObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            WordId = 2,
        })).Result);
        var fromKnown = Assert.IsType<SrsCreateDeckCardResultDto>(fromKnownRes.Value);
        Assert.True(fromKnown.Card.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Known, fromKnown.Card.SuspendReason);

        // Opening existing card by WordId or Term returns 200 OK without modifying existing card/word.
        var existingByIdRes = Assert.IsType<OkObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            WordId = 1,
            Tags = ["ignored_override"],
        })).Result);
        var existingById = Assert.IsType<SrsCreateDeckCardResultDto>(existingByIdRes.Value);
        Assert.False(existingById.Created);
        Assert.True(existingById.AlreadyExisted);
        Assert.Equal(fromSaved.Card.SrsCardReviewId, existingById.Card.SrsCardReviewId);
        Assert.Equal("noun,core", existingById.Card.Tags);

        var existingByTermRes = Assert.IsType<OkObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            Term = "CASA",
            Translation = "should not overwrite",
        })).Result);
        var existingByTerm = Assert.IsType<SrsCreateDeckCardResultDto>(existingByTermRes.Value);
        Assert.True(existingByTerm.AlreadyExisted);
        Assert.Equal("house", existingByTerm.Card.Translation);

        // Existing cardless word matched by Term preserves existing non-empty translation.
        var cardlessRes = Assert.IsType<ObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            Term = "Libro",
            Translation = "attempted overwrite",
        })).Result);
        Assert.Equal(201, cardlessRes.StatusCode);
        var cardless = Assert.IsType<SrsCreateDeckCardResultDto>(cardlessRes.Value);
        Assert.False(cardless.WordCreated);
        Assert.Equal("existing translation", cardless.Card.Translation);

        // Creating brand-new term + card + translation + example + tags together.
        var newTermRes = Assert.IsType<ObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            Term = "  Montaña ",
            Translation = "mountain",
            WordStatus = 2,
            ExampleSentence = "La montaña es alta.",
            Tags = ["nature", "noun"],
        })).Result);
        Assert.Equal(201, newTermRes.StatusCode);
        var newTerm = Assert.IsType<SrsCreateDeckCardResultDto>(newTermRes.Value);
        Assert.True(newTerm.Created);
        Assert.True(newTerm.WordCreated);
        Assert.Equal("montaña", newTerm.Card.Term);
        Assert.Equal("mountain", newTerm.Card.Translation);
        Assert.Equal(2, newTerm.Card.WordStatus);
        Assert.Equal("nature,noun", newTerm.Card.Tags);
        Assert.Equal(1, newTerm.Card.SavedExampleCount);
    }

    [Fact]
    public async Task BulkUpdateDeckCards_AndUndo_EnforcesIsolation_SkipsIneligible_IsIdempotent_AndDetectsConflicts()
    {
        await using var context = CreateContext();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        context.Languages.AddRange(
            new Language { LanguageId = 1, Name = "Spanish", Code = "es" },
            new Language { LanguageId = 2, Name = "French", Code = "fr" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userA,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend,
        });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userA, LanguageId = 1, Term = "uno", Status = 2 },
            new Word { WordId = 2, UserId = userA, LanguageId = 1, Term = "dos", Status = 2 },
            new Word { WordId = 3, UserId = userA, LanguageId = 1, Term = "tres", Status = 6 },
            new Word { WordId = 4, UserId = userA, LanguageId = 1, Term = "cuatro", Status = 2 },
            new Word { WordId = 5, UserId = userA, LanguageId = 2, Term = "cinq", Status = 2 },
            new Word { WordId = 6, UserId = userB, LanguageId = 1, Term = "uno", Status = 2 });
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 101, UserId = userA, WordId = 1, Tags = "core", NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 102, UserId = userA, WordId = 2, Tags = "verb", NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 103, UserId = userA, WordId = 3, IsSuspended = true, SuspendReason = SrsSuspendReasons.Ignored, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 104, UserId = userA, WordId = 4, IsSuspended = true, SuspendReason = SrsSuspendReasons.Leech, Tags = "leech", NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 105, UserId = userA, WordId = 5, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 106, UserId = userB, WordId = 6, NextReviewAt = FixedNowUtc });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userA);

        // Cross-user / wrong-language IDs only -> 404
        Assert.IsType<NotFoundObjectResult>((await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-foreign",
            Action = "suspend",
            CardIds = [105, 106],
        })).Result);

        // 1. Bulk add_tags with mixed already-tagged (101 already has "core"), cross-language (105), cross-user (106)
        var tagRes = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-tags-1",
            Action = "add_tags",
            CardIds = [101, 102, 105, 106],
            Tags = ["core", "priority"],
        }));
        Assert.False(tagRes.Replayed);
        Assert.Equal([101, 102], tagRes.AffectedCardIds);
        Assert.Equal(2, tagRes.SkippedCount);
        Assert.True(tagRes.CanUndo);
        Assert.Equal("core,priority", context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 101).Tags);
        Assert.Equal("verb,core,priority", context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 102).Tags);

        // Idempotent replay with same operationId and reordered identical CardIds
        var tagReplay = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-tags-1",
            Action = "add_tags",
            CardIds = [106, 105, 102, 101],
            Tags = ["core", "priority"],
        }));
        Assert.True(tagReplay.Replayed);
        Assert.Equal([101, 102], tagReplay.AffectedCardIds);

        // Reusing operationId with same action & tags but different CardIds (both different count and same count) -> 409 Conflict
        Assert.IsType<ConflictObjectResult>((await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-tags-1",
            Action = "add_tags",
            CardIds = [101, 102],
            Tags = ["core", "priority"],
        })).Result);
        Assert.IsType<ConflictObjectResult>((await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-tags-1",
            Action = "add_tags",
            CardIds = [101, 102, 103, 104],
            Tags = ["core", "priority"],
        })).Result);

        // Reusing operationId for a different action -> 409 Conflict
        Assert.IsType<ConflictObjectResult>((await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-tags-1",
            Action = "suspend",
            CardIds = [101],
        })).Result);

        // Modify card 102 individually after batch so Undo detects conflict on 102 while reverting 101 cleanly!
        Assert.IsType<OkObjectResult>((await controller.UpdateCard(102, new SrsCardPatchDto { AddTags = ["later"] })).Result);

        var undoTags = Unwrap(await controller.UndoBulkDeckCards(1, "op-tags-1"));
        Assert.Equal(1, undoTags.UndoneCount);
        Assert.Equal([101], undoTags.UndoneCardIds);
        Assert.Equal(1, undoTags.ConflictCount);
        Assert.Equal("card_modified", Assert.Single(undoTags.Conflicts).Reason);
        Assert.Equal("core", context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 101).Tags);
        Assert.Equal("verb,core,priority,later", context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 102).Tags);

        // Idempotent undo replay
        var undoTagsReplay = Unwrap(await controller.UndoBulkDeckCards(1, "op-tags-1"));
        Assert.True(undoTagsReplay.AlreadyUndone);
        Assert.Equal(1, undoTagsReplay.UndoneCount);
        Assert.Equal(1, undoTagsReplay.ConflictCount);

        // 2. Bulk resume on Ignored (103 skipped) + Leech (104 resumed), then Undo restores Leech SuspendReason!
        var resumeRes = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-resume-1",
            Action = "resume",
            CardIds = [103, 104],
        }));
        Assert.Equal([104], resumeRes.AffectedCardIds);
        Assert.Equal("ignored_word", Assert.Single(resumeRes.Skipped).Reason);
        var resumed104 = context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 104);
        Assert.False(resumed104.IsSuspended);
        Assert.Null(resumed104.SuspendReason);

        var undoResume = Unwrap(await controller.UndoBulkDeckCards(1, "op-resume-1"));
        Assert.Equal([104], undoResume.UndoneCardIds);
        var reverted104 = context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 104);
        Assert.True(reverted104.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Leech, reverted104.SuspendReason);

        // 3. Bulk suspend on 101 and 102, then word 1 becomes Ignored before Undo -> Undo reverts 102 and skips 101 as word_status_changed!
        var suspendRes = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-suspend-1",
            Action = "suspend",
            CardIds = [101, 102, 103],
        }));
        Assert.Equal([101, 102], suspendRes.AffectedCardIds);
        Assert.Equal("status_suspended", Assert.Single(suspendRes.Skipped).Reason);

        context.Words.Single(w => w.WordId == 1).Status = SrsCardLifecycle.StatusIgnored;
        await context.SaveChangesAsync();

        var undoSuspend = Unwrap(await controller.UndoBulkDeckCards(1, "op-suspend-1"));
        Assert.Equal([102], undoSuspend.UndoneCardIds);
        Assert.Equal("word_status_changed", Assert.Single(undoSuspend.Conflicts).Reason);
        Assert.True(context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 101).IsSuspended);
        Assert.False(context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 102).IsSuspended);
    }

    [Fact]
    public async Task BulkAndCreate_HandleLegacyWhitespaceNoOp_ReplayTagMismatch_ResumeUndoStatusChange_AndDueTags()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language
        {
            LanguageId = 1,
            Name = "Spanish",
            Code = "es",
            CharacterSubstitutions = "a=aaaaaaaaaa",
        });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Keep,
        });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "gato", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "perro", Status = 5 });
        context.SrsCardReviews.AddRange(
            new SrsCardReview
            {
                SrsCardReviewId = 10,
                UserId = userId,
                WordId = 1,
                Tags = " \t verb ,  noun ",
                MetadataRevision = 3,
                NextReviewAt = FixedNowUtc.AddHours(-1),
            },
            new SrsCardReview
            {
                SrsCardReviewId = 11,
                UserId = userId,
                WordId = 2,
                IsSuspended = true,
                SuspendReason = SrsSuspendReasons.Known,
                NextReviewAt = FixedNowUtc.AddHours(-1),
            });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // Mode A rejects translation/example when wordId is supplied; Term mode rejects >100 char normalized term.
        Assert.IsType<BadRequestObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            WordId = 1,
            Translation = "cat",
        })).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            Term = new string('a', 15), // expands via CharacterSubstitutions to 150 chars
        })).Result);

        // Legacy whitespace tags: adding an already-present tag is a true no-op (no mutation, no MetadataRevision bump).
        var noOpRes = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-noop-ws",
            Action = "add_tags",
            CardIds = [10],
            Tags = ["verb"],
        }));
        Assert.Equal(0, noOpRes.AffectedCount);
        Assert.Equal("already_unchanged", Assert.Single(noOpRes.Skipped).Reason);
        Assert.False(noOpRes.CanUndo);
        var card10 = context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 10);
        Assert.Equal(" \t verb ,  noun ", card10.Tags);
        Assert.Equal(3, card10.MetadataRevision);

        // Replay with same operationId & action but different TagPayload -> 409 Conflict.
        Assert.IsType<ConflictObjectResult>((await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-noop-ws",
            Action = "add_tags",
            CardIds = [10],
            Tags = ["other"],
        })).Result);

        // GetDueCards matches legacy whitespace-padded tags using NormalizeForMatch.
        var dueTagged = Unwrap(await controller.GetDueCards(languageId: 1, tags: "noun"));
        Assert.Contains(10, dueTagged.Select(c => c.SrsCardReviewId));

        // Bulk resume Known card (11), then move word 2 back to Learning (2) -> Undo must NOT restore SuspendReason="known".
        var resumeKnown = Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-resume-known",
            Action = "resume",
            CardIds = [11],
        }));
        Assert.Equal([11], resumeKnown.AffectedCardIds);

        context.Words.Single(w => w.WordId == 2).Status = 2;
        await context.SaveChangesAsync();

        var undoKnownResume = Unwrap(await controller.UndoBulkDeckCards(1, "op-resume-known"));
        Assert.Equal(0, undoKnownResume.UndoneCount);
        Assert.Equal("word_status_changed", Assert.Single(undoKnownResume.Conflicts).Reason);
        Assert.False(context.SrsCardReviews.AsNoTracking().Single(c => c.SrsCardReviewId == 11).IsSuspended);

        // Replay of successful undo reports non-empty UndoneCardIds matching UndoneCount.
        Unwrap(await controller.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
        {
            OperationId = "op-suspend-10",
            Action = "suspend",
            CardIds = [10],
        }));
        var firstUndo = Unwrap(await controller.UndoBulkDeckCards(1, "op-suspend-10"));
        Assert.Equal([10], firstUndo.UndoneCardIds);
        var replayUndo = Unwrap(await controller.UndoBulkDeckCards(1, "op-suspend-10"));
        Assert.True(replayUndo.AlreadyUndone);
        Assert.Equal(1, replayUndo.UndoneCount);
        Assert.Equal([10], replayUndo.UndoneCardIds);
    }

    [Fact]
    public async Task CreateDeckCard_PrefersExistingCardAcrossDuplicateNormalizedWordsInFrench()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "French", Code = "fr" });
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "l'eau", Status = 2 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "l’eau", Status = 1 });
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 55,
            UserId = userId,
            WordId = 2,
            NextReviewAt = FixedNowUtc,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var result = Assert.IsType<OkObjectResult>((await controller.CreateDeckCard(1, new SrsCreateDeckCardDto
        {
            Term = "l'eau",
        })).Result);
        var dto = Assert.IsType<SrsCreateDeckCardResultDto>(result.Value);
        Assert.True(dto.AlreadyExisted);
        Assert.False(dto.Created);
        Assert.Equal(55, dto.Card.SrsCardReviewId);
        Assert.Equal(1, await context.SrsCardReviews.CountAsync());
    }
}
