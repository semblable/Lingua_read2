using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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

    private static SrsController CreateController(AppDbContext context, Guid? userId = null) =>
        new(context, Mock.Of<IStoryGenerationServiceFactory>(), new FakeTimeProvider(FixedNowUtc))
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

    private static string Connection()
    {
        var value = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
        if (new NpgsqlConnectionStringBuilder(value).Database != "studycheck")
            throw new InvalidOperationException("Synthetic checks require Database=studycheck.");
        return value;
    }

    private sealed class Database(string schema, DbContextOptions<AppDbContext> options) : IAsyncDisposable
    {
        public AppDbContext Context() => new(options);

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
