using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LinguaReadApi.Authorization;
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

public partial class AccountModeEndpointTests
{
    private const string ReviewOnePixelPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO7+X2kAAAAASUVORK5CYII=";

    [Fact]
    public async Task AnonymousStatus_OmitsInstallationId()
    {
        using var fixture = new Fixture(AccountMode.Online);
        using var browser = fixture.Client();

        var response = await Send(browser, HttpMethod.Get, "/api/auth/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(
            !json.TryGetProperty("installationId", out var prop) || prop.ValueKind == JsonValueKind.Null,
            $"Anonymous status leaked installationId: {json}");
    }

    [Fact]
    public async Task InternalUploadSession_EnforcesLimitInNewModes()
    {
        foreach (var mode in new[] { AccountMode.SharedLocal, AccountMode.Online })
        {
            using var fixture = new Fixture(mode);
            using var browser = fixture.Client();

            SignedIn session;
            if (mode == AccountMode.SharedLocal)
            {
                var profile = await Create(browser, "Uploader", null);
                session = await Select(browser, profile.Id);
            }
            else
            {
                session = await OpenOnlineEnrollmentAsync(fixture, browser);
            }

            var oversized = await Send(browser, HttpMethod.Post, "/api/internal/upload/session", session: session, configure: req =>
                req.Headers.Add("X-Upload-Content-Length", (33L * 1024 * 1024 + 1).ToString()));
            Assert.Equal(HttpStatusCode.Forbidden, oversized.StatusCode);
            var payload = await oversized.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("upload_limit_exceeded", payload.GetProperty("code").GetString());

            var allowed = await Send(browser, HttpMethod.Post, "/api/internal/upload/session", session: session, configure: req =>
                req.Headers.Add("X-Upload-Content-Length", (33L * 1024 * 1024).ToString()));
            Assert.Equal(HttpStatusCode.NoContent, allowed.StatusCode);
        }
    }

