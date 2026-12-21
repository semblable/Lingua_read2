using System.Security.Claims;
using System.Data.Common;
using System.Text;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Tokenization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

public class BookUploadTransactionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CommitFailure_VerifiesOutcomeBeforeRetryingOrDeletingAssets(bool retry, bool committed)
    {
        var root = Path.Combine(Path.GetTempPath(), $"lingua-commit-{Guid.NewGuid():N}");
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var failure = new CommitFailure(committed);
            var builder = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(failure);
            if (retry) builder.ReplaceService<IExecutionStrategyFactory, CommitRetryFactory>();
            await using var context = new AppDbContext(builder.Options);
            await context.Database.EnsureCreatedAsync();
            var user = Guid.NewGuid();
            context.Users.Add(new User { Id = user, UserName = "commit-test" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
            await context.SaveChangesAsync();
            string? asset = null;
            context.SavingChanges += (_, _) =>
            {
                if (!context.ChangeTracker.Entries<Text>().Any(e => e.State == EntityState.Added)) return;
                var book = context.ChangeTracker.Entries<Book>().Single().Entity;
                // Simulate an extracted image present before chapter insertion/commit.
                asset = Path.Combine(root, "epub_assets", user.ToString(), book.BookId.ToString(), "cover.png");
                Directory.CreateDirectory(Path.GetDirectoryName(asset)!);
                File.WriteAllText(asset, "image");
            };
            var channel = new WordLinkingChannel();
            var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), wordLinkingChannel: channel) {
                WebRoot = root,
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test")) } }
            };
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here."));
            failure.Armed = true;
            var result = await controller.UploadBook(new UploadBookDto {
                File = new FormFile(stream, 0, stream.Length, "File", "book.txt"), LanguageId = 1,
                SplitMethod = "paragraph", MaxSegmentSize = 10
            });
            context.ChangeTracker.Clear();
            Assert.Null(context.Database.CurrentTransaction);
            if (committed || retry)
            {
                Assert.IsType<CreatedAtActionResult>(result.Result);
                Assert.Single(await context.Books.ToListAsync());
                Assert.Equal(2, await context.Texts.CountAsync());
                Assert.Equal(2, channel.Reader.Count);
                Assert.True(File.Exists(asset));
                if (committed) Assert.Equal(1, failure.Attempts);
            }
            else
            {
                Assert.Equal(500, Assert.IsType<ObjectResult>(result.Result).StatusCode);
                Assert.Empty(await context.Books.ToListAsync());
                Assert.False(File.Exists(asset));
                Assert.Equal(0, channel.Reader.Count);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(201)]
    [InlineData(500)]
    [InlineData(507)]
    public async Task Upload_CommitsCompleteAggregate_OrRollsBackWithoutCompensation(int expectedStatus)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var outage = new ChapterOutage(diskFull: expectedStatus == 507);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(outage).Options;
        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var user = Guid.NewGuid();
        context.Users.Add(new User { Id = user, UserName = "upload-test" });
        context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
        await context.SaveChangesAsync();
        outage.Armed = expectedStatus != 201;
        var channel = new WordLinkingChannel();
        var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), wordLinkingChannel: channel)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test")) } }
        };
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here."));
        var result = await controller.UploadBook(new UploadBookDto {
            File = new FormFile(stream, 0, stream.Length, "File", "book.txt"), LanguageId = 1,
            Tags = ["imported"], SplitMethod = "paragraph", MaxSegmentSize = 10
        });
        outage.Armed = false;
        await using var verify = new AppDbContext(options);
        if (expectedStatus != 201)
        {
            var failure = Assert.IsType<ObjectResult>(result.Result);
            Assert.Equal(expectedStatus, failure.StatusCode);
            if (expectedStatus == 507)
            {
                var response = System.Text.Json.JsonSerializer.Serialize(failure.Value);
                Assert.Contains("free space", response);
                Assert.DoesNotContain("pg_tblspc", response);
            }
            Assert.Empty(await verify.Books.ToListAsync());
            Assert.Empty(await verify.Texts.ToListAsync());
            Assert.Empty(await verify.Tags.ToListAsync());
            Assert.Empty(await verify.BookTags.ToListAsync());
            Assert.Equal(0, channel.Reader.Count);
        }
        else
        {
            Assert.IsType<CreatedAtActionResult>(result.Result);
            Assert.Single(await verify.Books.ToListAsync());
            Assert.Single(await verify.BookTags.ToListAsync());
            var texts = await verify.Texts.ToListAsync();
            Assert.Equal(2, texts.Count);
            Assert.All(texts, text => Assert.Equal("processing", text.WordLinkingStatus));
            Assert.Equal(texts.Count, channel.Reader.Count);
        }
    }

    [Fact]
    public void RetryingExecutionStrategy_DoesNotRetryDiskFull_ButRetriesTransientErrors()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=lingua_read_test")
            .Options;
        using var context = new AppDbContext(options);
        var strategy = new LinguaReadNpgsqlRetryingExecutionStrategy(
            context,
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(30),
            errorCodesToAdd: null);

        var diskFull = CreatePostgresException(Npgsql.PostgresErrorCodes.DiskFull);
        var wrappedDiskFull = new DbUpdateException("Chapter write failed", diskFull);
        var aggregateDiskFull = new AggregateException("Multiple failures", diskFull);
        var serializationFailure = CreatePostgresException(Npgsql.PostgresErrorCodes.SerializationFailure);
        var deadlockDetected = CreatePostgresException(Npgsql.PostgresErrorCodes.DeadlockDetected);
        var uniqueViolation = CreatePostgresException(Npgsql.PostgresErrorCodes.UniqueViolation);

        Assert.False(strategy.ShouldRetryForTesting(diskFull));
        Assert.False(strategy.ShouldRetryForTesting(wrappedDiskFull));
        Assert.False(strategy.ShouldRetryForTesting(aggregateDiskFull));
        Assert.True(strategy.ShouldRetryForTesting(serializationFailure));
        Assert.True(strategy.ShouldRetryForTesting(deadlockDetected));
        Assert.False(strategy.ShouldRetryForTesting(uniqueViolation));
    }

    [Fact]
    public async Task Upload_DiskFullWithRetryingStrategy_RunsOnceCleansAssetsAndRecovers()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lingua-diskfull-{Guid.NewGuid():N}");
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var outage = new ChapterOutage(diskFull: true);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(outage)
                .ReplaceService<IExecutionStrategyFactory, NpgsqlLikeRetryFactory>()
                .Options;
            await using var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync();
            var user = Guid.NewGuid();
            context.Users.Add(new User { Id = user, UserName = "diskfull-test" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
            await context.SaveChangesAsync();

            string? asset = null;
            context.SavingChanges += (_, _) =>
            {
                if (!context.ChangeTracker.Entries<Text>().Any(e => e.State == EntityState.Added)) return;
                var book = context.ChangeTracker.Entries<Book>().Single().Entity;
                asset = Path.Combine(root, "epub_assets", user.ToString(), book.BookId.ToString(), "cover.png");
                Directory.CreateDirectory(Path.GetDirectoryName(asset)!);
                File.WriteAllText(asset, "image");
            };

            var channel = new WordLinkingChannel();
            var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), wordLinkingChannel: channel)
            {
                WebRoot = root,
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
                    }
                }
            };

            outage.Armed = true;
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here.")))
            {
                var failedResult = await controller.UploadBook(new UploadBookDto
                {
                    File = new FormFile(stream, 0, stream.Length, "File", "book.txt"),
                    LanguageId = 1,
                    Tags = ["imported"],
                    SplitMethod = "paragraph",
                    MaxSegmentSize = 10
                });

                var failure = Assert.IsType<ObjectResult>(failedResult.Result);
                Assert.Equal(StatusCodes.Status507InsufficientStorage, failure.StatusCode);
                var response = System.Text.Json.JsonSerializer.Serialize(failure.Value);
                Assert.Contains("free space", response);
                Assert.DoesNotContain("pg_tblspc", response);
            }

            Assert.Equal(1, outage.Attempts);
            Assert.NotNull(asset);
            Assert.False(Directory.Exists(Path.GetDirectoryName(asset)!));
            Assert.Empty(await context.Books.AsNoTracking().ToListAsync());
            Assert.Empty(await context.Texts.AsNoTracking().ToListAsync());
            Assert.Empty(await context.Tags.AsNoTracking().ToListAsync());
            Assert.Empty(await context.BookTags.AsNoTracking().ToListAsync());
            Assert.Equal(0, channel.Reader.Count);

            // Recovery: after the outage is cleared, a subsequent upload on the same controller/context succeeds.
            outage.Armed = false;
            using (var retryStream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here.")))
            {
                var recoveredResult = await controller.UploadBook(new UploadBookDto
                {
                    File = new FormFile(retryStream, 0, retryStream.Length, "File", "book.txt"),
                    LanguageId = 1,
                    Tags = ["imported"],
                    SplitMethod = "paragraph",
                    MaxSegmentSize = 10
                });

                Assert.IsType<CreatedAtActionResult>(recoveredResult.Result);
            }

            await using var verify = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            Assert.Single(await verify.Books.ToListAsync());
            Assert.Single(await verify.BookTags.ToListAsync());
            Assert.Equal(2, await verify.Texts.CountAsync());
            Assert.Equal(2, channel.Reader.Count);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Upload_DiskFullWithLockedArtworkFile_StillReturns507()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lingua-locked-{Guid.NewGuid():N}");
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var outage = new ChapterOutage(diskFull: true);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(outage)
                .ReplaceService<IExecutionStrategyFactory, NpgsqlLikeRetryFactory>()
                .Options;
            await using var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync();
            var user = Guid.NewGuid();
            context.Users.Add(new User { Id = user, UserName = "locked-asset-test" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
            await context.SaveChangesAsync();

            string? asset = null;
            context.SavingChanges += (_, _) =>
            {
                if (!context.ChangeTracker.Entries<Text>().Any(e => e.State == EntityState.Added)) return;
                var book = context.ChangeTracker.Entries<Book>().Single().Entity;
                asset = Path.Combine(root, "epub_assets", user.ToString(), book.BookId.ToString(), "cover.png");
                Directory.CreateDirectory(Path.GetDirectoryName(asset)!);
                File.WriteAllText(asset, "image");
            };

            var deleteAttempted = false;
            var channel = new WordLinkingChannel();
            var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), wordLinkingChannel: channel)
            {
                WebRoot = root,
                DeleteAssetDirectory = _ =>
                {
                    deleteAttempted = true;
                    throw new IOException("Simulated locked asset directory");
                },
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
                    }
                }
            };

            outage.Armed = true;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here."));
            var result = await controller.UploadBook(new UploadBookDto
            {
                File = new FormFile(stream, 0, stream.Length, "File", "book.txt"),
                LanguageId = 1,
                Tags = ["imported"],
                SplitMethod = "paragraph",
                MaxSegmentSize = 10
            });

            var failure = Assert.IsType<ObjectResult>(result.Result);
            Assert.Equal(StatusCodes.Status507InsufficientStorage, failure.StatusCode);
            var response = System.Text.Json.JsonSerializer.Serialize(failure.Value);
            Assert.Contains("free space", response);
            Assert.DoesNotContain("pg_tblspc", response);
            Assert.True(deleteAttempted);
            Assert.NotNull(asset);
            Assert.True(File.Exists(asset));
            Assert.Equal(1, outage.Attempts);
            Assert.Empty(await context.Books.AsNoTracking().ToListAsync());
            Assert.Empty(await context.Texts.AsNoTracking().ToListAsync());
            Assert.Equal(0, channel.Reader.Count);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Upload_WhenStaleArtworkCannotBeRemoved_RollsBackBeforeReusingBookId()
    {
        var root = Path.Combine(Path.GetTempPath(), $"lingua-stale-assets-{Guid.NewGuid():N}");
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            await using var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync();
            var user = Guid.NewGuid();
            context.Users.Add(new User { Id = user, UserName = "stale-assets-test" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
            await context.SaveChangesAsync();

            // SQLite can reuse the first book ID after a rolled-back transaction.
            var assetDirectory = Path.Combine(root, "epub_assets", user.ToString(), "1");
            Directory.CreateDirectory(assetDirectory);
            var staleAsset = Path.Combine(assetDirectory, "cover.png");
            File.WriteAllText(staleAsset, "left over from a failed import");

            string? attemptedDirectory = null;
            var channel = new WordLinkingChannel();
            var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), wordLinkingChannel: channel)
            {
                WebRoot = root,
                DeleteAssetDirectory = path =>
                {
                    attemptedDirectory = path;
                    throw new IOException("Simulated locked asset directory");
                },
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
                    }
                }
            };

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here."));
            var result = await controller.UploadBook(new UploadBookDto
            {
                File = new FormFile(stream, 0, stream.Length, "File", "book.txt"),
                LanguageId = 1,
                Tags = ["imported"],
                SplitMethod = "paragraph",
                MaxSegmentSize = 10
            });

            Assert.Equal(assetDirectory, attemptedDirectory);
            Assert.Equal(StatusCodes.Status500InternalServerError, Assert.IsType<ObjectResult>(result.Result).StatusCode);
            Assert.True(File.Exists(staleAsset));
            Assert.Empty(await context.Books.AsNoTracking().ToListAsync());
            Assert.Empty(await context.Texts.AsNoTracking().ToListAsync());
            Assert.Empty(await context.Tags.AsNoTracking().ToListAsync());
            Assert.Equal(0, channel.Reader.Count);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("rollback", 507)]
    [InlineData("committed", 201)]
    [InlineData("verification_failed", 500)]
    public async Task CommitFailure_DiskFull_HandlesAllThreeVerificationOutcomes(string outcome, int expectedStatus)
    {
        var root = Path.Combine(Path.GetTempPath(), $"lingua-commit-diskfull-{Guid.NewGuid():N}");
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var verificationFailure = new VerificationFailureInterceptor();
            var failure = new CommitFailure(
                afterCommit: outcome == "committed",
                diskFull: true,
                onTriggered: outcome == "verification_failed" ? () => verificationFailure.Armed = true : null);
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(failure, verificationFailure)
                .ReplaceService<IExecutionStrategyFactory, NpgsqlLikeRetryFactory>()
                .Options;
            await using var context = new AppDbContext(options);
            await context.Database.EnsureCreatedAsync();
            var user = Guid.NewGuid();
            context.Users.Add(new User { Id = user, UserName = "commit-diskfull-test" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "English", Code = "en" });
            await context.SaveChangesAsync();

            string? asset = null;
            context.SavingChanges += (_, _) =>
            {
                if (!context.ChangeTracker.Entries<Text>().Any(e => e.State == EntityState.Added)) return;
                var book = context.ChangeTracker.Entries<Book>().Single().Entity;
                asset = Path.Combine(root, "epub_assets", user.ToString(), book.BookId.ToString(), "cover.png");
                Directory.CreateDirectory(Path.GetDirectoryName(asset)!);
                File.WriteAllText(asset, "image");
            };

            var channel = new WordLinkingChannel();
            var controller = new BooksController(context, NullLogger<BooksController>.Instance, new ChapterDetectionService(), wordLinkingChannel: channel)
            {
                WebRoot = root,
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
                    }
                }
            };

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("First paragraph here.\n\nAnother paragraph here."));
            failure.Armed = true;
            var result = await controller.UploadBook(new UploadBookDto
            {
                File = new FormFile(stream, 0, stream.Length, "File", "book.txt"),
                LanguageId = 1,
                SplitMethod = "paragraph",
                MaxSegmentSize = 10
            });

            verificationFailure.Armed = false;
            context.ChangeTracker.Clear();
            Assert.Null(context.Database.CurrentTransaction);
            Assert.Equal(1, failure.Attempts);
            Assert.NotNull(asset);

            if (outcome == "committed")
            {
                Assert.IsType<CreatedAtActionResult>(result.Result);
                Assert.Single(await context.Books.ToListAsync());
                Assert.Equal(2, await context.Texts.CountAsync());
                Assert.Equal(2, channel.Reader.Count);
                Assert.True(File.Exists(asset));
            }
            else if (outcome == "rollback")
            {
                var error = Assert.IsType<ObjectResult>(result.Result);
                Assert.Equal(expectedStatus, error.StatusCode);
                var response = System.Text.Json.JsonSerializer.Serialize(error.Value);
                Assert.Contains("free space", response);
                Assert.DoesNotContain("pg_tblspc", response);
                Assert.Empty(await context.Books.ToListAsync());
                Assert.False(File.Exists(asset));
                Assert.Equal(0, channel.Reader.Count);
            }
            else
            {
                var error = Assert.IsType<ObjectResult>(result.Result);
                Assert.Equal(expectedStatus, error.StatusCode);
                Assert.Equal("Unable to confirm book import. Check your library before retrying.", error.Value);
                Assert.True(File.Exists(asset));
                Assert.Equal(0, channel.Reader.Count);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static Npgsql.PostgresException CreatePostgresException(string sqlState) =>
        new("Simulated PostgreSQL error pg_tblspc/fixture", "ERROR", "ERROR", sqlState);

    private sealed class ChapterOutage(bool diskFull) : SaveChangesInterceptor
    {
        public bool Armed;
        public int Attempts;
        private bool failed;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && (failed || eventData.Context!.ChangeTracker.Entries<Text>().Any(e => e.State == EntityState.Added)))
            {
                Attempts++;
                failed = true;
                if (diskFull)
                    throw new DbUpdateException("Chapter write failed", CreatePostgresException(Npgsql.PostgresErrorCodes.DiskFull));
                throw new DbUpdateException("Database unavailable, including compensating writes.");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class CommitFailure(bool afterCommit, bool diskFull = false, Action? onTriggered = null) : DbTransactionInterceptor
    {
        public bool Armed;
        public int Attempts;
        private Exception CreateException(string message) => diskFull
            ? new DbUpdateException(message, CreatePostgresException(Npgsql.PostgresErrorCodes.DiskFull))
            : new TimeoutException(message);

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                Attempts++;
                if (!afterCommit)
                {
                    Armed = false;
                    onTriggered?.Invoke();
                    throw CreateException("Commit did not reach the server.");
                }
            }
            return new(result);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Armed && afterCommit)
            {
                Armed = false;
                onTriggered?.Invoke();
                throw CreateException("Commit acknowledgement lost.");
            }
            return Task.CompletedTask;
        }
    }

    private sealed class VerificationFailureInterceptor : DbCommandInterceptor
    {
        public bool Armed;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Armed)
            {
                throw new TimeoutException("Verification query timed out.");
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    public sealed class CommitRetryFactory(ExecutionStrategyDependencies dependencies) : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new CommitRetryStrategy(dependencies);
    }

    private sealed class CommitRetryStrategy(ExecutionStrategyDependencies dependencies) : ExecutionStrategy(dependencies, 2, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TimeoutException;
    }

    public sealed class NpgsqlLikeRetryFactory(ExecutionStrategyDependencies dependencies) : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new NpgsqlLikeRetryStrategy(dependencies);
    }

    private sealed class NpgsqlLikeRetryStrategy(ExecutionStrategyDependencies dependencies) : ExecutionStrategy(dependencies, 3, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception)
        {
            if (LinguaReadNpgsqlRetryingExecutionStrategy.IsPostgresDiskFull(exception))
            {
                return false;
            }

            return exception is TimeoutException or DbUpdateException;
        }
    }
}
