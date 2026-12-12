using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

public class PostgresStudyFactAttribute : FactAttribute
{
    public PostgresStudyFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")))
            Skip = "Set LINGUA_STUDY_TEST_POSTGRES to the isolated studycheck database; CI supplies it.";
    }
}

// Separate schemas do not isolate database-wide extension creation. Keep setup
// sequential across classes; concurrency within each test remains unchanged.
[CollectionDefinition("Postgres study database")]
public class PostgresStudyDatabaseCollection { }

[Collection("Postgres study database")]
public class PostgresStudyActivityTests
{
    private static readonly Guid UserId = Guid.Parse("deadbeef-0000-0000-0000-000000000044");
    private static ControllerContext Identity => new() { HttpContext = new DefaultHttpContext {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, UserId.ToString())], "test")) } };

    [PostgresStudyFact]
    public async Task GetText_ReadsChapterBodyOnce_AndSkipsWordsAndAccessWriteFor304And404()
    {
        await using var db = await Database.Create();
        await using var setup = db.Context();
        var terms = Enumerable.Range(2, 500).Select(id => new Word
        {
            WordId = id, UserId = UserId, LanguageId = 1, Term = $"word{id}", Status = 3
        }).ToArray();
        var chapter = (await setup.Texts.FindAsync(1))!;
        chapter.Content = string.Join(' ', terms.Select(word => word.Term));
        chapter.StructuredContent = JsonSerializer.Serialize(new[] { new ReaderContentBlock { Text = chapter.Content } });
        chapter.SrtContent = "1\n00:00:00,000 --> 00:00:03,000\none\n";
        chapter.StatsUpdatedAt = new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc).AddMilliseconds(123);
        setup.Words.AddRange(terms);
        setup.TextWords.AddRange(terms.Select(word => new TextWord { TextWordId = word.WordId, TextId = 1, WordId = word.WordId }));
        setup.WordTranslations.Add(new WordTranslation { WordId = terms[0].WordId, Translation = "first definition" });
        await setup.SaveChangesAsync();

        var commands = new TextDetailCommandCapture();
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();
        var controller = Texts(reader, provider);
        var dto = Assert.IsType<TextDetailDto>((await controller.GetText(1)).Value);
        Assert.Equal(chapter.Content, dto.Content);
        Assert.Equal(chapter.Content, Assert.Single(dto.StructuredContent).Text);
        Assert.True(dto.HasSrtContent);
        Assert.Null(dto.SrtContent);
        Assert.Equal(terms.Select(word => word.Term), dto.Words.Select(word => word.Term));
        Assert.Equal("first definition", dto.Words[0].Translation);
        Assert.Null(dto.Words[1].Translation);
        Assert.All(dto.Words, word => Assert.Equal(3, word.Status));
        Assert.Equal("Thu, 12 Nov 2026 10:00:00 GMT", controller.Response.Headers.LastModified.ToString());
        Assert.Equal("private, no-cache", controller.Response.Headers.CacheControl.ToString());
        var etag = controller.Response.Headers.ETag.ToString();

        Assert.Equal(3, commands.Items.Count);
        var (body, words, access) = (commands.Items[0], commands.Items[1], commands.Items[2]);
        Assert.Contains("\"Content\"", body.Sql);
        Assert.Contains("\"StructuredContent\"", body.Sql);
        Assert.DoesNotContain("\"TextWords\"", body.Sql);
        Assert.Contains("FROM \"TextWords\"", words.Sql);
        Assert.DoesNotContain("\"Content\"", words.Sql);
        Assert.DoesNotContain("\"StructuredContent\"", words.Sql);
        Assert.NotNull(body.TransactionId);
        Assert.Equal(body.TransactionId, words.TransactionId);
        Assert.Equal(IsolationLevel.RepeatableRead, body.Isolation);
        Assert.StartsWith("UPDATE \"Texts\"", access.Sql);
        Assert.Contains("\"LastAccessedAt\"", access.Sql);
        Assert.NotEqual(body.TransactionId, access.TransactionId);
        Assert.NotNull(await setup.Texts.Where(text => text.TextId == 1).Select(text => text.LastAccessedAt).SingleAsync());

        foreach (var header in new[] { etag, "*", $"\"other\", W/{etag}" })
        {
            commands.Items.Clear();
            controller = Texts(reader, provider);
            controller.Request.Headers.IfNoneMatch = header;
            var cached = Assert.IsType<StatusCodeResult>((await controller.GetText(1)).Result);
            Assert.Equal(304, cached.StatusCode);
            Assert.Equal(etag, controller.Response.Headers.ETag.ToString());
            Assert.Equal("private, no-cache", controller.Response.Headers.CacheControl.ToString());
            Assert.Equal(2, commands.Items.Count);
            Assert.Equal(body.Sql, commands.Items[0].Sql);
            var watermarkSql = commands.Items[1].Sql;
            Assert.Single(Regex.Matches(watermarkSql, "\"TextWords\""));
            Assert.Single(Regex.Matches(watermarkSql, "\"Words\""));
            Assert.DoesNotContain("\"Content\"", watermarkSql);
            Assert.DoesNotContain("\"StructuredContent\"", watermarkSql);
            Assert.DoesNotContain("ORDER BY", watermarkSql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AS \"Term\"", watermarkSql);
            Assert.NotNull(commands.Items[0].TransactionId);
            Assert.Equal(commands.Items[0].TransactionId, commands.Items[1].TransactionId);
            Assert.Equal(IsolationLevel.RepeatableRead, commands.Items[0].Isolation);
        }

        foreach (var invalidHeader in new[] { etag.Trim('"'), $"w/{etag}" })
        {
            commands.Items.Clear();
            controller = Texts(reader, provider);
            controller.Request.Headers.IfNoneMatch = invalidHeader;
            Assert.IsType<TextDetailDto>((await controller.GetText(1)).Value);
            Assert.Equal(3, commands.Items.Count);
            Assert.Equal(body.Sql, commands.Items[0].Sql);
            Assert.Equal(words.Sql, commands.Items[1].Sql);
            Assert.StartsWith("UPDATE \"Texts\"", commands.Items[2].Sql);
        }

        commands.Items.Clear();
        controller = Texts(reader, provider);
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "test"));
        controller.Request.Headers.IfNoneMatch = "*";
        Assert.IsType<NotFoundResult>((await controller.GetText(1)).Result);
        Assert.Equal(body.Sql, Assert.Single(commands.Items).Sql);
        Assert.False(controller.Response.Headers.ContainsKey("ETag"));
        Assert.False(controller.Response.Headers.ContainsKey("LastModified"));
    }

    [PostgresStudyFact]
    public async Task GetText_ReadsWordLinksFromTheSameSnapshotDuringAnEdit()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.TextWords.Add(new TextWord { TextId = 1, WordId = 1 });
        await writer.SaveChangesAsync();

        var commands = new TextDetailCommandCapture(async cancellationToken =>
        {
            var chapter = await writer.Texts.SingleAsync(text => text.TextId == 1, cancellationToken);
            chapter.Content = "changed";
            writer.TextWords.Remove(await writer.TextWords.SingleAsync(link => link.TextId == 1, cancellationToken));
            writer.TextWords.Add(new TextWord
            {
                TextId = 1,
                Word = new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "changed", Status = 2 }
            });
            await writer.SaveChangesAsync(cancellationToken);
        });
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var controller = Texts(reader, provider);
        controller.HttpContext.RequestAborted = timeout.Token;

        var original = Assert.IsType<TextDetailDto>((await controller.GetText(1)).Value);
        Assert.Equal("one two. one!", original.Content);
        Assert.Equal("one", Assert.Single(original.Words).Term);
        Assert.Equal(Revision, original.StudyRevision);

        var next = Texts(reader, provider);
        next.Request.Headers.IfNoneMatch = controller.Response.Headers.ETag;
        var updated = Assert.IsType<TextDetailDto>((await next.GetText(1)).Value);
        Assert.Equal("changed", updated.Content);
        Assert.Equal("changed", Assert.Single(updated.Words).Term);
        Assert.NotEqual(original.StudyRevision, updated.StudyRevision);
        Assert.NotEqual(controller.Response.Headers.ETag, next.Response.Headers.ETag);
    }

    [PostgresStudyFact]
    public async Task GetText_RetriesBothReadsAfterATransientWordQueryFailure()
    {
        await using var db = await Database.Create();
        var commands = new TextDetailCommandCapture(_ => throw new PostgresException(
            "Synthetic transient failure", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure));
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();
        var controller = Texts(reader, provider);

        var dto = Assert.IsType<TextDetailDto>((await controller.GetText(1)).Value);
        Assert.Equal("one two. one!", dto.Content);
        Assert.Empty(dto.Words);
        Assert.Equal(5, commands.Items.Count);
        Assert.Equal(commands.Items[0].Sql, commands.Items[2].Sql);
        Assert.Equal(commands.Items[1].Sql, commands.Items[3].Sql);
        Assert.Equal(commands.Items[0].TransactionId, commands.Items[1].TransactionId);
        Assert.Equal(commands.Items[2].TransactionId, commands.Items[3].TransactionId);
        Assert.NotEqual(commands.Items[0].TransactionId, commands.Items[2].TransactionId);
        Assert.StartsWith("UPDATE \"Texts\"", commands.Items[4].Sql);
    }

    [PostgresStudyFact]
    public async Task GetText_CancelsTheReadSnapshotWithoutWritingAccessTime()
    {
        await using var db = await Database.Create();
        using var request = new CancellationTokenSource();
        var commands = new TextDetailCommandCapture(cancellationToken =>
        {
            request.Cancel();
            return Task.FromCanceled(cancellationToken);
        });
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();
        var controller = Texts(reader, provider);
        controller.HttpContext.RequestAborted = request.Token;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.GetText(1));
        Assert.Null(reader.Database.CurrentTransaction);
        Assert.False(controller.Response.Headers.ContainsKey("ETag"));
        Assert.Equal(2, commands.Items.Count);
        Assert.Contains("FROM \"TextWords\"", commands.Items[1].Sql);
        Assert.Null(await reader.Texts.Where(text => text.TextId == 1).Select(text => text.LastAccessedAt).SingleAsync());
    }

    [PostgresStudyFact]
    public async Task GetText_SkipsLastAccessedWrite_WhenRequestIsCancelledAfterRead()
    {
        await using var db = await Database.Create();
        using var request = new CancellationTokenSource();
        var commands = new TextDetailCommandCapture();
        await using var reader = db.Context(commands, new TransactionCommitInterceptor(() => request.Cancel()));
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();
        var controller = Texts(reader, provider);
        controller.HttpContext.RequestAborted = request.Token;

        var dto = Assert.IsType<TextDetailDto>((await controller.GetText(1)).Value);
        Assert.Equal("one two. one!", dto.Content);
        Assert.Equal(2, commands.Items.Count);
        Assert.DoesNotContain(commands.Items, item => item.Sql.StartsWith("UPDATE \"Texts\"", StringComparison.Ordinal));
        Assert.Null(await reader.Texts.Where(text => text.TextId == 1).Select(text => text.LastAccessedAt).SingleAsync());
    }

    [PostgresStudyFact]
    public async Task PortugueseReaderVocabulary_ReturnsRelevantWordsAndPhrasesOnly()
    {
        await using var db = await Database.Create();
        await using var c = db.Context();
        var otherUserId = Guid.NewGuid();
        c.Users.Add(new User { Id = otherUserId, UserName = "another learner" });
        c.Languages.Add(new Language { LanguageId = 2, Code = "pt-BR", Name = "Portuguese",
            CharacterSubstitutions = "´='|a juízo=ajuízo" });
        var chapter = new Text { TextId = 3, UserId = UserId, LanguageId = 2,
            Content = "De repente, ela contá-las-á. Pão fresco para elas. D´água. Guarda-sol-vermelho. Foi a\njuízo e voltou.",
            StructuredContent = """[null,{"type":"paragraph","text":"Num primeiro\n momento."}]""",
            SrtContent = "1\n00:00:00,000 --> 00:00:02,000\nVoz tranquila.\n\n2\n00:00:02,000 --> 00:00:03,000\nchuva-\n\n3\n00:00:03,000 --> 00:00:04,000\nfina\n\n4\n100:00:00,000 --> 100:00:02,000\nBom\n\n5\n100:00:02,000 --> 100:00:04,000\n, dia.\n",
            IsAudioLesson = true };
        c.Texts.Add(chapter);
        c.Words.AddRange(
            new Word { WordId = 2, UserId = UserId, LanguageId = 2, Term = "de repente", Status = 4 },
            new Word { WordId = 3, UserId = UserId, LanguageId = 2, Term = "contá‑las‑á" },
            new Word { WordId = 4, UserId = UserId, LanguageId = 2, Term = "pa\u0303o" },
            new Word { WordId = 5, UserId = UserId, LanguageId = 2, Term = "FRESCO" },
            new Word { WordId = 6, UserId = UserId, LanguageId = 2, Term = "num primeiro momento" },
            new Word { WordId = 7, UserId = UserId, LanguageId = 2, Term = "voz tranquila" },
            new Word { WordId = 8, UserId = UserId, LanguageId = 2, Term = "para ela" },
            new Word { WordId = 9, UserId = UserId, LanguageId = 2, Term = "s" },
            new Word { WordId = 10, UserId = UserId, LanguageId = 2, Term = "ligação legada" },
            new Word { WordId = 11, UserId = UserId, LanguageId = 2, Term = "d’água" },
            new Word { WordId = 12, UserId = UserId, LanguageId = 2, Term = "ausente desta lição" },
            new Word { WordId = 13, UserId = otherUserId, LanguageId = 2, Term = "de repente" },
            new Word { WordId = 14, UserId = UserId, LanguageId = 1, Term = "de repente" },
            new Word { WordId = 15, UserId = UserId, LanguageId = 2, Term = "fresco" },
            new Word { WordId = 16, UserId = UserId, LanguageId = 2, Term = "guarda", Status = 5 },
            new Word { WordId = 17, UserId = UserId, LanguageId = 2, Term = "sol", Status = 4 },
            new Word { WordId = 18, UserId = UserId, LanguageId = 2, Term = "ajuízo", Status = 4 },
            new Word { WordId = 19, UserId = UserId, LanguageId = 2, Term = "chuva-fina", Status = 3 },
            new Word { WordId = 20, UserId = UserId, LanguageId = 2, Term = "bom, dia", Status = 4 },
            new Word { WordId = 21, UserId = UserId, LanguageId = 2, Term = "água", Status = 4 });
        c.TextWords.Add(new TextWord { TextId = 3, WordId = 10 });
        c.WordTranslations.Add(new WordTranslation { WordId = 2, Translation = "suddenly" });
        await c.SaveChangesAsync();
        await c.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Words" ("WordId", "UserId", "LanguageId", "Term", "Status", "CreatedAt")
            SELECT 1000 + i, "UserId", 2, 'irrelevante' || i, 0, now()
            FROM "Texts" CROSS JOIN generate_series(1, 2000) AS i WHERE "TextId" = 3
            """);

        var commands = new TextDetailCommandCapture();
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();
        var controller = Texts(reader, provider);
        var revision = LessonStudyActivity.Revision(chapter.Content, chapter.LanguageId, chapter.AudioFilePath);
        var words = Assert.IsType<List<WordDto>>((await controller.GetReaderVocabulary(3, revision)).Value);
        Assert.Equal("private, no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal(new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 15, 16, 17, 18, 19, 20, 21 }, words.Select(word => word.WordId).Order());
        var phrase = Assert.Single(words, word => word.WordId == 2);
        Assert.Equal(("de repente", 4, "suddenly"), (phrase.Term, phrase.Status, phrase.Translation));
        Assert.Collection(commands.Items,
            chapterQuery => Assert.DoesNotContain("FROM \"Words\"", chapterQuery.Sql),
            vocabularyQuery =>
            {
                Assert.Contains("FROM \"Words\"", vocabularyQuery.Sql);
                Assert.Contains("ANY", vocabularyQuery.Sql);
                Assert.Contains(" ~ ", vocabularyQuery.Sql);
            });
        Assert.IsType<ConflictResult>((await controller.GetReaderVocabulary(3, "old revision")).Result);
        Assert.IsType<NotFoundResult>((await controller.GetReaderVocabulary(1)).Result);

        c.Texts.Add(new Text { TextId = 4, UserId = UserId, LanguageId = 2, Content = "Texto", SegmentationProfile = "pt-custom" });
        await c.SaveChangesAsync();
        Assert.IsType<NotFoundResult>((await controller.GetReaderVocabulary(4)).Result);

        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, otherUserId.ToString())], "test"));
        Assert.IsType<NotFoundResult>((await controller.GetReaderVocabulary(3)).Result);
    }

    [PostgresStudyFact]
    public async Task GetText_InvalidatesETagWhenMetadataLinkingStatusOrSubSecondStatsChange()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        var chapter = await writer.Texts.SingleAsync(t => t.TextId == 1);
        chapter.Title = "Initial";
        chapter.Tag = "tag-a";
        chapter.WordLinkingStatus = "processing";
        chapter.StatsUpdatedAt = new DateTime(2026, 11, 12, 10, 0, 0, 100, DateTimeKind.Utc);
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        async Task<string> FetchETagAsync(string? ifNoneMatch = null)
        {
            var ctrl = Texts(reader, provider);
            if (ifNoneMatch != null) ctrl.Request.Headers.IfNoneMatch = ifNoneMatch;
            var res = await ctrl.GetText(1);
            Assert.IsType<TextDetailDto>(res.Value);
            return ctrl.Response.Headers.ETag.ToString();
        }

        var etag1 = await FetchETagAsync();

        // Title edit (without bumping StatsUpdatedAt) must invalidate ETag.
        chapter.Title = "Updated Title";
        await writer.SaveChangesAsync();
        var etag2 = await FetchETagAsync(etag1);
        Assert.NotEqual(etag1, etag2);

        // Background linking status completion (before stats sweep) must invalidate ETag.
        chapter.WordLinkingStatus = "completed";
        await writer.SaveChangesAsync();
        var etag3 = await FetchETagAsync(etag2);
        Assert.NotEqual(etag2, etag3);

        // Same-second sub-second StatsUpdatedAt update must invalidate ETag.
        chapter.StatsUpdatedAt = new DateTime(2026, 11, 12, 10, 0, 0, 900, DateTimeKind.Utc);
        await writer.SaveChangesAsync();
        var etag4 = await FetchETagAsync(etag3);
        Assert.NotEqual(etag3, etag4);
    }

    [PostgresStudyFact]
    public async Task GetText_InvalidatesETagWhenLinkedWordStatusChangesWithoutBumpingTextStats()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "two", Status = 2 });
        writer.TextWords.Add(new TextWord { TextWordId = 2, TextId = 1, WordId = 2 });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        Assert.Equal(2, Assert.Single(initial.Words).Status);
        var etag1 = first.Response.Headers.ETag.ToString();

        var recheck = Texts(reader, provider);
        recheck.Request.Headers.IfNoneMatch = etag1;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await recheck.GetText(1)).Result).StatusCode);
        Assert.Equal(etag1, recheck.Response.Headers.ETag.ToString());

        // Change Status 2 -> 3 without changing TotalWords, KnownWords, or StatsUpdatedAt.
        var word = await writer.Words.SingleAsync(w => w.WordId == 2);
        word.Status = 3;
        await writer.SaveChangesAsync();

        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = etag1;
        var updated = Assert.IsType<TextDetailDto>((await second.GetText(1)).Value);
        Assert.Equal(3, Assert.Single(updated.Words).Status);
        Assert.NotEqual(etag1, second.Response.Headers.ETag.ToString());
    }

    [PostgresStudyFact]
    public async Task GetText_InvalidatesETagWhenLinkedWordTranslationIsAddedEditedOrCleared()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "two", Status = 2 });
        writer.TextWords.Add(new TextWord { TextWordId = 2, TextId = 1, WordId = 2 });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        Assert.Null(Assert.Single(initial.Words).Translation);
        var etag1 = first.Response.Headers.ETag.ToString();

        // Add translation
        var createdAt = new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);
        writer.WordTranslations.Add(new WordTranslation { WordId = 2, Translation = "pair", CreatedAt = createdAt });
        var word = await writer.Words.SingleAsync(w => w.WordId == 2);
        word.LastEditedAt = createdAt;
        word.LastTranslationEditedAt = createdAt;
        await writer.SaveChangesAsync();

        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = etag1;
        var added = Assert.IsType<TextDetailDto>((await second.GetText(1)).Value);
        Assert.Equal("pair", Assert.Single(added.Words).Translation);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // Same-length translation edit changing timestamps
        var updatedAt = createdAt.AddSeconds(5);
        var translation = await writer.WordTranslations.SingleAsync(t => t.WordId == 2);
        translation.Translation = "dual";
        translation.UpdatedAt = updatedAt;
        word.LastEditedAt = updatedAt;
        word.LastTranslationEditedAt = updatedAt;
        await writer.SaveChangesAsync();

        var third = Texts(reader, provider);
        third.Request.Headers.IfNoneMatch = etag2;
        var edited = Assert.IsType<TextDetailDto>((await third.GetText(1)).Value);
        Assert.Equal("dual", Assert.Single(edited.Words).Translation);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        // Clear translation
        writer.WordTranslations.Remove(translation);
        word.LastEditedAt = updatedAt.AddSeconds(5);
        word.LastTranslationEditedAt = updatedAt.AddSeconds(5);
        await writer.SaveChangesAsync();

        var fourth = Texts(reader, provider);
        fourth.Request.Headers.IfNoneMatch = etag3;
        var cleared = Assert.IsType<TextDetailDto>((await fourth.GetText(1)).Value);
        Assert.Null(Assert.Single(cleared.Words).Translation);
        Assert.NotEqual(etag3, fourth.Response.Headers.ETag.ToString());
    }

    [PostgresStudyFact]
    public async Task GetText_InvalidatesETagWhenTextWordLinkIsAddedOrRemoved()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "two", Status = 2 });
        writer.TextWords.Add(new TextWord { TextWordId = 1, TextId = 1, WordId = 1 });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        Assert.Equal(["one"], initial.Words.Select(w => w.Term));
        var etag1 = first.Response.Headers.ETag.ToString();

        // Add link
        writer.TextWords.Add(new TextWord { TextWordId = 2, TextId = 1, WordId = 2 });
        await writer.SaveChangesAsync();

        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = etag1;
        var added = Assert.IsType<TextDetailDto>((await second.GetText(1)).Value);
        Assert.Equal(["one", "two"], added.Words.Select(w => w.Term));
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // Remove link
        writer.TextWords.Remove(await writer.TextWords.SingleAsync(tw => tw.TextWordId == 2));
        await writer.SaveChangesAsync();

        var third = Texts(reader, provider);
        third.Request.Headers.IfNoneMatch = etag2;
        var removed = Assert.IsType<TextDetailDto>((await third.GetText(1)).Value);
        Assert.Equal(["one"], removed.Words.Select(w => w.Term));
        Assert.NotEqual(etag2, third.Response.Headers.ETag.ToString());
    }

    [PostgresStudyFact]
    public async Task GetText_ZeroLinkedWordsProducesIdenticalETagOn200And304()
    {
        await using var db = await Database.Create();
        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        var dto = Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        Assert.Empty(dto.Words);
        var etag = first.Response.Headers.ETag.ToString();

        foreach (var header in new[] { etag, "*", $"\"other\", W/{etag}" })
        {
            var recheck = Texts(reader, provider);
            recheck.Request.Headers.IfNoneMatch = header;
            var cached = Assert.IsType<StatusCodeResult>((await recheck.GetText(1)).Result);
            Assert.Equal(304, cached.StatusCode);
            Assert.Equal(etag, recheck.Response.Headers.ETag.ToString());
        }
    }

    [PostgresStudyFact]
    public async Task GetText_ConcurrentLinkedWordMutationBetweenQuery1AndWatermarkOrWordsReadUsesRepeatableReadSnapshot()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "two", Status = 2 });
        writer.TextWords.Add(new TextWord { TextWordId = 1, TextId = 1, WordId = 1 });
        await writer.SaveChangesAsync();

        await using var baselineReader = db.Context();
        using var baselineProvider = new ServiceCollection().AddSingleton(baselineReader).BuildServiceProvider();
        var baseline = Texts(baselineReader, baselineProvider);
        var original = Assert.IsType<TextDetailDto>((await baseline.GetText(1)).Value);
        Assert.Equal(5, Assert.Single(original.Words).Status);
        var etag1 = baseline.Response.Headers.ETag.ToString();

        // Concurrent linked word mutation fires after Query 1 starts the RepeatableRead snapshot,
        // right before the watermark aggregate query runs.
        var commands = new TextDetailCommandCapture(async cancellationToken =>
        {
            var word = await writer.Words.SingleAsync(w => w.WordId == 1, cancellationToken);
            word.Status = 3;
            writer.TextWords.Add(new TextWord { TextWordId = 2, TextId = 1, WordId = 2 });
            await writer.SaveChangesAsync(cancellationToken);
        });
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var concurrentConditional = Texts(reader, provider);
        concurrentConditional.Request.Headers.IfNoneMatch = etag1;
        var cached = Assert.IsType<StatusCodeResult>((await concurrentConditional.GetText(1)).Result);
        Assert.Equal(304, cached.StatusCode);
        Assert.Equal(etag1, concurrentConditional.Response.Headers.ETag.ToString());
        Assert.Equal(2, commands.Items.Count);
        Assert.Equal(commands.Items[0].TransactionId, commands.Items[1].TransactionId);
        Assert.Equal(IsolationLevel.RepeatableRead, commands.Items[0].Isolation);

        // Next request sees the committed mutation and returns 200 OK with updated Words and new ETag.
        var afterMutation = Texts(baselineReader, baselineProvider);
        afterMutation.Request.Headers.IfNoneMatch = etag1;
        var updated = Assert.IsType<TextDetailDto>((await afterMutation.GetText(1)).Value);
        Assert.Equal(new[] { (1, 3), (2, 2) }, updated.Words.Select(w => (w.WordId, w.Status)).ToArray());
        Assert.NotEqual(etag1, afterMutation.Response.Headers.ETag.ToString());
    }

    [PostgresStudyFact]
    public async Task GetText_NonBmpEmojiTranslationAndTerm_ProducesIdenticalETagOn200And304()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "😀", Status = 2 });
        writer.WordTranslations.Add(new WordTranslation { WordId = 2, Translation = "😀 hello" });
        writer.TextWords.Add(new TextWord { TextWordId = 2, TextId = 1, WordId = 2 });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        var dto = Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        var linked = Assert.Single(dto.Words);
        Assert.Equal(("😀", "😀 hello"), (linked.Term, linked.Translation));
        var etag = first.Response.Headers.ETag.ToString();

        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = etag;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await second.GetText(1)).Result).StatusCode);
        Assert.Equal(etag, second.Response.Headers.ETag.ToString());
    }

    [PostgresStudyFact]
    public async Task GetText_StaleV3ETagMatchingPrefix_FallsThroughInsideSameRepeatableReadTransaction()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.TextWords.Add(new TextWord { TextWordId = 1, TextId = 1, WordId = 1 });
        await writer.SaveChangesAsync();

        var commands = new TextDetailCommandCapture();
        await using var reader = db.Context(commands);
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        var etag = first.Response.Headers.ETag.ToString();
        var lastDash = etag.LastIndexOf('-');
        var staleMatchingPrefix = string.Concat(etag.AsSpan(0, lastDash + 1), "0000000000000000\"");

        commands.Items.Clear();
        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = staleMatchingPrefix;
        var dto = Assert.IsType<TextDetailDto>((await second.GetText(1)).Value);
        Assert.Single(dto.Words);
        Assert.Equal(etag, second.Response.Headers.ETag.ToString());

        Assert.Equal(4, commands.Items.Count);
        Assert.NotNull(commands.Items[0].TransactionId);
        Assert.Equal(commands.Items[0].TransactionId, commands.Items[1].TransactionId);
        Assert.Equal(commands.Items[0].TransactionId, commands.Items[2].TransactionId);
        Assert.Equal(IsolationLevel.RepeatableRead, commands.Items[0].Isolation);
        Assert.Single(Regex.Matches(commands.Items[1].Sql, "\"TextWords\""));
        Assert.Contains("ORDER BY", commands.Items[2].Sql);
        Assert.StartsWith("UPDATE \"Texts\"", commands.Items[3].Sql);
        Assert.NotEqual(commands.Items[0].TransactionId, commands.Items[3].TransactionId);
    }

    [PostgresStudyFact]
    public async Task GetText_InvalidatesETagWhenLinkedWordTermLengthChangesWithoutBumpingTimestamps()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "cafe\u0301", Status = 2 });
        writer.TextWords.Add(new TextWord { TextWordId = 2, TextId = 1, WordId = 2 });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        var initial = Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        Assert.Equal("cafe\u0301", Assert.Single(initial.Words).Term);
        var etag1 = first.Response.Headers.ETag.ToString();

        var word = await writer.Words.SingleAsync(w => w.WordId == 2);
        word.Term = "café"; // Normalized NFC form without bumping LastEditedAt.
        await writer.SaveChangesAsync();

        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = etag1;
        var updated = Assert.IsType<TextDetailDto>((await second.GetText(1)).Value);
        Assert.Equal("café", Assert.Single(updated.Words).Term);
        Assert.NotEqual(etag1, second.Response.Headers.ETag.ToString());
    }

    [PostgresStudyFact]
    public async Task GetText_InvalidatesETagOnSameLengthTermRewriteAndCancellingBackdatedStatusSwap()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        var t0 = new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);
        var tBackdated = t0.AddMinutes(5);
        var tNewer = t0.AddHours(1);

        writer.Words.AddRange(
            new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "Casa", Status = 2, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 3, UserId = UserId, LanguageId = 1, Term = "Otro", Status = 3, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 4, UserId = UserId, LanguageId = 1, Term = "Nuevo", Status = 1, LastEditedAt = tNewer, LastStatusEditedAt = tNewer });
        writer.TextWords.AddRange(
            new TextWord { TextWordId = 2, TextId = 1, WordId = 2 },
            new TextWord { TextWordId = 3, TextId = 1, WordId = 3 },
            new TextWord { TextWordId = 4, TextId = 1, WordId = 4 });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();
        using var provider = new ServiceCollection().AddSingleton(reader).BuildServiceProvider();

        var first = Texts(reader, provider);
        Assert.IsType<TextDetailDto>((await first.GetText(1)).Value);
        var etag1 = first.Response.Headers.ETag.ToString();

        // Same-length Term rewrite without timestamp bump.
        var w2 = await writer.Words.SingleAsync(w => w.WordId == 2);
        w2.Term = "casa";
        await writer.SaveChangesAsync();

        var second = Texts(reader, provider);
        second.Request.Headers.IfNoneMatch = etag1;
        var afterTerm = Assert.IsType<TextDetailDto>((await second.GetText(1)).Value);
        Assert.Equal("casa", afterTerm.Words.Single(w => w.WordId == 2).Term);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // Cancelling backdated status swap (earlier than Word 4's timestamps).
        var w3 = await writer.Words.SingleAsync(w => w.WordId == 3);
        w2.Status = 3;
        w2.LastEditedAt = tBackdated;
        w2.LastStatusEditedAt = tBackdated;
        w3.Status = 2;
        w3.LastEditedAt = tBackdated;
        w3.LastStatusEditedAt = tBackdated;
        await writer.SaveChangesAsync();

        var third = Texts(reader, provider);
        third.Request.Headers.IfNoneMatch = etag2;
        var afterSwap = Assert.IsType<TextDetailDto>((await third.GetText(1)).Value);
        Assert.Equal(3, afterSwap.Words.Single(w => w.WordId == 2).Status);
        Assert.Equal(2, afterSwap.Words.Single(w => w.WordId == 3).Status);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        var recheck = Texts(reader, provider);
        recheck.Request.Headers.IfNoneMatch = etag3;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await recheck.GetText(1)).Result).StatusCode);
    }

    [PostgresStudyFact]
    public async Task GetWordsByLanguage_EmitsETagAndCacheControl_AndSupportsSingleScan304()
    {
        await using var db = await Database.Create();
        await using var setup = db.Context();
        setup.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "two", Status = 2 });
        setup.WordTranslations.Add(new WordTranslation { WordId = 1, Translation = "uno" });
        await setup.SaveChangesAsync();

        var commands = new TextDetailCommandCapture();
        await using var reader = db.Context(commands);

        var first = Words(reader);
        var list = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await first.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal(2, list.Count);
        Assert.Equal("uno", list.Single(w => w.WordId == 1).Translation);
        Assert.Equal("", list.Single(w => w.WordId == 2).Translation);
        Assert.Equal("private, no-cache", first.Response.Headers.CacheControl.ToString());
        var etag = first.Response.Headers.ETag.ToString();
        Assert.StartsWith("\"words-v1-", etag);

        var firstSql = Assert.Single(commands.Items).Sql;
        Assert.Contains("FROM \"Words\"", firstSql);
        Assert.DoesNotContain("ORDER BY", firstSql);

        foreach (var header in new[] { etag, "*", $"\"other\", W/{etag}" })
        {
            commands.Items.Clear();
            var cached = Words(reader);
            cached.Request.Headers.IfNoneMatch = header;
            var result = Assert.IsType<StatusCodeResult>((await cached.GetWordsByLanguage(1, skipSort: true)).Result);
            Assert.Equal(304, result.StatusCode);
            Assert.Equal(etag, cached.Response.Headers.ETag.ToString());
            Assert.Equal("private, no-cache", cached.Response.Headers.CacheControl.ToString());

            var watermarkSql = Assert.Single(commands.Items).Sql;
            Assert.Single(Regex.Matches(watermarkSql, "\"Words\""));
            Assert.Single(Regex.Matches(watermarkSql, "\"WordTranslations\""));
            Assert.DoesNotContain("ORDER BY", watermarkSql);
        }

        // Unquoted and lowercase weak tags do not trigger 304 and skip the watermark aggregate.
        foreach (var invalidHeader in new[] { etag.Trim('"'), $"w/{etag}" })
        {
            commands.Items.Clear();
            var miss = Words(reader);
            miss.Request.Headers.IfNoneMatch = invalidHeader;
            var missList = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await miss.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
            Assert.Equal(2, missList.Count);
            Assert.Single(commands.Items);
            Assert.DoesNotContain("count(*)", commands.Items[0].Sql, StringComparison.OrdinalIgnoreCase);
        }

        // Sort parameters yield distinct ETags and filtered queries bypass ETag with no-store.
        var sorted = Words(reader);
        sorted.Request.Headers.IfNoneMatch = etag;
        var sortedList = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await sorted.GetWordsByLanguage(1, sortBy: "term_desc")).Value!.ToList();
        Assert.Equal(new[] { "two", "one" }, sortedList.Select(w => w.Term).ToArray());
        Assert.NotEqual(etag, sorted.Response.Headers.ETag.ToString());

        commands.Items.Clear();
        var filtered = Words(reader);
        filtered.Request.Headers.IfNoneMatch = "*";
        var filteredList = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await filtered.GetWordsByLanguage(1, status: "2", skipSort: true)).Value!.ToList();
        Assert.Single(filteredList);
        Assert.Equal("private, no-store", filtered.Response.Headers.CacheControl.ToString());
        Assert.False(filtered.Response.Headers.ContainsKey("ETag"));
        Assert.Single(commands.Items);
    }

    [PostgresStudyFact]
    public async Task GetWordsByLanguage_InvalidatesETagOnAddStatusTranslationTermLengthAndDelete()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        await using var reader = db.Context();

        async Task<string> ReadAndAssertMissAsync(string? staleEtag, Action<List<WordResponseDto>>? check = null)
        {
            var c = Words(reader);
            if (staleEtag != null) c.Request.Headers.IfNoneMatch = staleEtag;
            var items = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await c.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
            check?.Invoke(items);
            return c.Response.Headers.ETag.ToString();
        }

        var etag1 = await ReadAndAssertMissAsync(null, items => Assert.Single(items));

        // 1. Add word -> new ETag
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "cafe\u0301", Status = 2 });
        await writer.SaveChangesAsync();
        var etag2 = await ReadAndAssertMissAsync(etag1, items => Assert.Equal(2, items.Count));
        Assert.NotEqual(etag1, etag2);

        // 2. Status change 2 -> 3
        var word2 = await writer.Words.SingleAsync(w => w.WordId == 2);
        word2.Status = 3;
        word2.LastStatusEditedAt = DateTime.UtcNow;
        await writer.SaveChangesAsync();
        var etag3 = await ReadAndAssertMissAsync(etag2, items => Assert.Equal(3, items.Single(w => w.WordId == 2).Status));
        Assert.NotEqual(etag2, etag3);

        // 3. Add translation, same-length edit, and clear translation
        writer.WordTranslations.Add(new WordTranslation { WordId = 2, Translation = "warm" });
        await writer.SaveChangesAsync();
        var etag4 = await ReadAndAssertMissAsync(etag3, items => Assert.Equal("warm", items.Single(w => w.WordId == 2).Translation));
        Assert.NotEqual(etag3, etag4);

        var t2 = await writer.WordTranslations.SingleAsync(t => t.WordId == 2);
        t2.Translation = "cool"; // Same length as "warm".
        t2.UpdatedAt = DateTime.UtcNow.AddSeconds(1);
        await writer.SaveChangesAsync();
        var etag5 = await ReadAndAssertMissAsync(etag4, items => Assert.Equal("cool", items.Single(w => w.WordId == 2).Translation));
        Assert.NotEqual(etag4, etag5);

        writer.WordTranslations.Remove(t2);
        await writer.SaveChangesAsync();
        var etag6 = await ReadAndAssertMissAsync(etag5, items => Assert.Equal("", items.Single(w => w.WordId == 2).Translation));
        Assert.NotEqual(etag5, etag6);

        // 4. Term length change without timestamp bump
        word2.Term = "café";
        await writer.SaveChangesAsync();
        var etag7 = await ReadAndAssertMissAsync(etag6, items => Assert.Equal("café", items.Single(w => w.WordId == 2).Term));
        Assert.NotEqual(etag6, etag7);

        // 5. Delete word -> new ETag
        writer.Words.Remove(word2);
        await writer.SaveChangesAsync();
        var etag8 = await ReadAndAssertMissAsync(etag7, items => Assert.Single(items));
        Assert.NotEqual(etag7, etag8);
    }

    [PostgresStudyFact]
    public async Task GetWordsByLanguage_InvalidatesETagOnSameLengthTermRewriteAndCancellingBackdatedStatusSwap()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        var t0 = new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);
        var tBackdated = t0.AddMinutes(5);
        var tNewer = t0.AddHours(1);

        writer.Words.AddRange(
            new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "Casa", Status = 2, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 3, UserId = UserId, LanguageId = 1, Term = "Otro", Status = 3, LastEditedAt = t0, LastStatusEditedAt = t0 },
            new Word { WordId = 4, UserId = UserId, LanguageId = 1, Term = "Nuevo", Status = 1, LastEditedAt = tNewer, LastStatusEditedAt = tNewer });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();

        var first = Words(reader);
        Assert.Equal(4, Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await first.GetWordsByLanguage(1, skipSort: true)).Value!.Count());
        var etag1 = first.Response.Headers.ETag.ToString();

        // Same-length Term rewrite without timestamp bump.
        var w2 = await writer.Words.SingleAsync(w => w.WordId == 2);
        w2.Term = "casa";
        await writer.SaveChangesAsync();

        var second = Words(reader);
        second.Request.Headers.IfNoneMatch = etag1;
        var afterTerm = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await second.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal("casa", afterTerm.Single(w => w.WordId == 2).Term);
        var etag2 = second.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag1, etag2);

        // Cancelling backdated status swap (earlier than Word 4's timestamps).
        var w3 = await writer.Words.SingleAsync(w => w.WordId == 3);
        w2.Status = 3;
        w2.LastEditedAt = tBackdated;
        w2.LastStatusEditedAt = tBackdated;
        w3.Status = 2;
        w3.LastEditedAt = tBackdated;
        w3.LastStatusEditedAt = tBackdated;
        await writer.SaveChangesAsync();

        var third = Words(reader);
        third.Request.Headers.IfNoneMatch = etag2;
        var afterSwap = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await third.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal(3, afterSwap.Single(w => w.WordId == 2).Status);
        Assert.Equal(2, afterSwap.Single(w => w.WordId == 3).Status);
        var etag3 = third.Response.Headers.ETag.ToString();
        Assert.NotEqual(etag2, etag3);

        var recheck = Words(reader);
        recheck.Request.Headers.IfNoneMatch = etag3;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await recheck.GetWordsByLanguage(1, skipSort: true)).Result).StatusCode);
    }

    [PostgresStudyFact]
    public async Task GetWordsByLanguage_EmptyNonBmpEmojiUserIsolationAndRepeatableReadFallthroughWorkOnPostgres()
    {
        await using var db = await Database.Create();
        await using var writer = db.Context();
        writer.Languages.Add(new Language { LanguageId = 2, Code = "es", Name = "Spanish" });
        var otherUser = Guid.NewGuid();
        writer.Users.Add(new User { Id = otherUser, UserName = "other synthetic reader" });
        writer.Words.Add(new Word { WordId = 2, UserId = UserId, LanguageId = 1, Term = "😀", Status = 2 });
        writer.WordTranslations.Add(new WordTranslation { WordId = 2, Translation = "😀 smile" });
        await writer.SaveChangesAsync();

        await using var reader = db.Context();

        // Empty language 2 produces matching 200/304 ETags, distinct across users.
        var emptyFirst = Words(reader);
        Assert.Empty(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await emptyFirst.GetWordsByLanguage(2, skipSort: true)).Value!);
        var emptyEtag = emptyFirst.Response.Headers.ETag.ToString();

        var emptySecond = Words(reader);
        emptySecond.Request.Headers.IfNoneMatch = emptyEtag;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await emptySecond.GetWordsByLanguage(2, skipSort: true)).Result).StatusCode);

        var otherUserWords = Words(reader, otherUser);
        Assert.Empty(Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await otherUserWords.GetWordsByLanguage(2, skipSort: true)).Value!);
        Assert.NotEqual(emptyEtag, otherUserWords.Response.Headers.ETag.ToString());

        // Non-BMP emoji term & translation match identically across 200 and 304 on PostgreSQL.
        var emojiFirst = Words(reader);
        Assert.Equal(2, Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await emojiFirst.GetWordsByLanguage(1, skipSort: true)).Value!.Count());
        var emojiEtag = emojiFirst.Response.Headers.ETag.ToString();

        var emojiSecond = Words(reader);
        emojiSecond.Request.Headers.IfNoneMatch = emojiEtag;
        Assert.Equal(304, Assert.IsType<StatusCodeResult>((await emojiSecond.GetWordsByLanguage(1, skipSort: true)).Result).StatusCode);
        Assert.Equal(emojiEtag, emojiSecond.Response.Headers.ETag.ToString());

        // Stale v1 prefix fallthrough shares one RepeatableRead transaction across watermark + row read.
        var lastDash = emojiEtag.LastIndexOf('-');
        var stalePrefixEtag = string.Concat(emojiEtag.AsSpan(0, lastDash + 1), "0000000000000000\"");

        var commands = new TextDetailCommandCapture(onReaderCall: async (index, _, ct) =>
        {
            if (index == 2)
            {
                var target = await writer.Words.SingleAsync(w => w.WordId == 1, ct);
                target.Status = 4;
                target.LastStatusEditedAt = DateTime.UtcNow;
                await writer.SaveChangesAsync(ct);
            }
        });
        await using var isolatedReader = db.Context(commands);
        var fallthrough = Words(isolatedReader);
        fallthrough.Request.Headers.IfNoneMatch = stalePrefixEtag;
        var snapshotWords = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await fallthrough.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();

        Assert.Equal(5, snapshotWords.Single(w => w.WordId == 1).Status);
        Assert.Equal(2, commands.Items.Count);
        Assert.NotNull(commands.Items[0].TransactionId);
        Assert.Equal(commands.Items[0].TransactionId, commands.Items[1].TransactionId);
        Assert.Equal(IsolationLevel.RepeatableRead, commands.Items[0].Isolation);
        Assert.Single(Regex.Matches(commands.Items[0].Sql, "\"Words\""));
        Assert.DoesNotContain("count(*)", commands.Items[1].Sql, StringComparison.OrdinalIgnoreCase);

        // Following request sees the committed status=4 mutation.
        var next = Words(reader);
        next.Request.Headers.IfNoneMatch = fallthrough.Response.Headers.ETag.ToString();
        var afterCommit = Assert.IsType<ActionResult<IEnumerable<WordResponseDto>>>(await next.GetWordsByLanguage(1, skipSort: true)).Value!.ToList();
        Assert.Equal(4, afterCommit.Single(w => w.WordId == 1).Status);
    }

    [PostgresStudyFact]
    public async Task LibraryContents_ProjectsFractionalPracticeCounts_AndScopesFolderAndOwner()
    {
        await using var db = await Database.Create();
        await using var c = db.Context();
        var otherUser = Guid.NewGuid();
        c.Users.Add(new User { Id = otherUser, UserName = "other synthetic learner" });
        c.Folders.Add(new Folder { FolderId = 1, UserId = UserId, Name = "Lessons" });
        c.Books.Add(new Book { BookId = 1, UserId = UserId, LanguageId = 1, Title = "Book" });
        (await c.Texts.FindAsync(1))!.IsAudioLesson = true;
        (await c.Texts.FindAsync(2))!.FolderId = 1;
        c.Texts.AddRange(
            new Text { TextId = 3, UserId = UserId, LanguageId = 1, Title = "Story", Content = "one", Tag = "srs-story" },
            new Text { TextId = 4, UserId = otherUser, LanguageId = 1, Title = "Private", Content = "one" },
            new Text { TextId = 5, UserId = UserId, LanguageId = 1, Title = "Part", Content = "one", BookId = 1 });
        foreach (var (kind, tenths) in new[] { ("read", 10), ("read-set", 3), ("listen", 10), ("list-set", 12), ("playback", 3) })
        {
            var e = LessonStudyActivity.Record(c, UserId, 1, "Synthetic", 1, "one two. one!", null, "library-" + kind, kind);
            e.PassTenths = tenths;
        }
        LessonStudyActivity.Record(c, UserId, 1, "Synthetic", 1, "one two. one!", null, "excluded", "read").CountsTowardStatistics = false;
        LessonStudyActivity.Record(c, otherUser, 1, "Synthetic", 1, "one two. one!", null, "other-user", "read");
        await c.SaveChangesAsync();
        c.ChangeTracker.Clear();

        var controller = new FoldersController(c, NullLogger<FoldersController>.Instance) { ControllerContext = Identity };
        var root = (await controller.GetLibraryContents()).Value!;
        var lesson = Assert.Single(root.Texts);
        Assert.Equal(1, lesson.TextId);
        Assert.True(lesson.IsAudioLesson);
        Assert.Equal(1.3m, lesson.ReadCount);
        Assert.Equal(2.5m, lesson.ListenCount);
        Assert.Equal(1, Assert.Single(root.Books).PartCount);
        Assert.Equal(1, Assert.Single(root.Folders).ItemCount);
        var folder = (await controller.GetLibraryContents(1)).Value!;
        var unread = Assert.Single(folder.Texts);
        Assert.Equal(2, unread.TextId);
        Assert.Equal(0m, unread.ReadCount);
        Assert.Equal(0m, unread.ListenCount);
    }

    [PostgresStudyFact]
    public async Task RecentTexts_LimitsAfterBookDeduplication_AndEnrichesOnlyOwnerProgress()
    {
        await using var db = await Database.Create();
        await using var c = db.Context();
        var accessed = new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);
        var otherUser = Guid.NewGuid();
        c.Users.Add(new User { Id = otherUser, UserName = "other synthetic learner" });
        c.Books.Add(new Book { BookId = 1, UserId = UserId, LanguageId = 1, Title = "Book", CoverImagePath = "cover.jpg" });
        // A long run of parts must not hide older standalone entries behind a
        // candidate limit. Equal timestamps also need one consistent book winner.
        c.Texts.AddRange(Enumerable.Range(10, 75).Select(id => new Text {
            TextId = id, UserId = UserId, LanguageId = 1, Title = $"Part {id}", Content = "one two",
            BookId = 1, LastAccessedAt = id <= 11 ? accessed : accessed.AddSeconds(-id) }));
        c.Texts.AddRange(Enumerable.Range(100, 7).Select(id => new Text {
            TextId = id, UserId = UserId, LanguageId = 1, Title = $"Lesson {id}",
            Content = new string('a', 310) + "<span title='" + new string('x', 330) + "'>&amp;" + new string('b', 30) + "</span>",
            LastAccessedAt = accessed.AddMinutes(-id), IsAudioLesson = true,
            SrtContent = "1\n00:00:00,000 --> 00:01:00,500\none\n" }));
        c.Texts.AddRange(
            new Text { TextId = 200, UserId = UserId, LanguageId = 1, Title = "Story", Content = "hidden", Tag = "srs-story", LastAccessedAt = accessed.AddDays(1), BookId = 1 },
            new Text { TextId = 201, UserId = otherUser, LanguageId = 1, Title = "Private", Content = "hidden", LastAccessedAt = accessed.AddDays(2) });
        c.UserSentenceProgresses.Add(new UserSentenceProgress { UserId = UserId, TextId = 100, CreditedWordCount = 5 });
        c.UserAudioLessonProgresses.AddRange(
            new UserAudioLessonProgress { UserId = UserId, TextId = 100, CurrentPosition = 12 },
            new UserAudioLessonProgress { UserId = otherUser, TextId = 100, CurrentPosition = 99 });
        await c.SaveChangesAsync();
        c.ChangeTracker.Clear();
        using var provider = new ServiceCollection().AddSingleton(c).BuildServiceProvider();
        var controller = Texts(c, provider);

        var recent = (await controller.GetRecentTexts()).Value!.ToList();
        Assert.Equal(new[] { 11, 100, 101, 102, 103 }, recent.Select(t => t.TextId));
        Assert.Equal("cover.jpg", recent[0].CoverImagePath);
        Assert.Equal(new string('a', 310) + " &" + new string('b', 8), recent[1].Preview);
        Assert.Equal(5, recent[1].ReadWords);
        Assert.Equal(12d, recent[1].AudioPositionSeconds);
        Assert.Equal(60.5d, recent[1].AudioDurationSeconds);
        Assert.Equal(accessed.AddMinutes(-100), await c.Texts.Where(t => t.TextId == 100).Select(t => t.LastAccessedAt).SingleAsync());
        Assert.Empty(c.ChangeTracker.Entries());
    }

    [PostgresStudyFact]
    public async Task LessonPlayback_AccumulatesFractionalCredit_DeduplicatesConcurrentFlushes_AndPreservesResetReceipts()
    {
        await using var db = await Database.Create();
        await using (var c = db.Context())
        {
            (await c.Texts.FindAsync(1))!.IsAudioLesson = true;
            await c.SaveChangesAsync();
        }
        var request = new UserActivityController.LogListeningRequest {
            LanguageId = 1, DurationSeconds = 0, ClientEventId = "lesson-fraction-a",
            Lesson = new() { TextId = 1, SourceRevision = Revision, PlayedSeconds = 0.4, AudioDurationSeconds = 4 } };
        await using var a = db.Context();
        await using var b = db.Context();
        Assert.All(await Task.WhenAll(Activity(a).LogListeningActivity(request), Activity(b).LogListeningActivity(request)),
            result => Assert.IsType<OkObjectResult>(result));
        await using var verify = db.Context();
        Assert.Single(await verify.UserActivities.ToListAsync());
        var first = await verify.LessonStudyEvents.SingleAsync();
        Assert.Equal("playback", first.Kind);
        Assert.Equal(1, first.PassTenths);
        Assert.Equal(0.1, first.PlaybackPasses, 8);
        var emptyStats = Assert.IsType<UserActivityController.ListeningStatsDto>(
            Assert.IsType<OkObjectResult>((await Activity(verify).GetListeningStats()).Result).Value);
        Assert.Empty(emptyStats.ListeningByDate);
        Assert.Empty(emptyStats.ListeningByLanguage);

        request = new() { LanguageId = 1, DurationSeconds = 1, ClientEventId = "lesson-fraction-b",
            Lesson = new() { TextId = 1, SourceRevision = Revision, PlayedSeconds = 1, AudioDurationSeconds = 4 } };
        Assert.IsType<OkObjectResult>(await Activity(verify).LogListeningActivity(request));
        Assert.IsType<OkObjectResult>(await Activity(verify).LogListeningActivity(request));
        Assert.Equal(3, (await LessonStudyActivity.PassCountsAsync(verify, UserId, 1)).Listen);
        Assert.Equal(1, (await verify.UserLanguageStatistics.SingleAsync()).TotalSecondsListened);
        Assert.Equal(2, await verify.LessonStudyEvents.CountAsync(e => e.Kind == "playback"));
        await Reset(verify);
        Assert.Equal(2, await LessonStudyActivity.ListeningResetReceipts(verify, UserId).CountAsync());
        Assert.IsType<OkObjectResult>(await Activity(verify).LogListeningActivity(request));
        Assert.Empty(await verify.UserActivities.ToListAsync());
        Assert.Equal(0, (await verify.UserLanguageStatistics.SingleAsync()).TotalSecondsListened);
    }

    [PostgresStudyFact]
    public async Task ConcurrentFractionalEdits_RejectStaleTotals_AndDeduplicateRetries()
    {
        await using var db = await Database.Create();
        var first = new SetLessonStudyCountRequest { ClientEventId = "set-first", SourceRevision = Revision,
            Kind = "read", Count = 2.5m, ExpectedCount = 0 };
        var second = new SetLessonStudyCountRequest { ClientEventId = "set-second", SourceRevision = Revision,
            Kind = "read", Count = 0.3m, ExpectedCount = 0 };
        await using var a = db.Context();
        await using var b = db.Context();
        var results = await Task.WhenAll(
            new LessonStudyController(a) { ControllerContext = Identity }.SetCount(1, first),
            new LessonStudyController(b) { ControllerContext = Identity }.SetCount(1, second));
        Assert.Single(results.OfType<OkObjectResult>());
        Assert.Single(results.OfType<ConflictObjectResult>());
        var accepted = results[0] is OkObjectResult ? first : second;
        await using var verify = db.Context();
        Assert.IsType<OkObjectResult>(await new LessonStudyController(verify) { ControllerContext = Identity }.SetCount(1, accepted));
        Assert.Equal(accepted.Count * 10, (await LessonStudyActivity.PassCountsAsync(verify, UserId, 1)).Read);
        Assert.Equal(LessonStudyActivity.RoundedWords((int)(accepted.Count * 10), 3),
            (await verify.UserLanguageStatistics.SingleAsync()).TotalWordsRead);
        Assert.Single(await verify.LessonStudyEvents.ToListAsync());
    }

    [PostgresStudyFact]
    public async Task FractionalMigration_BackfillsExistingPasses_AndProtectsCorrectionsOnDowngrade()
    {
        await using var db = await Database.Create(createTables: false);
        await using var c = db.Context();
        var migrator = c.GetService<IMigrator>();
        const string before = "20261030122947_AddTextSegmentationProfile";
        await migrator.MigrateAsync(before);
        await Seed(c, legacyWordSchema: true);
        // Simulate a row written by the previous server, without the new columns.
        await c.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "LessonStudyEvents" ("UserId", "SourceTextId", "SourceTitle", "LanguageId", "SourceRevision",
                "ClientEventId", "Kind", "CreditedWords", "CreditedListeningSeconds", "CountingVersion",
                "CountsTowardStatistics", "IsCompletionCheckpoint", "CreatedAt")
            VALUES ({UserId}, 1, 'Synthetic', 1, {Revision}, 'legacy-read', 'read', 3, 0, 1, TRUE, TRUE, {DateTime.UtcNow})
            """);
        c.UserLanguageStatistics.Add(new UserLanguageStatistics { UserId = UserId, LanguageId = 1, TotalWordsRead = 3 });
        c.UserActivities.Add(new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "TextCompleted", WordCount = 3, Timestamp = DateTime.UtcNow });
        await c.SaveChangesAsync();
        await migrator.MigrateAsync();
        Assert.Equal(10, (await c.LessonStudyEvents.SingleAsync()).PassTenths);
        Assert.IsType<OkObjectResult>(await new LessonStudyController(c) { ControllerContext = Identity }.SetCount(1,
            new SetLessonStudyCountRequest { ClientEventId = "fractional", SourceRevision = Revision, Kind = "read", Count = 0.3m, ExpectedCount = 1 }));
        Assert.Equal(1, (await c.UserLanguageStatistics.SingleAsync()).TotalWordsRead);
        await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(before));
        Assert.Equal(2, await c.LessonStudyEvents.CountAsync());
    }

    [PostgresStudyFact]
    public async Task PlainListening_SeesStatisticsCommittedByPreviousLockHolderWithoutRetry() =>
        await Listening_SeesStatisticsCommittedByPreviousLockHolderWithoutRetry(withLesson: false);

    [PostgresStudyFact]
    public async Task LessonListening_SeesStatisticsCommittedByPreviousLockHolderWithoutRetry() =>
        await Listening_SeesStatisticsCommittedByPreviousLockHolderWithoutRetry(withLesson: true);

    private static async Task Listening_SeesStatisticsCommittedByPreviousLockHolderWithoutRetry(bool withLesson)
    {
        await using var db = await Database.Create();
        await using var setup = db.Context();
        string? lessonRevision = null;
        if (withLesson)
        {
            var text = await setup.Texts.SingleAsync(t => t.TextId == 1);
            text.IsAudioLesson = true;
            text.AudioFilePath = "audio.mp3";
            await setup.SaveChangesAsync();
            lessonRevision = LessonStudyActivity.Revision(text.Content, text.LanguageId, text.AudioFilePath);
        }
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(setup.Database.GetConnectionString()).Options;
        await using var writer = new AppDbContext(options);
        await using var listener = new AppDbContext(options);
        await listener.Database.OpenConnectionAsync();
        var listenerPid = ((NpgsqlConnection)listener.Database.GetDbConnection()).ProcessID;

        await using var transaction = await writer.Database.BeginTransactionAsync();
        await LessonStudyActivity.LockAsync(writer, UserId);
        var writerPid = ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID;
        var listening = Activity(listener).LogListeningActivity(new()
        {
            LanguageId = 1,
            DurationSeconds = 7,
            ClientEventId = "waiter",
            Lesson = withLesson ? new() { TextId = 1, SourceRevision = lessonRevision!, PlayedSeconds = 3.5, AudioDurationSeconds = 70 } : null
        });
        try
        {
            // Release the writer only after PostgreSQL has started the waiter's lock statement.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!await writer.Database.SqlQuery<bool>($"""SELECT {writerPid} = ANY(pg_blocking_pids({listenerPid})) AS "Value" """)
                .SingleAsync(timeout.Token))
                await Task.Delay(10, timeout.Token);

            writer.UserLanguageStatistics.Add(new() { UserId = UserId, LanguageId = 1, TotalSecondsListened = 5, LastUpdatedAt = DateTime.UtcNow });
            if (withLesson)
            {
                // Half a tenth committed before releasing the lock: the waiter's 0.05 only crosses
                // the 0.1 threshold if it reads this committed playback row after acquiring the lock.
                var prior = LessonStudyActivity.Record(writer, UserId, 1, "Synthetic", 1, "one two. one!", "audio.mp3", "writer-playback", "playback", seconds: 5);
                prior.PassTenths = 0;
                prior.PlaybackPasses = 0.05;
            }
            await writer.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            await listening;
            throw;
        }

        Assert.IsType<OkObjectResult>(await listening);
        Assert.Equal(12, (await setup.UserLanguageStatistics.SingleAsync()).TotalSecondsListened);
        Assert.Equal("waiter", (await setup.UserActivities.SingleAsync()).ClientEventId);
        if (withLesson)
        {
            var playbacks = await setup.LessonStudyEvents.OrderBy(e => e.LessonStudyEventId).ToListAsync();
            Assert.Equal(2, playbacks.Count);
            Assert.Equal(1, playbacks[1].PassTenths);
        }
    }

    [PostgresStudyFact]
    public async Task PlainListening_DoesNotAcknowledgeAnUnrelatedUniqueViolation()
    {
        await using var db = await Database.Create();
        await using var c = db.Context();
        // An explicit ID leaves the next generated ID pointing at this unrelated activity.
        c.UserActivities.Add(new() { ActivityId = 1, UserId = UserId, LanguageId = 1, ActivityType = "Reading", Timestamp = DateTime.UtcNow });
        await c.SaveChangesAsync();
        var request = new UserActivityController.LogListeningRequest { LanguageId = 1, DurationSeconds = 7, ClientEventId = "different-event" };
        var failure = Assert.IsType<ObjectResult>(await Activity(c).LogListeningActivity(request));
        Assert.Equal(500, failure.StatusCode);
        Assert.False(await c.UserActivities.AnyAsync(a => a.ClientEventId == request.ClientEventId));
        Assert.Empty(await c.UserLanguageStatistics.ToListAsync());

        Assert.IsType<OkObjectResult>(await Activity(c).LogListeningActivity(request));
        Assert.Equal(7, (await c.UserLanguageStatistics.SingleAsync()).TotalSecondsListened);
    }

    [PostgresStudyFact]
    public async Task ConcurrentDifferentLessonsAndExistingListening_PreserveSharedTotalsAndDedup()
    {
        await using var db = await Database.Create();
        await Task.WhenAll(
            Worker(async (c, i) => await Complete(c, 1, "same-read")),
            Worker(async (c, i) => await Complete(c, 2, $"read-{i}")),
            Worker(async (c, i) => Assert.IsType<OkObjectResult>(await Activity(c).LogListeningActivity(new() {
                LanguageId = 1, DurationSeconds = 7, ClientEventId = $"old-listening-{i}" }))),
            Worker(async (c, i) => {
                var controller = new LessonStudyController(c) { ControllerContext = Identity };
                var request = new LogLessonListenRequest { ClientEventId = $"new-listening-{i}", DurationSeconds = 11, SourceRevision = Revision };
                Assert.IsType<OkResult>(await controller.Listen(1, request));
                Assert.IsType<OkResult>(await controller.Listen(1, request));
            }));
        await using var verify = db.Context();
        var stats = await verify.UserLanguageStatistics.SingleAsync();
        Assert.Equal(18, stats.TotalWordsRead); // 1 pass of text 1 + 5 deliberate passes of text 2.
        Assert.Equal(90, stats.TotalSecondsListened);
        Assert.Equal(6, stats.TotalTextCompletions);
        Assert.Equal(2, stats.TotalTextsCompleted);
        Assert.Equal(18, await verify.UserActivities.SumAsync(a => a.WordCount));
        Assert.Equal(90, await verify.UserActivities.SumAsync(a => a.ListeningDurationSeconds ?? 0));
        Assert.Equal(11, await verify.LessonStudyEvents.CountAsync());

        async Task Worker(Func<AppDbContext, int, Task> action)
        {
            for (var i = 0; i < 5; i++) { await using var c = db.Context(); await action(c, i); }
        }
    }

    [PostgresStudyFact]
    public async Task ConcurrentSentenceCompletionAndReset_KeepAtomicEarnedTotals()
    {
        await using var db = await Database.Create();
        for (var i = 0; i < 6; i++)
        {
            await using var sentence = db.Context();
            await using var completion = db.Context();
            await using var reset = db.Context();
            await Task.WhenAll(
                Activity(sentence).LogSentenceRead(new() { TextId = 1, Segments = [new() { SegmentIndex = i, SegmentText = "one two." }] }),
                Complete(completion, 1, $"read-cycle-{i}"),
                Reset(reset));
            await using var verify = db.Context();
            var words = await verify.UserActivities.SumAsync(a => a.WordCount);
            Assert.Equal(words, (await verify.UserLanguageStatistics.SingleAsync()).TotalWordsRead);
            Assert.Contains(words, new[] { 0, 3 });
        }
    }

    [PostgresStudyFact]
    public async Task ConcurrentListeningReplayAndReset_DoNotResurrectAcceptedSeconds()
    {
        await using var db = await Database.Create();
        for (var i = 0; i < 5; i++)
        {
            var request = new UserActivityController.LogListeningRequest {
                LanguageId = 1, DurationSeconds = 7, ClientEventId = $"reset-listening-{i}" };
            await using (var first = db.Context())
                Assert.IsType<OkObjectResult>(await Activity(first).LogListeningActivity(request));
            await using var replay = db.Context();
            await using var reset = db.Context();
            await Task.WhenAll(Activity(replay).LogListeningActivity(request), Reset(reset));
            await using var after = db.Context();
            Assert.IsType<OkObjectResult>(await Activity(after).LogListeningActivity(request));
            Assert.Equal(0, (await after.UserLanguageStatistics.SingleAsync()).TotalSecondsListened);
            Assert.Empty(await after.UserActivities.ToListAsync());
            Assert.Equal(i + 1, await after.LessonStudyEvents.CountAsync(e => e.Kind == "time"));
        }
    }

    [PostgresStudyFact]
    public async Task DefinitionAndSentenceCoverageMigration_PreservesLegacyCreditAndDefinitionClocks()
    {
        await using var db = await Database.Create(createTables: false);
        await using var c = db.Context();
        var migrator = c.GetService<IMigrator>();
        await migrator.MigrateAsync("20261120134002_RecordWordStatusEditTime");
        await Seed(c, legacyWordSchema: true);
        var definitionAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds()).UtcDateTime;
        var statusAt = definitionAt.AddMinutes(1);
        var statusAfterClearAt = definitionAt.AddMinutes(3);
        await c.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Words" SET "LastEditedAt" = {statusAt}, "LastStatusEditedAt" = {statusAt} WHERE "WordId" = 1;
            INSERT INTO "Words" ("WordId", "UserId", "LanguageId", "Term", "Status", "CreatedAt", "LastEditedAt", "LastStatusEditedAt")
            VALUES (2, {UserId}, 1, 'cleared', 3, {definitionAt}, {statusAfterClearAt}, {statusAfterClearAt}),
                   (3, {UserId}, 1, 'status-only', 3, {definitionAt}, {statusAt}, {statusAt}),
                   (4, {UserId}, 1, 'untracked', 0, {definitionAt}, NULL, NULL);
            INSERT INTO "WordTranslations" ("WordId", "Translation", "CreatedAt") VALUES (1, 'old definition', {definitionAt});
            INSERT INTO "UserSentenceProgresses" ("UserId", "TextId", "CreditedSegmentIndicesJson", "CreditedWordCount", "LastSegmentIndex", "UpdatedAt")
            VALUES ({UserId}, 1, '[0]', 2, 0, {statusAt});
            """);

        await migrator.MigrateAsync();

        var words = new WordsController(c, NullLogger<WordsController>.Instance) { ControllerContext = Identity };
        Assert.IsType<ConflictObjectResult>(await words.UpdateWord(2, new()
        {
            Status = 3, TranslationOnly = true, Translation = "offline draft", ClientUpdatedAt = statusAt
        }));
        Assert.False(await c.WordTranslations.AnyAsync(t => t.WordId == 2));
        var clocks = await c.Words.OrderBy(w => w.WordId).Select(w => w.LastTranslationEditedAt).ToArrayAsync();
        Assert.Equal(new DateTime?[] { definitionAt, statusAfterClearAt, statusAt, null }, clocks);
        var progress = await c.UserSentenceProgresses.SingleAsync();
        Assert.Equal("[0]", progress.CreditedSegmentIndicesJson);
        Assert.Equal(2, progress.CreditedWordCount);
        Assert.Null(progress.SourceCoverageJson);
    }

    [PostgresStudyFact]
    public async Task AdditiveMigration_PreservesHistoricalData_AndRefusesToDropRecordedPasses()
    {
        await using var db = await Database.Create(createTables: false);
        await using var c = db.Context();
        var migrator = c.GetService<IMigrator>();
        const string before = "20260927181306_AddTextImagePath";
        await migrator.MigrateAsync(before);
        await Seed(c, legacyTextSchema: true, legacyWordSchema: true);
        c.UserActivities.Add(new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "Reading",
            WordCount = 123, Timestamp = DateTime.UtcNow.AddYears(-1) });
        c.WordTranslations.Add(new WordTranslation { WordId = 1, Translation = "edited meaning" });
        c.SrsPhrases.Add(new SrsPhrase { UserId = UserId, WordId = 1, TextId = 1, Sentence = "one two.", TextTitle = "Synthetic" });
        await c.SaveChangesAsync();
        await SeedLegacySrsCard(c, new SrsCardReview { SrsCardReviewId = 1, WordId = 1, UserId = UserId, Stability = 4.5,
            Difficulty = 3.2, NextReviewAt = DateTime.UtcNow.AddDays(12) });
        await c.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SrsReviewLogs" ("SrsCardReviewId", "UserId", "Grade", "ReviewedAt", "OldInterval", "OldRepetitions", "OldNextReviewAt")
            VALUES (1, {UserId}, 2, {DateTime.UtcNow}, 0, 0, {DateTime.UtcNow})
            """);
        var beforeData = await Snapshot(c);
        await migrator.MigrateAsync();
        Assert.Null(await c.Words.Select(w => w.LastEditedAt).SingleAsync());
        Assert.Null(await c.Words.Select(w => w.LastManualStatusAt).SingleAsync());
        Assert.Null(await c.SrsReviewLogs.Select(l => l.WordStatusIntentAt).SingleAsync());
        Assert.Null(await c.SrsReviewLogs.Select(l => l.StudyDay).SingleAsync());
        Assert.Null(await c.SrsReviewLogs.Select(l => l.DurationMs).SingleAsync());
        Assert.Empty(await c.SrsDeckStudyEntries.ToListAsync());
        Assert.Empty(await c.SrsDeckSettings.ToListAsync());
        Assert.Empty(await c.LessonStudyEvents.ToListAsync());
        Assert.Equal(0, await c.SrsCardReviews.Select(card => card.MetadataRevision).SingleAsync());
        Assert.Empty(await c.SrsBulkOperations.ToListAsync());
        Assert.Empty(await c.SrsBulkOperationItems.ToListAsync());
        Assert.Equal(0, await c.SrsCardReviews.Select(card => card.SchedulingRevision).SingleAsync());
        Assert.Null(await c.SrsCardReviews.Select(card => card.NamedDeckId).SingleAsync());
        Assert.Null(await c.SrsCardReviews.Select(card => card.PortableSourceId).SingleAsync());
        Assert.False(await c.SrsCardReviews.Select(card => card.IsRemoved).SingleAsync());
        Assert.Equal(0, await c.SrsReviewLogs.Select(log => log.SchedulingRevision).SingleAsync());
        Assert.False(await c.SrsReviewLogs.Select(log => log.IsImported).SingleAsync());
        Assert.Empty(await c.SrsNamedDecks.ToListAsync());
        Assert.Empty(await c.SrsSavedSearches.ToListAsync());
        Assert.Equal(beforeData, await Snapshot(c));
        await c.Database.ExecuteSqlRawAsync("""UPDATE "SrsCardReviews" SET "IsRemoved" = TRUE""");
        var removedCardError = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(before));
        Assert.Contains("Removed flashcards exist", removedCardError.MessageText);
        Assert.True(await c.SrsCardReviews.Select(card => card.IsRemoved).SingleAsync());
        await c.Database.ExecuteSqlRawAsync("""UPDATE "SrsCardReviews" SET "IsRemoved" = FALSE""");
        await migrator.MigrateAsync(before); // Empty ledger can be removed.
        Assert.Equal(beforeData, await Snapshot(c));
        await migrator.MigrateAsync();
        LessonStudyActivity.Record(c, UserId, 1, "Synthetic", 1, "one two. one!", null, "migration-pass", "read", words: 3);
        await c.SaveChangesAsync();
        await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(before));
        // Earlier successful downgrade steps may already have removed additive
        // columns. Inspect history through a column present in both schemas.
        Assert.Single(await c.LessonStudyEvents.Select(e => e.LessonStudyEventId).ToListAsync());
        Assert.Equal(beforeData, await Snapshot(c));
    }

    [PostgresStudyFact]
    public async Task SrsDeckMigration_PreservesSharedDefaultsAndRefusesToDropDeckData()
    {
        await using var db = await Database.Create(createTables: false);
        await using var c = db.Context();
        var migrator = c.GetService<IMigrator>();
        const string before = "20261122134007_PreservePendingHardcoverFinishDate";
        var day = new DateTime(2026, 11, 22, 0, 0, 0, DateTimeKind.Utc);
        await migrator.MigrateAsync(before);
        await Seed(c);
        var legacySettings = JsonSerializer.Serialize(new UserSettings
        {
            UserId = UserId, SrsMaxNewCards = 0, SrsMaxReviews = 91, SrsNewCardsIgnoreReviewLimit = true,
            SrsNewCardOrder = "oldest", SrsDayStartHour = 6, SrsDailyStudyDate = day,
            SrsCurrentStreak = 8, SrsLongestStreak = 14, SrsDailyNewCardsStudied = 3, SrsDailyReviewsStudied = 17
        });
        await c.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "UserSettings" SELECT * FROM jsonb_populate_record(NULL::"UserSettings", CAST({legacySettings} AS jsonb))
            """);
        const int cardId = 1;
        await SeedLegacySrsCard(c, new SrsCardReview { SrsCardReviewId = cardId, UserId = UserId, WordId = 1 });
        var accountSrs = c.UserSettings.AsNoTracking().Select(s => new
        {
            s.SrsMaxNewCards, s.SrsMaxReviews, s.SrsNewCardsIgnoreReviewLimit, s.SrsNewCardOrder, s.SrsDayStartHour,
            s.SrsDailyStudyDate, s.SrsCurrentStreak, s.SrsLongestStreak, s.SrsDailyNewCardsStudied, s.SrsDailyReviewsStudied
        });
        var savedDefaults = await accountSrs.SingleAsync();
        await migrator.MigrateAsync();
        Assert.Equal(savedDefaults, await accountSrs.SingleAsync());
        var exampleDefaults = await c.UserSettings.Select(s => new
            { s.SrsAutoCaptureExampleSentence, s.SrsExampleSentenceDisplay }).SingleAsync();
        Assert.True(exampleDefaults.SrsAutoCaptureExampleSentence);
        Assert.Equal(SrsExampleSentenceDisplay.Front, exampleDefaults.SrsExampleSentenceDisplay);
        var cardExample = await c.SrsCardReviews.Select(card => new
            { card.SelectedExamplePhraseId, card.ExampleSentenceDisabled }).SingleAsync();
        Assert.Null(cardExample.SelectedExamplePhraseId);
        Assert.False(cardExample.ExampleSentenceDisabled);

        async Task AssertDowngradeRefused()
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(before));
            Assert.Contains("SRS deck settings or study history exist", error.MessageText);
            // Re-apply newer additive migrations (such as AddSrsReviewDurationMs) whose Down()
            // committed before AddSrsDeckSettings.Down() threw, so the DB matches the EF model.
            await migrator.MigrateAsync();
        }

        var deck = new SrsDeckSettings { UserId = UserId, LanguageId = 1, MaxNewCards = 5 };
        c.SrsDeckSettings.Add(deck);
        await c.SaveChangesAsync();
        await AssertDowngradeRefused();
        Assert.Equal(5, await c.SrsDeckSettings.Select(d => d.MaxNewCards).SingleAsync());

        c.SrsDeckSettings.Remove(deck);
        var studyDay = DateOnly.FromDateTime(day);
        var log = new SrsReviewLog { UserId = UserId, SrsCardReviewId = cardId, StudyDay = studyDay };
        c.SrsReviewLogs.Add(log);
        await c.SaveChangesAsync();
        await AssertDowngradeRefused();
        Assert.Equal(studyDay, await c.SrsReviewLogs.Select(l => l.StudyDay).SingleAsync());

        c.SrsReviewLogs.Remove(log);
        c.SrsDeckStudyEntries.Add(new SrsDeckStudyEntry { UserId = UserId, LanguageId = 1, StudyDay = studyDay, IsNewCard = true });
        await c.SaveChangesAsync();
        await AssertDowngradeRefused();
        Assert.Single(await c.SrsDeckStudyEntries.ToListAsync());
    }

    [PostgresStudyFact]
    public async Task AddSrsReviewDurationMs_DropsEmptyColumn_AndRefusesToDropNonNullDurationMs()
    {
        await using var db = await Database.Create(createTables: false);
        await using var c = db.Context();
        var migrator = c.GetService<IMigrator>();
        const string before = "20261122143221_AddSrsDeckSettings";
        await migrator.MigrateAsync(before);
        await Seed(c);
        const int cardId = 1;
        await SeedLegacySrsCard(c, new SrsCardReview { SrsCardReviewId = cardId, UserId = UserId, WordId = 1 });
        var now = DateTime.UtcNow;
        await c.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SrsReviewLogs" ("SrsCardReviewId", "UserId", "Grade", "Kind", "ReviewedAt", "OldInterval", "OldRepetitions", "OldNextReviewAt", "OldIsLearning", "OldCurrentLearningStepIndex", "OldHasEverGraduated", "OldLapses")
            VALUES ({cardId}, {UserId}, 2, 1, {now}, 0, 0, {now}, FALSE, 0, FALSE, 0)
            """);

        await migrator.MigrateAsync();
        Assert.Null(await c.SrsReviewLogs.Select(l => l.DurationMs).SingleAsync());

        // Empty DurationMs column can be dropped cleanly on downgrade.
        await migrator.MigrateAsync(before);

        await migrator.MigrateAsync();
        var log = await c.SrsReviewLogs.SingleAsync();
        log.DurationMs = 4200;
        await c.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(before));
        Assert.Contains("SRS review duration data exists", error.MessageText);
        c.ChangeTracker.Clear();
        Assert.Equal(4200, await c.SrsReviewLogs.Select(l => l.DurationMs).SingleAsync());
    }

    [PostgresStudyFact]
    public async Task SrsAnalyticsService_ExecutesCleanlyOnPostgres_IncludingLegacyNullSuspendReasonAndSimulator()
    {
        await using var db = await Database.Create();
        await using var c = db.Context();
        var now = new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);
        var clock = new FakeTimeProvider(new DateTimeOffset(now));
        var today = DateOnly.FromDateTime(now);

        c.UserSettings.Add(new UserSettings
        {
            UserId = UserId,
            SrsDesiredRetention = 0.90,
            SrsLeechThreshold = 8,
            SrsDayStartHour = 4,
        });
        c.Words.AddRange(
            new Word
            {
                WordId = 2, UserId = UserId, LanguageId = 1, Term = "legacy-manual", Status = 2,
                Translation = new WordTranslation { WordId = 2, Translation = "legacy" }
            },
            new Word
            {
                WordId = 3, UserId = UserId, LanguageId = 1, Term = "buried-term", Status = 2,
                Translation = new WordTranslation { WordId = 3, Translation = "buried" }
            },
            new Word
            {
                WordId = 4, UserId = UserId, LanguageId = 1, Term = "ignored-manual", Status = SrsCardLifecycle.StatusIgnored,
                Translation = new WordTranslation { WordId = 4, Translation = "ignored" }
            },
            new Word
            {
                WordId = 5, UserId = UserId, LanguageId = 1, Term = "mature-leech", Status = 4,
                Translation = new WordTranslation { WordId = 5, Translation = "leech" }
            });

        var activeCard = new SrsCardReview
        {
            UserId = UserId,
            WordId = 1,
            HasEverGraduated = true,
            Interval = 5,
            Stability = 5.0,
            Difficulty = 4.5,
            LastReviewedAt = now.AddDays(-1),
            NextReviewAt = now,
            CreatedAt = now.AddDays(-10),
        };
        var legacySuspendedCard = new SrsCardReview
        {
            UserId = UserId,
            WordId = 2,
            IsSuspended = true,
            SuspendReason = null,
            CreatedAt = now.AddDays(-20),
        };
        var buriedCard = new SrsCardReview
        {
            UserId = UserId,
            WordId = 3,
            HasEverGraduated = true,
            Interval = 8,
            Stability = 8.0,
            Difficulty = 5.0,
            LastReviewedAt = now.AddDays(-2),
            NextReviewAt = now,
            BuriedUntil = now.AddDays(1),
            CreatedAt = now.AddDays(-15),
        };
        var ignoredCard = new SrsCardReview
        {
            UserId = UserId,
            WordId = 4,
            IsSuspended = true,
            SuspendReason = SrsSuspendReasons.Manual,
            CreatedAt = now.AddDays(-12),
        };
        var leechCard = new SrsCardReview
        {
            UserId = UserId,
            WordId = 5,
            HasEverGraduated = true,
            Interval = 30,
            Stability = 30.0,
            Difficulty = 6.0,
            Lapses = 6,
            LastReviewedAt = now.AddDays(-3),
            NextReviewAt = now.AddDays(27),
            CreatedAt = now.AddDays(-40),
        };
        c.SrsCardReviews.AddRange(activeCard, legacySuspendedCard, buriedCard, ignoredCard, leechCard);
        await c.SaveChangesAsync();

        c.SrsReviewLogs.AddRange(
            new SrsReviewLog
            {
                UserId = UserId,
                SrsCardReviewId = activeCard.SrsCardReviewId,
                Grade = 2,
                Kind = (int)SrsReviewKind.Review,
                ReviewedAt = now,
                StudyDay = today,
                OldInterval = 3,
                NewInterval = 5,
                DurationMs = 3000,
            },
            new SrsReviewLog
            {
                UserId = UserId,
                SrsCardReviewId = leechCard.SrsCardReviewId,
                Grade = 2,
                Kind = (int)SrsReviewKind.Learn,
                ReviewedAt = now.AddDays(-1),
                StudyDay = today.AddDays(-1),
                OldIsLearning = false,
                OldLastReviewedAt = null,
                DurationMs = null,
            },
            new SrsReviewLog
            {
                UserId = UserId,
                SrsCardReviewId = leechCard.SrsCardReviewId,
                Grade = 2,
                Kind = (int)SrsReviewKind.Reading,
                ReviewedAt = now,
                StudyDay = null,
                OldInterval = 20,
                NewInterval = 30,
                DurationMs = null,
            });
        await c.SaveChangesAsync();
        c.ChangeTracker.Clear();

        var analytics = new SrsAnalyticsService(c, clock);

        var supplement = await analytics.GetStatsSupplementAsync(UserId, languageId: 1);
        Assert.Equal(1, supplement.SuspendedCards);
        Assert.Equal(1, supplement.StatusSuspendedCards);
        Assert.Equal(1, supplement.BuriedCards);
        Assert.Equal(1, supplement.ReviewsTodayCount);
        Assert.Equal(3000, supplement.TodayDurationMs);
        Assert.Equal(1, supplement.TodayTimedReviewsCount);

        var detailed = await analytics.GetDetailedStatsAsync(UserId, languageId: 1, range: "1m");
        Assert.Equal(5, detailed.CardCounts.TotalAll);
        Assert.Equal(1, detailed.CardCounts.SuspendedManual);
        Assert.Equal(1, detailed.CardCounts.SuspendedByStatus);
        Assert.Equal(1, detailed.CardCounts.Buried);
        Assert.Equal(1, detailed.Today.ReviewsCount);
        Assert.Equal(1, detailed.ReviewsHistory.Buckets[^1].ReadingCredit);
        Assert.Contains(detailed.Leeches, l => l.SrsCardReviewId == leechCard.SrsCardReviewId);

        var cardInfo = await analytics.GetCardInfoAsync(UserId, cardId: activeCard.SrsCardReviewId);
        Assert.NotNull(cardInfo);
        Assert.Equal(3000, cardInfo!.TotalReviewDurationMs);
        Assert.Equal(1, cardInfo.TimedReviewCount);

        var forecast = await analytics.GetForecastAsync(UserId, languageId: 1, days: 7);
        Assert.Equal(7, forecast.Days.Count);
        Assert.Equal(1, forecast.Days[0].Count);
        Assert.Equal(1, forecast.Days[1].Count);

        const int simulationOffset = 330;
        var nextStudyDay = SrsDay.DayStartUtc(today.AddDays(2), simulationOffset, 4);
        c.SrsCardReviews.Add(new SrsCardReview
        {
            UserId = UserId,
            Word = new Word { WordId = 6, UserId = UserId, LanguageId = 1, Term = "buried-new", Status = 2 },
            NextReviewAt = now,
            BuriedUntil = nextStudyDay.AddMinutes(-5),
        });
        await c.SaveChangesAsync();

        var sim = await analytics.SimulateWorkloadAsync(UserId, new SrsSimulationRequestDto
        {
            LanguageId = 1,
            Days = 14,
            NewCardsPerDay = 5,
            MaxReviewsPerDay = 50,
            UnlimitedNewCards = false,
            TimezoneOffsetMinutes = simulationOffset,
            IncludeTradeoffCurve = true,
        });
        Assert.Equal(14, sim.DailyProjection.Count);
        Assert.Equal(0, sim.DailyProjection[0].NewCards);
        Assert.Equal(1, sim.DailyProjection[1].NewCards);
        Assert.Equal(5, sim.TradeoffCurve?.Count);
    }

    [PostgresStudyFact]
    public async Task DiscordReportService_SendReportForUserAsync_ExecutesAllQueriesAgainstPostgres()
    {
        await using var db = await Database.Create();
        await using var setup = db.Context();

        var seededWord = await setup.Words.SingleAsync(w => w.WordId == 1);
        seededWord.CreatedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        var settings = new UserSettings
        {
            UserId = UserId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/123/abc",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 120,
            SrsDayStartHour = 4
        };
        setup.UserSettings.Add(settings);

        setup.UserActivities.AddRange(
            new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "Reading", WordCount = 1000, Timestamp = new DateTime(2026, 3, 12, 12, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "Listening", WordCount = 0, ListeningDurationSeconds = 1800, Timestamp = new DateTime(2026, 3, 12, 13, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "Reading", WordCount = 1000, Timestamp = new DateTime(2026, 3, 21, 10, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "Reading", WordCount = 500, Timestamp = new DateTime(2026, 3, 22, 10, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = UserId, LanguageId = 1, ActivityType = "Listening", WordCount = 0, ListeningDurationSeconds = 3600, Timestamp = new DateTime(2026, 3, 22, 11, 0, 0, DateTimeKind.Utc) });

        var w100 = new Word { WordId = 100, UserId = UserId, LanguageId = 1, Term = "two", Status = 4, CreatedAt = new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc), LastStatusEditedAt = new DateTime(2026, 3, 18, 12, 0, 0, DateTimeKind.Utc) };
        var w101 = new Word { WordId = 101, UserId = UserId, LanguageId = 1, Term = "three", Status = 5, CreatedAt = new DateTime(2026, 3, 19, 12, 0, 0, DateTimeKind.Utc) };
        var w102 = new Word { WordId = 102, UserId = UserId, LanguageId = 1, Term = "four", Status = 2, CreatedAt = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc) };
        var w103 = new Word { WordId = 103, UserId = UserId, LanguageId = 1, Term = "five", Status = 2, CreatedAt = new DateTime(2026, 2, 5, 0, 0, 0, DateTimeKind.Utc) };
        setup.Words.AddRange(w100, w101, w102, w103);

        var c100 = new SrsCardReview { SrsCardReviewId = 100, UserId = UserId, WordId = 1, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 22, 4, 0, 0, DateTimeKind.Utc) };
        var c101 = new SrsCardReview { SrsCardReviewId = 101, UserId = UserId, WordId = 100, IsLearning = true, LastReviewedAt = new DateTime(2026, 3, 22, 10, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 23, 5, 0, 0, DateTimeKind.Utc) };
        var c102 = new SrsCardReview { SrsCardReviewId = 102, UserId = UserId, WordId = 101, IsLearning = false, LastReviewedAt = null, NextReviewAt = new DateTime(2026, 3, 22, 0, 0, 0, DateTimeKind.Utc) };
        var c103 = new SrsCardReview { SrsCardReviewId = 103, UserId = UserId, WordId = 102, IsSuspended = true, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 20, 0, 0, 0, DateTimeKind.Utc) };
        var c104 = new SrsCardReview { SrsCardReviewId = 104, UserId = UserId, WordId = 103, IsLearning = false, LastReviewedAt = null, NextReviewAt = new DateTime(2026, 3, 22, 0, 0, 0, DateTimeKind.Utc), BuriedUntil = new DateTime(2026, 3, 24, 2, 0, 0, DateTimeKind.Utc) };
        setup.SrsCardReviews.AddRange(c100, c101, c102, c103, c104);

        setup.SrsReviewLogs.AddRange(
            new SrsReviewLog { UserId = UserId, SrsCardReviewId = 100, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 5, NewInterval = 10, ReviewedAt = new DateTime(2026, 3, 12, 9, 0, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = UserId, SrsCardReviewId = 101, Kind = (int)SrsReviewKind.Learn, Grade = 2, OldInterval = 0, NewInterval = 1, ReviewedAt = new DateTime(2026, 3, 12, 9, 5, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = UserId, SrsCardReviewId = 100, Kind = (int)SrsReviewKind.Review, Grade = 0, OldInterval = 10, NewInterval = 1, DurationMs = 60000, StudyDay = new DateOnly(2026, 3, 21), ReviewedAt = new DateTime(2026, 3, 21, 9, 0, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = UserId, SrsCardReviewId = 100, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 1, NewInterval = 4, DurationMs = 30000, StudyDay = new DateOnly(2026, 3, 21), ReviewedAt = new DateTime(2026, 3, 21, 9, 5, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = UserId, SrsCardReviewId = 101, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 10, NewInterval = 25, DurationMs = 30000, StudyDay = new DateOnly(2026, 3, 22), ReviewedAt = new DateTime(2026, 3, 22, 9, 0, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = UserId, SrsCardReviewId = 102, Kind = (int)SrsReviewKind.Reading, Grade = 2, OldInterval = 1, NewInterval = 2, DurationMs = 60000, ReviewedAt = new DateTime(2026, 3, 22, 12, 0, 0, DateTimeKind.Utc) });

        setup.Books.AddRange(
            new Book { BookId = 100, UserId = UserId, LanguageId = 1, Title = "Active Finished Book", IsFinished = true, LastReadAt = new DateTime(2026, 3, 20, 15, 0, 0, DateTimeKind.Utc) },
            new Book { BookId = 101, UserId = UserId, LanguageId = 1, Title = "Reopened Old Book", IsFinished = true, LastReadAt = new DateTime(2026, 3, 22, 15, 0, 0, DateTimeKind.Utc) });

        setup.Texts.AddRange(
            new Text { TextId = 100, UserId = UserId, LanguageId = 1, BookId = 100, Title = "Chapter 1", Content = "a", IsFinished = true, LastCompletedAt = new DateTime(2026, 3, 20, 15, 0, 0, DateTimeKind.Utc) },
            new Text { TextId = 101, UserId = UserId, LanguageId = 1, BookId = 101, Title = "Old Chapter", Content = "b", IsFinished = true, LastCompletedAt = new DateTime(2026, 1, 15, 15, 0, 0, DateTimeKind.Utc) },
            new Text { TextId = 102, UserId = UserId, LanguageId = 1, BookId = null, Title = "Audio Lesson", Content = "c", IsAudioLesson = true, IsFinished = true, LastCompletedAt = new DateTime(2026, 3, 21, 16, 0, 0, DateTimeKind.Utc), Tag = null },
            new Text { TextId = 103, UserId = UserId, LanguageId = 1, BookId = null, Title = "SRS Story", Content = "d", IsAudioLesson = false, IsFinished = true, LastCompletedAt = new DateTime(2026, 3, 21, 17, 0, 0, DateTimeKind.Utc), Tag = "srs-story" },
            new Text { TextId = 104, UserId = UserId, LanguageId = 1, BookId = null, Title = "News Article", Content = "e", IsAudioLesson = false, IsFinished = true, LastCompletedAt = new DateTime(2026, 3, 21, 18, 0, 0, DateTimeKind.Utc), Tag = "news" });

        setup.UserGoals.AddRange(
            new UserGoal { GoalId = 100, UserId = UserId, LanguageId = 1, GoalType = GoalType.WordsRead, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Weekly, TargetValue = 1000, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new UserGoal { GoalId = 101, UserId = UserId, LanguageId = 1, GoalType = GoalType.ListeningSeconds, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Monthly, TargetValue = 3600, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new UserGoal { GoalId = 102, UserId = UserId, LanguageId = 1, GoalType = GoalType.WordsKnown, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Weekly, TargetValue = 5, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new UserGoal { GoalId = 103, UserId = UserId, LanguageId = null, GoalType = GoalType.WordsKnown, Mode = GoalMode.Milestone, Recurrence = GoalRecurrence.None, TargetValue = 10, Title = "First 10 Known", CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) });

        var emptyUserId = Guid.Parse("deadbeef-0000-0000-0000-000000000045");
        var emptySettings = new UserSettings
        {
            UserId = emptyUserId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/123/empty",
            DiscordTimezoneOffsetMinutes = 0,
            SrsDayStartHour = 4
        };
        setup.Users.Add(new User { Id = emptyUserId, UserName = "empty-report" });
        setup.UserSettings.Add(emptySettings);
        setup.UserGoals.AddRange(
            new UserGoal { GoalId = 200, UserId = emptyUserId, LanguageId = 1, GoalType = GoalType.WordsRead, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Weekly, TargetValue = 1000, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new UserGoal { GoalId = 201, UserId = emptyUserId, LanguageId = 1, GoalType = GoalType.ListeningSeconds, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Monthly, TargetValue = 3600, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new UserGoal { GoalId = 202, UserId = emptyUserId, LanguageId = null, GoalType = GoalType.WordsKnown, Mode = GoalMode.Milestone, Recurrence = GoalRecurrence.None, TargetValue = 10, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) });
        await setup.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 16, 6, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 23, 6, 0, 0, DateTimeKind.Utc);

        await using var reader = db.Context();
        var handler = new StubReportHttpHandler();
        var service = new DiscordReportService(reader, new StubReportHttpClientFactory(handler), NullLogger<DiscordReportService>.Instance);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None, isScheduledWeeklyReport: true);

        Assert.True(result.Sent);
        var fields = ParseDiscordEmbedFields(handler.Payloads[0]);
        Assert.Equal("1,500 (+50%)\nAvg 750/day", fields["Words Read"]);
        Assert.Equal("1h (+100%)\nAvg 30m/day", fields["Listening"]);
        Assert.Equal("2/7 days\nStreak: 2d", fields["Consistency"]);
        Assert.Equal("3 (+50%)\n50% ret \u00b7 2m \u00b7 1 matured", fields["SRS Reviews"]);
        Assert.Equal("+2 known\n3 total \u00b7 +2 saved", fields["Vocabulary"]);
        Assert.Equal("2 due\n1 new waiting", fields["SRS Queue"]);
        Assert.Contains("3 sessions (2 read, 1 listened)", fields["Highlights"]);
        Assert.Contains("Books: Active Finished Book", fields["Completed"]);
        Assert.DoesNotContain("Reopened Old Book", fields["Completed"]);
        Assert.Contains("1 chapter \u00b7 1 lesson \u00b7 1 text finished", fields["Completed"]);
        Assert.Contains("Weekly Words (English): 1,500 / 1,000 (150%)", fields["Goals"]);
        Assert.Contains("Monthly Listening (English): 1h 30m / 1h (150%)", fields["Goals"]);
        Assert.Contains("Weekly Known Words (English): 2 / 5 (40%)", fields["Goals"]);
        Assert.Contains("First 10 Known: 3 / 10 (30%)", fields["Goals"]);
        Assert.Contains("**English** \u2014 1,500 words, 1h, 3 sessions, 3 reviews, +2 known", fields["Languages"]);
        Assert.Empty(await reader.UserGoalPeriods.ToListAsync());

        // Exercise empty-set Postgres aggregates (SumAsync / GroupBy / CountAsync) for a user with zero data.
        var emptyResult = await service.SendReportForUserAsync(emptySettings, startUtc, endUtc, false, CancellationToken.None, isScheduledWeeklyReport: true);
        Assert.True(emptyResult.Sent);
        var emptyFields = ParseDiscordEmbedFields(handler.Payloads[1]);
        Assert.Equal("No activity recorded this period.", emptyFields["Status"]);
    }

    private static Dictionary<string, string> ParseDiscordEmbedFields(string jsonPayload)
    {
        using var doc = JsonDocument.Parse(jsonPayload);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in doc.RootElement.GetProperty("embeds")[0].GetProperty("fields").EnumerateArray())
        {
            fields[field.GetProperty("name").GetString()!] = field.GetProperty("value").GetString()!;
        }
        return fields;
    }

    private sealed class StubReportHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubReportHttpHandler : HttpMessageHandler
    {
        public List<string> Payloads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Payloads.Add(request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty);
            return new HttpResponseMessage(HttpStatusCode.NoContent)
            {
                Content = new StringContent(string.Empty, Encoding.UTF8, "application/json")
            };
        }
    }

    private static string Revision => LessonStudyActivity.Revision("one two. one!", 1, null);
    private static UserActivityController Activity(AppDbContext c) => new(c, null!, NullLogger<UserActivityController>.Instance) { ControllerContext = Identity };
    private static async Task Reset(AppDbContext c) => Assert.IsType<OkObjectResult>(await new UsersController(c,
        NullLogger<UsersController>.Instance) { ControllerContext = Identity }.ResetStatistics());
    private static async Task Complete(AppDbContext c, int textId, string id)
    {
        using var provider = new ServiceCollection().AddSingleton(c).BuildServiceProvider();
        var controller = Texts(c, provider);
        Assert.IsType<OkObjectResult>((await controller.CompleteText(textId, clientEventId: id, repeat: true, sourceRevision: Revision)).Result);
    }
    private static TextsController Texts(AppDbContext c, IServiceProvider provider) => new(c, NullLogger<TextsController>.Instance,
            new UserActivityService(c, NullLogger<UserActivityService>.Instance), new WordLinkingChannel(),
            new StatsRecomputeService(provider, NullLogger<StatsRecomputeService>.Instance, new MigrationSignal())) { ControllerContext = Identity };
    [PostgresStudyFact]
    public async Task TermsImport_PreviewsWithoutWriting_RejectsChanges_AndRetriesOnlyForTheSameSession()
    {
        await using var db = await Database.Create();
        await using var c = db.Context();
        await c.Database.ExecuteSqlRawAsync("""SELECT setval(pg_get_serial_sequence('"Words"', 'WordId'), 1)""");
        var api = Words(c);
        var session = new AccountBrowserSession { Context = Guid.NewGuid(), Stamp = "test" };
        api.HttpContext.Features.Set(new VerifiedAccountSession(
            new AccountInstallation { Mode = AccountMode.SharedLocal },
            new AccountAccess { Mode = AccountMode.SharedLocal, Role = AccountAccess.Profile, DisplayName = "Reader" },
            await c.Users.SingleAsync(), session));
        var request = new TermsImportRequest(Guid.NewGuid(), 1, [
            new("one", "keep existing", 3, "English"), new("two", "second", 2, "English"),
            new("three", null, 0, "English"), new("four", null, null, null)
        ]);
        async Task<TermsImportSummary> Preview(TermsImportRequest input) =>
            Assert.IsType<TermsImportSummary>(Assert.IsType<OkObjectResult>(await api.PreviewTerms(input)).Value);
        Assert.IsType<BadRequestObjectResult>(await api.PreviewTerms(request with {
            Rows = [new("uno", null, 3, "Spanish")] }));
        var preview = await Preview(request);
        Assert.Equal((2, 0, 2, 1), (preview.Added, preview.Updated, preview.Skipped, preview.NewCards));
        Assert.Single(await c.Words.ToListAsync());
        Assert.Empty(await c.SrsCardReviews.ToListAsync());
        var commit = request with { Preview = preview.Preview };
        Assert.IsType<ConflictObjectResult>(await api.CommitTerms(commit with { UpdateLevels = true }));
        Assert.IsType<OkObjectResult>(await api.CommitTerms(commit));
        Assert.IsType<OkObjectResult>(await api.CommitTerms(commit));
        c.ChangeTracker.Clear();
        var rows = await c.Words.Include(w => w.Translation).OrderBy(w => w.Term).ToListAsync();
        Assert.Equal(new[] { "four", "one", "two" }, rows.Select(w => w.Term));
        Assert.Equal(new[] { 5, 5, 2 }, rows.Select(w => w.Status));
        Assert.Null(rows[1].Translation);
        Assert.Equal("second", rows[2].Translation.Translation);
        Assert.Equal(rows[2].WordId, (await c.SrsCardReviews.SingleAsync()).WordId);
        session.Context = Guid.NewGuid();
        Assert.IsType<ConflictObjectResult>(await api.CommitTerms(commit));
        var changes = request with { OperationId = Guid.NewGuid(), UpdateLevels = true, UpdateDefinitions = true };
        var changed = await Preview(changes);
        Assert.Equal((1, 1, 1), (changed.Updated, changed.Definitions, changed.NewCards));
        await c.Words.Where(w => w.WordId == 1).ExecuteUpdateAsync(set => set.SetProperty(w => w.Status, 6));
        Assert.IsType<ConflictObjectResult>(await api.CommitTerms(changes with { Preview = changed.Preview }));
        Assert.Single(await c.Set<TermsImportReceipt>().ToListAsync());
    }

    private static WordsController Words(AppDbContext c, Guid? userId = null) => new(c, NullLogger<WordsController>.Instance)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, (userId ?? UserId).ToString())], "test"))
            }
        }
    };
    private static string Connection()
    {
        var value = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
        if (new NpgsqlConnectionStringBuilder(value).Database != "studycheck") throw new InvalidOperationException("Synthetic checks require Database=studycheck.");
        return value;
    }
    private static DbContextOptions<AppDbContext> Options(string connection) => new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(connection, o => o.EnableRetryOnFailure(5, TimeSpan.FromMilliseconds(100), null)).Options;
    private static async Task Seed(AppDbContext c, bool legacyTextSchema = false, bool legacyWordSchema = false)
    {
        c.Users.Add(new User { Id = UserId, UserName = "synthetic" });
        c.Languages.Add(new Language { LanguageId = 1, Code = "en", Name = "English" });
        if (!legacyTextSchema)
            c.Texts.AddRange(Enumerable.Range(1, 2).Select(id => new Text { TextId = id, UserId = UserId, LanguageId = 1,
                Title = "Synthetic", Content = "one two. one!" }));
        if (!legacyWordSchema)
            c.Words.Add(new Word { WordId = 1, UserId = UserId, LanguageId = 1, Term = "one", Status = 5 });
        await c.SaveChangesAsync();
        if (legacyWordSchema)
            await c.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Words" ("WordId", "UserId", "LanguageId", "Term", "Status", "CreatedAt")
                VALUES (1, {UserId}, 1, 'one', 5, {DateTime.UtcNow})
                """);
        if (legacyTextSchema)
        {
            // Seed the historical table shape without projecting new optional columns.
            foreach (var id in Enumerable.Range(1, 2))
                await c.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Texts" ("TextId", "UserId", "LanguageId", "Title", "Content", "CreatedAt",
                        "SortOrder", "IsAudioLesson", "IsFinished", "TotalWords", "KnownWords")
                    VALUES ({id}, {UserId}, 1, 'Synthetic', 'one two. one!', {DateTime.UtcNow}, 0, FALSE, FALSE, 0, 0)
                    """);
        }
        c.ChangeTracker.Clear();
    }
    private static async Task<string> Snapshot(AppDbContext c)
    {
        c.ChangeTracker.Clear();
        var words = await c.Words.Select(w => new { w.WordId, w.UserId, w.LanguageId, w.Term, w.Status, w.CreatedAt }).ToArrayAsync();
        var reviewLogs = await c.Database.SqlQueryRaw<string>("""
            SELECT (to_jsonb(log) - 'WordStatusIntentAt' - 'StudyDay' - 'DurationMs'
                - 'SchedulingRevision' - 'IsImported')::text AS "Value"
            FROM "SrsReviewLogs" log ORDER BY "SrsReviewLogId"
            """).ToArrayAsync();
        var cards = await c.Database.SqlQueryRaw<string>("""
            SELECT (to_jsonb(card) - 'ExampleSentenceDisabled' - 'SelectedExamplePhraseId' - 'MetadataRevision'
                - 'SchedulingRevision' - 'NamedDeckId' - 'PortableSourceId' - 'IsRemoved')::text AS "Value"
            FROM "SrsCardReviews" card ORDER BY "SrsCardReviewId"
            """).ToArrayAsync();
        Array[] rows = [await c.WordTranslations.ToArrayAsync(), await c.SrsPhrases.ToArrayAsync(),
            await c.UserActivities.ToArrayAsync()];
        var tables = rows.Select(a => a.Cast<object>().Select(e => c.Entry(e).Properties
            .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue)).ToArray()).ToArray();
        return JsonSerializer.Serialize(new { words, cards, reviewLogs, tables });
    }
    private static Task SeedLegacySrsCard(AppDbContext c, SrsCardReview card)
    {
        // The historical table's row type only accepts the properties it had before this upgrade.
        var json = JsonSerializer.Serialize(card);
        return c.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SrsCardReviews" SELECT * FROM jsonb_populate_record(NULL::"SrsCardReviews", CAST({json} AS jsonb))
            """);
    }
    private sealed record TextDetailCommand(string Sql, Guid? TransactionId, IsolationLevel? Isolation);

    private sealed class TextDetailCommandCapture(
        Func<CancellationToken, Task>? beforeFirstWordQuery = null,
        Func<int, DbCommand, CancellationToken, Task>? onReaderCall = null) : DbCommandInterceptor
    {
        public List<TextDetailCommand> Items { get; } = new();
        private bool _wordQuerySeen;
        private int _readerCount;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var callIndex = ++_readerCount;
            if (onReaderCall != null)
                await onReaderCall(callIndex, command, cancellationToken);
            Capture(command, eventData);
            if (beforeFirstWordQuery != null && !_wordQuerySeen && command.CommandText.Contains("FROM \"TextWords\"", StringComparison.Ordinal))
            {
                _wordQuerySeen = true;
                await beforeFirstWordQuery(cancellationToken);
            }
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Capture(command, eventData);
            return ValueTask.FromResult(result);
        }

        private void Capture(DbCommand command, CommandEventData eventData) => Items.Add(new(
            command.CommandText, eventData.Context?.Database.CurrentTransaction?.TransactionId, command.Transaction?.IsolationLevel));
    }

    private sealed class TransactionCommitInterceptor(Action onCommit) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            onCommit();
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private sealed class Database(string schema, DbContextOptions<AppDbContext> options) : IAsyncDisposable
    {
        public AppDbContext Context() => new(options);
        public AppDbContext Context(params IInterceptor[] interceptors) => new(new DbContextOptionsBuilder<AppDbContext>(options)
            .AddInterceptors(interceptors).Options);
        public static async Task<Database> Create(bool createTables = true)
        {
            var schema = "study_probe_" + Guid.NewGuid().ToString("N");
            await using var connection = new NpgsqlConnection(Connection());
            await connection.OpenAsync();
            await new NpgsqlCommand($"CREATE SCHEMA {schema}", connection).ExecuteNonQueryAsync();
            var settings = new NpgsqlConnectionStringBuilder(Connection()) { SearchPath = schema };
            var db = new Database(schema, Options(settings.ToString()));
            await using var c = db.Context();
            if (createTables)
            {
                await c.Database.ExecuteSqlRawAsync(c.Database.GenerateCreateScript());
                await Seed(c);
            }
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
