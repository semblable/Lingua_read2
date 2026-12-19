using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services.News;
using Xunit;
using static LinguaReadApi.Tests.NewsTestHarness;

namespace LinguaReadApi.Tests;

/// <summary>
/// User-uploaded content under wwwroot (/audio_lessons, /audiobooks, /epub_assets,
/// /hardcover-covers) has guessable paths, so the pipeline gates those prefixes behind
/// authentication AND ownership. These tests pin that gate: anonymous → 401; authenticated but
/// not the owner → 403; the owner passes through to the static-file middleware (404 when the file
/// doesn't exist — the point is it's neither 401 nor 403). Paths that dodge the prefix test
/// ("//audiobooks/...") must not be served at all.
/// </summary>
public class ProtectedStaticContentTests : IClassFixture<WebApplicationFactory<Program>>
{
    // 32+ bytes: HS256 signing requires a 256-bit key.
    private const string JwtKey = "test-jwt-key-1234567890-abcdefgh";
    private const string JwtIssuer = "LinguaRead.Tests";
    private const string JwtAudience = "LinguaRead.Tests";
    // The authenticated caller in these tests; ownership is checked against this id.
    private const string UserId = "a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5";
    // Hardcover covers use the "N" (no-dash) form of the id.
    private const string UserIdNoDashes = "a1a1a1a1b2b2c3c3d4d4e5e5e5e5e5e5";
    private const string OtherUserId = "b9b9b9b9-c8c8-d7d7-e6e6-f5f5f5f5f5f5";
    private const string OtherUserIdNoDashes = "b9b9b9b9c8c8d7d7e6e6f5f5f5f5f5f5";

    private readonly WebApplicationFactory<Program> _factory;

