using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LinguaReadApi.Tests;

public class MultiUserHardeningTests
{
    [Fact]
    public void IsWithinImportLimits_RejectsZipBombExceeding16MiBDecompressed_AndAcceptsSmallFiles()
    {
        // Crafted ZIP whose compressed size is tiny (~17 KiB) but actual decompressed size exceeds 16 MiB.
        using var zipBombStream = new MemoryStream();
        using (var archive = new ZipArchive(zipBombStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("chapter1.xhtml", CompressionLevel.SmallestSize);
            using var entryStream = entry.Open();
            var chunk = new byte[64 * 1024];
            for (var i = 0; i < (17 * 1024 * 1024) / chunk.Length; i++)
            {
                entryStream.Write(chunk, 0, chunk.Length);
            }
        }
        zipBombStream.Position = 0;
        Assert.True(zipBombStream.Length < 1024 * 1024);
        var zipBombFormFile = new FormFile(zipBombStream, 0, zipBombStream.Length, "File", "bomb.epub");
        Assert.False(BooksController.IsWithinImportLimits(zipBombFormFile, ".epub"));

        // Multiple entries each <= 16 MiB whose combined decompressed size exceeds 96 MiB.
        using var multiEntryBombStream = new MemoryStream();
        using (var archive = new ZipArchive(multiEntryBombStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var chunk = new byte[64 * 1024];
            for (var e = 0; e < 7; e++)
            {
                var entry = archive.CreateEntry($"part{e}.xhtml", CompressionLevel.SmallestSize);
                using var entryStream = entry.Open();
                for (var i = 0; i < (15 * 1024 * 1024) / chunk.Length; i++)
                {
                    entryStream.Write(chunk, 0, chunk.Length);
                }
            }
        }
        multiEntryBombStream.Position = 0;
        var multiEntryFile = new FormFile(multiEntryBombStream, 0, multiEntryBombStream.Length, "File", "multi-bomb.epub");
        Assert.False(BooksController.IsWithinImportLimits(multiEntryFile, ".epub"));

        // Valid small .epub
        using var smallEpubStream = new MemoryStream();
        using (var archive = new ZipArchive(smallEpubStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("chapter1.xhtml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("<html><body><p>Hello world.</p></body></html>");
        }
        smallEpubStream.Position = 0;
        var smallEpubFile = new FormFile(smallEpubStream, 0, smallEpubStream.Length, "File", "small.epub");
        Assert.True(BooksController.IsWithinImportLimits(smallEpubFile, ".epub"));

        // Valid small .txt
        using var smallTxtStream = new MemoryStream(Encoding.UTF8.GetBytes("Hello world."));
        var smallTxtFile = new FormFile(smallTxtStream, 0, smallTxtStream.Length, "File", "small.txt");
        Assert.True(BooksController.IsWithinImportLimits(smallTxtFile, ".txt"));
    }

    [Fact]
    public async Task BooksController_CreateAndUpdateWithUntrimmedLegacyTag_ReusesExistingTagWithoutDuplicates()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "tag-user" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
        context.Tags.Add(new Tag { UserId = userId, Name = " Fantasy ", NormalizedName = "fantasy" });
        await context.SaveChangesAsync();

        var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"))
                }
            }
        };

        var createResult = await controller.CreateBook(new CreateBookDto
        {
            Title = "Legacy Tag Book",
            Description = "Desc",
            LanguageId = 1,
            Content = "First paragraph.\n\nSecond paragraph.",
            Tags = ["fantasy", "   ", null!, "sci-fi"],
            SplitMethod = "paragraph",
            MaxSegmentSize = 3000
        });

        var created = Assert.IsType<CreatedAtActionResult>(createResult.Result);
        var bookDto = Assert.IsType<BookDto>(created.Value);
        Assert.Equal(2, await context.Tags.CountAsync());
        Assert.Equal(2, await context.BookTags.CountAsync(bt => bt.BookId == bookDto.BookId));

        var updateResult = await controller.UpdateBook(bookDto.BookId, new UpdateBookDto
        {
            Title = "Legacy Tag Book Updated",
            Description = "Updated",
            Tags = ["  FANTASY ", "  ", null!, "mystery"]
        });

        Assert.IsType<NoContentResult>(updateResult);

        context.ChangeTracker.Clear();
        var tags = await context.Tags.Where(t => t.UserId == userId).OrderBy(t => t.NormalizedName).ToListAsync();
        Assert.Equal(["fantasy", "mystery", "sci-fi"], tags.Select(t => t.NormalizedName).ToArray());

        var bookTags = await context.BookTags
            .Include(bt => bt.Tag)
            .Where(bt => bt.BookId == bookDto.BookId)
            .Select(bt => bt.Tag.NormalizedName)
            .OrderBy(n => n)
            .ToListAsync();
        Assert.Equal(["fantasy", "mystery"], bookTags);
    }

