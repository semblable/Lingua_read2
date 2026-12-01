using System.Security.Claims;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

public class LessonLoadingOptimizationTests
{
    // --- GetText Tests ---

    [Fact]
    public async Task GetText_ReturnsTextWithWords()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 1, content: "Hola mundo");

        var word = new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "hola", Status = 3 };
        context.Words.Add(word);
        context.WordTranslations.Add(new WordTranslation { WordId = 1, Translation = "hello" });
        context.TextWords.Add(new TextWord { TextWordId = 1, TextId = 1, WordId = 1, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var controller = CreateTextsController(context, userId);
        var result = await controller.GetText(1);

        var okResult = Assert.IsType<ActionResult<TextDetailDto>>(result);
        var dto = okResult.Value;
        Assert.NotNull(dto);
        Assert.Equal(1, dto!.TextId);
        Assert.Equal("Hola mundo", dto.Content);
        Assert.Single(dto.Words);
        Assert.Equal("hola", dto.Words[0].Term);
        Assert.Equal("hello", dto.Words[0].Translation);
        Assert.Equal(3, dto.Words[0].Status);
    }

    [Fact]
    public async Task GetText_ReturnsNotFound_ForOtherUsersText()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 1, content: "Private text");

        var controller = CreateTextsController(context, otherUserId);
        var result = await controller.GetText(1);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task GetText_UpdatesLastAccessedAt()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 1, content: "Test");

        var controller = CreateTextsController(context, userId);
        var result = await controller.GetText(1);

        Assert.NotNull(result.Value);

        // The update is applied synchronously within the request.
        var textAfter = await context.Texts.AsNoTracking().SingleAsync(t => t.TextId == 1);
        Assert.True(textAfter.LastAccessedAt.HasValue,
            "LastAccessedAt should be set after GetText");
    }

    [Fact]
    public async Task GetText_ReturnsLanguageInfo()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 1, content: "Test");

        var controller = CreateTextsController(context, userId);
        var result = await controller.GetText(1);

        var dto = result.Value;
        Assert.NotNull(dto);
        Assert.Equal("Spanish", dto!.LanguageName);
        Assert.Equal("ES", dto.LanguageCode);
        Assert.Equal(1, dto.LanguageId);
    }

    // --- GetWordsByLanguage skipSort Tests ---

    [Fact]
    public async Task GetWordsByLanguage_DefaultSort_ReturnsWordsSortedByTerm()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        SeedWords(context, userId);
        context.ChangeTracker.Clear();

        var controller = CreateWordsController(context, userId);
        var result = await controller.GetWordsByLanguage(1);

        var okResult = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(result);
        var words = okResult.Value!.ToList();
        Assert.Equal(3, words.Count);
        // Default sort is by term ascending
        Assert.Equal("alpha", words[0].Term);
        Assert.Equal("beta", words[1].Term);
        Assert.Equal("gamma", words[2].Term);
    }

    [Fact]
    public async Task GetWordsByLanguage_SkipSort_ReturnsAllWordsWithoutGuaranteedOrder()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        SeedWords(context, userId);
        context.ChangeTracker.Clear();

        var controller = CreateWordsController(context, userId);
        var result = await controller.GetWordsByLanguage(1, skipSort: true);

        var okResult = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(result);
        var words = okResult.Value!.ToList();
        Assert.Equal(3, words.Count);
        // All words should be present regardless of sort
        Assert.Contains(words, w => w.Term == "alpha");
        Assert.Contains(words, w => w.Term == "beta");
        Assert.Contains(words, w => w.Term == "gamma");
    }

    [Fact]
    public async Task GetWordsByLanguage_SkipSort_StillAppliesStatusFilter()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        SeedWords(context, userId);
        context.ChangeTracker.Clear();

        var controller = CreateWordsController(context, userId);
        var result = await controller.GetWordsByLanguage(1, status: "3", skipSort: true);

        var okResult = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(result);
        var words = okResult.Value!.ToList();
        Assert.Single(words);
        Assert.Equal("beta", words[0].Term);
    }

    [Fact]
    public async Task GetWordsByLanguage_ExplicitSort_ReturnsWordsSortedDescending()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        SeedWords(context, userId);
        context.ChangeTracker.Clear();

        var controller = CreateWordsController(context, userId);
        var result = await controller.GetWordsByLanguage(1, sortBy: "term_desc", skipSort: false);

        var okResult = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(result);
        var words = okResult.Value!.ToList();
        Assert.Equal("gamma", words[0].Term);
        Assert.Equal("beta", words[1].Term);
        Assert.Equal("alpha", words[2].Term);
    }

    [Theory]
    [InlineData(false, null, "ORDER BY w.\"Term\"")]
    [InlineData(false, "term_desc", "ORDER BY w.\"Term\" DESC")]
    [InlineData(true, null, null)]
    [InlineData(true, "term_desc", null)]
    public async Task GetWordsByLanguage_SkipSort_ControlsSqlOrdering(
        bool skipSort, string? sortBy, string? expectedOrderBy)
    {
        var capture = new NpgsqlQueryCapture();
        await using var context = capture.CreateContext();
        var controller = CreateWordsController(context, Guid.NewGuid());

        var query = await capture.CaptureAsync(() =>
            controller.GetWordsByLanguage(1, sortBy: sortBy, skipSort: skipSort));

        if (expectedOrderBy == null)
            Assert.DoesNotContain("ORDER BY", query.Sql, StringComparison.OrdinalIgnoreCase);
        else
            Assert.EndsWith(expectedOrderBy, query.Sql.TrimEnd());
    }

    [Fact]
    public async Task GetWordsByLanguage_ReturnsOnlyOwnWords()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        // Add another user
        context.Users.Add(new User { Id = otherUserId, UserName = "other", Email = "other@test.com" });
        context.SaveChanges();

        SeedWords(context, userId);
        // Add a word for the other user
        context.Words.Add(new Word { WordId = 100, UserId = otherUserId, LanguageId = 1, Term = "othersword", Status = 1 });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var controller = CreateWordsController(context, userId);
        var result = await controller.GetWordsByLanguage(1, skipSort: true);

        var words = result.Value!.ToList();
        Assert.Equal(3, words.Count);
        Assert.DoesNotContain(words, w => w.Term == "othersword");
    }

    // --- Helpers ---

    private static TextsController CreateTextsController(AppDbContext context, Guid userId)
    {
        var sp = CreateContextProvider(context);
        var service = new UserActivityService(context, NullLogger<UserActivityService>.Instance);
        var stats = new StatsRecomputeService(sp, NullLogger<StatsRecomputeService>.Instance, new MigrationSignal());
        return new TextsController(context, NullLogger<TextsController>.Instance, service, new WordLinkingChannel(), stats)
        {
            ControllerContext = BuildControllerContext(userId)
        };
    }

    private static IServiceProvider CreateContextProvider(AppDbContext context)
    {
        var services = new ServiceCollection();
        services.AddSingleton(context);
        return services.BuildServiceProvider();
    }

    private static WordsController CreateWordsController(AppDbContext context, Guid userId)
    {
        return new WordsController(context, NullLogger<WordsController>.Instance)
        {
            ControllerContext = BuildControllerContext(userId)
        };
    }

    private static ControllerContext BuildControllerContext(Guid userId)
    {
        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                ], "TestAuth"))
            }
        };
    }

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    private static void SeedUserAndLanguage(AppDbContext context, Guid userId)
    {
        context.Users.Add(new User { Id = userId, UserName = "tester", Email = "tester@example.com" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "ES" });
        context.SaveChanges();
    }

    private static void SeedUserLanguageAndText(AppDbContext context, Guid userId, int textId, string content)
    {
        SeedUserAndLanguage(context, userId);
        context.Texts.Add(new Text
        {
            TextId = textId,
            UserId = userId,
            LanguageId = 1,
            Title = "Test text",
            Content = content
        });
        context.SaveChanges();
    }

    private static void SeedWords(AppDbContext context, Guid userId)
    {
        context.Words.AddRange(
            new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "gamma", Status = 5 },
            new Word { WordId = 2, UserId = userId, LanguageId = 1, Term = "alpha", Status = 1 },
            new Word { WordId = 3, UserId = userId, LanguageId = 1, Term = "beta", Status = 3 }
        );
        context.SaveChanges();
    }

    // --- ETag / Last-Modified support (Feature 3) ---

    [Fact]
    public async Task GetText_SetsETagAndLastModifiedHeaders()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        context.Texts.Add(new Text
        {
            TextId = 1, UserId = userId, LanguageId = 1, Title = "T", Content = "hello",
            StatsUpdatedAt = new DateTime(2026, 5, 1, 10, 30, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc),
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var controller = CreateTextsController(context, userId);
        var result = await controller.GetText(1);

        Assert.NotNull(result.Value);
        var etag = controller.Response.Headers.ETag.ToString();
        Assert.False(string.IsNullOrWhiteSpace(etag));
        Assert.StartsWith("\"text-v3-1-", etag);
        var lastModified = controller.Response.Headers.LastModified.ToString();
        Assert.False(string.IsNullOrWhiteSpace(lastModified));
        // RFC 1123 ("Fri, 01 May 2026 10:30:00 GMT")
        Assert.Contains("2026", lastModified);
        Assert.EndsWith("GMT", lastModified);
    }

    [Fact]
    public async Task GetText_WithMatchingIfNoneMatch_Returns304()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        context.Texts.Add(new Text
        {
            TextId = 2, UserId = userId, LanguageId = 1, Title = "T", Content = "hello",
            StatsUpdatedAt = new DateTime(2026, 5, 1, 10, 30, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc),
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        // First request: capture the ETag the server returns.
        var first = CreateTextsController(context, userId);
        await first.GetText(2);
        var etag = first.Response.Headers.ETag.ToString();
        Assert.False(string.IsNullOrEmpty(etag));

        // Second request: echo the ETag in If-None-Match → server should 304.
        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag;
        var result = await second.GetText(2);

        var status = Assert.IsType<StatusCodeResult>(result.Result);
        Assert.Equal(304, status.StatusCode);
        // Cache headers should still be present on the 304 response.
        Assert.Equal(etag, second.Response.Headers.ETag.ToString());
        Assert.False(string.IsNullOrEmpty(second.Response.Headers.LastModified.ToString()));
        Assert.Equal("private, no-cache", second.Response.Headers.CacheControl.ToString());

        // Wildcard and weak ETag headers also revalidate as 304, while substring-only values do not.
        foreach (var header in new[] { "*", "W/" + etag })
        {
            var recheck = CreateTextsController(context, userId);
            recheck.Request.Headers.IfNoneMatch = header;
            Assert.Equal(304, Assert.IsType<StatusCodeResult>((await recheck.GetText(2)).Result).StatusCode);
        }

        foreach (var nonMatching in new[] { etag.Trim('"'), $"w/{etag}" })
        {
            var partial = CreateTextsController(context, userId);
            partial.Request.Headers.IfNoneMatch = nonMatching;
            Assert.NotNull((await partial.GetText(2)).Value);
        }
    }

    [Fact]
    public async Task GetText_TreatsUnspecifiedTimestampsAsUtcInHeadersAndETag()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        var unspecified = new DateTime(2026, 5, 1, 10, 30, 0, DateTimeKind.Unspecified);
        context.Texts.Add(new Text
        {
            TextId = 5, UserId = userId, LanguageId = 1, Title = "T", Content = "hello",
            StatsUpdatedAt = unspecified,
            CreatedAt = unspecified,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var controller = CreateTextsController(context, userId);
        await controller.GetText(5);

        Assert.Equal("Fri, 01 May 2026 10:30:00 GMT", controller.Response.Headers.LastModified.ToString());
        var expectedEpoch = new DateTimeOffset(DateTime.SpecifyKind(unspecified, DateTimeKind.Utc)).ToUnixTimeSeconds();
        Assert.StartsWith($"\"text-v3-5-{expectedEpoch}-", controller.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetText_WithStaleIfNoneMatch_ReturnsBody()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        context.Texts.Add(new Text
        {
            TextId = 3, UserId = userId, LanguageId = 1, Title = "T", Content = "hello",
            StatsUpdatedAt = new DateTime(2026, 5, 1, 10, 30, 0, DateTimeKind.Utc),
            CreatedAt = new DateTime(2026, 4, 1, 10, 0, 0, DateTimeKind.Utc),
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var controller = CreateTextsController(context, userId);
        controller.Request.Headers.IfNoneMatch = "\"text-3-9999999999\""; // never matches
        var result = await controller.GetText(3);

        // Full body, not 304.
        Assert.NotNull(result.Value);
        Assert.Equal(3, result.Value!.TextId);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("language")]
    [InlineData("audio")]
    public async Task GetText_RevalidatesLegacyResponseAndChangedStudySource(string change)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        var timestamp = new DateTime(2026, 5, 1, 10, 30, 0, DateTimeKind.Utc);
        context.Languages.Add(new Language { LanguageId = 2, Name = "French", Code = "fr" });
        context.Texts.Add(new Text { TextId = 4, UserId = userId, LanguageId = 1, Content = "one two",
            Title = "Synthetic", CreatedAt = timestamp, StatsUpdatedAt = timestamp });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var first = CreateTextsController(context, userId);
        first.Request.Headers.IfNoneMatch = $"\"text-4-{new DateTimeOffset(timestamp).ToUnixTimeSeconds()}\"";
        var original = Assert.IsType<TextDetailDto>((await first.GetText(4)).Value);
        Assert.Equal(64, original.StudyRevision.Length);
        var etag = first.Response.Headers.ETag.ToString();
        context.ChangeTracker.Clear();
        var text = await context.Texts.SingleAsync(t => t.TextId == 4);
        if (change == "content") text.Content = "new source";
        if (change == "language") text.LanguageId = 2;
        if (change == "audio") text.AudioFilePath = "synthetic-new.mp3";
        await context.SaveChangesAsync(); // StatsUpdatedAt deliberately unchanged.
        context.ChangeTracker.Clear();
        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag;
        var updated = Assert.IsType<TextDetailDto>((await second.GetText(4)).Value);
        Assert.NotEqual(original.StudyRevision, updated.StudyRevision);
        Assert.NotEqual(etag, second.Response.Headers.ETag.ToString());
    }

    [Theory]
    [InlineData("title")]
    [InlineData("tag")]
    [InlineData("linking")]
    [InlineData("subsecond")]
    public async Task GetText_InvalidatesETagWhenMetadataOrSubSecondTimestampChanges(string change)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        var timestamp = new DateTime(2026, 5, 1, 10, 30, 0, 100, DateTimeKind.Utc);
        context.Texts.Add(new Text
        {
            TextId = 6, UserId = userId, LanguageId = 1, Title = "Initial", Tag = "t1",
            Content = "hello", WordLinkingStatus = "processing", CreatedAt = timestamp, StatsUpdatedAt = timestamp
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var initialDto = Assert.IsType<TextDetailDto>((await first.GetText(6)).Value);
        var etag = first.Response.Headers.ETag.ToString();

        context.ChangeTracker.Clear();
        var text = await context.Texts.SingleAsync(t => t.TextId == 6);
        if (change == "title") text.Title = "Renamed";
        if (change == "tag") text.Tag = "t2";
        if (change == "linking") text.WordLinkingStatus = "completed";
        if (change == "subsecond") text.StatsUpdatedAt = timestamp.AddMilliseconds(500);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag;
        var updatedDto = Assert.IsType<TextDetailDto>((await second.GetText(6)).Value);
        Assert.Equal(initialDto.StudyRevision, updatedDto.StudyRevision);
        Assert.NotEqual(etag, second.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetText_InvalidatesETagWhenLinkedWordStatusChangesWithoutBumpingTextStats()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 10, content: "hola");
        context.Words.Add(new Word { WordId = 10, UserId = userId, LanguageId = 1, Term = "hola", Status = 2 });
        context.TextWords.Add(new TextWord { TextWordId = 10, TextId = 10, WordId = 10 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(10)).Value);
        Assert.Equal(2, Assert.Single(initial.Words).Status);
        var etag1 = first.Response.Headers.ETag.ToString();

        var recheck = CreateTextsController(context, userId);
        recheck.Request.Headers.IfNoneMatch = etag1;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await recheck.GetText(10)).Result).StatusCode);
        Assert.Equal(etag1, recheck.Response.Headers.ETag.ToString());

        context.ChangeTracker.Clear();
        var word = await context.Words.SingleAsync(w => w.WordId == 10);
        word.Status = 3; // TotalWords, KnownWords, and StatsUpdatedAt stay unchanged.
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        var updated = Assert.IsType<TextDetailDto>((await second.GetText(10)).Value);
        Assert.Equal(3, Assert.Single(updated.Words).Status);
        Assert.NotEqual(etag1, second.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetText_InvalidatesETagWhenLinkedWordTranslationIsAddedEditedOrCleared()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 11, content: "casa");
        context.Words.Add(new Word { WordId = 11, UserId = userId, LanguageId = 1, Term = "casa", Status = 2 });
        context.TextWords.Add(new TextWord { TextWordId = 11, TextId = 11, WordId = 11 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(11)).Value);
        Assert.Null(Assert.Single(initial.Words).Translation);
        var etag1 = first.Response.Headers.ETag.ToString();

        // Add translation
        var createdAt = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        context.WordTranslations.Add(new WordTranslation { WordId = 11, Translation = "home", CreatedAt = createdAt });
        var word = await context.Words.SingleAsync(w => w.WordId == 11);
        word.LastEditedAt = createdAt;
        word.LastTranslationEditedAt = createdAt;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        var withTranslation = Assert.IsType<TextDetailDto>((await second.GetText(11)).Value);
        Assert.Equal("home", Assert.Single(withTranslation.Words).Translation);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // Same-length translation edit changing timestamps
        var updatedAt = createdAt.AddSeconds(5);
        var translation = await context.WordTranslations.SingleAsync(t => t.WordId == 11);
        translation.Translation = "yard";
        translation.UpdatedAt = updatedAt;
        var word2 = await context.Words.SingleAsync(w => w.WordId == 11);
        word2.LastEditedAt = updatedAt;
        word2.LastTranslationEditedAt = updatedAt;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var third = CreateTextsController(context, userId);
        third.Request.Headers.IfNoneMatch = etag2;
        var edited = Assert.IsType<TextDetailDto>((await third.GetText(11)).Value);
        Assert.Equal("yard", Assert.Single(edited.Words).Translation);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        // Clear translation
        context.WordTranslations.Remove(await context.WordTranslations.SingleAsync(t => t.WordId == 11));
        var word3 = await context.Words.SingleAsync(w => w.WordId == 11);
        word3.LastEditedAt = updatedAt.AddSeconds(5);
        word3.LastTranslationEditedAt = updatedAt.AddSeconds(5);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var fourth = CreateTextsController(context, userId);
        fourth.Request.Headers.IfNoneMatch = etag3;
        var cleared = Assert.IsType<TextDetailDto>((await fourth.GetText(11)).Value);
        Assert.Null(Assert.Single(cleared.Words).Translation);
        Assert.NotEqual(etag3, fourth.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetText_InvalidatesETagWhenTextWordLinkIsAddedOrRemoved()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 12, content: "uno dos");
        context.Words.AddRange(
            new Word { WordId = 12, UserId = userId, LanguageId = 1, Term = "uno", Status = 2 },
            new Word { WordId = 13, UserId = userId, LanguageId = 1, Term = "dos", Status = 3 });
        context.TextWords.Add(new TextWord { TextWordId = 12, TextId = 12, WordId = 12 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(12)).Value);
        Assert.Single(initial.Words);
        var etag1 = first.Response.Headers.ETag.ToString();

        // Add link
        context.TextWords.Add(new TextWord { TextWordId = 13, TextId = 12, WordId = 13 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        var added = Assert.IsType<TextDetailDto>((await second.GetText(12)).Value);
        Assert.Equal(2, added.Words.Count);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // Remove link
        context.TextWords.Remove(await context.TextWords.SingleAsync(tw => tw.TextWordId == 13));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var third = CreateTextsController(context, userId);
        third.Request.Headers.IfNoneMatch = etag2;
        var removed = Assert.IsType<TextDetailDto>((await third.GetText(12)).Value);
        Assert.Single(removed.Words);
        Assert.NotEqual(etag2, third.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetText_ZeroLinkedWordsProducesIdenticalETagFor200And304()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 13, content: "empty words");
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var dto = Assert.IsType<TextDetailDto>((await first.GetText(13)).Value);
        Assert.Empty(dto.Words);
        var etag = first.Response.Headers.ETag.ToString();

        foreach (var header in new[] { etag, "*", $"W/{etag}" })
        {
            var recheck = CreateTextsController(context, userId);
            recheck.Request.Headers.IfNoneMatch = header;
            var status = Assert.IsType<StatusCodeResult>((await recheck.GetText(13)).Result);
            Assert.Equal(304, status.StatusCode);
            Assert.Equal(etag, recheck.Response.Headers.ETag.ToString());
        }
    }

    [Fact]
    public async Task GetText_LinkedWordsWatermarkTreatsUnspecifiedTimestampsAsUtcAndMatchesBetween200And304()
    {
        var t1 = new DateTime(2026, 5, 1, 10, 0, 0, 123, DateTimeKind.Unspecified);
        var t2 = new DateTime(2026, 5, 1, 10, 0, 0, 123, DateTimeKind.Utc);
        var created = new DateTime(2026, 5, 1, 9, 30, 0, DateTimeKind.Unspecified);

        async Task<(string ETag200, string ETag304)> RunWithKindAsync(DateTime editTime, DateTime translationCreated)
        {
            await using var context = CreateContext();
            var userId = Guid.NewGuid();
            SeedUserAndLanguage(context, userId);
            context.Texts.Add(new Text
            {
                TextId = 14, UserId = userId, LanguageId = 1, Title = "T", Content = "uno dos",
                CreatedAt = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc),
                StatsUpdatedAt = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc)
            });
            context.Words.AddRange(
                new Word
                {
                    WordId = 14, UserId = userId, LanguageId = 1, Term = "uno", Status = 2,
                    LastEditedAt = editTime, LastStatusEditedAt = editTime, LastTranslationEditedAt = editTime
                },
                new Word { WordId = 15, UserId = userId, LanguageId = 1, Term = "dos", Status = 3 });
            context.WordTranslations.Add(new WordTranslation
            {
                WordId = 14, Translation = "one", CreatedAt = translationCreated, UpdatedAt = null
            });
            context.TextWords.AddRange(
                new TextWord { TextWordId = 14, TextId = 14, WordId = 14 },
                new TextWord { TextWordId = 15, TextId = 14, WordId = 15 });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();

            var first = CreateTextsController(context, userId);
            Assert.IsType<TextDetailDto>((await first.GetText(14)).Value);
            var etag200 = first.Response.Headers.ETag.ToString();

            var second = CreateTextsController(context, userId);
            second.Request.Headers.IfNoneMatch = etag200;
            Assert.Equal(304, Assert.IsType<StatusCodeResult>((await second.GetText(14)).Result).StatusCode);
            var etag304 = second.Response.Headers.ETag.ToString();
            return (etag200, etag304);
        }

        var (unspec200, unspec304) = await RunWithKindAsync(t1, created);
        var (utc200, utc304) = await RunWithKindAsync(t2, DateTime.SpecifyKind(created, DateTimeKind.Utc));

        Assert.Equal(unspec200, unspec304);
        Assert.Equal(utc200, utc304);
        Assert.Equal(unspec200, utc200);
    }

    [Fact]
    public async Task GetText_InvalidatesETagWhenLinkedWordTermLengthChangesWithoutBumpingTimestamps()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 15, content: "cafe");
        context.Words.Add(new Word { WordId = 16, UserId = userId, LanguageId = 1, Term = "cafe\u0301", Status = 2 });
        context.TextWords.Add(new TextWord { TextWordId = 16, TextId = 15, WordId = 16 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(15)).Value);
        Assert.Equal("cafe\u0301", Assert.Single(initial.Words).Term);
        var etag1 = first.Response.Headers.ETag.ToString();

        context.ChangeTracker.Clear();
        var word = await context.Words.SingleAsync(w => w.WordId == 16);
        word.Term = "café";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        var updated = Assert.IsType<TextDetailDto>((await second.GetText(15)).Value);
        Assert.Equal("café", Assert.Single(updated.Words).Term);
        Assert.NotEqual(etag1, second.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetWordsByLanguage_EmitsETagSupports304_AndIsolatesUsersAndSorts()
    {
        await using var context = CreateContext();
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();
        SeedUserAndLanguage(context, user1);
        context.Users.Add(new User { Id = user2, UserName = "second" });
        SeedWords(context, user1);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateWordsController(context, user1);
        var list = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await first.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal(3, list.Count);
        Assert.Equal("private, no-cache", first.Response.Headers.CacheControl.ToString());
        var etag = first.Response.Headers.ETag.ToString();

        foreach (var header in new[] { etag, "*", $"\"x\", W/{etag}" })
        {
            var cached = CreateWordsController(context, user1);
            cached.Request.Headers.IfNoneMatch = header;
            var res = Assert.IsType<StatusCodeResult>((await cached.GetWordsByLanguage(1, skipSort: true)).Result);
            Assert.Equal(304, res.StatusCode);
            Assert.Equal(etag, cached.Response.Headers.ETag.ToString());
        }

        // Rejects lowercase weak ETag.
        var lowerWeak = CreateWordsController(context, user1);
        lowerWeak.Request.Headers.IfNoneMatch = $"w/{etag}";
        Assert.Equal(3, Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await lowerWeak.GetWordsByLanguage(1, skipSort: true)).Value!.Count());

        // Distinct user and distinct sort key yield different ETags.
        var sorted = CreateWordsController(context, user1);
        sorted.Request.Headers.IfNoneMatch = etag;
        Assert.Equal(3, Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await sorted.GetWordsByLanguage(1, sortBy: "term_desc")).Value!.Count());
        Assert.NotEqual(etag, sorted.Response.Headers.ETag.ToString());

        var otherUserEmpty = CreateWordsController(context, user2);
        Assert.Empty(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await otherUserEmpty.GetWordsByLanguage(1, skipSort: true)).Value!);
        var emptyOtherEtag = otherUserEmpty.Response.Headers.ETag.ToString();
        var otherUserCached = CreateWordsController(context, user2);
        otherUserCached.Request.Headers.IfNoneMatch = emptyOtherEtag;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await otherUserCached.GetWordsByLanguage(1, skipSort: true)).Result).StatusCode);

        // Filtered queries return no-store and omit ETag.
        var filtered = CreateWordsController(context, user1);
        filtered.Request.Headers.IfNoneMatch = "*";
        var filteredItems = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await filtered.GetWordsByLanguage(1, status: "3", skipSort: true)).Value!.ToList();
        Assert.Single(filteredItems);
        Assert.Equal("private, no-store", filtered.Response.Headers.CacheControl.ToString());
        Assert.False(filtered.Response.Headers.ContainsKey("ETag"));
    }

    [Fact]
    public async Task GetWordsByLanguage_InvalidatesETagOnWordStatusTranslationTermLengthAddAndDelete()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        context.Words.Add(new Word { WordId = 20, UserId = userId, LanguageId = 1, Term = "cafe\u0301", Status = 2 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateWordsController(context, userId);
        Assert.Single(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await first.GetWordsByLanguage(1, skipSort: true)).Value!);
        var etag1 = first.Response.Headers.ETag.ToString();

        var word = await context.Words.SingleAsync(w => w.WordId == 20);
        word.Status = 4;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var second = CreateWordsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        Assert.Equal(4, Assert.Single(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await second.GetWordsByLanguage(1, skipSort: true)).Value!).Status);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        context.WordTranslations.Add(new WordTranslation { WordId = 20, Translation = "coffee" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var third = CreateWordsController(context, userId);
        third.Request.Headers.IfNoneMatch = etag2;
        Assert.Equal("coffee", Assert.Single(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await third.GetWordsByLanguage(1, skipSort: true)).Value!).Translation);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        var w2 = await context.Words.SingleAsync(w => w.WordId == 20);
        w2.Term = "café";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var fourth = CreateWordsController(context, userId);
        fourth.Request.Headers.IfNoneMatch = etag3;
        Assert.Equal("café", Assert.Single(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await fourth.GetWordsByLanguage(1, skipSort: true)).Value!).Term);
        var etag4 = fourth.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag3, etag4);

        var added = new Word { WordId = 21, UserId = userId, LanguageId = 1, Term = "agua", Status = 1 };
        context.Words.Add(added);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var fifth = CreateWordsController(context, userId);
        fifth.Request.Headers.IfNoneMatch = etag4;
        Assert.Equal(2, Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await fifth.GetWordsByLanguage(1, skipSort: true)).Value!.Count());
        var etag5 = fifth.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag4, etag5);

        context.Words.Remove(await context.Words.SingleAsync(w => w.WordId == 21));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var sixth = CreateWordsController(context, userId);
        sixth.Request.Headers.IfNoneMatch = etag5;
        Assert.Single(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await sixth.GetWordsByLanguage(1, skipSort: true)).Value!);
        Assert.NotEqual(etag5, sixth.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetText_InvalidatesETagOnSameLengthTermRewriteCancellingStatusSwapAndTimestampFreeTranslationEdit()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserLanguageAndText(context, userId, textId: 16, content: "Casa Otro Nuevo");
        var t0 = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var tBackdated = t0.AddMinutes(5);
        var tNewer = t0.AddHours(1);

        context.Words.AddRange(
            new Word { WordId = 30, UserId = userId, LanguageId = 1, Term = "Casa", Status = 2, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 31, UserId = userId, LanguageId = 1, Term = "Otro", Status = 3, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 32, UserId = userId, LanguageId = 1, Term = "Nuevo", Status = 1, LastEditedAt = tNewer, LastStatusEditedAt = tNewer, LastTranslationEditedAt = tNewer });
        context.WordTranslations.Add(new WordTranslation { WordId = 30, Translation = "pair", CreatedAt = t0, UpdatedAt = t0 });
        context.TextWords.AddRange(
            new TextWord { TextWordId = 30, TextId = 16, WordId = 30 },
            new TextWord { TextWordId = 31, TextId = 16, WordId = 31 },
            new TextWord { TextWordId = 32, TextId = 16, WordId = 32 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        Assert.IsType<TextDetailDto>((await first.GetText(16)).Value);
        var etag1 = first.Response.Headers.ETag.ToString();

        // 1. Same-length Term rewrite without timestamp bump.
        var w30 = await context.Words.SingleAsync(w => w.WordId == 30);
        w30.Term = "casa";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        var afterTermRewrite = Assert.IsType<TextDetailDto>((await second.GetText(16)).Value);
        Assert.Equal("casa", afterTermRewrite.Words.Single(w => w.WordId == 30).Term);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // 2. Cancelling backdated offline status swap (earlier than Word 32's timestamps).
        var swapA = await context.Words.SingleAsync(w => w.WordId == 30);
        var swapB = await context.Words.SingleAsync(w => w.WordId == 31);
        swapA.Status = 3;
        swapA.LastEditedAt = tBackdated;
        swapA.LastStatusEditedAt = tBackdated;
        swapB.Status = 2;
        swapB.LastEditedAt = tBackdated;
        swapB.LastStatusEditedAt = tBackdated;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var third = CreateTextsController(context, userId);
        third.Request.Headers.IfNoneMatch = etag2;
        var afterSwap = Assert.IsType<TextDetailDto>((await third.GetText(16)).Value);
        Assert.Equal(3, afterSwap.Words.Single(w => w.WordId == 30).Status);
        Assert.Equal(2, afterSwap.Words.Single(w => w.WordId == 31).Status);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        // 3. Same-length translation edit without any timestamp bump.
        var trans = await context.WordTranslations.SingleAsync(t => t.WordId == 30);
        trans.Translation = "dual";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var fourth = CreateTextsController(context, userId);
        fourth.Request.Headers.IfNoneMatch = etag3;
        var afterTranslation = Assert.IsType<TextDetailDto>((await fourth.GetText(16)).Value);
        Assert.Equal("dual", afterTranslation.Words.Single(w => w.WordId == 30).Translation);
        Assert.NotEqual(etag3, fourth.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task GetWordsByLanguage_InvalidatesETagOnSameLengthTermRewriteCancellingStatusSwapAndTimestampFreeTranslationEdit()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        var t0 = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        var tBackdated = t0.AddMinutes(5);
        var tNewer = t0.AddHours(1);

        context.Words.AddRange(
            new Word { WordId = 40, UserId = userId, LanguageId = 1, Term = "Casa", Status = 2, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 41, UserId = userId, LanguageId = 1, Term = "Otro", Status = 3, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 42, UserId = userId, LanguageId = 1, Term = "Nuevo", Status = 1, LastEditedAt = tNewer, LastStatusEditedAt = tNewer, LastTranslationEditedAt = tNewer });
        context.WordTranslations.Add(new WordTranslation { WordId = 40, Translation = "pair", CreatedAt = t0, UpdatedAt = t0 });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateWordsController(context, userId);
        Assert.Equal(3, Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await first.GetWordsByLanguage(1, skipSort: true)).Value!.Count());
        var etag1 = first.Response.Headers.ETag.ToString();

        // 1. Same-length Term rewrite without timestamp bump.
        var w40 = await context.Words.SingleAsync(w => w.WordId == 40);
        w40.Term = "casa";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var second = CreateWordsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag1;
        var afterTermRewrite = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await second.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal("casa", afterTermRewrite.Single(w => w.WordId == 40).Term);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // 2. Cancelling backdated offline status swap (earlier than Word 42's timestamps).
        var swapA = await context.Words.SingleAsync(w => w.WordId == 40);
        var swapB = await context.Words.SingleAsync(w => w.WordId == 41);
        swapA.Status = 3;
        swapA.LastEditedAt = tBackdated;
        swapA.LastStatusEditedAt = tBackdated;
        swapB.Status = 2;
        swapB.LastEditedAt = tBackdated;
        swapB.LastStatusEditedAt = tBackdated;
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var third = CreateWordsController(context, userId);
        third.Request.Headers.IfNoneMatch = etag2;
        var afterSwap = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await third.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal(3, afterSwap.Single(w => w.WordId == 40).Status);
        Assert.Equal(2, afterSwap.Single(w => w.WordId == 41).Status);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        // 3. Same-length translation edit without any timestamp bump.
        var trans = await context.WordTranslations.SingleAsync(t => t.WordId == 40);
        trans.Translation = "dual";
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var fourth = CreateWordsController(context, userId);
        fourth.Request.Headers.IfNoneMatch = etag3;
        var afterTranslation = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await fourth.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal("dual", afterTranslation.Single(w => w.WordId == 40).Translation);
        Assert.NotEqual(etag3, fourth.Response.Headers.ETag.ToString());
    }

    [Theory]
    [InlineData("languageCode")]
    [InlineData("languageName")]
    [InlineData("isAudioLesson")]
    public async Task GetText_InvalidatesETagWhenLanguageMetadataOrIsAudioLessonChangesWithoutBumpingStatsUpdatedAt(string change)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        SeedUserAndLanguage(context, userId);
        var timestamp = new DateTime(2026, 5, 1, 10, 30, 0, DateTimeKind.Utc);
        context.Texts.Add(new Text
        {
            TextId = 17, UserId = userId, LanguageId = 1, Title = "Lesson", Content = "hola",
            IsAudioLesson = false, CreatedAt = timestamp, StatsUpdatedAt = timestamp
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var first = CreateTextsController(context, userId);
        var initialDto = Assert.IsType<TextDetailDto>((await first.GetText(17)).Value);
        var etag = first.Response.Headers.ETag.ToString();

        context.ChangeTracker.Clear();
        var language = await context.Languages.SingleAsync(l => l.LanguageId == 1);
        var text = await context.Texts.SingleAsync(t => t.TextId == 17);
        if (change == "languageCode") language.Code = "es-MX";
        if (change == "languageName") language.Name = "Castilian";
        if (change == "isAudioLesson") text.IsAudioLesson = true;
        await context.SaveChangesAsync(); // StatsUpdatedAt deliberately unchanged.
        context.ChangeTracker.Clear();

        var second = CreateTextsController(context, userId);
        second.Request.Headers.IfNoneMatch = etag;
        var updatedDto = Assert.IsType<TextDetailDto>((await second.GetText(17)).Value);
        Assert.Equal(initialDto.StudyRevision, updatedDto.StudyRevision);
        Assert.NotEqual(etag, second.Response.Headers.ETag.ToString());
        if (change == "languageCode") Assert.Equal("es-MX", updatedDto.LanguageCode);
        if (change == "languageName") Assert.Equal("Castilian", updatedDto.LanguageName);
        if (change == "isAudioLesson") Assert.True(updatedDto.IsAudioLesson);
    }
}
