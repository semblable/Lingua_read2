using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

/// <summary>Controller + EF InMemory integration tests for SRS detailed stats, card info, forecast, heatmap, and duration tracking.</summary>
public class SrsDetailedStatsTests
{
    private static readonly DateTime FixedNowUtc = new(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);

    private static AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static SrsController CreateController(AppDbContext context, Guid userId, TimeProvider clock) =>
        new(context, Mock.Of<IStoryGenerationServiceFactory>(), clock)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "TestAuth"))
                }
            }
        };

    private static T Unwrap<T>(ActionResult<T> result) where T : class =>
        result.Value ?? Assert.IsType<T>(Assert.IsAssignableFrom<ObjectResult>(result.Result).Value);

    private static Guid SeedBase(AppDbContext context, UserSettings? settings = null)
    {
        var userId = Guid.NewGuid();
        settings ??= new UserSettings();
        settings.UserId = userId;
        context.UserSettings.Add(settings);
        if (!context.Languages.Any(l => l.LanguageId == 1))
            context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
        if (!context.Languages.Any(l => l.LanguageId == 2))
            context.Languages.Add(new Language { LanguageId = 2, Name = "French", Code = "fr" });
        context.SaveChanges();
        return userId;
    }

    private static Word AddWord(AppDbContext context, Guid userId, int wordId, int languageId = 1, int status = 2, string? term = null, string? translation = null)
    {
        var word = new Word
        {
            WordId = wordId,
            UserId = userId,
            LanguageId = languageId,
            Term = term ?? $"word{wordId}",
            Status = status,
        };
        if (translation != null)
        {
            word.Translation = new WordTranslation { WordId = wordId, Translation = translation };
        }
        context.Words.Add(word);
        return word;
    }

    [Fact]
    public async Task GetForecast_ReturnsAdditiveBreakdown_AndRespectsOverdueBoundary()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);

        var today = SrsDay.UserDay(FixedNowUtc, 0, SrsDay.DefaultDayStartHour);
        var todayStartUtc = SrsDay.DayStartUtc(today, 0, SrsDay.DefaultDayStartHour);

        AddWord(context, userId, 1, languageId: 1);
        AddWord(context, userId, 2, languageId: 1);
        AddWord(context, userId, 3, languageId: 1);
        AddWord(context, userId, 4, languageId: 1);
        AddWord(context, userId, 5, languageId: 2);

        context.SrsCardReviews.AddRange(
            // Graduated Young due at TodayStartUtc -> NOT overdue
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userId, HasEverGraduated = true, LastReviewedAt = todayStartUtc.AddDays(-5), Interval = 5, NextReviewAt = todayStartUtc },
            // Graduated Mature due yesterday -> overdue
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, HasEverGraduated = true, LastReviewedAt = todayStartUtc.AddDays(-31), Interval = 30, NextReviewAt = todayStartUtc.AddMinutes(-5) },
            // Learning buried until day 2
            new SrsCardReview { SrsCardReviewId = 3, WordId = 3, UserId = userId, IsLearning = true, LastReviewedAt = FixedNowUtc.AddHours(-1), NextReviewAt = todayStartUtc, BuriedUntil = todayStartUtc.AddDays(2).AddHours(1) },
            // Suspended excluded
            new SrsCardReview { SrsCardReviewId = 4, WordId = 4, UserId = userId, HasEverGraduated = true, LastReviewedAt = todayStartUtc.AddDays(-1), Interval = 5, NextReviewAt = todayStartUtc, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual },
            // Language 2 excluded when filtering languageId=1
            new SrsCardReview { SrsCardReviewId = 5, WordId = 5, UserId = userId, HasEverGraduated = true, LastReviewedAt = todayStartUtc.AddDays(-1), Interval = 5, NextReviewAt = todayStartUtc });
        context.SaveChanges();

        var forecast = Unwrap(await CreateController(context, userId, clock).GetForecast(languageId: 1, days: 5));

        Assert.Equal(5, forecast.Count);
        Assert.Equal(2, forecast[0].Count);
        Assert.Equal(1, forecast[0].OverdueCount);
        Assert.Equal(1, forecast[0].YoungCount);
        Assert.Equal(1, forecast[0].MatureCount);
        Assert.Equal(0, forecast[0].LearningCount);
        Assert.Equal(2, forecast[0].CumulativeCount);

        Assert.Equal(1, forecast[2].Count);
        Assert.Equal(1, forecast[2].LearningCount);
        Assert.Equal(3, forecast[2].CumulativeCount);
    }

    [Fact]
    public async Task GetHeatmap_FiltersByLanguageAndYear_AndPreservesStudyDayAcrossTimezoneRollover()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);

        AddWord(context, userId, 1, languageId: 1);
        AddWord(context, userId, 2, languageId: 2);
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userId, HasEverGraduated = true, LastReviewedAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, HasEverGraduated = true, LastReviewedAt = FixedNowUtc });

        context.SrsReviewLogs.AddRange(
            // UTC timestamp is 2026-01-01, but StudyDay stamped in negative offset is 2025-12-31
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = new DateTime(2026, 1, 1, 2, 0, 0, DateTimeKind.Utc), StudyDay = new DateOnly(2025, 12, 31) },
            // UTC timestamp is 2026-06-15, StudyDay is 2026-06-14
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = new DateTime(2026, 6, 15, 1, 30, 0, DateTimeKind.Utc), StudyDay = new DateOnly(2026, 6, 14) },
            // Reading credit on 2026-06-15 -> excluded
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Reading, ReviewedAt = FixedNowUtc },
            // Language 2 review on 2026-06-15 -> excluded when filtering languageId=1
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 2, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc, StudyDay = new DateOnly(2026, 6, 15) });
        context.SaveChanges();

        var controller = CreateController(context, userId, clock);

        var year2025 = Unwrap(await controller.GetHeatmap(languageId: 1, year: 2025));
        var entry2025 = Assert.Single(year2025);
        Assert.Equal("2025-12-31", entry2025.Date);
        Assert.Equal(1, entry2025.ReviewCount);

        var year2026Lang1 = Unwrap(await controller.GetHeatmap(languageId: 1, year: 2026));
        var entry2026 = Assert.Single(year2026Lang1);
        Assert.Equal("2026-06-14", entry2026.Date);
        Assert.Equal(1, entry2026.ReviewCount);
    }

    [Fact]
    public async Task GetStats_ReturnsCardStatusCounts_DesiredRetention_AndDurationMetrics()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context, new UserSettings { SrsDesiredRetention = 0.88 });
        var today = SrsDay.UserDay(FixedNowUtc, 0, SrsDay.DefaultDayStartHour);

        for (int i = 1; i <= 7; i++)
            AddWord(context, userId, i, languageId: 1, status: i == 4 ? SrsCardLifecycle.StatusIgnored : i == 5 ? SrsCardLifecycle.StatusKnown : 2);

        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userId, HasEverGraduated = true, Interval = 10, LastReviewedAt = FixedNowUtc.AddDays(-1), NextReviewAt = FixedNowUtc.AddDays(9) },
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual },
            new SrsCardReview { SrsCardReviewId = 3, WordId = 3, UserId = userId, IsSuspended = true, SuspendReason = SrsSuspendReasons.Leech },
            new SrsCardReview { SrsCardReviewId = 4, WordId = 4, UserId = userId, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual }, // Ignored word -> StatusSuspendedCards
            new SrsCardReview { SrsCardReviewId = 5, WordId = 5, UserId = userId, IsSuspended = true, SuspendReason = SrsSuspendReasons.Known },
            new SrsCardReview { SrsCardReviewId = 6, WordId = 6, UserId = userId, BuriedUntil = FixedNowUtc.AddHours(6) },
            new SrsCardReview { SrsCardReviewId = 7, WordId = 7, UserId = userId, BuriedUntil = FixedNowUtc.AddHours(-1) }); // expired bury -> active

        context.SrsReviewLogs.AddRange(
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc, StudyDay = today, DurationMs = 3000 },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Learn, ReviewedAt = FixedNowUtc.AddMinutes(-5), StudyDay = today, DurationMs = 5000 },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc.AddMinutes(-10), StudyDay = today, DurationMs = null },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Reading, ReviewedAt = FixedNowUtc, DurationMs = 9999 },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc.AddDays(-10), StudyDay = today.AddDays(-10), DurationMs = 4000 },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc.AddDays(-35), StudyDay = today.AddDays(-35), DurationMs = 20000 });
        context.SaveChanges();

        var stats = Unwrap(await CreateController(context, userId, clock).GetStats());

        Assert.Equal(2, stats.SuspendedCards);
        Assert.Equal(2, stats.StatusSuspendedCards);
        Assert.Equal(1, stats.BuriedCards);
        Assert.Equal(0.88, stats.DesiredRetention);
        Assert.Equal(3, stats.ReviewsTodayCount);
        Assert.Equal(8000, stats.TodayDurationMs);
        Assert.Equal(2, stats.TodayTimedReviewsCount);
        Assert.Equal(3, stats.TimedReviewsCount30d);
        Assert.Equal(4000.0, stats.AvgReviewDurationMs30d);
        Assert.Equal(2, stats.TotalCards); // AvailableCards excludes suspended (2..5) and buried (6), leaving cards 1 & 7
    }

    [Fact]
    public async Task GetStats_TotalCardsExcludesBuriedAndSuspended_SupplementTracksThem()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);

        AddWord(context, userId, 1, languageId: 1);
        AddWord(context, userId, 2, languageId: 1);
        AddWord(context, userId, 3, languageId: 1);
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userId, NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, NextReviewAt = FixedNowUtc, BuriedUntil = FixedNowUtc.AddHours(2) },
            new SrsCardReview { SrsCardReviewId = 3, WordId = 3, UserId = userId, NextReviewAt = FixedNowUtc, IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual });
        context.SaveChanges();

        var stats = Unwrap(await CreateController(context, userId, clock).GetStats());

        Assert.Equal(1, stats.TotalCards);
        Assert.Equal(1, stats.BuriedCards);
        Assert.Equal(1, stats.SuspendedCards);
    }

    [Fact]
    public async Task GetDetailedStats_EmptyDeck_AndSingleCard_ReturnValidPayloads()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);
        var controller = CreateController(context, userId, clock);

        var empty = Unwrap(await controller.GetDetailedStats());
        Assert.Equal("2026-06-15", empty.TodayDate);
        Assert.Equal(0, empty.CardCounts.TotalAll);
        Assert.Equal(0, empty.Today.ReviewsCount);
        Assert.Equal(24, empty.HourlyBreakdown.Count);
        Assert.Equal(30, empty.ReviewsHistory.Buckets.Count);
        Assert.Empty(empty.Leeches);

        AddWord(context, userId, 1, languageId: 1, term: "uno");
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 1,
            WordId = 1,
            UserId = userId,
            CreatedAt = FixedNowUtc,
            NextReviewAt = FixedNowUtc,
        });
        context.SaveChanges();

        var single = Unwrap(await controller.GetDetailedStats());
        Assert.Equal(1, single.CardCounts.TotalAll);
        Assert.Equal(1, single.CardCounts.New);
        Assert.Equal(1, single.CardCounts.TotalActive);
        Assert.Equal(1, single.AddedCards.TotalAdded);
    }

    [Fact]
    public async Task GetDetailedStats_MultiStateStreamingAndReadingIsolation_FiltersLanguageAndUser()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context, new UserSettings { SrsLeechThreshold = 8, SrsDesiredRetention = 0.90 });
        var otherUserId = SeedBase(context);
        var today = SrsDay.UserDay(FixedNowUtc, 0, SrsDay.DefaultDayStartHour);

        AddWord(context, userId, 1, languageId: 1, status: 1, term: "uno", translation: "one");
        AddWord(context, userId, 2, languageId: 1, status: 2, term: "dos", translation: "two");
        AddWord(context, userId, 3, languageId: 1, status: 3, term: "tres", translation: "three");
        AddWord(context, userId, 4, languageId: 1, status: 4, term: "cuatro", translation: "four");
        AddWord(context, userId, 5, languageId: 1, status: SrsCardLifecycle.StatusIgnored, term: "cinco");
        AddWord(context, userId, 6, languageId: 2, status: 2, term: "bonjour");
        AddWord(context, otherUserId, 7, languageId: 1, status: 2, term: "other");

        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userId, CreatedAt = FixedNowUtc.AddDays(-2), NextReviewAt = FixedNowUtc },
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, CreatedAt = FixedNowUtc.AddDays(-10), LastReviewedAt = FixedNowUtc.AddDays(-1), NextReviewAt = FixedNowUtc, HasEverGraduated = true, Interval = 5, Stability = 5.0, Difficulty = 4.5, Lapses = 5 },
            new SrsCardReview { SrsCardReviewId = 3, WordId = 3, UserId = userId, CreatedAt = FixedNowUtc.AddDays(-15), LastReviewedAt = FixedNowUtc.AddDays(-2), NextReviewAt = FixedNowUtc.AddDays(28), HasEverGraduated = true, Interval = 30, Stability = 30.0, Difficulty = 3.5 },
            new SrsCardReview { SrsCardReviewId = 4, WordId = 4, UserId = userId, CreatedAt = FixedNowUtc.AddDays(-5), LastReviewedAt = FixedNowUtc.AddDays(-1), NextReviewAt = FixedNowUtc.AddDays(5), HasEverGraduated = true, Interval = 6, BuriedUntil = FixedNowUtc.AddDays(1), Stability = 6.0, Difficulty = 5.0 },
            new SrsCardReview { SrsCardReviewId = 5, WordId = 5, UserId = userId, CreatedAt = FixedNowUtc.AddDays(-5), IsSuspended = true, SuspendReason = SrsSuspendReasons.Manual },
            new SrsCardReview { SrsCardReviewId = 6, WordId = 6, UserId = userId, CreatedAt = FixedNowUtc, LastReviewedAt = FixedNowUtc, NextReviewAt = FixedNowUtc.AddDays(1), HasEverGraduated = true, Interval = 2 },
            new SrsCardReview { SrsCardReviewId = 7, WordId = 7, UserId = otherUserId, CreatedAt = FixedNowUtc, LastReviewedAt = FixedNowUtc, NextReviewAt = FixedNowUtc.AddDays(1), HasEverGraduated = true, Interval = 2 });

        context.SrsReviewLogs.AddRange(
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 2, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc, StudyDay = today, OldInterval = 3, NewInterval = 5, DurationMs = 2500 },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 3, Grade = 2, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc.AddDays(-1), StudyDay = today.AddDays(-1), OldInterval = 20, NewInterval = 30, DurationMs = 3500 },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 3, Grade = 2, Kind = (int)SrsReviewKind.Reading, ReviewedAt = FixedNowUtc, DurationMs = 8000 },
            // Lang 2 and other user logs must be filtered out
            new SrsReviewLog { UserId = userId, SrsCardReviewId = 6, Grade = 0, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc, StudyDay = today, DurationMs = 1500 },
            new SrsReviewLog { UserId = otherUserId, SrsCardReviewId = 7, Grade = 0, Kind = (int)SrsReviewKind.Review, ReviewedAt = FixedNowUtc, StudyDay = today, DurationMs = 1500 });
        context.SaveChanges();

        var detailed = Unwrap(await CreateController(context, userId, clock).GetDetailedStats(languageId: 1, range: "1m"));

        Assert.Equal(5, detailed.CardCounts.TotalAll);
        Assert.Equal(1, detailed.CardCounts.New);
        Assert.Equal(1, detailed.CardCounts.Young);
        Assert.Equal(1, detailed.CardCounts.Mature);
        Assert.Equal(1, detailed.CardCounts.Buried);
        Assert.Equal(1, detailed.CardCounts.SuspendedByStatus);
        Assert.Equal(3, detailed.CardCounts.TotalActive);

        Assert.Equal(1, detailed.Today.ReviewsCount);
        Assert.Equal(2500, detailed.Today.TotalDurationMs);
        Assert.Equal(2, detailed.ReviewsHistory.TotalReviews);
        Assert.Equal(1, detailed.ReviewsHistory.Buckets[^1].ReadingCredit);
        Assert.Equal(2, detailed.CalendarHeatmap.CurrentStreak);
        Assert.Equal(1, detailed.CardsMaturedThisWeek);
        var leech = Assert.Single(detailed.Leeches);
        Assert.Equal(2, leech.SrsCardReviewId);
    }

    [Fact]
    public async Task GetCardInfo_EnforcesUserIsolation_AndWordWithoutCardReturns404()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userA = SeedBase(context);
        var userB = SeedBase(context);

        AddWord(context, userA, 1, term: "casa", translation: "house");
        AddWord(context, userA, 2, term: "sin_tarjeta");
        context.SrsCardReviews.Add(new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userA, NextReviewAt = FixedNowUtc });
        context.SaveChanges();

        var controllerB = CreateController(context, userB, clock);
        Assert.IsType<NotFoundResult>((await controllerB.GetCardInfo(1)).Result);
        Assert.IsType<NotFoundResult>((await controllerB.GetCardInfoByWord(1)).Result);

        var controllerA = CreateController(context, userA, clock);
        Assert.IsType<NotFoundResult>((await controllerA.GetCardInfoByWord(2)).Result);
    }

    [Fact]
    public async Task GetCardInfo_IncludesReadingCreditInHistory_ExcludesFromDuration_AndCapsAt500()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);

        AddWord(context, userId, 1, languageId: 1, term: "correr", translation: "to run");
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 1,
            WordId = 1,
            UserId = userId,
            HasEverGraduated = true,
            LastReviewedAt = FixedNowUtc.AddDays(-2),
            NextReviewAt = FixedNowUtc.AddDays(8),
            Interval = 10,
            Stability = null, // SM-2 unbackfilled -> triggers estimation for Retrievability
            Difficulty = null,
            Repetitions = 504,
        });
        context.SrsPhrases.AddRange(
            new SrsPhrase { SrsPhraseId = 1, UserId = userId, WordId = 1, Sentence = "Me gusta correr." },
            new SrsPhrase { SrsPhraseId = 2, UserId = userId, WordId = 1, Sentence = "Correr es bueno." });

        var firstReviewAt = FixedNowUtc.AddDays(-10);
        for (int i = 0; i < 504; i++)
        {
            context.SrsReviewLogs.Add(new SrsReviewLog
            {
                UserId = userId,
                SrsCardReviewId = 1,
                Grade = 2,
                Kind = (int)SrsReviewKind.Review,
                ReviewedAt = firstReviewAt.AddMinutes(i),
                DurationMs = i < 10 ? 2000 : null,
            });
        }
        // Newest row is Reading credit with DurationMs that must NOT count toward review duration or FirstReviewedAt
        context.SrsReviewLogs.Add(new SrsReviewLog
        {
            UserId = userId,
            SrsCardReviewId = 1,
            Grade = 2,
            Kind = (int)SrsReviewKind.Reading,
            ReviewedAt = FixedNowUtc,
            DurationMs = 9999,
        });
        context.SaveChanges();

        var controller = CreateController(context, userId, clock);
        var byCard = Unwrap(await controller.GetCardInfo(1));
        var byWord = Unwrap(await controller.GetCardInfoByWord(1));

        foreach (var info in new[] { byCard, byWord })
        {
            Assert.Equal("correr", info.Term);
            Assert.Equal("to run", info.Translation);
            Assert.Equal("Spanish", info.LanguageName);
            Assert.Equal("review", info.State);
            Assert.Equal(2, info.PhraseCount);
            Assert.NotNull(info.Retrievability);
            Assert.Equal(firstReviewAt, info.FirstReviewedAt);
            Assert.Equal(505, info.TotalLogCount);
            Assert.Equal(500, info.History.Count);
            Assert.Equal((int)SrsReviewKind.Reading, info.History[0].Kind);
            Assert.Equal(20_000, info.TotalReviewDurationMs);
            Assert.Equal(10, info.TimedReviewCount);
            Assert.Equal(2000.0, info.AvgReviewDurationMs);

            for (int i = 1; i < info.History.Count; i++)
            {
                Assert.True(info.History[i - 1].ReviewedAt >= info.History[i].ReviewedAt);
            }
        }
    }

    [Fact]
    public async Task SubmitReview_ClampsDurationMs_NeverRejectsWith400_AndUndoRemovesDuration()
    {
        // Prove data annotations on SrsReviewSubmitDto never reject extreme DurationMs
        foreach (var extreme in new int?[] { 900_000, -5, 0, null })
        {
            var probe = new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 2, DurationMs = extreme };
            var validationErrors = new List<ValidationResult>();
            Assert.True(Validator.TryValidateObject(probe, new ValidationContext(probe), validationErrors, validateAllProperties: true));
        }

        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context, new UserSettings { SrsStatusSyncMode = "off" });

        AddWord(context, userId, 1, languageId: 1);
        context.SrsCardReviews.Add(new SrsCardReview
        {
            SrsCardReviewId = 1,
            WordId = 1,
            UserId = userId,
            NextReviewAt = FixedNowUtc.AddHours(-1),
            CreatedAt = FixedNowUtc.AddDays(-1),
        });
        context.SaveChanges();

        var controller = CreateController(context, userId, clock);

        // 1. 900_000 -> clamped to 60_000
        var r1 = Unwrap(await controller.SubmitReview(new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 2, DurationMs = 900_000 }));
        var log1 = await context.SrsReviewLogs.AsNoTracking().SingleAsync(l => l.SrsReviewLogId == r1.SrsReviewLogId);
        Assert.Equal(60_000, log1.DurationMs);

        var statsAfterSubmit = Unwrap(await controller.GetStats());
        Assert.Equal(60_000, statsAfterSubmit.TodayDurationMs);
        Assert.Equal(1, statsAfterSubmit.TodayTimedReviewsCount);
        Assert.Equal(1, statsAfterSubmit.TimedReviewsCount30d);
        Assert.Equal(60_000.0, statsAfterSubmit.AvgReviewDurationMs30d);

        // Undo removes duration from totals
        var undoResult = await controller.UndoLastReview(new SrsUndoDto { SrsReviewLogId = r1.SrsReviewLogId });
        Assert.IsType<OkObjectResult>(undoResult);

        var statsAfterUndo = Unwrap(await controller.GetStats());
        Assert.Equal(0, statsAfterUndo.TodayDurationMs);
        Assert.Equal(0, statsAfterUndo.TodayTimedReviewsCount);
        Assert.Equal(0, statsAfterUndo.TimedReviewsCount30d);
        Assert.Null(statsAfterUndo.AvgReviewDurationMs30d);

        // 2. Negative duration (-5) -> stored as null
        clock.Advance(TimeSpan.FromMinutes(1));
        var r2 = Unwrap(await controller.SubmitReview(new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 2, DurationMs = -5 }));
        var log2 = await context.SrsReviewLogs.AsNoTracking().SingleAsync(l => l.SrsReviewLogId == r2.SrsReviewLogId);
        Assert.Null(log2.DurationMs);

        // 3. Null duration -> stored as null
        clock.Advance(TimeSpan.FromMinutes(1));
        var r3 = Unwrap(await controller.SubmitReview(new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 2, DurationMs = null }));
        var log3 = await context.SrsReviewLogs.AsNoTracking().SingleAsync(l => l.SrsReviewLogId == r3.SrsReviewLogId);
        Assert.Null(log3.DurationMs);

        // 4. Zero duration (0) -> stored as 0 (counts as timed)
        clock.Advance(TimeSpan.FromMinutes(1));
        var r4 = Unwrap(await controller.SubmitReview(new SrsReviewSubmitDto { SrsCardReviewId = 1, Grade = 2, DurationMs = 0 }));
        var log4 = await context.SrsReviewLogs.AsNoTracking().SingleAsync(l => l.SrsReviewLogId == r4.SrsReviewLogId);
        Assert.Equal(0, log4.DurationMs);

        var statsAfterZero = Unwrap(await controller.GetStats());
        Assert.Equal(3, statsAfterZero.ReviewsTodayCount);
        Assert.Equal(1, statsAfterZero.TodayTimedReviewsCount);
        Assert.Equal(0, statsAfterZero.TodayDurationMs);
        Assert.Equal(0.0, statsAfterZero.AvgReviewDurationMs30d);
    }

    [Fact]
    public async Task GetDetailedStats_OutOfRangeHeatmapYear_Returns200AndClampsYear()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);
        var controller = CreateController(context, userId, clock);

        var lowResult = await controller.GetDetailedStats(heatmapYear: 0);
        Assert.IsType<OkObjectResult>(lowResult.Result);
        Assert.Equal(1970, Unwrap(lowResult).CalendarHeatmap.SelectedYear);

        var highResult = await controller.GetDetailedStats(heatmapYear: 9999);
        Assert.IsType<OkObjectResult>(highResult.Result);
        Assert.Equal(2100, Unwrap(highResult).CalendarHeatmap.SelectedYear);
    }

    [Fact]
    public async Task GetCardInfo_ReturnsNullBuriedUntilWhenExpired_AndPreservesFutureBuriedUntil()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);

        AddWord(context, userId, 1, languageId: 1, term: "expired");
        AddWord(context, userId, 2, languageId: 1, term: "active-bury");
        var futureBuriedUntil = FixedNowUtc.AddHours(6);
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userId, NextReviewAt = FixedNowUtc, BuriedUntil = FixedNowUtc.AddMinutes(-1) },
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userId, NextReviewAt = FixedNowUtc, BuriedUntil = futureBuriedUntil });
        context.SaveChanges();

        var controller = CreateController(context, userId, clock);
        var expiredInfo = Unwrap(await controller.GetCardInfo(1));
        Assert.Null(expiredInfo.BuriedUntil);

        var activeInfo = Unwrap(await controller.GetCardInfo(2));
        Assert.Equal(futureBuriedUntil, activeInfo.BuriedUntil);
    }

    [Fact]
    public async Task ApplyReadingCredit_LeavesDurationNull_AndIdempotentReplayPreservesOriginalDurationMs()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context, new UserSettings { SrsStatusSyncMode = "off" });

        AddWord(context, userId, 1, languageId: 1, term: "leer");
        AddWord(context, userId, 2, languageId: 1, term: "repasar");
        context.SrsCardReviews.AddRange(
            new SrsCardReview
            {
                SrsCardReviewId = 1,
                WordId = 1,
                UserId = userId,
                HasEverGraduated = true,
                IsLearning = false,
                LastReviewedAt = FixedNowUtc.AddDays(-2),
                NextReviewAt = FixedNowUtc,
                Interval = 5,
                Stability = 5.0,
                Difficulty = 5.0,
            },
            new SrsCardReview
            {
                SrsCardReviewId = 2,
                WordId = 2,
                UserId = userId,
                NextReviewAt = FixedNowUtc.AddHours(-1),
                CreatedAt = FixedNowUtc.AddDays(-1),
            });
        context.SaveChanges();

        var controller = CreateController(context, userId, clock);

        var readingResult = await controller.ApplyReadingCredit(1);
        Assert.IsType<OkObjectResult>(readingResult);
        var readingLog = await context.SrsReviewLogs.AsNoTracking().SingleAsync(l => l.SrsCardReviewId == 1);
        Assert.Equal((int)SrsReviewKind.Reading, readingLog.Kind);
        Assert.Null(readingLog.DurationMs);

        var first = Unwrap(await controller.SubmitReview(new SrsReviewSubmitDto
        {
            SrsCardReviewId = 2,
            Grade = 2,
            ClientEventId = "evt-duration-replay",
            DurationMs = 4321,
        }));

        clock.Advance(TimeSpan.FromMinutes(1));
        var replay = Unwrap(await controller.SubmitReview(new SrsReviewSubmitDto
        {
            SrsCardReviewId = 2,
            Grade = 0,
            ClientEventId = "evt-duration-replay",
            DurationMs = 9999,
        }));

        Assert.Equal(first.SrsReviewLogId, replay.SrsReviewLogId);
        var logs = await context.SrsReviewLogs.AsNoTracking()
            .Where(l => l.SrsCardReviewId == 2 && l.ClientEventId == "evt-duration-replay")
            .ToListAsync();
        var saved = Assert.Single(logs);
        Assert.Equal(4321, saved.DurationMs);
    }

    [Fact]
    public async Task SimulateWorkload_FiltersUserAndLanguage_ShiftsBuriedToDay1_AndRejectsInvalidModelState()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userA = SeedBase(context, new UserSettings { SrsDesiredRetention = 0.90 });
        var userB = SeedBase(context);

        AddWord(context, userA, 1, languageId: 1);
        AddWord(context, userA, 2, languageId: 1);
        AddWord(context, userA, 3, languageId: 2);
        AddWord(context, userB, 4, languageId: 1);

        context.SrsCardReviews.AddRange(
            // User A, Lang 1: 1 due review card + 1 untouched new card
            new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = userA, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-5), NextReviewAt = FixedNowUtc, Interval = 5, Stability = 5.0, Difficulty = 5.0 },
            new SrsCardReview { SrsCardReviewId = 2, WordId = 2, UserId = userA, IsLearning = false, LastReviewedAt = null, NextReviewAt = FixedNowUtc },
            // User A, Lang 2: must be excluded when languageId=1
            new SrsCardReview { SrsCardReviewId = 3, WordId = 3, UserId = userA, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-5), NextReviewAt = FixedNowUtc, Interval = 5, Stability = 5.0, Difficulty = 5.0 },
            // User B, Lang 1: must be excluded for userA
            new SrsCardReview { SrsCardReviewId = 4, WordId = 4, UserId = userB, HasEverGraduated = true, LastReviewedAt = FixedNowUtc.AddDays(-5), NextReviewAt = FixedNowUtc, Interval = 5, Stability = 5.0, Difficulty = 5.0 });
        context.SaveChanges();

        var controllerA = CreateController(context, userA, clock);
        var happyResult = await controllerA.SimulateWorkload(new SrsSimulationRequestDto
        {
            LanguageId = 1,
            Days = 10,
            NewCardsPerDay = 5,
            MaxReviewsPerDay = 50,
            UnlimitedNewCards = false,
            IncludeTradeoffCurve = true,
        });
        Assert.IsType<OkObjectResult>(happyResult.Result);
        var sim = Unwrap(happyResult);
        Assert.Equal(10, sim.DailyProjection.Count);
        Assert.Equal(5, sim.TradeoffCurve?.Count);
        Assert.Equal(1, sim.DailyProjection[0].Reviews);
        Assert.Equal(1, sim.DailyProjection.Sum(d => d.NewCards));

        // Buried card shifts from Day 0 to Day 1
        var card1 = await context.SrsCardReviews.SingleAsync(c => c.SrsCardReviewId == 1);
        card1.BuriedUntil = FixedNowUtc.AddDays(1);
        await context.SaveChangesAsync();

        var buriedSim = Unwrap(await controllerA.SimulateWorkload(new SrsSimulationRequestDto
        {
            LanguageId = 1,
            Days = 5,
            NewCardsPerDay = 0,
            MaxReviewsPerDay = 50,
            UnlimitedNewCards = false,
        }));
        Assert.Equal(0, buriedSim.DailyProjection[0].Reviews);
        Assert.Equal(1, buriedSim.DailyProjection[1].Reviews);

        // Invalid model state -> 400 BadRequest
        controllerA.ModelState.AddModelError("Days", "The field Days must be between 1 and 365.");
        var badResult = await controllerA.SimulateWorkload(new SrsSimulationRequestDto { Days = 0 });
        Assert.IsType<BadRequestObjectResult>(badResult.Result);
    }

    [Fact]
    public async Task SimulateWorkload_FiniteNewCardsWaitUntilDueAndUnburied()
    {
        using var context = CreateContext();
        var clock = new FakeTimeProvider(new DateTimeOffset(FixedNowUtc));
        var userId = SeedBase(context);
        const int offset = 330;
        const int dayStart = SrsDay.DefaultDayStartHour;
        var today = SrsDay.UserDay(FixedNowUtc, offset, dayStart);
        var tomorrow = SrsDay.DayStartUtc(today.AddDays(1), offset, dayStart);

        for (int id = 1; id <= 4; id++) AddWord(context, userId, id, languageId: 1);
        context.SrsCardReviews.AddRange(
            new SrsCardReview { WordId = 1, UserId = userId, NextReviewAt = FixedNowUtc, BuriedUntil = tomorrow },
            new SrsCardReview { WordId = 2, UserId = userId, NextReviewAt = tomorrow.AddDays(1) },
            new SrsCardReview { WordId = 3, UserId = userId, NextReviewAt = tomorrow.AddDays(2) },
            new SrsCardReview { WordId = 4, UserId = userId, NextReviewAt = FixedNowUtc, IsSuspended = true });
        await context.SaveChangesAsync();

        var result = Unwrap(await CreateController(context, userId, clock).SimulateWorkload(new SrsSimulationRequestDto
        {
            LanguageId = 1,
            Days = 3,
            NewCardsPerDay = 5,
            MaxReviewsPerDay = 50,
            UnlimitedNewCards = false,
            IncludeTradeoffCurve = true,
            TimezoneOffsetMinutes = offset,
        }));
        Assert.Equal(new[] { 0, 1, 1 }, result.DailyProjection.Select(day => day.NewCards));
        Assert.Equal(5, result.TradeoffCurve?.Count);
    }
}
