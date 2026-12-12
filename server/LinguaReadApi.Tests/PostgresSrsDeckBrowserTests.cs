using System;
using System.Data.Common;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public class PostgresSrsDeckBrowserTests
{
    private static readonly DateTime FixedNowUtc = new(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.Parse("deadbeef-0000-0000-0000-000000000077");

    private static SrsController CreateController(AppDbContext context, Guid? userId = null, TimeProvider? clock = null) =>
        new(context, Mock.Of<IStoryGenerationServiceFactory>(), clock ?? new FakeTimeProvider(FixedNowUtc))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, (userId ?? UserId).ToString())], "TestAuth"))
                }
            }
        };

    private static T Read<T>(ActionResult<T> result) =>
        result.Value is { } value ? value : Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

    [PostgresStudyFact]
    public async Task RemovedCards_LeaveActiveStudyAndExport_CanBeFoundRestoredAndUndone()
    {
        await using var db = await Database.Create();
        await using var context = db.Context();
        var foreignId = Guid.NewGuid();
        context.Users.AddRange(new User { Id = UserId }, new User { Id = foreignId });
        var language = new Language { Name = "Spanish", Code = "es" };
        context.Languages.Add(language);
        await context.SaveChangesAsync();
        var controller = CreateController(context);
        var deck = Read(await controller.CreateNamedDeck(language.LanguageId, new() { Name = "Travel" }));

        var word = new Word { UserId = UserId, LanguageId = language.LanguageId, Term = "maría", Status = 2,
            Translation = new WordTranslation { Translation = "Maria" } };
        var card = new SrsCardReview
        {
            UserId = UserId, Word = word, NamedDeckId = deck.DeckId, NextReviewAt = FixedNowUtc,
            CreatedAt = FixedNowUtc.AddDays(-4), LastReviewedAt = FixedNowUtc.AddDays(-1), HasEverGraduated = true,
            Interval = 1, Stability = 1.5, Difficulty = 4, Repetitions = 2, Tags = "name", Flag = 1,
        };
        var suspended = new SrsCardReview
        {
            UserId = UserId, CreatedAt = FixedNowUtc, NextReviewAt = FixedNowUtc,
            IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual,
            Word = new Word { UserId = UserId, LanguageId = language.LanguageId, Term = "parís", Status = 1 },
        };
        var foreign = new SrsCardReview
        {
            UserId = foreignId, Word = new Word { UserId = foreignId, LanguageId = language.LanguageId, Term = "madrid", Status = 1 },
        };
        var reviewedAt = FixedNowUtc.AddHours(-1);
        context.AddRange(card, suspended, foreign,
            new SrsPhrase { Word = word, UserId = UserId, Sentence = "María viaja mucho." },
            new SrsReviewLog { SrsCardReview = card, UserId = UserId, Grade = 2, ReviewedAt = reviewedAt,
                OldNextReviewAt = reviewedAt, Kind = (int)SrsReviewKind.Review, StudyDay = DateOnly.FromDateTime(FixedNowUtc) });
        await context.SaveChangesAsync();
        Assert.Equal(card.SrsCardReviewId, Assert.Single(Read(await controller.GetDueCards(languageId: language.LanguageId))).SrsCardReviewId);
        var historyBefore = Read(await controller.GetCardInfo(card.SrsCardReviewId));

        var request = new SrsBulkCardActionRequestDto { OperationId = "remove", Action = "remove",
            CardIds = [card.SrsCardReviewId, suspended.SrsCardReviewId, foreign.SrsCardReviewId] };
        var removed = Read(await controller.BulkUpdateDeckCards(language.LanguageId, request));
        Assert.Equal(2, removed.AffectedCount);
        Assert.True(removed.CanUndo);
        Assert.Equal("not_found", Assert.Single(removed.Skipped).Reason);
        Assert.True(Read(await controller.BulkUpdateDeckCards(language.LanguageId, request)).Replayed);

        Assert.Empty(Read(await controller.GetDueCards(languageId: language.LanguageId)));
        Assert.Empty(Read(await controller.GetSuspendedCards(languageId: language.LanguageId)));
        var stats = Read(await controller.GetStats(languageId: language.LanguageId));
        Assert.Equal(0, stats.TotalCards);
        Assert.Equal(1, stats.ReviewedToday);
        var detailed = Read(await controller.GetDetailedStats(language.LanguageId, range: "all"));
        Assert.Equal(0, detailed.CardCounts.TotalAll);
        Assert.Equal(2, detailed.AddedCards.TotalAdded);
        Assert.Equal(0, Assert.Single(Read(await controller.GetDecks())).TotalCards);
        Assert.All(Read(await controller.GetNamedDecks(language.LanguageId)), deck => Assert.Equal(0, deck.TotalCards));
        Assert.Empty(Read(await controller.GetDeckCards(language.LanguageId)).Items);
        var removedPage = Read(await controller.GetDeckCards(language.LanguageId, availability: "removed", deckId: deck.DeckId));
        Assert.Equal(0, removedPage.DeckTotalCards);
        var removedRow = Assert.Single(removedPage.Items);
        Assert.True(removedRow.IsRemoved);
        Assert.False(removedRow.IsDue);
        Assert.Empty(Read(await controller.GetPracticeCards(language.LanguageId, new())).Cards);
        Assert.Empty(Read(await controller.GetPracticeCards(language.LanguageId, new() { Filters = new(Availability: "removed") })).Cards);
        Assert.All(Read(await controller.GetForecast(language.LanguageId)), day => Assert.Equal(0, day.Count));
        Assert.IsType<BadRequestObjectResult>((await controller.ExportDeck(language.LanguageId)).Result);
        Assert.IsType<ConflictObjectResult>((await controller.SubmitReview(new() { SrsCardReviewId = card.SrsCardReviewId, Grade = 2 })).Result);
        Assert.IsType<OkObjectResult>(await controller.ApplyReadingCredit(word.WordId));

        Assert.IsType<OkObjectResult>(await controller.MineSentence(new() { WordId = word.WordId, Sentence = "María estudia aquí." }));
        var savedTerm = Assert.Single(Read(await controller.GetDeckSavedTerms(language.LanguageId, search: "Maria")).Items);
        Assert.True(savedTerm.CardIsRemoved);
        var existingCard = Read(await controller.CreateDeckCard(language.LanguageId, new() { WordId = word.WordId }));
        Assert.True(existingCard.AlreadyExisted);
        Assert.True(existingCard.Card.IsRemoved);
        var preview = Read(await controller.PreviewDeckImport(language.LanguageId, new()
        {
            Package = new() { Version = 1, LanguageCode = "es",
                Cards = [new() { SourceId = new string('A', 64), Term = word.Term, Translation = "Other name" }] },
        }));
        Assert.Equal("removed_card", Assert.Single(preview.Items).Outcome);
        var savedInfo = Read(await controller.GetCardInfo(card.SrsCardReviewId));
        Assert.True(savedInfo.IsRemoved);
        Assert.Equal(historyBefore.TotalLogCount, savedInfo.TotalLogCount);
        Assert.Equal(historyBefore.NextReviewAt, savedInfo.NextReviewAt);
        Assert.Equal(historyBefore.Stability, savedInfo.Stability);
        Assert.Equal(historyBefore.WordStatus, savedInfo.WordStatus);
        Assert.Equal("Maria", savedInfo.Translation);
        Assert.Equal(2, savedInfo.PhraseCount);

        var restored = Read(await controller.UndoBulkDeckCards(language.LanguageId, "remove"));
        Assert.Equal(2, restored.UndoneCount);
        Assert.Equal(card.SrsCardReviewId, Assert.Single(Read(await controller.GetDueCards(languageId: language.LanguageId))).SrsCardReviewId);
        Assert.Equal(SrsSuspendReasons.Manual, Assert.Single(Read(await controller.GetSuspendedCards(languageId: language.LanguageId))).SuspendReason);

        request.CardIds = [card.SrsCardReviewId];
        request.OperationId = "remove-again";
        Assert.Equal(1, Read(await controller.BulkUpdateDeckCards(language.LanguageId, request)).AffectedCount);
        Assert.IsType<NoContentResult>(await controller.DeleteNamedDeck(language.LanguageId, deck.DeckId));
        request.Action = "restore";
        request.OperationId = "restore";
        Assert.Equal(1, Read(await controller.BulkUpdateDeckCards(language.LanguageId, request)).AffectedCount);
        Assert.Equal(0, Assert.Single(Read(await controller.GetDeckCards(language.LanguageId, availability: "due", deckId: 0)).Items).DeckId);
        Assert.Equal(1, Read(await controller.UndoBulkDeckCards(language.LanguageId, "restore")).UndoneCount);
        Assert.True(Read(await controller.GetCardInfo(card.SrsCardReviewId)).IsRemoved);
    }

    [PostgresStudyFact]
    public async Task PortableImport_LeavesConcurrentlyMinedCardUntouchedAndRollsBackOtherAdditions()
    {
        await using var db = await Database.Create();
        await using var miner = db.Context();
        miner.Users.Add(new User { Id = UserId });
        var language = new Language { Name = "Spanish", Code = "es" };
        miner.Languages.Add(language);
        await miner.SaveChangesAsync();
        var word = new Word { UserId = UserId, LanguageId = language.LanguageId, Term = "casa", Status = 1 };
        miner.Words.Add(word);
        await miner.SaveChangesAsync();
        var minerController = CreateController(miner);
        var deck = Assert.IsType<SrsNamedDeckDto>(Assert.IsType<OkObjectResult>(
            (await minerController.CreateNamedDeck(language.LanguageId, new() { Name = "Incoming" })).Result).Value);
        var barrier = new BeforeImportSettingsRead(async () =>
        {
            Assert.IsType<OkObjectResult>(await minerController.MineSentence(
                new() { WordId = word.WordId, Sentence = "Esta es mi casa." }));
        });
        await using var importer = db.Context(barrier);
        var request = new SrsPortableImportDto
        {
            DeckId = deck.DeckId, RestoreProgress = true,
            Package = new()
            {
                Version = 1, LanguageCode = "es",
                Cards =
                [
                    new() { Term = "lago", SourceId = new string('B', 64), Translation = "lake" },
                    new()
                    {
                        Term = "casa", SourceId = new string('A', 64), Translation = "house", Flag = 4,
                        Progress = new() { CreatedAt = FixedNowUtc, DueAt = FixedNowUtc.AddDays(10) },
                    },
                ],
            },
        };
        Assert.IsType<ConflictObjectResult>((await CreateController(importer).ImportDeck(language.LanguageId, request)).Result);
        Assert.True(barrier.Mined);

        await using var verify = db.Context();
        var card = Assert.Single(await verify.SrsCardReviews.AsNoTracking().ToListAsync());
        Assert.Null(card.NamedDeckId);
        Assert.Null(card.PortableSourceId);
        Assert.Equal(0, card.Flag);
        Assert.Equal(card.CreatedAt, card.NextReviewAt);
        Assert.Equal("Esta es mi casa.", Assert.Single(await verify.SrsPhrases.ToListAsync()).Sentence);
        Assert.Equal("casa", Assert.Single(await verify.Words.ToListAsync()).Term);
        Assert.Empty(await verify.WordTranslations.ToListAsync());
    }

    [PostgresStudyFact]
    public async Task LegacyFallBackDueDate_AgreesAcrossReviewBrowserAndStats_WithoutRewritingTheSchedule()
    {
        await using var db = await Database.Create();
        await using var context = db.Context();
        var today = new DateTime(2027, 10, 30, 12, 0, 0, DateTimeKind.Utc);
        var clock = new FakeTimeProvider(today);
        var storedDue = new DateTime(2027, 10, 31, 2, 0, 0, DateTimeKind.Utc);
        var rollover = storedDue.AddHours(1);
        context.Users.Add(new User { Id = UserId });
        var language = new Language { Name = "Spanish", Code = "es" };
        context.Languages.Add(language);
        context.UserSettings.Add(new UserSettings { UserId = UserId, SrsDayStartHour = 4 });
        await context.SaveChangesAsync();
        var word = new Word { UserId = UserId, LanguageId = language.LanguageId, Term = "casa", Status = 2 };
        var card = new SrsCardReview
        {
            UserId = UserId, Word = word, CreatedAt = today.AddDays(-4), LastReviewedAt = today.AddDays(-1),
            NextReviewAt = storedDue, Interval = 2, HasEverGraduated = true, Stability = 2, Difficulty = 4,
        };
        context.SrsCardReviews.Add(card);
        await context.SaveChangesAsync();
        var controller = CreateController(context, clock: clock);
        controller.Request.QueryString = QueryString.Create("timeZoneId", "Europe/Warsaw");

        Assert.Empty((await controller.GetDueCards(languageId: language.LanguageId, timezoneOffsetMinutes: 120)).Value!);
        Assert.Equal(0, (await controller.GetStats(languageId: language.LanguageId, timezoneOffsetMinutes: 120)).Value!.DueCount);
        var deck = (await controller.GetDeckCards(language.LanguageId, timezoneOffsetMinutes: 120)).Value!;
        var row = Assert.Single(deck.Items);
        Assert.False(row.IsDue);
        Assert.Equal(rollover, row.NextReviewAt);
        Assert.Empty((await controller.GetDeckCards(language.LanguageId, availability: "due", timezoneOffsetMinutes: 120)).Value!.Items);
        Assert.Empty((await controller.GetPracticeCards(language.LanguageId, new() { Filters = new(Availability: "due") }, 120)).Value!.Cards);
        var forecast = (await controller.GetForecast(language.LanguageId, days: 2, timezoneOffsetMinutes: 120)).Value!;
        Assert.Equal(new[] { 0, 1 }, forecast.Select(day => day.Count));
        var sim = Assert.IsType<SrsSimulationResultDto>(Assert.IsType<OkObjectResult>((await controller.SimulateWorkload(new()
        {
            LanguageId = language.LanguageId, Days = 2, MaxReviewsPerDay = 10, TimezoneOffsetMinutes = 120,
        })).Result).Value);
        Assert.Equal(0, sim.DailyProjection[0].Reviews);
        Assert.True(sim.DailyProjection[1].Reviews > 0);
        var package = (await controller.ExportDeck(language.LanguageId, includeProgress: true)).Value!;
        Assert.Equal(rollover, Assert.Single(package.Cards).Progress!.DueAt);
        Assert.Equal(storedDue, await context.SrsCardReviews.AsNoTracking().Select(c => c.NextReviewAt).SingleAsync());

        clock.SetUtcNow(rollover.AddSeconds(-1));
        Assert.Empty((await controller.GetDueCards(languageId: language.LanguageId, timezoneOffsetMinutes: 60)).Value!);
        clock.SetUtcNow(rollover);
        Assert.Single((await controller.GetDueCards(languageId: language.LanguageId, timezoneOffsetMinutes: 60)).Value!);
        var info = Assert.IsType<SrsCardInfoDto>(Assert.IsType<OkObjectResult>(
            (await controller.GetCardInfo(card.SrsCardReviewId, timezoneOffsetMinutes: 60)).Result).Value);
        Assert.Equal(rollover, info.NextReviewAt);
        var repair = await controller.RepairCardSchedule(card.SrsCardReviewId, new()
        {
            Action = "set_due_date", DueDate = new DateOnly(2027, 11, 1),
            ExpectedNextReviewAt = info.NextReviewAt, ExpectedLastReviewedAt = info.LastReviewedAt,
        }, timezoneOffsetMinutes: 60);
        Assert.Equal(rollover.AddDays(1), Assert.IsType<SrsCardInfoDto>(Assert.IsType<OkObjectResult>(repair.Result).Value).NextReviewAt);
    }

    private sealed class BeforeImportSettingsRead(Func<Task> mine) : DbCommandInterceptor
    {
        public bool Mined { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (!Mined && command.CommandText.Contains("FROM \"UserSettings\"", StringComparison.Ordinal))
            {
                Mined = true;
                await mine();
            }
            return result;
        }
    }

    [PostgresStudyFact]
    public async Task NamedDeckClozeSearchAndPortableTransfer_WorkThroughPostgres()
    {
        await using var db = await Database.Create();
        var recipient = Guid.NewGuid();
        await using var context = db.Context();
        context.Users.AddRange(new User { Id = UserId }, new User { Id = recipient });
        var language = new Language { Name = "Spanish", Code = "es" };
        context.Languages.Add(language);
        await context.SaveChangesAsync();

        var source = CreateController(context);
        var deck = Assert.IsType<SrsNamedDeckDto>(Assert.IsType<OkObjectResult>(
            (await source.CreateNamedDeck(language.LanguageId, new() { Name = "Travel" })).Result).Value);
        var first = Assert.IsType<SrsCreateDeckCardResultDto>(Assert.IsType<ObjectResult>(
            (await source.CreateDeckCard(language.LanguageId, new() { Term = "casa", ExampleSentence = "Es mi casa." })).Result).Value);
        var second = Assert.IsType<SrsCreateDeckCardResultDto>(Assert.IsType<ObjectResult>(
            (await source.CreateDeckCard(language.LanguageId, new() { Term = "lago", DeckId = deck.DeckId })).Result).Value);
        var move = Assert.IsType<SrsBulkCardActionResultDto>(Assert.IsType<OkObjectResult>((await source.BulkUpdateDeckCards(
            language.LanguageId, new() { OperationId = "move", Action = "move", CardIds = [first.Card.SrsCardReviewId],
                DestinationDeckId = deck.DeckId })).Result).Value);
        Assert.Equal(1, move.AffectedCount);

        var page = (await source.GetDeckCards(language.LanguageId, exampleState: "no_usable_cloze", pageSize: 1, deckId: deck.DeckId)).Value!;
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(second.Card.SrsCardReviewId, Assert.Single(page.Items).SrsCardReviewId);
        Assert.Equal(2, page.DeckTotalCards);
        Assert.Equal(2, (await source.GetDueCards(languageId: language.LanguageId, deckId: deck.DeckId)).Value!.Count);

        var package = (await source.ExportDeck(language.LanguageId, deck.DeckId)).Value!;
        var destination = CreateController(context, recipient);
        var request = new SrsPortableImportDto { Package = package };
        var received = Assert.IsType<SrsPortableImportResultDto>(Assert.IsType<OkObjectResult>(
            (await destination.ImportDeck(language.LanguageId, request)).Result).Value);
        Assert.Equal(2, received.Additions);
        context.ChangeTracker.Clear();
        var repeated = Assert.IsType<SrsPortableImportResultDto>(Assert.IsType<OkObjectResult>(
            (await destination.ImportDeck(language.LanguageId, request)).Result).Value);
        Assert.Equal(0, repeated.Additions);
        Assert.Equal(2, await context.SrsCardReviews.CountAsync(card => card.UserId == recipient));

        var undone = Assert.IsType<SrsBulkUndoResultDto>(Assert.IsType<OkObjectResult>(
            (await source.UndoBulkDeckCards(language.LanguageId, "move")).Result).Value);
        Assert.Equal(1, undone.UndoneCount);
        Assert.IsType<NoContentResult>(await source.DeleteNamedDeck(language.LanguageId, deck.DeckId));
        Assert.Equal(2, await context.SrsCardReviews.CountAsync(card => card.UserId == UserId && card.NamedDeckId == null));
    }

    [PostgresStudyFact]
    public async Task DeckBrowserQueries_ExecuteInPostgresSql_WithAccentedSearch_DueRollover_Examples_Tags_AndPagination()
    {
        await using var db = await Database.Create();
        await using (var setup = db.Context())
        {
            var otherUser = Guid.NewGuid();
            setup.Users.AddRange(
                new User { Id = UserId, UserName = "pg_learner" },
                new User { Id = otherUser, UserName = "pg_other" });
            setup.Languages.AddRange(
                new Language { LanguageId = 1, Name = "Portuguese", Code = "pt" },
                new Language { LanguageId = 2, Name = "Spanish", Code = "es" });
            setup.UserSettings.Add(new UserSettings
            {
                UserId = UserId,
                SrsDayStartHour = 4,
                SrsMaxNewCards = 2,
                SrsMaxReviews = 5,
            });
            setup.SrsDeckSettings.Add(new SrsDeckSettings { UserId = UserId, LanguageId = 2 });

            var tomorrowStart = new DateTime(2026, 11, 16, 4, 0, 0, DateTimeKind.Utc);
            setup.Words.AddRange(
                new Word { WordId = 1, UserId = UserId, LanguageId = 1, Term = "sanção", Status = 2 },
                new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "coração", Status = 2 },
                new Word { WordId = 3, UserId = UserId, LanguageId = 1, Term = "estrada", Status = 3 },
                new Word { WordId = 4, UserId = UserId, LanguageId = 1, Term = "desativada", Status = 2 },
                new Word { WordId = 5, UserId = UserId, LanguageId = 1, Term = "sem_traducao", Status = 1 },
                new Word { WordId = 6, UserId = otherUser, LanguageId = 1, Term = "sanção", Status = 2 });
            setup.WordTranslations.AddRange(
                new WordTranslation { WordId = 1, Translation = "sanction" },
                new WordTranslation { WordId = 2, Translation = "heart" },
                new WordTranslation { WordId = 3, Translation = "Straße" },
                new WordTranslation { WordId = 4, Translation = "   " });

            setup.SrsPhrases.Add(new SrsPhrase { SrsPhraseId = 1, UserId = UserId, WordId = 1, Sentence = "Sem sanção.", CreatedAt = FixedNowUtc });

            setup.SrsCardReviews.AddRange(
                new SrsCardReview
                {
                    SrsCardReviewId = 10, UserId = UserId, WordId = 1,
                    IsLearning = true, HasEverGraduated = false, LastReviewedAt = FixedNowUtc.AddMinutes(-30),
                    NextReviewAt = FixedNowUtc.AddMinutes(10), CreatedAt = FixedNowUtc.AddDays(-5),
                    Tags = "noun,leech", Flag = 1,
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 11, UserId = UserId, WordId = 2,
                    IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-2),
                    NextReviewAt = tomorrowStart.AddMinutes(-5), CreatedAt = FixedNowUtc.AddDays(-4),
                    Tags = "noun",
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 12, UserId = UserId, WordId = 3,
                    IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-1),
                    NextReviewAt = tomorrowStart.AddMinutes(5), CreatedAt = FixedNowUtc.AddDays(-3),
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 13, UserId = UserId, WordId = 4,
                    IsLearning = false, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-1),
                    NextReviewAt = FixedNowUtc.AddHours(-1), ExampleSentenceDisabled = true,
                    IsSuspended = true, SuspendReason = SrsSuspendReasons.Leech,
                    CreatedAt = FixedNowUtc.AddDays(-2),
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 14, UserId = UserId, WordId = 5,
                    NextReviewAt = FixedNowUtc.AddHours(-1), CreatedAt = FixedNowUtc.AddDays(-1),
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 15, UserId = otherUser, WordId = 6,
                    NextReviewAt = FixedNowUtc.AddHours(-1), CreatedAt = FixedNowUtc.AddDays(-1),
                });
            await setup.SaveChangesAsync();
        }

        await using var reader = db.Context();
        var controller = CreateController(reader);

        var decks = (await controller.GetDecks()).Value!;
        Assert.Equal(2, decks.Count);
        var pt = Assert.Single(decks, d => d.LanguageId == 1);
        Assert.Equal((5, 3, 3), (pt.TotalCards, pt.DueCount, pt.AvailableTodayCount));

        // Accented SQL search on Postgres unaccent(lower(...))
        var accent = (await controller.GetDeckCards(1, search: "sancao")).Value!;
        Assert.Equal([10], accent.Items.Select(i => i.SrsCardReviewId));

        var strasse = (await controller.GetDeckCards(1, search: "strasse")).Value!;
        Assert.Equal([12], strasse.Items.Select(i => i.SrsCardReviewId));

        // No saved example excludes card 10 (has phrase) and card 13 (examples disabled)
        var noSavedP1 = (await controller.GetDeckCards(1, exampleState: "none", sortBy: "created_asc", page: 1, pageSize: 2)).Value!;
        var noSavedP2 = (await controller.GetDeckCards(1, exampleState: "none", sortBy: "created_asc", page: 2, pageSize: 2)).Value!;
        Assert.Equal(3, noSavedP1.TotalCount);
        Assert.Equal(new[] { 11, 12, 14 }, noSavedP1.Items.Concat(noSavedP2.Items).Select(i => i.SrsCardReviewId).ToArray());

        // Leech filter matches tag (10) and SuspendReason (13)
        var leeches = (await controller.GetDeckCards(1, leech: true)).Value!;
        Assert.Equal(new[] { 10, 13 }, leeches.Items.Select(i => i.SrsCardReviewId).OrderBy(x => x));

        // Additional SQL filter/sort/overflow checks on real PostgreSQL
        var tagged = (await controller.GetDeckCards(1, tags: "NOUN,Leech")).Value!;
        Assert.Equal([10], tagged.Items.Select(i => i.SrsCardReviewId));
        Assert.Equal(["leech", "noun"], tagged.AvailableTags);

        var missing = (await controller.GetDeckCards(1, missingTranslation: true, sortBy: "term_asc")).Value!;
        Assert.Equal(new[] { 13, 14 }, missing.Items.Select(i => i.SrsCardReviewId).ToArray());

        var suspendedOnly = (await controller.GetDeckCards(1, availability: "suspended", exampleState: "disabled")).Value!;
        Assert.Equal([13], suspendedOnly.Items.Select(i => i.SrsCardReviewId));

        var hasSaved = (await controller.GetDeckCards(1, stage: "learning", flag: "1", exampleState: "has_saved")).Value!;
        Assert.Equal([10], hasSaved.Items.Select(i => i.SrsCardReviewId));

        var overflowPage = (await controller.GetDeckCards(1, page: 999_999_999, pageSize: 50)).Value!;
        Assert.Empty(overflowPage.Items);
        Assert.Equal(5, overflowPage.TotalCount);

        // Guarded tag delta on Postgres transaction
        var patched = Assert.IsType<SrsCardPatchResultDto>(
            Assert.IsType<OkObjectResult>((await controller.UpdateCard(10, new SrsCardPatchDto { AddTags = ["important"], RemoveTags = ["noun"] })).Result).Value);
        Assert.Equal("leech,important", patched.Tags);
        Assert.True(patched.IsLeech);
    }

    [PostgresStudyFact]
    public async Task LegacyWhitespaceAndTabTags_FilterInPostgresSql_AndConcurrentCardPatch_SerializesDeltaAndNonDelta()
    {
        await using var db = await Database.Create();
        await using (var setup = db.Context())
        {
            setup.Users.Add(new User { Id = UserId, UserName = "pg_tags" });
            setup.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
            setup.Words.AddRange(
                new Word { WordId = 1, UserId = UserId, LanguageId = 1, Term = "uno", Status = 2 },
                new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "dos", Status = 2 },
                new Word { WordId = 3, UserId = UserId, LanguageId = 1, Term = "tres", Status = 2 });
            setup.SrsCardReviews.AddRange(
                new SrsCardReview
                {
                    SrsCardReviewId = 10, UserId = UserId, WordId = 1,
                    Tags = "verb,  leech", Flag = 1, Stability = 3.0, NextReviewAt = FixedNowUtc,
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 11, UserId = UserId, WordId = 2,
                    Tags = "verb,\tleech", Flag = 0, Stability = 3.0, NextReviewAt = FixedNowUtc,
                },
                new SrsCardReview
                {
                    SrsCardReviewId = 12, UserId = UserId, WordId = 3,
                    Tags = "  verb \r\n,\t noun  ", Flag = 0, Stability = 3.0, NextReviewAt = FixedNowUtc,
                });
            await setup.SaveChangesAsync();
        }

        await using (var reader = db.Context())
        {
            var controller = CreateController(reader);

            var byTag = (await controller.GetDeckCards(1, tags: "leech")).Value!;
            Assert.Equal(new[] { 10, 11 }, byTag.Items.Select(i => i.SrsCardReviewId).OrderBy(id => id));

            var byLeech = (await controller.GetDeckCards(1, leech: true)).Value!;
            Assert.Equal(new[] { 10, 11 }, byLeech.Items.Select(i => i.SrsCardReviewId).OrderBy(id => id));

            var byMultiple = (await controller.GetDeckCards(1, tags: "verb,noun")).Value!;
            Assert.Equal([12], byMultiple.Items.Select(i => i.SrsCardReviewId));
        }

        // Verify form-feed and vertical-tab tag whitespace matches C# SrsTagHelpers.NormalizeForMatch in Postgres SQL.
        await using (var extra = db.Context())
        {
            extra.Words.Add(new Word { WordId = 4, UserId = UserId, LanguageId = 1, Term = "cuatro", Status = 2 });
            extra.SrsCardReviews.Add(new SrsCardReview
            {
                SrsCardReviewId = 13, UserId = UserId, WordId = 4,
                Tags = "\f verb \v , \t leech \f", Flag = 0, Stability = 3.0, NextReviewAt = FixedNowUtc,
            });
            await extra.SaveChangesAsync();
            var byFf = (await CreateController(extra).GetDeckCards(1, tags: "leech")).Value!;
            Assert.Contains(13, byFf.Items.Select(i => i.SrsCardReviewId));
        }

        // Concurrent delta (addTags/removeTags) and non-delta (Flag) PATCHes serialize via RunWithPostgresUserLockAsync.
        await using var ctxA = db.Context();
        await using var ctxB = db.Context();
        var taskA = CreateController(ctxA).UpdateCard(10, new SrsCardPatchDto { AddTags = ["important"], RemoveTags = ["verb"] });
        var taskB = CreateController(ctxB).UpdateCard(10, new SrsCardPatchDto { Flag = 4 });
        var results = await Task.WhenAll(taskA, taskB);

        Assert.IsType<OkObjectResult>(results[0].Result);
        Assert.IsType<OkObjectResult>(results[1].Result);

        await using var verify = db.Context();
        var updated = await verify.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == 10);
        Assert.Equal(4, updated.Flag);
        Assert.Equal("leech,important", updated.Tags);

        // Transactional bulk add_tags + post-batch conflict detection on Undo in Postgres.
        await using var bulkCtx = db.Context();
        var bulkController = CreateController(bulkCtx);
        var bulkResult = Assert.IsType<SrsBulkCardActionResultDto>(
            Assert.IsType<OkObjectResult>((await bulkController.BulkUpdateDeckCards(1, new SrsBulkCardActionRequestDto
            {
                OperationId = "pg-bulk-1",
                Action = "add_tags",
                CardIds = [10, 11],
                Tags = ["pgbatch"],
            })).Result).Value);
        Assert.Equal(new[] { 10, 11 }, bulkResult.AffectedCardIds);

        await using (var raceCtx = db.Context())
        {
            Assert.IsType<OkObjectResult>((await CreateController(raceCtx).UpdateCard(11, new SrsCardPatchDto { AddTags = ["later"] })).Result);
        }

        await using var undoCtx = db.Context();
        var undoResult = Assert.IsType<SrsBulkUndoResultDto>(
            Assert.IsType<OkObjectResult>((await CreateController(undoCtx).UndoBulkDeckCards(1, "pg-bulk-1")).Result).Value);
        Assert.Equal([10], undoResult.UndoneCardIds);
        Assert.Equal(1, undoResult.ConflictCount);
        Assert.Equal("card_modified", Assert.Single(undoResult.Conflicts).Reason);
    }

    [PostgresStudyFact]
    public async Task SavedTerms_CreateDeckCard_AndBulkKnownSuspend_ExecuteAtomicallyInPostgres()
    {
        await using var db = await Database.Create();
        int languageId;
        int cardlessWordId;
        int existingCardId;
        int knownActiveCardId;

        await using (var setup = db.Context())
        {
            setup.Users.Add(new User { Id = UserId, UserName = "pg_create_bulk" });
            var pt = new Language { Name = "Portuguese", Code = "pt" };
            setup.Languages.Add(pt);
            setup.UserSettings.Add(new UserSettings
            {
                UserId = UserId,
                SrsAutoCreateCards = SrsCardLifecycle.AutoCreate.Never,
                SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend,
            });

            var wExisting = new Word { User = setup.Users.Local.Single(), Language = pt, Term = "sanção", Status = 2 };
            var wCardless = new Word { User = setup.Users.Local.Single(), Language = pt, Term = "coração", Status = 2 };
            var wKnownActive = new Word { User = setup.Users.Local.Single(), Language = pt, Term = "sabido", Status = SrsCardLifecycle.StatusKnown };
            var wIgnored = new Word { User = setup.Users.Local.Single(), Language = pt, Term = "ignorado", Status = SrsCardLifecycle.StatusIgnored };
            var wUnseen = new Word { User = setup.Users.Local.Single(), Language = pt, Term = "oculto", Status = 0 };
            setup.Words.AddRange(wExisting, wCardless, wKnownActive, wIgnored, wUnseen);
            setup.WordTranslations.AddRange(
                new WordTranslation { Word = wExisting, Translation = "penalty" },
                new WordTranslation { Word = wCardless, Translation = "heart" });

            var cExisting = new SrsCardReview
            {
                UserId = UserId,
                Word = wExisting,
                NextReviewAt = FixedNowUtc,
            };
            var cKnownActive = new SrsCardReview
            {
                UserId = UserId,
                Word = wKnownActive,
                IsSuspended = false,
                NextReviewAt = FixedNowUtc,
            };
            setup.SrsCardReviews.AddRange(cExisting, cKnownActive);
            await setup.SaveChangesAsync();

            languageId = pt.LanguageId;
            cardlessWordId = wCardless.WordId;
            existingCardId = cExisting.SrsCardReviewId;
            knownActiveCardId = cKnownActive.SrsCardReviewId;
        }

        // 1. GetDeckSavedTerms: excludes status 0, maps card/ignored flags, filters onlyWithoutCard & unaccent search in Postgres.
        await using (var termsCtx = db.Context())
        {
            var termsCtrl = CreateController(termsCtx);
            var allTerms = (await termsCtrl.GetDeckSavedTerms(languageId)).Value!;
            Assert.Equal(4, allTerms.TotalCount);
            Assert.DoesNotContain(allTerms.Items, i => i.Term == "oculto");
            Assert.Equal(existingCardId, Assert.Single(allTerms.Items, i => i.Term == "sanção").SrsCardReviewId);
            Assert.True(Assert.Single(allTerms.Items, i => i.Term == "ignorado").IsIgnored);

            var withoutCard = (await termsCtrl.GetDeckSavedTerms(languageId, onlyWithoutCard: true)).Value!;
            Assert.Equal(new[] { "coração", "ignorado" }, withoutCard.Items.Select(i => i.Term).OrderBy(t => t).ToArray());

            var unaccentSearch = (await termsCtrl.GetDeckSavedTerms(languageId, search: "sancao")).Value!;
            Assert.Equal(["sanção"], unaccentSearch.Items.Select(i => i.Term));
        }

        // 2. CreateDeckCard from saved WordId works under AutoCreate=Never.
        await using (var fromSavedCtx = db.Context())
        {
            var res = Assert.IsType<ObjectResult>((await CreateController(fromSavedCtx).CreateDeckCard(languageId, new SrsCreateDeckCardDto
            {
                WordId = cardlessWordId,
                Tags = ["noun", "core"],
            })).Result);
            Assert.Equal(201, res.StatusCode);
            var dto = Assert.IsType<SrsCreateDeckCardResultDto>(res.Value);
            Assert.True(dto.Created);
            Assert.False(dto.WordCreated);
            Assert.Equal("coração", dto.Card.Term);
            Assert.Equal("noun,core", dto.Card.Tags);
        }

        // 3. CreateDeckCard by new Term atomically persists Word, WordTranslation, SrsPhrase, and SrsCardReview.
        int createdNewCardId;
        await using (var createNewCtx = db.Context())
        {
            var res = Assert.IsType<ObjectResult>((await CreateController(createNewCtx).CreateDeckCard(languageId, new SrsCreateDeckCardDto
            {
                Term = "  Montanha ",
                Translation = "mountain",
                WordStatus = 2,
                ExampleSentence = "A montanha é alta.",
                Tags = ["nature", "noun"],
            })).Result);
            Assert.Equal(201, res.StatusCode);
            var dto = Assert.IsType<SrsCreateDeckCardResultDto>(res.Value);
            Assert.True(dto.Created);
            Assert.True(dto.WordCreated);
            Assert.Equal("montanha", dto.Card.Term);
            Assert.Equal("mountain", dto.Card.Translation);
            Assert.Equal("nature,noun", dto.Card.Tags);
            Assert.Equal(1, dto.Card.SavedExampleCount);
            createdNewCardId = dto.Card.SrsCardReviewId;
        }

        await using (var verifyCtx = db.Context())
        {
            var card = await verifyCtx.SrsCardReviews
                .AsNoTracking()
                .Include(c => c.Word).ThenInclude(w => w.Translation)
                .SingleAsync(c => c.SrsCardReviewId == createdNewCardId);
            var phrase = await verifyCtx.SrsPhrases
                .AsNoTracking()
                .SingleAsync(p => p.UserId == UserId && p.WordId == card.WordId);
            Assert.Equal("montanha", card.Word.Term);
            Assert.Equal("mountain", card.Word.Translation.Translation);
            Assert.Equal("A montanha é alta.", phrase.Sentence);
            Assert.Equal(phrase.SrsPhraseId, card.SelectedExamplePhraseId);
        }

        // 4. CreateDeckCard with existing term opens the existing card without duplicating rows.
        await using (var replayCreateCtx = db.Context())
        {
            var res = Assert.IsType<OkObjectResult>((await CreateController(replayCreateCtx).CreateDeckCard(languageId, new SrsCreateDeckCardDto
            {
                Term = "MONTANHA",
            })).Result);
            var dto = Assert.IsType<SrsCreateDeckCardResultDto>(res.Value);
            Assert.True(dto.AlreadyExisted);
            Assert.False(dto.Created);
            Assert.Equal(createdNewCardId, dto.Card.SrsCardReviewId);
        }

        // 5. Bulk suspend active Known card retires it as Known (CanUndo=false), and replay checks CardIds set parity.
        await using (var bulkCtx = db.Context())
        {
            var ctrl = CreateController(bulkCtx);
            var res = Assert.IsType<SrsBulkCardActionResultDto>(
                Assert.IsType<OkObjectResult>((await ctrl.BulkUpdateDeckCards(languageId, new SrsBulkCardActionRequestDto
                {
                    OperationId = "pg-known-1",
                    Action = "suspend",
                    CardIds = [knownActiveCardId],
                })).Result).Value);
            Assert.Equal([knownActiveCardId], res.AffectedCardIds);
            Assert.False(res.CanUndo);

            var replayOk = Assert.IsType<SrsBulkCardActionResultDto>(
                Assert.IsType<OkObjectResult>((await ctrl.BulkUpdateDeckCards(languageId, new SrsBulkCardActionRequestDto
                {
                    OperationId = "pg-known-1",
                    Action = "suspend",
                    CardIds = [knownActiveCardId],
                })).Result).Value);
            Assert.True(replayOk.Replayed);

            Assert.IsType<ConflictObjectResult>((await ctrl.BulkUpdateDeckCards(languageId, new SrsBulkCardActionRequestDto
            {
                OperationId = "pg-known-1",
                Action = "suspend",
                CardIds = [existingCardId],
            })).Result);
        }

        await using (var verifyKnownCtx = db.Context())
        {
            var knownCard = await verifyKnownCtx.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == knownActiveCardId);
            Assert.True(knownCard.IsSuspended);
            Assert.Equal(SrsSuspendReasons.Known, knownCard.SuspendReason);
        }
    }

    private static string Connection()
    {
        var value = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
        if (new NpgsqlConnectionStringBuilder(value).Database != "studycheck")
            throw new InvalidOperationException("Synthetic checks require Database=studycheck.");
        return value;
    }

    private sealed class Database(string schema, DbContextOptions<AppDbContext> options) : IAsyncDisposable
    {
        public AppDbContext Context(params IInterceptor[] interceptors) =>
            new(new DbContextOptionsBuilder<AppDbContext>(options).AddInterceptors(interceptors).Options);

        public static async Task<Database> Create()
        {
            var schema = "srs_browser_" + Guid.NewGuid().ToString("N");
            await using var connection = new NpgsqlConnection(Connection());
            await connection.OpenAsync();
            await new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS unaccent SCHEMA public", connection).ExecuteNonQueryAsync();
            await new NpgsqlCommand($"CREATE SCHEMA {schema}", connection).ExecuteNonQueryAsync();
            var settings = new NpgsqlConnectionStringBuilder(Connection()) { SearchPath = $"{schema},public" };
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(settings.ToString(), o => o.EnableRetryOnFailure(5, TimeSpan.FromMilliseconds(100), null))
                .Options;
            var db = new Database(schema, options);
            await using var c = db.Context();
            await c.Database.ExecuteSqlRawAsync(c.Database.GenerateCreateScript());
            return db;
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(Connection());
            await connection.OpenAsync();
            await new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection).ExecuteNonQueryAsync();
        }
    }
}
