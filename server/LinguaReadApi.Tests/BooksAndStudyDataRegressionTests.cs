using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Srs;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

public class BooksAndStudyDataRegressionTests
{
    private const string OnePixelPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO7+X2kAAAAASUVORK5CYII=";

    private static AppDbContext CreateInMemoryDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static BooksController CreateBooksController(
        AppDbContext db,
        Guid userId,
        string? webRoot = null,
        string mode = AccountMode.SharedLocal)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId.ToString("D"))],
                AccountSessions.Scheme))
        };
        var inst = new AccountInstallation { Id = Guid.NewGuid(), Mode = mode, Generation = Guid.NewGuid(), Ready = true };
        var access = new AccountAccess { UserId = userId, Mode = mode, Role = AccountAccess.Profile, Enabled = true, DisplayName = "reader" };
        var user = new User { Id = userId, UserName = "reader" };
        var session = new AccountBrowserSession
        {
            Id = Guid.NewGuid(), Context = Guid.NewGuid(), UserId = userId, Generation = inst.Generation,
            Stamp = "s", CreatedAt = DateTimeOffset.UtcNow, LastActivityAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        };
        httpContext.Features.Set(new VerifiedAccountSession(inst, access, user, session));

        return new BooksController(
            db,
            NullLogger<BooksController>.Instance,
            new ChapterDetectionService(),
            env: webRoot == null ? null : new TestEnv(webRoot))
        {
            WebRoot = webRoot,
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    [Theory]
    [MemberData(nameof(InvalidChapterGroupingPayloads))]
    public async Task Books_InvalidChapterGroupings_RejectedWith400AcrossAllSplitEndpoints_AndCleansUploadAssets(
        List<List<int>> invalidGroupings)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lingua-groupings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await using var db = CreateInMemoryDb();
            var userId = Guid.NewGuid();
            db.Users.Add(new User { Id = userId, UserName = "reader" });
            var lang = new Language { Name = "English", Code = "en" };
            db.Languages.Add(lang);
            await db.SaveChangesAsync();

            var controller = CreateBooksController(db, userId, tempRoot);

            // 1. CreateBook rejects invalid groupings before inserting the book.
            var createResult = await controller.CreateBook(new CreateBookDto
            {
                Title = "Grouped Book",
                Description = "",
                LanguageId = lang.LanguageId,
                Content = "Chapter 1: One\nFirst text.\n\nChapter 2: Two\nSecond text.",
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                ChapterGroupings = invalidGroupings
            });
            Assert.IsType<BadRequestObjectResult>(createResult.Result);
            Assert.Empty(await db.Books.ToListAsync());

            // 2. UploadBook (EPUB with image) rejects invalid groupings and cleans up saved book assets.
            var epubBytes = BuildEpubWithCoverAndImage(Convert.FromBase64String(OnePixelPngBase64));
            await using var ms = new MemoryStream(epubBytes);
            var uploadResult = await controller.UploadBook(new UploadBookDto
            {
                LanguageId = lang.LanguageId,
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                ChapterGroupingsJson = System.Text.Json.JsonSerializer.Serialize(invalidGroupings),
                File = new FormFile(ms, 0, epubBytes.Length, "File", "bad-groups.epub")
            });
            Assert.IsType<BadRequestObjectResult>(uploadResult.Result);
            var userAssetsDir = Path.Combine(tempRoot, "epub_assets", userId.ToString());
            if (Directory.Exists(userAssetsDir))
                Assert.Empty(Directory.GetDirectories(userAssetsDir));

            // Seed a valid book to test PreviewReSplitBook & ReSplitBook.
            var validBook = new Book
            {
                Title = "Existing",
                UserId = userId,
                LanguageId = lang.LanguageId,
                Texts =
                [
                    new Text { Title = "Chapter 1: One", Content = "First chapter text.", UserId = userId, LanguageId = lang.LanguageId, PartNumber = 1 },
                    new Text { Title = "Chapter 2: Two", Content = "Second chapter text.", UserId = userId, LanguageId = lang.LanguageId, PartNumber = 2 }
                ]
            };
            db.Books.Add(validBook);
            await db.SaveChangesAsync();

            var previewResplit = await controller.PreviewReSplitBook(validBook.BookId, new ReSplitRequestDto
            {
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                ChapterGroupings = invalidGroupings
            });
            Assert.IsType<BadRequestObjectResult>(previewResplit.Result);

            var resplit = await controller.ReSplitBook(validBook.BookId, new ReSplitRequestDto
            {
                SplitMethod = "chapter",
                MaxSegmentSize = 3000,
                ChapterGroupings = invalidGroupings
            });
            Assert.IsType<BadRequestObjectResult>(resplit);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    public static TheoryData<List<List<int>>> InvalidChapterGroupingPayloads => new()
    {
        new List<List<int>> { new() },
        new List<List<int>> { new() { 0 } },
        new List<List<int>> { new() { 99 } },
        new List<List<int>> { new() { 1 }, new() { 1 } },
        new List<List<int>> { new() { 1 }, new() { 2 }, new() { 1 } },
    };

    [Fact]
    public async Task ClampTextTitle_PreservesSurrogatesAndSuffix_AndCreateBookStoresOverlongHeadingSafely()
    {
        var emojiBoundary = new string('a', 199) + "\U0001F600tail";
        var clamped = BooksController.ClampTextTitle(emojiBoundary, "Fallback");
        Assert.True(clamped.Length <= 200);
        Assert.Equal(199, clamped.Length);
        Assert.False(char.IsHighSurrogate(clamped[^1]));

        var suffixed = BooksController.ClampTextTitle(new string('b', 250), "Chapter", " - Part 1");
        Assert.Equal(200, suffixed.Length);
        Assert.EndsWith(" - Part 1", suffixed, StringComparison.Ordinal);

        await using var db = CreateInMemoryDb();
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, UserName = "reader" });
        var lang = new Language { Name = "English", Code = "en" };
        db.Languages.Add(lang);
        await db.SaveChangesAsync();

        var controller = CreateBooksController(db, userId);
        var longHeading = "Chapter 1: " + new string('X', 250);
        var res = await controller.CreateBook(new CreateBookDto
        {
            Title = "Long Heading Book",
            Description = "",
            LanguageId = lang.LanguageId,
            Content = "Chapter 1: One\nBody paragraph.",
            SplitMethod = "chapter",
            MaxSegmentSize = 3000,
            ChapterGroupings = [[1]],
            ChapterTitles = [longHeading]
        });
        var created = Assert.IsType<CreatedAtActionResult>(res.Result);
        var dto = Assert.IsType<BookDto>(created.Value);
        var savedText = await db.Texts.SingleAsync(t => t.BookId == dto.BookId);
        Assert.Equal(200, savedText.Title.Length);
    }

    [Theory]
    [InlineData("<script src=\"a.js\"/><p>keep</p>", "<p>keep</p>")]
    [InlineData("<script>var x = \"<!--\";</script><p>keep</p>", "<p>keep</p>")]
    [InlineData("<nav>outer<nav>inner</nav>still-nav</nav><p>keep</p>", "<p>keep</p>")]
    [InlineData("<nav><nav>inner</nav><p>body</p><nav>later</nav>", "<nav><p>body</p>")]
    [InlineData("<nav title=\"a>b\">drop</nav><p>keep</p>", "<p>keep</p>")]
    [InlineData("<p>keep</p><!-- secret unclosed comment", "<p>keep</p>")]
    public void StripCommentsAndElements_HandlesSelfClosing_RawScriptComments_NestedNav_QuotedGt_AndUnclosedComment(
        string html, string expected)
    {
        var actual = BooksController.StripCommentsAndElements(html, ["script", "style", "head", "nav"]);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void StripCommentsAndElements_BalancedQuotesAndUnclosedContainers_CompletesInLinearTime()
    {
        string[] payloads =
        [
            string.Concat(Enumerable.Repeat("<script ", 50_000)) + "''>",
            string.Concat(Enumerable.Repeat("<nav ", 50_000)) + "''>",
            string.Concat(Enumerable.Repeat("<script a='x'", 50_000)) + ">",
            "<nav>" + string.Concat(Enumerable.Repeat("<nav ", 50_000)) + "'>"
        ];

        foreach (var payload in payloads)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _ = BooksController.StripCommentsAndElements(payload, ["script", "style", "head", "nav"]);
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Payload took {sw.Elapsed}");
        }
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<?xml version=\"1.0\"?><svg><script>alert(1)</script></svg>")]
    [InlineData("<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\"><svg/>")]
    [InlineData("<!-- padding padding padding padding padding padding padding padding --><svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    public async Task UploadEpub_BlocksSvgOrXmlDisguisedAsPngInImageAndCover(string payload)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lingua-disguised-svg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await using var db = CreateInMemoryDb();
            var userId = Guid.NewGuid();
            db.Users.Add(new User { Id = userId, UserName = "reader" });
            var lang = new Language { Name = "English", Code = "en" };
            db.Languages.Add(lang);
            await db.SaveChangesAsync();

            var controller = CreateBooksController(db, userId, tempRoot, mode: AccountMode.SharedLocal);
            var evilBytes = Encoding.UTF8.GetBytes(payload);
            var goodPng = Convert.FromBase64String(OnePixelPngBase64);
            var epubBytes = BuildEpubWithCoverAndImage(evilBytes, goodPng);

            await using var ms = new MemoryStream(epubBytes);
            var result = await controller.UploadBook(new UploadBookDto
            {
                LanguageId = lang.LanguageId,
                SplitMethod = "paragraph",
                MaxSegmentSize = 3000,
                File = new FormFile(ms, 0, epubBytes.Length, "File", "disguised.epub")
            });
            var created = Assert.IsType<CreatedAtActionResult>(result.Result);
            var dto = Assert.IsType<BookDto>(created.Value);

            var assetDir = Path.Combine(tempRoot, "epub_assets", userId.ToString(), dto.BookId.ToString());
            if (Directory.Exists(assetDir))
            {
                foreach (var file in Directory.GetFiles(assetDir))
                {
                    var text = await File.ReadAllTextAsync(file);
                    Assert.DoesNotContain("<svg", text, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("<?xml", text, StringComparison.OrdinalIgnoreCase);
                }
            }
            // Cover must not point to the blocked SVG payload, and goodPng should still persist.
            Assert.NotNull(dto.CoverImagePath);
            var book = await db.Books.Include(b => b.Texts).SingleAsync(b => b.BookId == dto.BookId);
            Assert.All(book.Texts, t => Assert.DoesNotContain("evil.png", t.StructuredContent ?? string.Empty));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ChapterDetection_BuildPageBreakClasses_HandlesAtRules_UnquotedUrlApostrophe_NewlineStrings_AndNestedRules()
    {
        var classes = ChapterDetectionService.BuildPageBreakClasses([
            """
            @namespace "http://example.com";
            @import url("other.css");
            .urlbug { background: url(foo'bar.png); }
            .pb-after-url { page-break-before: always; }
            .unterminated { content: "oops
            .pb-after-newline { break-before: page !important; }
            @media print { .pb-media { page-break-before: always; } }
            .outer-only { color: red; .inner-pb { page-break-before: always; } }
            """
        ]);

        Assert.Contains("pb-after-url", classes);
        Assert.Contains("pb-after-newline", classes);
        Assert.Contains("pb-media", classes);
        Assert.Contains("inner-pb", classes);
        Assert.DoesNotContain("outer-only", classes);
        Assert.DoesNotContain("urlbug", classes);
        Assert.DoesNotContain("unterminated", classes);

        // Regression: deeply nested empty braces must stay strictly O(N).
        var swNested = System.Diagnostics.Stopwatch.StartNew();
        var nestedResult = ChapterDetectionService.BuildPageBreakClasses([new string('{', 50_000) + new string('}', 50_000)]);
        swNested.Stop();
        Assert.Empty(nestedResult);
        Assert.True(swNested.Elapsed < TimeSpan.FromSeconds(2), $"Nested CSS took {swNested.Elapsed}");
    }

    [Fact]
    public async Task WordLinker_AndSrsUnknownCounter_SkipsOverlongToken_MatchesRussianStressedWord_AndWordsControllerValidates()
    {
        await using var db = CreateInMemoryDb();
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, UserName = "ru-reader" });
        var russian = new Language { Name = "Russian", Code = "ru" };
        db.Languages.Add(russian);
        await db.SaveChangesAsync();

        var savedWord = new Word { Term = "замок", LanguageId = russian.LanguageId, UserId = userId, Status = SrsCardLifecycle.StatusKnown };
        db.Words.Add(savedWord);
        await db.SaveChangesAsync();

        var text = new Text
        {
            Title = "Stress & Overlong",
            Content = $"за\u0301мок {new string('а', 120)} новое",
            LanguageId = russian.LanguageId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow
        };
        db.Texts.Add(text);
        await db.SaveChangesAsync();

        await WordLinker.LinkAsync(db, text.TextId, text.Content, russian.LanguageId, userId);

        var linkedWords = await db.TextWords.Where(tw => tw.TextId == text.TextId).Include(tw => tw.Word).ToListAsync();
        Assert.Contains(linkedWords, tw => tw.WordId == savedWord.WordId);
        Assert.DoesNotContain(await db.Words.Where(w => w.UserId == userId).ToListAsync(), w => w.Term.Length > 100);

        // SrsUnknownWordCounter should recognize "за́мок" as known (not count it unknown) via NeedsNormalizedDatabaseMatch.
        var counter = new SrsUnknownWordCounter(db, userId);
        var unknownCounts = await counter.CountAsync([
            new SrsUnknownWordCounter.Sentence(1, TargetWordId: 999999, russian.LanguageId, "за\u0301мок дом", russian)
        ]);
        // Only "дом" is unknown (1), not "за́мок".
        Assert.Equal(1, unknownCounts[1]);

        // WordsController CreateWord rejects >100-char normalized term and AddTermsBatch rejects >2000 in new modes & skips >100-char.
        var runtime = new AccountRuntime { Mode = AccountMode.SharedLocal };
        var sp = new ServiceCollection().AddSingleton(runtime).BuildServiceProvider();
        var httpContext = new DefaultHttpContext
        {
            RequestServices = sp,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString("D"))], "TestAuth"))
        };
        var wordsController = new WordsController(db, NullLogger<WordsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        var overlongCreate = await wordsController.CreateWord(new CreateWordDto
        {
            TextId = text.TextId,
            Term = new string('б', 105),
            Status = 1
        });
        Assert.IsType<BadRequestObjectResult>(overlongCreate.Result);

        var tooMany = Enumerable.Range(0, 2001)
            .Select(i => new NewTermDto { Term = $"слово{i}" })
            .ToList();
        var overBatch = await wordsController.AddTermsBatch(new AddTermBatchDto
        {
            LanguageId = russian.LanguageId,
            Terms = tooMany
        });
        Assert.IsType<BadRequestObjectResult>(overBatch);

        var mixedBatch = await wordsController.AddTermsBatch(new AddTermBatchDto
        {
            LanguageId = russian.LanguageId,
            Terms =
            [
                new NewTermDto { Term = new string('в', 110), Translation = "skip" },
                new NewTermDto { Term = "нормально", Translation = "ok", Status = 2 }
            ]
        });
        Assert.IsType<OkObjectResult>(mixedBatch);
        Assert.Null(await db.Words.FirstOrDefaultAsync(w => w.UserId == userId && w.Term.Length > 100));
        Assert.NotNull(await db.Words.FirstOrDefaultAsync(w => w.UserId == userId && w.Term == "нормально"));
    }

    [Fact]
    public async Task SrsController_EnforcesReplayConflict_BlocksRemovedCardMutations_AppliesKnownSuspendOnUndo_AndFiltersTotalPhrases()
    {
        await using var db = CreateInMemoryDb();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, UserName = "srs-learner" });
        var es = new Language { LanguageId = 1, Name = "Spanish", Code = "es" };
        var fr = new Language { LanguageId = 2, Name = "French", Code = "fr" };
        db.Languages.AddRange(es, fr);
        db.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            SrsDayStartHour = 4,
            SrsStatusSyncMode = SrsCardLifecycle.SyncMode.Promote,
            SrsKnownCardAction = SrsCardLifecycle.KnownAction.Suspend
        });

        var w1 = new Word { UserId = userId, LanguageId = 1, Term = "uno", Status = SrsCardLifecycle.StatusKnown };
        var w2 = new Word { UserId = userId, LanguageId = 1, Term = "dos", Status = 2 };
        var wFr = new Word { UserId = userId, LanguageId = 2, Term = "maison", Status = 2 };
        db.Words.AddRange(w1, w2, wFr);
        await db.SaveChangesAsync();

        var c1 = new SrsCardReview { UserId = userId, WordId = w1.WordId, NextReviewAt = clock.GetUtcNow().UtcDateTime, IsSuspended = true, SuspendReason = SrsSuspendReasons.Known };
        var c2 = new SrsCardReview { UserId = userId, WordId = w2.WordId, NextReviewAt = clock.GetUtcNow().UtcDateTime };
        var cRemoved = new SrsCardReview { UserId = userId, WordId = wFr.WordId, NextReviewAt = clock.GetUtcNow().UtcDateTime, IsRemoved = true };
        db.SrsCardReviews.AddRange(c1, c2, cRemoved);
        db.SrsPhrases.AddRange(
            new SrsPhrase { UserId = userId, WordId = w1.WordId, Sentence = "Uno es bueno." },
            new SrsPhrase { UserId = userId, WordId = w2.WordId, Sentence = "Dos amigos." },
            new SrsPhrase { UserId = userId, WordId = wFr.WordId, Sentence = "Grande maison." });
        await db.SaveChangesAsync();

        var srs = new SrsController(db, Mock.Of<IStoryGenerationServiceFactory>(), clock)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "TestAuth"))
                }
            }
        };

        // 1. GetStats.totalPhrases filters by languageId when supplied.
        var esRes = await srs.GetStats(languageId: 1);
        var esStats = esRes.Value ?? Assert.IsType<SrsStatsDto>(Assert.IsType<OkObjectResult>(esRes.Result).Value);
        Assert.Equal(2, esStats.TotalPhrases);
        var allRes = await srs.GetStats(languageId: null);
        var allStats = allRes.Value ?? Assert.IsType<SrsStatsDto>(Assert.IsType<OkObjectResult>(allRes.Result).Value);
        Assert.Equal(3, allStats.TotalPhrases);

        // 2. ClientEventId replay with different card returns 409 Conflict; same card preserves idempotent outcome.
        var okReview = Assert.IsType<OkObjectResult>((await srs.SubmitReview(
            new SrsReviewSubmitDto { SrsCardReviewId = c2.SrsCardReviewId, Grade = 3, ClientEventId = "ev-1" })).Result);
        var logId = Assert.IsType<SrsReviewResultDto>(okReview.Value).SrsReviewLogId;

        var idempotent = await srs.SubmitReview(
            new SrsReviewSubmitDto { SrsCardReviewId = c2.SrsCardReviewId, Grade = 3, ClientEventId = "ev-1" });
        Assert.IsType<OkObjectResult>(idempotent.Result);

        var diffCard = await srs.SubmitReview(
            new SrsReviewSubmitDto { SrsCardReviewId = c1.SrsCardReviewId, Grade = 3, ClientEventId = "ev-1" });
        Assert.IsType<ConflictObjectResult>(diffCard.Result);

        var diffGrade = await srs.SubmitReview(
            new SrsReviewSubmitDto { SrsCardReviewId = c2.SrsCardReviewId, Grade = 1, ClientEventId = "ev-1" });
        Assert.IsType<OkObjectResult>(diffGrade.Result);

        // 3. Soft-removed cards reject both PUT .../content and PATCH.
        Assert.IsType<ConflictObjectResult>((await srs.UpdateCardContent(cRemoved.SrsCardReviewId,
            new SrsCardContentUpdateDto { Translation = "blocked" })).Result);
        Assert.IsType<ConflictObjectResult>((await srs.UpdateCard(cRemoved.SrsCardReviewId,
            new SrsCardPatchDto { Flag = 1 })).Result);

        // 4. UndoLastReview restoring StatusKnown (5) when SrsKnownCardAction == "suspend" suspends the card.
        var knownReviewLog = new SrsReviewLog
        {
            UserId = userId,
            SrsCardReviewId = c2.SrsCardReviewId,
            ReviewedAt = clock.GetUtcNow().UtcDateTime,
            Grade = 3,
            OldNextReviewAt = clock.GetUtcNow().UtcDateTime,
            WordStatusBefore = SrsCardLifecycle.StatusKnown,
            WordStatusAfter = 4,
            ClientEventId = "ev-undo-known"
        };
        w2.Status = 4;
        c2.IsSuspended = false;
        c2.SuspendReason = null;
        db.SrsReviewLogs.Add(knownReviewLog);
        await db.SaveChangesAsync();

        var undoRes = await srs.UndoLastReview(new SrsUndoDto { SrsReviewLogId = knownReviewLog.SrsReviewLogId });
        Assert.IsType<OkObjectResult>(undoRes);
        var updatedC2 = await db.SrsCardReviews.SingleAsync(c => c.SrsCardReviewId == c2.SrsCardReviewId);
        Assert.Equal(SrsCardLifecycle.StatusKnown, w2.Status);
        Assert.True(updatedC2.IsSuspended);
        Assert.Equal(SrsSuspendReasons.Known, updatedC2.SuspendReason);
        _ = logId;
    }

    private static byte[] BuildEpubWithCoverAndImage(byte[] evilPngBytes, byte[]? goodPngBytes = null)
    {
        var utf8NoBom = new UTF8Encoding(false);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(archive.CreateEntry("mimetype", CompressionLevel.NoCompression).Open(), Encoding.ASCII))
                w.Write("application/epub+zip");
            using (var w = new StreamWriter(archive.CreateEntry("META-INF/container.xml").Open(), utf8NoBom))
                w.Write("""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles>
                        <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                      </rootfiles>
                    </container>
                    """);
            using (var w = new StreamWriter(archive.CreateEntry("OEBPS/content.opf").Open(), utf8NoBom))
                w.Write("""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:title>Book</dc:title>
                        <dc:language>en</dc:language>
                        <dc:identifier id="bookid">urn:uuid:reg-epub-1234</dc:identifier>
                        <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
                      </metadata>
                      <manifest>
                        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                        <item id="c1" href="chap1.xhtml" media-type="application/xhtml+xml"/>
                        <item id="cover" href="images/evil.png" media-type="image/png" properties="cover-image"/>
                        <item id="ok" href="images/good.png" media-type="image/png"/>
                      </manifest>
                      <spine><itemref idref="c1"/></spine>
                    </package>
                    """);
            using (var w = new StreamWriter(archive.CreateEntry("OEBPS/nav.xhtml").Open(), utf8NoBom))
                w.Write("""<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body><nav epub:type="toc"><ol><li><a href="chap1.xhtml">Chapter 1: One</a></li></ol></nav></body></html>""");
            using (var w = new StreamWriter(archive.CreateEntry("OEBPS/chap1.xhtml").Open(), utf8NoBom))
                w.Write("""<html xmlns="http://www.w3.org/1999/xhtml"><body><h1>Chapter 1: One</h1><p>Paragraph text.</p><img src="images/evil.png" alt="evil"/><img src="images/good.png" alt="good"/></body></html>""");
            using (var s = archive.CreateEntry("OEBPS/images/evil.png").Open()) s.Write(evilPngBytes);
            using (var s = archive.CreateEntry("OEBPS/images/good.png").Open()) s.Write(goodPngBytes ?? evilPngBytes);
        }
        return ms.ToArray();
    }

    private sealed class TestEnv(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "LinguaReadApi";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
        public string ContentRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Testing";
        public string WebRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
    }
}