    public ProtectedStaticContentTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["Jwt:Key"] = JwtKey,
                    ["Jwt:Issuer"] = JwtIssuer,
                    ["Jwt:Audience"] = JwtAudience,
                    ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=tests;Username=tests;Password=tests"
                };
                config.AddInMemoryCollection(settings);
            });
            builder.ConfigureServices(services =>
            {
                // Remove the app's Npgsql registration — both the built options and the EF Core 9+
                // options-configuration service — so the InMemory provider below is the only one;
                // otherwise EF sees two providers and throws when the context is first queried.
                var efDescriptors = services
                    .Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                             || d.ServiceType == typeof(DbContextOptions)
                             || (d.ServiceType.IsGenericType
                                 && d.ServiceType.GetGenericTypeDefinition().Name
                                     .StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal)))
                    .ToList();
                foreach (var d in efDescriptors)
                {
                    services.Remove(d);
                }

                services.AddDbContext<AppDbContext>(options =>
                {
                    options.UseInMemoryDatabase("LinguaReadStaticGateTests");
                });
            });
        });
    }

    [Theory]
    [InlineData("/audio_lessons/lesson.mp3")]
    [InlineData("/audiobooks/1/track_1.mp3")]
    [InlineData("/epub_assets/a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5/1/cover.jpg")]
    [InlineData("/epub_assets/a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5/news/1.jpg")] // a news article's photo
    [InlineData("/hardcover-covers/" + UserIdNoDashes + "/1.jpg")]
    public async Task UploadedContent_WithoutAuth_Returns401(string path)
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task NewsPhotos_CustomWebRoot_ImportsServesAndDeletesNewAndPreviousPhotos()
    {
        var ownerId = Guid.NewGuid();
        var webRoot = Path.Combine(Path.GetTempPath(), $"lingua-news-webroot-{ownerId:N}");
        var relativeDirectory = $"epub_assets/{ownerId}/news";
        var previousDirectory = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", relativeDirectory);
        var newDirectory = Path.Combine(webRoot, relativeDirectory);
        Directory.CreateDirectory(webRoot);
        Directory.CreateDirectory(previousDirectory);
        try
        {
            var imageBytes = Jpeg();
            var now = DateTimeOffset.UtcNow;
            const string photoUrl = "https://img.example.com/photo.jpg";
            string ArticleWithPhoto(string title) => $"""<p><img src="{photoUrl}" width="1200" height="675"></p>""" + ArticleBody(title, 8);
            var web = new FakeWeb();
            web.ServeFeed(FeedUrl, Rss("Notícias",
                new Item("Uma", "https://news.example.com/uma", now, ContentHtml: ArticleWithPhoto("Uma")),
                new Item("Outra", "https://news.example.com/outra", now, ContentHtml: ArticleWithPhoto("Outra"))));
            web.ServeBytes(photoUrl, imageBytes, "image/jpeg");

            using var app = _factory.WithWebHostBuilder(builder =>
            {
                builder.UseWebRoot(webRoot);
                builder.ConfigureServices(services => services.AddSingleton(new NewsFetcher(new HttpClient(web))));
            });
            using var client = app.CreateClient();
            int currentId;
            int previousId;
            int folderId;
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.Users.Add(new User { Id = ownerId, UserName = $"reader-{ownerId:N}", SecurityStamp = "news-session" });
                var language = new Language { Name = "Portuguese", Code = "pt" };
                db.Languages.Add(language);
                var feed = new NewsFeed { UserId = ownerId, Language = language, Title = "Notícias", Url = FeedUrl, Enabled = true };
                db.NewsFeeds.Add(feed);
                await db.SaveChangesAsync();

                var imported = await scope.ServiceProvider.GetRequiredService<NewsFeedImporter>()
                    .ImportAsync(feed.NewsFeedId, CancellationToken.None);
                Assert.Equal(2, imported.Imported);
                var articles = await db.Texts.Where(text => text.UserId == ownerId).OrderBy(text => text.TextId).ToListAsync();
                currentId = articles[0].TextId;
                previousId = articles[1].TextId;
                folderId = articles[1].FolderId!.Value;
            }

            var currentPath = Path.Combine(newDirectory, $"{currentId}.jpg");
            var previousPath = Path.Combine(previousDirectory, $"{previousId}.jpg");
            Assert.True(File.Exists(currentPath));
            Assert.False(File.Exists(previousPath));
            File.Move(Path.Combine(newDirectory, $"{previousId}.jpg"), previousPath);
            var duplicatePath = Path.Combine(previousDirectory, $"{currentId}.jpg");
            await File.WriteAllBytesAsync(duplicatePath, Jpeg(size: 99));

            var jwt = CreateJwt(app, ownerId);
            async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token = null)
            {
                using var request = new HttpRequestMessage(method, path);
                if (token != null) request.Headers.Add("Cookie", $".LinguaRead.Auth={token}");
                request.Headers.Add("X-Requested-With", "XMLHttpRequest");
                return await client.SendAsync(request);
            }

            string PhotoPath(int textId) => $"/{relativeDirectory}/{textId}.jpg";
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, PhotoPath(previousId))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, PhotoPath(previousId), CreateJwt(app))).StatusCode);
            foreach (var id in new[] { currentId, previousId })
            {
                using var photo = await SendAsync(HttpMethod.Get, PhotoPath(id), jwt);
                Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
                Assert.Equal("image/jpeg", photo.Content.Headers.ContentType?.MediaType);
                Assert.True(photo.Headers.TryGetValues("X-Content-Type-Options", out var nosniff) &&
                    nosniff.Contains("nosniff", StringComparer.OrdinalIgnoreCase));
                Assert.Equal(imageBytes, await photo.Content.ReadAsByteArrayAsync());
            }

            // Edited legacy news article (StructuredContent cleared) still serves its legacy photo via ImagePath match.
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var edited = await db.Texts.FindAsync(previousId);
                Assert.NotNull(edited);
                edited!.StructuredContent = null;
                edited.ImagePath = PhotoPath(previousId).TrimStart('/');
                await db.SaveChangesAsync();
            }
            using (var editedPhoto = await SendAsync(HttpMethod.Get, PhotoPath(previousId), jwt))
            {
                Assert.Equal(HttpStatusCode.OK, editedPhoto.StatusCode);
                Assert.True(editedPhoto.Headers.TryGetValues("X-Content-Type-Options", out var nosniffEdited) &&
                    nosniffEdited.Contains("nosniff", StringComparer.OrdinalIgnoreCase));
            }

            var oldBookFile = Path.Combine(previousDirectory, "..", "123.jpg");
            await File.WriteAllBytesAsync(oldBookFile, imageBytes);
            var oldBookPath = $"/epub_assets/{ownerId}/123.jpg";
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, oldBookPath, jwt)).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/texts/{currentId}", jwt)).StatusCode);
            Assert.False(File.Exists(currentPath));
            Assert.False(File.Exists(duplicatePath));
            var folderDeletePath = $"/api/folders/delete-items?folderIds={folderId}&textIds={previousId}";
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, folderDeletePath, jwt)).StatusCode);
            Assert.False(File.Exists(previousPath));
            // A disk-level cleanup failure must leave the deleted photo inaccessible.
            await File.WriteAllBytesAsync(previousPath, imageBytes);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, PhotoPath(currentId), jwt)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, PhotoPath(previousId), jwt)).StatusCode);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
            Directory.Delete(Path.GetDirectoryName(previousDirectory)!, recursive: true);
        }
    }

    [Theory]
    // These prefixes embed the owner's user id as the first path segment. UserId is also the
    // app's real default user and the files are looked up in the developer's real wwwroot, so the
    // paths are ones no real upload can have (a real book 1 cover would turn the 404 into a 200).
    [InlineData("/audio_lessons/" + UserId + "/does-not-exist.mp3")]
    [InlineData("/epub_assets/" + UserId + "/" + GateTestBookId + "/does-not-exist.jpg")]
    [InlineData("/epub_assets/" + UserId + "/news/" + GateTestBookId + ".jpg")]
    [InlineData("/hardcover-covers/" + UserIdNoDashes + "/does-not-exist.jpg")]
    public async Task OwnedContent_WithAuthCookie_PassesTheGate(string path)
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

        var response = await client.SendAsync(request);

        // Caller owns the content; the file doesn't exist, so static middleware yields 404
        // (not 401/403) — the gate let us through.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task OwnedAudiobook_WithAuthCookie_PassesTheGate()
    {
        // Audiobooks key on an int book id, so ownership is a DB lookup. Seed a book owned by the
        // caller and confirm the request reaches the (empty) static middleware → 404.
        await SeedBookAsync(bookId: 4242, ownerId: UserId);
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/audiobooks/4242/track_1.mp3");
        request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/audio_lessons/" + OtherUserId + "/secret.mp3")]
    [InlineData("/epub_assets/" + OtherUserId + "/1/cover.jpg")]
    [InlineData("/epub_assets/" + OtherUserId + "/news/1.jpg")]
    [InlineData("/hardcover-covers/b9b9b9b9c8c8d7d7e6e6f5f5f5f5f5f5/1.jpg")]
    [InlineData("/audiobooks/999999/track_1.mp3")] // no such book owned by the caller
    public async Task OtherUsersContent_WithAuthCookie_Returns403(string path)
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

        var response = await client.SendAsync(request);

        // Authenticated, but the content belongs to another user (or no such owned book): 403,
        // not 404 — ownership is enforced, not just authentication.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Book ids and file names no real upload uses: these files go into the developer's actual
    // (gitignored) wwwroot, so they must never collide with, overwrite or delete local data.
    private const string GateTestBookId = "2000000001";
    private const int OwnedGateTestBookId = 2_000_000_002;

    [Theory]
    [InlineData("audio_lessons/" + UserId + "/gate-test.mp3")]
    [InlineData("audiobooks/" + GateTestBookId + "/track_1.mp3")]
    [InlineData("epub_assets/" + UserId + "/" + GateTestBookId + "/gate-test.jpg")]
    [InlineData("hardcover-covers/" + UserIdNoDashes + "/gate-test.jpg")]
    public async Task DoubleSlashPath_DoesNotServeUploadedContent(string relativePath)
    {
        // "//audiobooks/..." does not start with the "/audiobooks" segment, so the gate skips it.
        // A catch-all wwwroot file server trims the leading slashes and would serve the file
        // anonymously; with per-prefix mounts nothing matches, so the file must not come back.
        var file = WriteUploadedFile(relativePath, "private upload");
        try
        {
            var client = _factory.CreateClient();
            // Absolute URI: a relative "//x/..." would be read as a host name, not a path.
            var response = await client.GetAsync(new Uri("http://localhost//" + relativePath));

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            DeleteUploadedFile(file);
        }
    }

    [Fact]
    public async Task OwnedAudiobook_WithAuthCookie_ServesTheFile()
    {
        await SeedBookAsync(bookId: OwnedGateTestBookId, ownerId: UserId);
        var relativePath = $"audiobooks/{OwnedGateTestBookId}/track_1.mp3";
        var file = WriteUploadedFile(relativePath, "owned audio");
        try
        {
            var client = _factory.CreateClient();
            var request = new HttpRequestMessage(HttpMethod.Get, "/" + relativePath);
            request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("owned audio", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            DeleteUploadedFile(file);
        }
    }

    [Theory]
    // Audio lessons keep the uploader's file name, and files stored before extensions were
    // sanitized can still sit on disk: each mount only serves its own media types.
    [InlineData("audio_lessons/" + UserId + "/gate-test.js")]
    [InlineData("epub_assets/" + UserId + "/" + GateTestBookId + "/gate-test.html")]
    [InlineData("hardcover-covers/" + UserIdNoDashes + "/gate-test.html")]
    public async Task OwnedFile_WithNonMediaExtension_IsNotServed(string relativePath)
    {
        var file = WriteUploadedFile(relativePath, "<script>alert(1)</script>");
        try
        {
            var client = _factory.CreateClient();
            var request = new HttpRequestMessage(HttpMethod.Get, "/" + relativePath);
            request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            DeleteUploadedFile(file);
        }
    }

    [Fact]
    public async Task OwnedSvg_IsServedSandboxed()
    {
        var relativePath = $"epub_assets/{UserId}/{GateTestBookId}/gate-test.svg";
        var file = WriteUploadedFile(relativePath, "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        try
        {
            var client = _factory.CreateClient();
            var request = new HttpRequestMessage(HttpMethod.Get, "/" + relativePath);
            request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

            var response = await client.SendAsync(request);

            // Still usable as <img src>, but opened directly it can't run script on our origin.
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/svg+xml", response.Content.Headers.ContentType?.MediaType);
            Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var policies));
            Assert.Contains("sandbox", string.Join(";", policies));
        }
        finally
        {
            DeleteUploadedFile(file);
        }
    }

    [Theory]
    [InlineData(
        "hardcover-covers/" + OtherUserIdNoDashes + "/gate-test.jpg",
        "/hardcover-covers/" + UserIdNoDashes + "/..%5c" + OtherUserIdNoDashes + "%5cgate-test.jpg")]
    [InlineData(
        "hardcover-covers/" + OtherUserIdNoDashes + "/gate-test.jpg",
        "/hardcover-covers/" + UserIdNoDashes + "%5c..%5c" + OtherUserIdNoDashes + "%5cgate-test.jpg")]
    [InlineData(
        "hardcover-covers/" + OtherUserIdNoDashes + "/gate-test.jpg",
        "/hardcover-covers/" + UserIdNoDashes + "/../" + OtherUserIdNoDashes + "/gate-test.jpg")]
    [InlineData(
        "audio_lessons/" + OtherUserId + "/gate-test.mp3",
        "/audio_lessons/" + UserId + "/..%5c" + OtherUserId + "%5cgate-test.mp3")]
    [InlineData(
        "audio_lessons/" + OtherUserId + "/gate-test.mp3",
        "/audio_lessons/" + UserId + "%5c..%5c" + OtherUserId + "%5cgate-test.mp3")]
    [InlineData(
        "epub_assets/" + OtherUserId + "/" + GateTestBookId + "/gate-test.jpg",
        "/epub_assets/" + UserId + "/..%5c" + OtherUserId + "%5c" + GateTestBookId + "%5cgate-test.jpg")]
    [InlineData(
        "epub_assets/" + OtherUserId + "/" + GateTestBookId + "/gate-test.jpg",
        "/epub_assets/" + UserId + "%5c..%5c" + OtherUserId + "%5c" + GateTestBookId + "%5cgate-test.jpg")]
    [InlineData(
        "audiobooks/" + GateTestBookId + "/track_1.mp3",
        "/audiobooks/2000000002/..%5c" + GateTestBookId + "%5ctrack_1.mp3")]
    [InlineData(
        "audiobooks/" + GateTestBookId + "/track_1.mp3",
        "/audiobooks/2000000002%5c..%5c" + GateTestBookId + "%5ctrack_1.mp3")]
    public async Task BackslashAndDotSegmentTraversal_WhenTargetFileExistsOnDisk_Returns403(
        string targetRelativePath,
        string requestPath)
    {
        await SeedBookAsync(bookId: OwnedGateTestBookId, ownerId: UserId);
        var file = WriteUploadedFile(targetRelativePath, "other user secret media");
        try
        {
            var client = _factory.CreateClient();
            var request = new HttpRequestMessage(HttpMethod.Get, requestPath);
            request.Headers.Add("Cookie", $".LinguaRead.Auth={CreateJwt()}");

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally
        {
            DeleteUploadedFile(file);
        }
    }

    // Writes a real file under the test host's wwwroot (gitignored) so the static-file
    // middleware has something to serve. The names above are test-only (real lesson audio is
    // "{guid}_{name}", real books have small ids), so overwriting a leftover from an aborted
    // run is safe.
    private string WriteUploadedFile(string relativePath, string contents)
    {
        var contentRoot = _factory.Services.GetRequiredService<IWebHostEnvironment>().ContentRootPath;
        var fullPath = Path.Combine(contentRoot, "wwwroot", relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, contents);
        return fullPath;
    }

    // Deletes the file, and its folder when that folder is one of the test-only book/user ids above:
    // only this class writes there, and its tests run one at a time. Every other folder stays:
    // audio_lessons/{UserId} is shared with CompressionPipelineTests, which xUnit runs in
    // parallel, so removing an "empty" one could pull it out from under that test's write.
    private static void DeleteUploadedFile(string fullPath)
    {
        File.Delete(fullPath);

        var directory = Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(directory))
        {
            var name = Path.GetFileName(directory);
            if ((name == GateTestBookId ||
                 name == OwnedGateTestBookId.ToString() ||
                 name == OtherUserId ||
                 name == OtherUserIdNoDashes) &&
                !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
                directory = Path.GetDirectoryName(directory);
            }
            else
            {
                break;
            }
        }
    }

    private async Task SeedBookAsync(int bookId, string ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await db.Books.AnyAsync(b => b.BookId == bookId))
        {
            db.Books.Add(new Book { BookId = bookId, Title = "Owned", UserId = Guid.Parse(ownerId), LanguageId = 1 });
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task OtherEndpoints_RemainReachableAnonymously()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/Health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private string CreateJwt(WebApplicationFactory<Program>? application = null, Guid? userId = null)
    {
        using var scope = (application ?? _factory).Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = userId ?? Guid.Parse(UserId);
        var user = db.Users.Find(id);
        if (user == null)
        {
            user = new User { Id = id, UserName = "fixture", SecurityStamp = "fixture-session" };
            db.Users.Add(user);
            db.SaveChanges();
        }
        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtKey));
        var token = new JwtSecurityToken(
            issuer: JwtIssuer,
            audience: JwtAudience,
            claims: new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("security_stamp", user.SecurityStamp!) },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