    [Fact]
    public async Task LanguagesController_UpdateAndDelete_PropagateAccountOperationException_AndCreateReturnsOnlyPresetFields()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 16, 0, 0, TimeSpan.Zero));
        var now = clock.GetUtcNow();
        var installationId = Guid.NewGuid();
        var generation = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var stamp = Guid.NewGuid().ToString("N");

        var installation = new AccountInstallation
        {
            Id = installationId,
            Mode = AccountMode.Online,
            Ready = true,
            Generation = generation
        };
        var user = new User { Id = userId, UserName = "op@example.test", SecurityStamp = stamp };
        var access = new AccountAccess
        {
            UserId = userId,
            Mode = AccountMode.Online,
            Role = AccountAccess.Operator,
            DisplayName = "Operator",
            Enabled = true
        };
        var session = new AccountBrowserSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Generation = generation,
            Stamp = stamp,
            Context = Guid.NewGuid(),
            CreatedAt = now,
            LastActivityAt = now,
            ExpiresAt = now.AddDays(1)
        };
        var existingLanguage = new Language
        {
            LanguageId = 1,
            Name = "Spanish",
            Code = "es",
            IsActiveForTranslation = true,
            DeepLTargetCode = "ES"
        };

        context.AccountInstallations.Add(installation);
        context.Users.Add(user);
        context.AccountAccess.Add(access);
        context.AccountBrowserSessions.Add(session);
        context.Languages.Add(existingLanguage);
        await context.SaveChangesAsync();

        var runtime = new AccountRuntime { Mode = AccountMode.Online, InstallationId = installationId };
        using var throttles = new AccountThrottles();
        var sessions = new AccountSessions(context, runtime, clock);
        var lifecycle = new AccountLifecycle(context, runtime, sessions, new PasswordHasher<User>(), throttles, clock);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var languageService = new LanguageService(context, cache);

        var services = new ServiceCollection()
            .AddSingleton(context)
            .AddSingleton(lifecycle)
            .BuildServiceProvider();

        HttpContext BuildHttpContext(AccountBrowserSession activeSession)
        {
            var httpContext = new DefaultHttpContext
            {
                RequestServices = services,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
                    AccountSessions.Scheme))
            };
            httpContext.Features.Set(new VerifiedAccountSession(installation, access, user, activeSession));
            return httpContext;
        }

        // 1. CreateLanguage in BrowserAccount mode persists and returns only preset fields.
        var createController = new LanguagesController(languageService, NullLogger<LanguagesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = BuildHttpContext(session) }
        };

        var createResult = await createController.CreateLanguage(new Language
        {
            Name = "French",
            Code = "fr",
            ShowRomanization = true,
            RightToLeft = false,
            ParserType = "spacedel",
            CharacterSubstitutions = "’='",
            SplitSentences = ".!?",
            WordCharacters = Language.LatinWordCharacters,
            IsActiveForTranslation = true,
            DeepLTargetCode = "FR",
            GeminiTargetCode = "French",
            WordsRead = 500,
            Dictionaries = [new LanguageDictionary { Purpose = "terms", UrlTemplate = "https://example.test/###", SortOrder = 1 }],
            SentenceSplitExceptions = [new LanguageSentenceSplitException { ExceptionString = "M." }]
        });

        var createdAction = Assert.IsType<CreatedAtActionResult>(createResult.Result);
        var returned = Assert.IsType<Language>(createdAction.Value);
        Assert.Equal("French", returned.Name);
        Assert.Equal("fr", returned.Code);
        Assert.True(returned.ShowRomanization);
        Assert.Equal("’='", returned.CharacterSubstitutions);
        Assert.False(returned.IsActiveForTranslation);
        Assert.Null(returned.DeepLTargetCode);
        Assert.Null(returned.GeminiTargetCode);
        Assert.Equal(0, returned.WordsRead);
        Assert.Empty(returned.Dictionaries);
        Assert.Equal(["M."], returned.SentenceSplitExceptions.Select(e => e.ExceptionString).ToArray());

        context.ChangeTracker.Clear();
        var persisted = await context.Languages
            .Include(l => l.Dictionaries)
            .Include(l => l.SentenceSplitExceptions)
            .SingleAsync(l => l.LanguageId == returned.LanguageId);
        Assert.False(persisted.IsActiveForTranslation);
        Assert.Null(persisted.DeepLTargetCode);
        Assert.Null(persisted.GeminiTargetCode);
        Assert.Equal(0, persisted.WordsRead);
        Assert.Empty(persisted.Dictionaries);
        Assert.Equal(["M."], persisted.SentenceSplitExceptions.Select(e => e.ExceptionString).ToArray());

        // 2. Revoked / stale session propagates AccountOperationException (409 stale_context) instead of 500.
        var trackedSession = await context.AccountBrowserSessions.FindAsync(session.Id);
        trackedSession!.RevokedAt = now;
        await context.SaveChangesAsync();

        var staleController = new LanguagesController(languageService, NullLogger<LanguagesController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = BuildHttpContext(session) }
        };

        var updateEx = await Assert.ThrowsAsync<AccountOperationException>(() =>
            staleController.UpdateLanguage(existingLanguage.LanguageId, new Language
            {
                LanguageId = existingLanguage.LanguageId,
                Name = "Spanish Updated",
                Code = "es"
            }));
        Assert.Equal(409, updateEx.Failure.Status);
        Assert.Equal("stale_context", updateEx.Failure.Code);

        var deleteEx = await Assert.ThrowsAsync<AccountOperationException>(() =>
            staleController.DeleteLanguage(existingLanguage.LanguageId));
        Assert.Equal(409, deleteEx.Failure.Status);
        Assert.Equal("stale_context", deleteEx.Failure.Code);
    }
}