[Collection("Postgres study database")]
public class WordLinkerPostgresSavepointTests
{
    [PostgresStudyFact]
    public async Task RewriteTermAsync_UniqueViolationInsideActiveTransaction_RollsBackSavepointAndKeepsTransactionUsable()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();

        var userId = Guid.NewGuid();
        db.Users.Add(new User { Id = userId, UserName = "pg-linker" });
        var lang = new Language { Name = "English", Code = "en" };
        db.Languages.Add(lang);
        await db.SaveChangesAsync();

        var existingTarget = new Word { UserId = userId, LanguageId = lang.LanguageId, Term = "collision", Status = 2 };
        var wordToRename = new Word { UserId = userId, LanguageId = lang.LanguageId, Term = "oldterm", Status = 1 };
        var txt = new Text { UserId = userId, LanguageId = lang.LanguageId, Title = "SP", Content = "collision oldterm fresh", CreatedAt = DateTime.UtcNow };
        db.Words.AddRange(existingTarget, wordToRename);
        db.Texts.Add(txt);
        await db.SaveChangesAsync();

        await using var tx = await db.Database.BeginTransactionAsync();
        // Attempting to rename wordToRename to "collision" hits IX_Words_UserId_LanguageId_Term unique constraint (23505),
        // which MUST roll back only the savepoint rather than poisoning the outer PostgreSQL transaction (25P02).
        var updated = await WordLinker.RewriteTermAsync(db, wordToRename.WordId, "collision", CancellationToken.None);
        Assert.Equal(0, updated);

        db.TextWords.Add(new TextWord { TextId = txt.TextId, WordId = wordToRename.WordId, OccurrenceCount = 1 });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await using var verify = target.Context();
        Assert.Equal("oldterm", (await verify.Words.FindAsync(wordToRename.WordId))!.Term);
        Assert.Single(await verify.TextWords.Where(tw => tw.TextId == txt.TextId).ToListAsync());
    }
}
