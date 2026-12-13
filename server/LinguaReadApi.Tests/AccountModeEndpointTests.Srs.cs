using System.Net;
using System.Net.Http.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [PostgresStudyFact]
    public Task Postgres_SharedLocalReadersResumeNextDayReviewsSeparately() =>
        VerifyNextDayReviewsAsync(AccountMode.SharedLocal);

    [PostgresStudyFact]
    public Task Postgres_OnlineLearnersResumeNextDayReviewsSeparately() =>
        VerifyNextDayReviewsAsync(AccountMode.Online);

    private static async Task VerifyNextDayReviewsAsync(string mode)
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        var language = new Language { Name = "Review test language", Code = "en-x-srs" };
        db.Languages.Add(language);
        await db.SaveChangesAsync();

        using var fixture = new Fixture(mode, target.ConnectionString);
        using var firstBrowser = fixture.Client();
        using var secondBrowser = fixture.Client();
        const string firstEmail = "first-reader@example.test";
        const string secondEmail = "second-reader@example.test";
        SignedIn first;
        SignedIn second;
        if (mode == AccountMode.Online)
        {
            var @operator = await OpenOnlineEnrollmentAsync(fixture, firstBrowser);
            first = await EnrollOnlineLearnerAsync(fixture, firstBrowser, @operator, firstEmail);
            second = await EnrollOnlineLearnerAsync(fixture, secondBrowser, @operator, secondEmail);
        }
        else
        {
            first = await Select(firstBrowser, (await Create(firstBrowser, "First reader", null)).Id);
            second = await Select(secondBrowser, (await Create(secondBrowser, "Second reader", null)).Id);
        }

        var studyDay = DateOnly.FromDateTime(fixture.Clock.GetUtcNow().UtcDateTime);
        var tomorrow = studyDay.AddDays(1);
        var firstDue = tomorrow.ToDateTime(new TimeOnly(4, 0), DateTimeKind.Utc);
        var secondDue = tomorrow.ToDateTime(new TimeOnly(6, 0), DateTimeKind.Utc);
        var firstCard = await CreateReviewCardAsync(firstBrowser, first, 4, "first private definition");
        var secondCard = await CreateReviewCardAsync(secondBrowser, second, 6, "second private definition");
        Assert.NotEqual(firstCard.SrsCardReviewId, secondCard.SrsCardReviewId);
        Assert.NotEqual(firstCard.WordId, secondCard.WordId);

        var firstReviewed = await GradeAsync(firstBrowser, first, firstCard, 3, "review-day-one");
        var secondReviewed = await GradeAsync(secondBrowser, second, secondCard, 3, "review-day-one");
        Assert.Equal(firstDue, firstReviewed.NextReviewAt);
        Assert.Equal(secondDue, secondReviewed.NextReviewAt);
        Assert.NotEqual(firstReviewed.SrsReviewLogId, secondReviewed.SrsReviewLogId);
        Assert.Empty(await DueAsync(firstBrowser, first));
        Assert.Empty(await DueAsync(secondBrowser, second));
        Assert.Equal(HttpStatusCode.OK, (await Send(firstBrowser, HttpMethod.Post, "/api/auth/logout", new { }, first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(secondBrowser, HttpMethod.Post, "/api/auth/logout", new { }, second)).StatusCode);

        fixture.Clock.SetUtcNow(new DateTimeOffset(firstDue.AddSeconds(-1)));
        var firstReader = mode == AccountMode.Online
            ? await Login(firstBrowser, firstEmail, Password)
            : await Select(firstBrowser, first.Status.UserId!.Value);
        var secondReader = mode == AccountMode.Online
            ? await Login(secondBrowser, secondEmail, Password)
            : await Select(secondBrowser, second.Status.UserId!.Value);
        Assert.NotEqual(first.Context, firstReader.Context);
        Assert.NotEqual(second.Context, secondReader.Context);
        Assert.Empty(await DueAsync(firstBrowser, firstReader));
        Assert.Empty(await DueAsync(secondBrowser, secondReader));

        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var resumedFirst = Assert.Single(await DueAsync(firstBrowser, firstReader));
        Assert.Equal(firstCard.SrsCardReviewId, resumedFirst.SrsCardReviewId);
        Assert.Equal(firstCard.Translation, resumedFirst.Translation);
        Assert.Empty(await DueAsync(secondBrowser, secondReader));
        await RejectPeerReviewAsync(secondBrowser, secondReader, resumedFirst);
        var firstToday = await GradeAsync(firstBrowser, firstReader, resumedFirst, 2, "review-day-two");
        Assert.Equal(HttpStatusCode.NotFound, (await Send(secondBrowser, HttpMethod.Get, "/api/srs/last-review",
            session: secondReader)).StatusCode);

        fixture.Clock.SetUtcNow(new DateTimeOffset(secondDue));
        Assert.Empty(await DueAsync(firstBrowser, firstReader));
        var resumedSecond = Assert.Single(await DueAsync(secondBrowser, secondReader));
        Assert.Equal(secondCard.SrsCardReviewId, resumedSecond.SrsCardReviewId);
        Assert.Equal(secondCard.Translation, resumedSecond.Translation);
        await RejectPeerReviewAsync(firstBrowser, firstReader, resumedSecond);
        var secondToday = await GradeAsync(secondBrowser, secondReader, resumedSecond, 0, "review-day-two");
        Assert.NotEqual(firstToday.SrsReviewLogId, secondToday.SrsReviewLogId);

        var history = await db.SrsReviewLogs.AsNoTracking().OrderBy(x => x.ReviewedAt).ToListAsync();
        Assert.Equal(4, history.Count);
        CheckHistory(firstReader, firstCard, 2, firstDue, firstReviewed, firstToday);
        CheckHistory(secondReader, secondCard, 0, secondDue, secondReviewed, secondToday);

        async Task<SrsDueCardDto> CreateReviewCardAsync(HttpClient browser, SignedIn reader, int dayStart, string definition)
        {
            var settings = await Send(browser, HttpMethod.Put, "/api/usersettings",
                new { defaultLanguageId = language.LanguageId, srsDayStartHour = dayStart, srsMaxIntervalDays = 1 }, reader);
            Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
            var added = await Send(browser, HttpMethod.Post, $"/api/srs/decks/{language.LanguageId}/cards",
                new { term = "example", translation = definition }, reader);
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
            var row = (await added.Content.ReadFromJsonAsync<SrsCreateDeckCardResultDto>())!.Card;
            var card = Assert.Single(await DueAsync(browser, reader));
            Assert.Equal(row.SrsCardReviewId, card.SrsCardReviewId);
            Assert.Equal("example", card.Term);
            Assert.Equal(definition, card.Translation);
            return card;
        }

        async Task<SrsDueCardDto[]> DueAsync(HttpClient browser, SignedIn reader)
        {
            var response = await Send(browser, HttpMethod.Get, $"/api/srs/due?languageId={language.LanguageId}", session: reader);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<SrsDueCardDto[]>())!;
        }

        void CheckHistory(SignedIn reader, SrsDueCardDto card, int secondGrade, DateTime reviewedAt,
            SrsReviewResultDto firstReview, SrsReviewResultDto secondReview)
        {
            var own = history.Where(x => x.UserId == reader.Status.UserId).ToArray();
            Assert.Equal(new[] { firstReview.SrsReviewLogId, secondReview.SrsReviewLogId }, own.Select(x => x.SrsReviewLogId));
            Assert.All(own, x => Assert.Equal(card.SrsCardReviewId, x.SrsCardReviewId));
            Assert.Equal(new[] { 3, secondGrade }, own.Select(x => x.Grade));
            Assert.Equal(new DateOnly?[] { studyDay, tomorrow }, own.Select(x => x.StudyDay));
            Assert.Equal(reviewedAt, own[1].ReviewedAt);
        }
    }

    private static async Task<SrsReviewResultDto> GradeAsync(HttpClient browser, SignedIn reader,
        SrsDueCardDto card, int grade, string eventId)
    {
        var response = await Send(browser, HttpMethod.Post, "/api/srs/review",
            new SrsReviewSubmitDto
            {
                SrsCardReviewId = card.SrsCardReviewId, SchedulingRevision = card.SchedulingRevision,
                Grade = grade, ClientEventId = eventId
            }, reader);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SrsReviewResultDto>())!;
    }

    private static async Task RejectPeerReviewAsync(HttpClient browser, SignedIn reader, SrsDueCardDto card) =>
        Assert.Equal(HttpStatusCode.NotFound, (await Send(browser, HttpMethod.Post, "/api/srs/review",
            new { card.SrsCardReviewId, card.SchedulingRevision, grade = 2 }, reader)).StatusCode);
}
