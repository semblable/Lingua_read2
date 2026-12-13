using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public class MultiUserReviewRegressionTests
{
    private const string LegacyBaselineMigration = "20261212095315_AddSrsCardRemoval";
    private const string AddAccountModesMigration = "20261212202735_AddAccountModes";

    [Theory]
    [InlineData(AccountMode.SharedLocal)]
    [InlineData(AccountMode.Online)]
    public void AccountRuntime_Configure_RejectsLegacyLocalModeEnvInNewModes(string mode)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LINGUAREAD_LOCAL_MODE"] = "true"
            })
            .Build();

        var runtime = new AccountRuntime();
        Assert.Throws<InvalidOperationException>(() =>
            runtime.Configure(mode, config, Guid.NewGuid(), null));
    }

    [Fact]
    public async Task InternalUploadSession_AllowsLargeContentLengthInLegacyMode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lingua-legacy-upload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseWebRoot(tempRoot);
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Auth:AccountMode"] = AccountMode.Legacy,
                    ["Auth:LocalMode"] = "true",
                    ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused"
                }));
                builder.ConfigureServices(services =>
                {
                    foreach (var descriptor in services.Where(d =>
                        d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) ||
                        (d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition().Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal))).ToList())
                    {
                        services.Remove(descriptor);
                    }
                    var dbName = Guid.NewGuid().ToString();
                    services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));
                    services.AddSingleton<IStartupFilter, LoopbackFilter>();
                });
            });

            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "local", NormalizedUserName = "LOCAL" });
                db.SaveChanges();
            }

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/internal/upload/session");
            req.Headers.Add("X-Upload-Content-Length", (64L * 1024 * 1024).ToString());
            req.Headers.Add("X-Requested-With", "XMLHttpRequest");
            var response = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [PostgresStudyFact]
    public async Task Startup_CheckSchema_RejectsPreBaselineStrayAccountTableBeforeMutating()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var db = target.Context())
        {
            await db.Database.MigrateAsync(LegacyBaselineMigration);
        }

        // Simulate a pre-baseline DB state in __EFMigrationsHistory alongside a stray AccountAccess table.
        await using (var conn = new NpgsqlConnection(target.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '{LegacyBaselineMigration}';
                CREATE TABLE "AccountAccess" ("Id" integer);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            target.StartAsync(target.Configuration("upgrade", AccountMode.SharedLocal), new AccountRuntime()));

        Assert.False(File.Exists(target.RecordFile));
        await using (var conn = new NpgsqlConnection(target.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """SELECT "MigrationId" FROM "__EFMigrationsHistory" """;
            await using var reader = await cmd.ExecuteReaderAsync();
            var applied = new List<string>();
            while (await reader.ReadAsync()) applied.Add(reader.GetString(0));
            Assert.DoesNotContain(AddAccountModesMigration, applied);
        }
    }

    [PostgresStudyFact]
    public async Task Startup_Classify_RejectsUnreadyNonLegacyMarkerWithExistingUsers()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();

        // First produce a valid installation record matching this target hash, then simulate an unready marker alongside an unexpected user row.
        await target.StartAsync(target.Configuration("initialize", AccountMode.SharedLocal), new AccountRuntime());
        var existingRecord = InstallationStartup.ReadRecord(target.RecordFile)!;
        InstallationStartup.WriteRecord(target.RecordFile, existingRecord with { Ready = false });

        await using (var db = target.Context())
        {
            var installation = await db.AccountInstallations.SingleAsync();
            installation.Ready = false;
            db.Users.Add(new User { Id = Guid.NewGuid(), UserName = "existing", NormalizedUserName = "EXISTING" });
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            target.StartAsync(target.Configuration("start", AccountMode.SharedLocal), new AccountRuntime()));
    }

    [PostgresStudyFact]
    public async Task Startup_CheckLegacyTags_RejectsUntrimmedCollisionAndWhitespaceOnlyBeforeMutating()
    {
        // Case 1: ('Science') vs (E'science\t') untrimmed case-insensitive collision
        await using (var target1 = await InstallationStartupTests.IsolatedTarget.CreateAsync())
        {
            await using (var db = target1.Context())
            {
                await db.Database.MigrateAsync(LegacyBaselineMigration);
                db.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "local", NormalizedUserName = "LOCAL" });
                await db.SaveChangesAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """INSERT INTO "Tags" ("Name") VALUES ('Science'), (E'science\t')""");
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                target1.StartAsync(target1.Configuration("upgrade", AccountMode.SharedLocal), new AccountRuntime()));
            Assert.False(File.Exists(target1.RecordFile));
            await using var checkDb = target1.Context();
            var applied = await checkDb.Database.GetAppliedMigrationsAsync();
            Assert.DoesNotContain(AddAccountModesMigration, applied);
        }

        // Case 2: whitespace-only tab tag (E'\t')
        await using (var target2 = await InstallationStartupTests.IsolatedTarget.CreateAsync())
        {
            await using (var db = target2.Context())
            {
                await db.Database.MigrateAsync(LegacyBaselineMigration);
                db.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "local", NormalizedUserName = "LOCAL" });
                await db.SaveChangesAsync();
                await db.Database.ExecuteSqlRawAsync(
                    """INSERT INTO "Tags" ("Name") VALUES (E'\t')""");
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                target2.StartAsync(target2.Configuration("upgrade", AccountMode.SharedLocal), new AccountRuntime()));
            Assert.False(File.Exists(target2.RecordFile));
        }
    }

    [Theory]
    [InlineData("josé@example.test")]
    [InlineData("ａｂｃ@example.test")]
    [InlineData("bad\r\n@example.test")]
    [InlineData("Display Name <user@example.test>")]
    [InlineData("")]
    public void AccountAddress_TryNormalize_RejectsUnsafeLocalPartsAndFormats(string input)
    {
        Assert.Null(AccountAddress.TryNormalize(input));
    }

    [Fact]
    public void AccountAddress_TryNormalize_CanonicalizesUnicodeIdnAndPunycodeIdentically()
    {
        var unicode = AccountAddress.TryNormalize("User@Bücher.Example");
        var punycode = AccountAddress.TryNormalize("user@xn--bcher-kva.example");

        Assert.NotNull(unicode);
        Assert.NotNull(punycode);
        Assert.Equal("USER@XN--BCHER-KVA.EXAMPLE", unicode!.Key);
        Assert.Equal(unicode.Key, punycode!.Key);
        Assert.Equal("User@xn--bcher-kva.example", unicode.Value);
    }

    [Fact]
    public async Task RecoveryMailQueue_RetriesTransientFailureAndDelivers()
    {
        var stubMail = new TransientFailMail(failuresBeforeSuccess: 1);
        var queue = new RecoveryMailQueue(new AccountRuntime(), stubMail, NullLogger<RecoveryMailQueue>.Instance)
        {
            RetryDelay = TimeSpan.Zero
        };

        var delivered = await queue.DeliverWithRetryAsync(
            new AccountMessage("user@example.test", "Reset", "Body"), CancellationToken.None);

        Assert.True(delivered);
        Assert.Equal(2, stubMail.Calls);
        Assert.Single(stubMail.Sent);
    }

    [PostgresStudyFact]
    public async Task HostAccounts_PresetsAdd_AndCredentialClearingOnConvertAndRecoverOperator()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var sharedStartConfig = target.Configuration("initialize", AccountMode.SharedLocal);
        await target.StartAsync(sharedStartConfig, new AccountRuntime());
        var hostId = InstallationStartup.ReadRecord(target.RecordFile)!.Id.ToString("D");

        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>()
            .AddMemoryCache()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(target.ConnectionString, pg => pg.EnableRetryOnFailure()))
            .AddScoped<ILanguageService, LanguageService>()
            .BuildServiceProvider();
        await using var servicesDisposable = services;
        var hostConfig = target.Configuration("start", AccountMode.SharedLocal);

        // Relative path must fail
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HostAccounts.RunAsync(services, hostConfig, Directory.GetCurrentDirectory(), ["presets-add", hostId, "relative.json"]));

        // Absolute JSON file with provider/dict fields is sanitized and audited
        var presetPath = Path.Combine(Path.GetTempPath(), $"lingua-preset-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(presetPath, """
                {
                  "name": "Polish Preset",
                  "code": "pl",
                  "isActiveForTranslation": true,
                  "deepLTargetCode": "EN-US",
                  "geminiTargetCode": "English",
                  "dictionaries": [{ "purpose": "lookup", "urlTemplate": "https://bad.test/###" }]
                }
                """);
            await HostAccounts.RunAsync(services, hostConfig, Directory.GetCurrentDirectory(), ["presets-add", hostId, presetPath]);
        }
        finally
        {
            if (File.Exists(presetPath)) File.Delete(presetPath);
        }

        await using (var db = target.Context())
        {
            var lang = await db.Languages.Include(l => l.Dictionaries).SingleAsync(l => l.Code == "pl");
            Assert.False(lang.IsActiveForTranslation);
            Assert.Null(lang.DeepLTargetCode);
            Assert.Null(lang.GeminiTargetCode);
            Assert.Empty(lang.Dictionaries);
            Assert.Contains(await db.AccountAudits.ToListAsync(), a => a.Action == "presets-add" && a.Result == "success");
        }

        // Now convert legacy -> online (requires HostAccounts convert from legacy or test Online convert + recover-operator)
        await using var target2 = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var db2 = target2.Context())
        {
            await db2.Database.MigrateAsync(LegacyBaselineMigration);
            db2.Users.Add(new User
            {
                Id = LocalMode.OwnerId,
                UserName = "legacy2",
                NormalizedUserName = "LEGACY2",
                PasswordHash = "stale-hash-must-be-cleared",
                AccessFailedCount = 3,
                LockoutEnd = clock.GetUtcNow().AddMinutes(15)
            });
            await db2.SaveChangesAsync();
        }
        var legacyAdoptConfig = target2.Configuration("upgrade", AccountMode.Legacy);
        legacyAdoptConfig["Auth:LocalMode"] = "true";
        await target2.StartAsync(legacyAdoptConfig, new AccountRuntime());
        var legacyId = InstallationStartup.ReadRecord(target2.RecordFile)!.Id.ToString("D");

        await using var services2 = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>()
            .AddMemoryCache()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(target2.ConnectionString, pg => pg.EnableRetryOnFailure()))
            .BuildServiceProvider();
        var config2 = target2.Configuration("start", AccountMode.Online);
        config2["Auth:PublicOrigin"] = "https://localhost:7443";

        await HostAccounts.RunAsync(services2, config2, Directory.GetCurrentDirectory(),
            ["convert", legacyId, LocalMode.OwnerId.ToString("D"), AccountMode.Online, "cp1"]);

        await using (var db2 = target2.Context())
        {
            var user = await db2.Users.SingleAsync();
            Assert.Null(user.PasswordHash);
        }

        // Mark operator enrollment complete and seed PasswordHash + lockout, then verify recover-operator clears both.
        await using (var db2 = target2.Context())
        {
            var inst = await db2.AccountInstallations.SingleAsync();
            inst.BootstrapClosed = true;
            var user = await db2.Users.SingleAsync();
            user.PasswordHash = "compromised-hash";
            user.AccessFailedCount = 5;
            user.LockoutEnd = clock.GetUtcNow().AddHours(2);
            await db2.SaveChangesAsync();
        }

        using var output = new StringWriter();
        await HostAccounts.RunAsync(services2, config2, Directory.GetCurrentDirectory(),
            ["recover-operator", legacyId, LocalMode.OwnerId.ToString("D")], grantOutput: output);
        Assert.Contains("#account=bootstrap&token=", output.ToString());

        await using (var db2 = target2.Context())
        {
            var user = await db2.Users.SingleAsync();
            Assert.Null(user.PasswordHash);
            Assert.Equal(0, user.AccessFailedCount);
            Assert.Null(user.LockoutEnd);
        }
    }

    [Fact]
    public async Task EpubImport_PilotSession_SkipsSvg_AndReDoSCompletesFast()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lingua-epub-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await using var conn = new SqliteConnection("DataSource=:memory:");
            await conn.OpenAsync();
            var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
            await using var db = new AppDbContext(dbOptions);
            await db.Database.EnsureCreatedAsync();

            var ownerId = Guid.NewGuid();
            var ownerUser = new User { Id = ownerId, UserName = "pilot", NormalizedUserName = "PILOT" };
            db.Users.Add(ownerUser);
            var lang = new Language { Name = "English", Code = "en" };
            db.Languages.Add(lang);
            await db.SaveChangesAsync();

            var httpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, ownerId.ToString("D"))],
                    AccountSessions.Scheme))
            };
            httpContext.Features.Set(CreateTestSession(ownerUser, AccountMode.SharedLocal));

            var controller = new BooksController(
                db,
                NullLogger<BooksController>.Instance,
                new ChapterDetectionService(),
                env: new TestWebHostEnvironment(tempRoot))
            {
                WebRoot = tempRoot,
                ControllerContext = new ControllerContext { HttpContext = httpContext }
            };

            // Pathological unclosed constructs + single trailing '>' / '}' (catches O(N^2) rescanning) + raster & SVG images
            var maliciousHtml =
                new string('<', 2000)
                + string.Concat(Enumerable.Repeat("<script>", 40000))
                + string.Concat(Enumerable.Repeat("<script ", 40000)) + ">"
                + string.Concat(Enumerable.Repeat("<!--", 2000))
                + "<style>" + string.Concat(Enumerable.Repeat("a{", 40000)) + "}</style>"
                + "<p>Clean book text paragraph.</p>"
                + "<img src=\"images/evil.svg\" alt=\"svg\"/>"
                + "<img src=\"images/ok.png\" alt=\"ok\"/>";

            var utf8NoBom = new UTF8Encoding(false);
            using var epubMs = new MemoryStream();
            using (var archive = new ZipArchive(epubMs, ZipArchiveMode.Create, leaveOpen: true))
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
                            <dc:title>ReDoS SVG Book</dc:title>
                            <dc:language>en</dc:language>
                            <dc:identifier id="bookid">urn:uuid:redos-svg-1234</dc:identifier>
                            <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
                          </metadata>
                          <manifest>
                            <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                            <item id="c1" href="chap1.xhtml" media-type="application/xhtml+xml"/>
                            <item id="ok" href="images/ok.png" media-type="image/png"/>
                            <item id="evil" href="images/evil.svg" media-type="image/svg+xml"/>
                          </manifest>
                          <spine><itemref idref="c1"/></spine>
                        </package>
                        """);
                using (var w = new StreamWriter(archive.CreateEntry("OEBPS/nav.xhtml").Open(), utf8NoBom))
                    w.Write("""<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><body><nav epub:type="toc"><ol><li><a href="chap1.xhtml">Chap 1</a></li></ol></nav></body></html>""");
                using (var w = new StreamWriter(archive.CreateEntry("OEBPS/chap1.xhtml").Open(), utf8NoBom))
                    w.Write($"<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><h1>Chap 1</h1>{maliciousHtml}</body></html>");
                var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO7+X2kAAAAASUVORK5CYII=");
                using (var s = archive.CreateEntry("OEBPS/images/ok.png").Open()) s.Write(pngBytes);
                using (var s = archive.CreateEntry("OEBPS/images/evil.svg").Open()) s.Write(utf8NoBom.GetBytes("<svg/>"));
            }
            epubMs.Position = 0;

            var sw = Stopwatch.StartNew();
            var cssClasses = ChapterDetectionService.BuildPageBreakClasses([string.Concat(Enumerable.Repeat("a{", 100000)) + ".pb{page-break-before:always}"]);
            Assert.Contains("pb", cssClasses);
            var result = await controller.UploadBook(new UploadBookDto
            {
                LanguageId = lang.LanguageId,
                SplitMethod = "paragraph",
                MaxSegmentSize = 3000,
                File = new FormFile(epubMs, 0, epubMs.Length, "File", "test.epub")
            });
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"EPUB upload took {sw.Elapsed}");
            Assert.True(result.Result is CreatedAtActionResult, $"Unexpected result {result.Result?.GetType().Name}: {(result.Result as ObjectResult)?.Value}");
            var created = (CreatedAtActionResult)result.Result!;
            var dto = Assert.IsType<BookDto>(created.Value);

            var assetDir = Path.Combine(tempRoot, "epub_assets", ownerId.ToString(), dto.BookId.ToString());
            Assert.NotEmpty(Directory.GetFiles(assetDir, "*.png"));
            Assert.Empty(Directory.GetFiles(assetDir, "*.svg"));
            var chaps = await db.Texts.Where(t => t.BookId == dto.BookId).ToListAsync();
            Assert.NotEmpty(chaps);
            Assert.All(chaps, c => Assert.DoesNotContain(".svg", c.StructuredContent ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task WordsController_ImportCommit_RussianCombiningAcute_MatchesExistingAndPreservesRemovedCard()
    {
        await using var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var ownerId = Guid.NewGuid();
        var ruUser = new User { Id = ownerId, UserName = "ru", NormalizedUserName = "RU" };
        db.Users.Add(ruUser);
        var russian = new Language { Name = "Russian", Code = "ru" };
        db.Languages.Add(russian);
        await db.SaveChangesAsync();

        var existingWord = new Word { Term = "замок", LanguageId = russian.LanguageId, UserId = ownerId, Status = 2 };
        db.Words.Add(existingWord);
        await db.SaveChangesAsync();
        db.WordTranslations.Add(new WordTranslation { WordId = existingWord.WordId, Translation = "castle" });
        db.SrsCardReviews.Add(new SrsCardReview
        {
            UserId = ownerId,
            WordId = existingWord.WordId,
            IsRemoved = true
        });
        await db.SaveChangesAsync();

        var wordsHttp = new HttpContextAccessor();
        var wordsContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, ownerId.ToString("D"))], AccountSessions.Scheme))
        };
        wordsContext.Features.Set(CreateTestSession(ruUser, AccountMode.SharedLocal));

        var controller = new WordsController(db, NullLogger<WordsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = wordsContext }
        };

        var opId1 = Guid.NewGuid();
        ImportTerm[] rows = [new ImportTerm("за\u0301мок", "lock", 3, null)];
        // Without update flags, matching existing normalized Russian term skips it without adding.
        var skipPreview = await controller.PreviewTerms(new TermsImportRequest(
            opId1, russian.LanguageId, [.. rows], UpdateDefinitions: false, UpdateLevels: false));
        var skipPreviewOk = Assert.IsType<OkObjectResult>(skipPreview);
        var skipPreviewSummary = Assert.IsType<TermsImportSummary>(skipPreviewOk.Value);
        Assert.Equal(0, skipPreviewSummary.Added);
        Assert.Equal(1, skipPreviewSummary.Skipped);

        // With UpdateDefinitions & UpdateLevels, updating the existing word preserves IsRemoved on its SRS card.
        var opId2 = Guid.NewGuid();
        var previewResp = await controller.PreviewTerms(new TermsImportRequest(
            opId2, russian.LanguageId, [.. rows], UpdateDefinitions: true, UpdateLevels: true));
        var previewOk = Assert.IsType<OkObjectResult>(previewResp);
        var previewSummary = Assert.IsType<TermsImportSummary>(previewOk.Value);

        var response = await controller.CommitTerms(new TermsImportRequest(
            opId2,
            russian.LanguageId,
            [.. rows],
            UpdateDefinitions: true,
            UpdateLevels: true,
            Preview: previewSummary.Preview));

        var ok = Assert.IsType<OkObjectResult>(response);
        var summary = Assert.IsType<TermsImportSummary>(ok.Value);
        Assert.Equal(0, summary.Added);
        Assert.Equal(1, summary.Updated);
        Assert.Equal(0, summary.ChangedCards);
        var card = await db.SrsCardReviews.SingleAsync(c => c.WordId == existingWord.WordId);
        Assert.True(card.IsRemoved);
    }

    [PostgresStudyFact]
    public async Task WordLinkingBackgroundService_ProcessPendingBatch_FairnessAndRollbackOnDisable()
    {
        // Part 1: Round-robin fairness — User A has 260 pending chapters, User B has 2 -> batch 1 handles User B too.
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var db = target.Context())
        {
            await db.Database.MigrateAsync();
        }

        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();
        int langId;
        await using (var db = target.Context())
        {
            db.Users.AddRange(
                new User { Id = userA, UserName = "userA", NormalizedUserName = "USERA" },
                new User { Id = userB, UserName = "userB", NormalizedUserName = "USERB" });
            db.AccountAccess.AddRange(
                new AccountAccess { UserId = userA, Mode = AccountMode.SharedLocal, Role = AccountAccess.Profile, Enabled = true, DisplayName = "A", NormalizedProfileName = "A" },
                new AccountAccess { UserId = userB, Mode = AccountMode.SharedLocal, Role = AccountAccess.Profile, Enabled = true, DisplayName = "B", NormalizedProfileName = "B" });
            var lang = new Language { Name = "English", Code = "en" };
            db.Languages.Add(lang);
            await db.SaveChangesAsync();
            langId = lang.LanguageId;

            var baseTime = new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);
            for (var i = 0; i < 260; i++)
            {
                db.Texts.Add(new Text
                {
                    Title = $"A-{i}",
                    Content = "alpha beta",
                    LanguageId = langId,
                    UserId = userA,
                    CreatedAt = baseTime.AddSeconds(i),
                    WordLinkingStatus = "processing"
                });
            }
            for (var i = 0; i < 2; i++)
            {
                db.Texts.Add(new Text
                {
                    Title = $"B-{i}",
                    Content = "gamma delta",
                    LanguageId = langId,
                    UserId = userB,
                    CreatedAt = baseTime.AddMinutes(10).AddSeconds(i),
                    WordLinkingStatus = "processing"
                });
            }
            await db.SaveChangesAsync();
        }

        var runtime = new AccountRuntime();
        runtime.Configure(AccountMode.SharedLocal, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:PublicOrigin"] = "http://localhost:5000" })
            .Build(), Guid.NewGuid(), new byte[32]);

        var sp = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(target.ConnectionString, pg => pg.EnableRetryOnFailure()))
            .BuildServiceProvider();
        await using var spDisp = sp;
        var recompute = new StatsRecomputeService(sp, NullLogger<StatsRecomputeService>.Instance, new MigrationSignal());

        await using (var db = target.Context())
        {
            var processed = await WordLinkingBackgroundService.ProcessPendingBatchAsync(
                db, recompute, NullLogger.Instance, runtime, CancellationToken.None);
            Assert.Equal(32, processed);
        }

        await using (var db = target.Context())
        {
            Assert.Equal(2, await db.Texts.CountAsync(t => t.UserId == userB && t.WordLinkingStatus == "completed"));
            Assert.Equal(30, await db.Texts.CountAsync(t => t.UserId == userA && t.WordLinkingStatus == "completed"));
        }

        // Part 2: Mid-link user disable rolls back WordLinking commit; edited content prevents failure overwrite.
        await using var target2 = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var db2 = target2.Context())
        {
            await db2.Database.MigrateAsync();
        }
        var targetUser = Guid.NewGuid();
        int targetTextId;
        await using (var db2 = target2.Context())
        {
            db2.Users.Add(new User { Id = targetUser, UserName = "midfail", NormalizedUserName = "MIDFAIL" });
            db2.AccountAccess.Add(new AccountAccess { UserId = targetUser, Mode = AccountMode.SharedLocal, Role = AccountAccess.Profile, Enabled = true, DisplayName = "Mid", NormalizedProfileName = "MID" });
            var lang = new Language { Name = "English", Code = "en" };
            db2.Languages.Add(lang);
            await db2.SaveChangesAsync();
            var txt = new Text
            {
                Title = "Mid",
                Content = "uniqueunlinkedword",
                LanguageId = lang.LanguageId,
                UserId = targetUser,
                CreatedAt = DateTime.UtcNow,
                WordLinkingStatus = "processing"
            };
            db2.Texts.Add(txt);
            await db2.SaveChangesAsync();
            targetTextId = txt.TextId;
        }

        var interceptor = new DisableOnSaveStatusInterceptor(target2.ConnectionString, targetUser);
        var opts2 = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(target2.ConnectionString, pg => pg.EnableRetryOnFailure())
            .AddInterceptors(interceptor)
            .Options;
        await using (var interceptedDb = new AppDbContext(opts2))
        {
            await WordLinkingBackgroundService.ProcessPendingBatchAsync(
                interceptedDb, recompute, NullLogger.Instance, runtime, CancellationToken.None);
        }

        await using (var verifyDb2 = target2.Context())
        {
            var txt = await verifyDb2.Texts.SingleAsync(t => t.TextId == targetTextId);
            Assert.Equal("processing", txt.WordLinkingStatus);
            Assert.Empty(await verifyDb2.TextWords.Where(tw => tw.TextId == targetTextId).ToListAsync());
        }
    }

    private static VerifiedAccountSession CreateTestSession(User user, string mode)
    {
        var installation = new AccountInstallation { Id = Guid.NewGuid(), Mode = mode, Generation = Guid.NewGuid(), Ready = true };
        var access = new AccountAccess { UserId = user.Id, Mode = mode, Role = AccountAccess.Profile, Enabled = true, DisplayName = user.UserName ?? "user" };
        var session = new AccountBrowserSession
        {
            Id = Guid.NewGuid(),
            Context = Guid.NewGuid(),
            UserId = user.Id,
            Generation = installation.Generation,
            Stamp = "stamp",
            CreatedAt = DateTimeOffset.UtcNow,
            LastActivityAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        };
        return new VerifiedAccountSession(installation, access, user, session);
    }

    private sealed class LoopbackFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, continuation) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                return continuation(context);
            });
            next(app);
        };
    }

    private sealed class DisableOnSaveStatusInterceptor(string connString, Guid userId) : DbCommandInterceptor
    {
        private bool _fired;

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            MaybeDisable();
            return base.NonQueryExecuting(command, eventData, result);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_fired && command.CommandText.Contains("UPDATE \"Texts\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("AccountAccess", StringComparison.Ordinal))
            {
                _fired = true;
                await using var conn = new NpgsqlConnection(connString);
                await conn.OpenAsync(cancellationToken);
                await using var disableCmd = conn.CreateCommand();
                disableCmd.CommandText = "UPDATE \"AccountAccess\" SET \"Enabled\" = FALSE WHERE \"UserId\" = @uid";
                disableCmd.Parameters.AddWithValue("uid", userId);
                await disableCmd.ExecuteNonQueryAsync(cancellationToken);
            }
            return await base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void MaybeDisable() { }
    }

    private sealed class TransientFailMail(int failuresBeforeSuccess) : IAccountMail
    {
        public int Calls { get; private set; }
        public List<AccountMessage> Sent { get; } = [];

        public Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken)
        {
            Calls++;
            if (Calls <= failuresBeforeSuccess) return Task.FromResult(false);
            Sent.Add(message);
            return Task.FromResult(true);
        }
    }

    private sealed class TestWebHostEnvironment(string webRootPath) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "LinguaReadApi";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
        public string ContentRootPath { get; set; } = webRootPath;
        public string EnvironmentName { get; set; } = "Testing";
        public string WebRootPath { get; set; } = webRootPath;
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
    }
}