    [PostgresStudyFact]
    public async Task Online_ChangeEmail_MailFailure_ReleasesClaimAndClosesGrant()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var initDb = target.Context())
        {
            await initDb.Database.MigrateAsync();
        }

        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var @operator = await OpenOnlineEnrollmentAsync(fixture, browser);

        fixture.Mail.FailSends = true;
        var failed = await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
            new { email = "new-op@example.test", currentPassword = Password }, @operator);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        var error = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("mail_unavailable", error.GetProperty("code").GetString());

        await using (var db = target.Context())
        {
            Assert.Empty(await db.AccountEmailClaims
                .Where(c => c.HolderId == @operator.Status.UserId && c.Purpose == AccountEmailClaim.EmailChange)
                .ToListAsync());
            var grants = await db.AccountGrants
                .Where(g => g.TargetId == @operator.Status.UserId && g.Purpose == OnlineAccounts.VerifyAddress)
                .ToListAsync();
            Assert.NotEmpty(grants);
            Assert.All(grants, g => Assert.NotNull(g.ClosedAt));
            Assert.Contains(await db.AccountAudits.ToListAsync(),
                a => a.Action == "request-email-change" && a.Result == "delivery_failed");
        }

        fixture.Mail.FailSends = false;
        var retried = await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
            new { email = "new-op@example.test", currentPassword = Password }, @operator);
        Assert.Equal(HttpStatusCode.NoContent, retried.StatusCode);
        var verifyToken = await fixture.Mail.TokenAsync("new-op@example.test", "verify-email");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify-email",
            new { token = verifyToken }, @operator)).StatusCode);
    }

    [PostgresStudyFact]
    public async Task Online_InviteAndReissue_MailFailure_RevokesGrantAndBlocksGhostRedemption()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var initDb = target.Context())
        {
            await initDb.Database.MigrateAsync();
        }

        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var @operator = await OpenOnlineEnrollmentAsync(fixture, browser);

        fixture.Mail.FailSends = true;
        var failedInvite = await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = "learner-fail@example.test" }, @operator);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedInvite.StatusCode);
        Assert.Equal("mail_unavailable", (await failedInvite.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        var invitations = await (await Send(browser, HttpMethod.Get, "/api/accounts/invites", session: @operator))
            .Content.ReadFromJsonAsync<LearnerInvitation[]>();
        var revokedInvite = Assert.Single(invitations!);
        Assert.Equal("revoked", revokedInvite.State);

        await using (var db = target.Context())
        {
            var grants = await db.AccountGrants.Where(g => g.TargetId == revokedInvite.Id).ToListAsync();
            Assert.NotEmpty(grants);
            Assert.All(grants, g => Assert.NotNull(g.ClosedAt));
            Assert.Contains(await db.AccountAudits.ToListAsync(),
                a => a.TargetId == revokedInvite.Id && a.Action == "issue-invitation" && a.Result == "delivery_failed");
        }

        fixture.Mail.FailSends = false;
        var reissued = await Send(browser, HttpMethod.Post, $"/api/accounts/invites/{revokedInvite.Id}/reissue", session: @operator);
        Assert.Equal(HttpStatusCode.OK, reissued.StatusCode);
        var validToken = await fixture.Mail.TokenAsync("learner-fail@example.test", "enroll");

        fixture.Mail.FailSends = true;
        var failedReissue = await Send(browser, HttpMethod.Post, $"/api/accounts/invites/{revokedInvite.Id}/reissue", session: @operator);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedReissue.StatusCode);

        await using (var db = target.Context())
        {
            var grants = await db.AccountGrants.Where(g => g.TargetId == revokedInvite.Id).ToListAsync();
            Assert.Equal(3, grants.Count);
            Assert.All(grants, g => Assert.NotNull(g.ClosedAt));
            Assert.Contains(await db.AccountAudits.ToListAsync(),
                a => a.TargetId == revokedInvite.Id && a.Action == "reissue-invitation" && a.Result == "delivery_failed");
        }

        // Previous token was superseded and the failed reissue closed its grant; enrollment with the superseded token fails.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/enroll",
            new { token = validToken })).StatusCode);
    }

    [PostgresStudyFact]
    public async Task Online_ProtectedContent_AllowsReferencedRasterAsset_DeniesOrphanAndSvg()
    {
        var tempWebRoot = Path.Combine(Path.GetTempPath(), $"lingua-webroot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempWebRoot);
        try
        {
            await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
            await using (var initDb = target.Context())
            {
                await initDb.Database.MigrateAsync();
            }

            using var fixture = new Fixture(AccountMode.Online, target.ConnectionString, webRootPath: tempWebRoot);
            using var browser = fixture.Client();
            var @operator = await OpenOnlineEnrollmentAsync(fixture, browser);

            int languageId;
            await using (var scope = fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var lang = new Language { Name = "English", Code = "en", IsActiveForTranslation = false };
                db.Languages.Add(lang);
                await db.SaveChangesAsync();
                languageId = lang.LanguageId;
            }

            var epubBytes = BuildSyntheticEpubWithAssets(
                ("images/ok.png", Convert.FromBase64String(ReviewOnePixelPngBase64)),
                ("images/evil.svg", Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")));

            using var multipart = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(epubBytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/epub+zip");
            multipart.Add(fileContent, "File", "sample.epub");
            multipart.Add(new StringContent(languageId.ToString()), "LanguageId");
            multipart.Add(new StringContent("paragraph"), "SplitMethod");
            multipart.Add(new StringContent("3000"), "MaxSegmentSize");

            using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/books/upload") { Content = multipart };
            uploadReq.Headers.Add(AccountSessions.ProtocolHeader, AccountSessions.ProtocolVersion);
            uploadReq.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
            uploadReq.Headers.Add("X-Requested-With", "XMLHttpRequest");
            uploadReq.Headers.Add("Cookie", @operator.Cookie);
            uploadReq.Headers.Add(AccountSessions.ContextHeader, @operator.Context.ToString("D"));

            var uploadResp = await browser.SendAsync(uploadReq);
            Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);
            var bookJson = await uploadResp.Content.ReadFromJsonAsync<JsonElement>();
            var bookId = bookJson.GetProperty("bookId").GetInt32();

            var userDir = @operator.Status.UserId!.Value.ToString();
            var assetDir = Path.Combine(tempWebRoot, "epub_assets", userDir, bookId.ToString());
            Assert.True(Directory.Exists(assetDir));
            var rasterFile = Directory.GetFiles(assetDir, "*.png").Single();
            var rasterName = Path.GetFileName(rasterFile);

            // Plant an unreferenced orphan raster file and an SVG in the same directory.
            await File.WriteAllBytesAsync(Path.Combine(assetDir, "orphan.png"), Convert.FromBase64String(ReviewOnePixelPngBase64));
            await File.WriteAllTextAsync(Path.Combine(assetDir, "evil.svg"), "<svg xmlns='http://www.w3.org/2000/svg'/>");

            Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get,
                $"/epub_assets/{userDir}/{bookId}/{rasterName}", session: @operator)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Send(browser, HttpMethod.Get,
                $"/epub_assets/{userDir}/{bookId}/orphan.png", session: @operator)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Send(browser, HttpMethod.Get,
                $"/epub_assets/{userDir}/{bookId}/evil.svg", session: @operator)).StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempWebRoot))
            {
                Directory.Delete(tempWebRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SharedLocal_CrossLanguageInvariants_BlockChapterLanguageChangeAndCrossLanguageMining()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var browser = fixture.Client();
        var profile = await Create(browser, "Learner", null);
        var session = await Select(browser, profile.Id);

        int langAId;
        int langBId;
        int chapterId;
        int wordInLangBId;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var langA = new Language { Name = "Spanish", Code = "es" };
            var langB = new Language { Name = "French", Code = "fr" };
            db.Languages.AddRange(langA, langB);
            await db.SaveChangesAsync();
            langAId = langA.LanguageId;
            langBId = langB.LanguageId;

            var book = new Book { Title = "Libro", LanguageId = langAId, UserId = session.Status.UserId!.Value };
            db.Books.Add(book);
            await db.SaveChangesAsync();

            var chapter = new Text
            {
                Title = "Cap 1",
                Content = "Hola mundo.",
                LanguageId = langAId,
                UserId = session.Status.UserId!.Value,
                BookId = book.BookId,
                PartNumber = 1
            };
            var wordB = new Word { Term = "bonjour", LanguageId = langBId, UserId = session.Status.UserId!.Value, Status = 2 };
            db.Texts.Add(chapter);
            db.Words.Add(wordB);
            await db.SaveChangesAsync();
            chapterId = chapter.TextId;
            wordInLangBId = wordB.WordId;
        }

        var chapterUpdate = await Send(browser, HttpMethod.Put, $"/api/texts/{chapterId}",
            new { textId = chapterId, title = "Cap 1", content = "Hola mundo.", languageId = langBId }, session);
        Assert.Equal(HttpStatusCode.BadRequest, chapterUpdate.StatusCode);

        var mineCrossLang = await Send(browser, HttpMethod.Post, "/api/srs/mine",
            new { wordId = wordInLangBId, sentence = "Hola mundo.", textId = chapterId }, session);
        Assert.Equal(HttpStatusCode.BadRequest, mineCrossLang.StatusCode);
    }

    [Fact]
    public async Task SharedLocal_FoldersController_MixedOwnerBatchesReturnNotFoundAtomically()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var browser = fixture.Client();

        var profileA = await Create(browser, "Alice", null);
        var sessionA = await Select(browser, profileA.Id);
        var profileB = await Create(browser, "Bob", null);
        var sessionB = await Select(browser, profileB.Id);

        int textAId;
        int folderAId;
        int textBId;
        int folderBId;
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var lang = new Language { Name = "German", Code = "de" };
            db.Languages.Add(lang);
            await db.SaveChangesAsync();

            var userA = sessionA.Status.UserId!.Value;
            var userB = sessionB.Status.UserId!.Value;
            var fA = new Folder { Name = "Folder A", UserId = userA, SortOrder = 0 };
            var fB = new Folder { Name = "Folder B", UserId = userB, SortOrder = 0 };
            var tA = new Text { Title = "Text A", Content = "Hallo", LanguageId = lang.LanguageId, UserId = userA, SortOrder = 1 };
            var tB = new Text { Title = "Text B", Content = "Welt", LanguageId = lang.LanguageId, UserId = userB, SortOrder = 1 };
            db.Folders.AddRange(fA, fB);
            db.Texts.AddRange(tA, tB);
            await db.SaveChangesAsync();
            folderAId = fA.FolderId;
            folderBId = fB.FolderId;
            textAId = tA.TextId;
            textBId = tB.TextId;
        }

        Assert.Equal(HttpStatusCode.NotFound, (await Send(browser, HttpMethod.Delete,
            $"/api/folders/delete-items?textIds={textAId},{textBId}", session: sessionA)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(browser, HttpMethod.Put,
            "/api/folders/move-items", new { textIds = new[] { textAId, textBId }, targetFolderId = folderAId }, sessionA)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(browser, HttpMethod.Put,
            "/api/folders/reorder", new
            {
                folderId = (int?)null,
                items = new[]
                {
                    new { id = textAId, type = "text", sortOrder = 5 },
                    new { id = folderBId, type = "folder", sortOrder = 6 }
                }
            }, sessionA)).StatusCode);

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tA = await db.Texts.SingleAsync(t => t.TextId == textAId);
            Assert.Null(tA.FolderId);
            Assert.Equal(1, tA.SortOrder);
            Assert.True(await db.Texts.AnyAsync(t => t.TextId == textBId));
            Assert.True(await db.Folders.AnyAsync(f => f.FolderId == folderBId));
        }
    }

    [PostgresStudyFact]
    public async Task SharedLocal_ConcurrentTagCreation_Postgres_DeduplicatesCleanly()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var initDb = target.Context())
        {
            await initDb.Database.MigrateAsync();
        }

        using var fixture = new Fixture(AccountMode.SharedLocal, target.ConnectionString);
        using var browserA = fixture.Client();
        var profile = await Create(browserA, "Reader", null);
        var session = await Select(browserA, profile.Id);

        int langId;
        await using (var verifyDb = target.Context())
        {
            var lang = new Language { Name = "Spanish", Code = "es" };
            verifyDb.Languages.Add(lang);
            await verifyDb.SaveChangesAsync();
            langId = lang.LanguageId;
        }

        BooksController BuildController(AppDbContext db) => new(
            db,
            NullLogger<BooksController>.Instance,
            new ChapterDetectionService())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, session.Status.UserId!.Value.ToString("D"))],
                        AccountSessions.Scheme))
                }
            }
        };

        await using var db1 = target.Context();
        await using var db2 = target.Context();
        var c1 = BuildController(db1);
        var c2 = BuildController(db2);
        var dto1 = new CreateBookDto { Title = "Book 1", Description = "", LanguageId = langId, Content = "Uno dos tres.", SplitMethod = "paragraph", MaxSegmentSize = 3000, Tags = ["ConcurrencyTag"] };
        var dto2 = new CreateBookDto { Title = "Book 2", Description = "", LanguageId = langId, Content = "Cuatro cinco seis.", SplitMethod = "paragraph", MaxSegmentSize = 3000, Tags = ["ConcurrencyTag"] };

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ActionResult<BookDto>> CreateAlignedAsync(BooksController controller, CreateBookDto dto)
        {
            await gate.Task;
            return await controller.CreateBook(dto);
        }

        var first = CreateAlignedAsync(c1, dto1);
        var second = CreateAlignedAsync(c2, dto2);
        gate.SetResult();
        var responses = await Task.WhenAll(first, second);

        Assert.All(responses, r => Assert.IsType<CreatedAtActionResult>(r.Result));
        await using var checkDb = target.Context();
        var tags = await checkDb.Tags.Where(t => t.UserId == session.Status.UserId!.Value && t.NormalizedName == "concurrencytag").ToListAsync();
        Assert.Single(tags);
        Assert.Equal(2, await checkDb.BookTags.CountAsync(bt => bt.TagId == tags[0].TagId));
    }

    private static byte[] BuildSyntheticEpubWithAssets(params (string EntryPath, byte[] Bytes)[] assets)
    {
        var utf8NoBom = new UTF8Encoding(false);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var mime = archive.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (var w = new StreamWriter(mime.Open(), Encoding.ASCII))
                w.Write("application/epub+zip");

            var container = archive.CreateEntry("META-INF/container.xml");
            using (var w = new StreamWriter(container.Open(), utf8NoBom))
                w.Write("""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles>
                        <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                      </rootfiles>
                    </container>
                    """);

            var manifestAssets = string.Join("\n", assets.Select((a, i) =>
            {
                var mediaType = a.EntryPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? "image/svg+xml" : "image/png";
                return $"""    <item id="asset{i}" href="{a.EntryPath}" media-type="{mediaType}"/>""";
            }));

            var opf = archive.CreateEntry("OEBPS/content.opf");
            using (var w = new StreamWriter(opf.Open(), utf8NoBom))
                w.Write($"""
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:title>Asset Book</dc:title>
                    <dc:language>en</dc:language>
                    <dc:identifier id="bookid">urn:uuid:asset-book-1234</dc:identifier>
                    <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
                  </metadata>
                  <manifest>
                    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                    <item id="chap1" href="chapter1.xhtml" media-type="application/xhtml+xml"/>
                {manifestAssets}
                  </manifest>
                  <spine><itemref idref="chap1"/></spine>
                </package>
                """);

            var nav = archive.CreateEntry("OEBPS/nav.xhtml");
            using (var w = new StreamWriter(nav.Open(), utf8NoBom))
                w.Write("""<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body><nav epub:type="toc"><ol><li><a href="chapter1.xhtml">Chapter 1</a></li></ol></nav></body></html>""");

            var imgs = string.Join("\n", assets.Select(a => $"""<img src="{a.EntryPath}" alt="img"/>"""));
            var chap = archive.CreateEntry("OEBPS/chapter1.xhtml");
            using (var w = new StreamWriter(chap.Open(), utf8NoBom))
                w.Write($"""<html xmlns="http://www.w3.org/1999/xhtml"><body><h1>Chapter 1</h1><p>Hello protected media.</p>{imgs}</body></html>""");

            foreach (var (path, bytes) in assets)
            {
                var entry = archive.CreateEntry($"OEBPS/{path}");
                using var s = entry.Open();
                s.Write(bytes, 0, bytes.Length);
            }
        }
        return ms.ToArray();
    }
}
