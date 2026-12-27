using System.Net;
using System.Security.Claims;
using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.News;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static LinguaReadApi.Tests.NewsTestHarness;

namespace LinguaReadApi.Tests;

public class ExternalIntegrationAccountTests
{
    [Fact]
    public async Task NewsPassSkipsPausedLearnersAndRetainsTheirArticles()
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: false);
        var operatorFeed = await harness.AddFeedAsync();
        const string learnerFeedUrl = "https://learner.example.com/rss";
        var learnerFeed = await harness.AddFeedAsync(url: learnerFeedUrl, userId: OtherUserId);
        harness.Web.ServeFeed(FeedUrl, Rss("Operator news"));
        harness.Web.ServeFeed(learnerFeedUrl, Rss("Learner news"));
        db.Texts.AddRange(StaleArticle(UserId, operatorFeed, harness.Now), StaleArticle(OtherUserId, learnerFeed, harness.Now));
        await db.SaveChangesAsync();

        var services = new ServiceCollection();
        services.AddScoped(_ => harness.NewContext());
        services.AddScoped(sp => CreateImporter(harness, sp.GetRequiredService<AppDbContext>(), runtime, harness.Fetcher()));
        services.AddSingleton<StudyImportSlots>();
        await using var provider = services.BuildServiceProvider();
        using var worker = new NewsFeedBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<NewsFeedOptions>(new NewsFeedOptions()), NullLogger<NewsFeedBackgroundService>.Instance,
            harness.Time, runtime);

        await worker.RunOnceAsync(CancellationToken.None);
        var importer = CreateImporter(harness, db, runtime, harness.Fetcher());
        Assert.False((await importer.ImportAsync(learnerFeed, CancellationToken.None, UserId)).Success);
        Assert.False((await importer.ImportAsync(learnerFeed, CancellationToken.None, OtherUserId)).Success);
        await Assert.ThrowsAsync<NewsFetchException>(() => importer.BrowseAsync(operatorFeed, CancellationToken.None, OtherUserId));

        Assert.Equal([FeedUrl], harness.Web.Requests);
        Assert.Equal(OtherUserId, (await db.Texts.AsNoTracking().SingleAsync()).UserId);
        Assert.Null(await db.NewsFeeds.Where(feed => feed.NewsFeedId == learnerFeed).Select(feed => feed.LastCheckedAt).SingleAsync());
    }

    [Fact]
    public async Task ScheduledNewsOptOutDuringPhotoDownloadLeavesNoPartialImport()
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: true);
        var feedId = await harness.AddFeedAsync();
        const string photo = "https://news.example.com/photo.jpg";
        var article = new Item("An article", "https://news.example.com/story", harness.Time.GetUtcNow(),
            $"<img src=\"{photo}\">" + ArticleBody("An article", paragraphs: 8));
        using var client = new HttpClient(new CallbackHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsoluteUri == FeedUrl)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Rss("News", article), Encoding.UTF8, "application/rss+xml") };

            Assert.Equal(photo, request.RequestUri.AbsoluteUri);
            await using var revoke = harness.NewContext();
            (await revoke.UserSettings.SingleAsync(settings => settings.UserId == UserId, ct)).NewsImportEnabled = false;
            await revoke.SaveChangesAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg()) };
        }));
        var importer = CreateImporter(harness, db, runtime, new NewsFetcher(client));

        var result = await importer.ImportAsync(feedId, CancellationToken.None, UserId, scheduled: true);

        Assert.False(result.Success);
        await using var check = harness.NewContext();
        Assert.Empty(check.Folders);
        Assert.Empty(check.Texts);
        Assert.Empty(check.NewsFeedItems);
        Assert.Null((await check.NewsFeeds.SingleAsync()).LastCheckedAt);
        Assert.Empty(harness.DrainLinkingQueue());
    }

    [Fact]
    public async Task DiscordScheduleSkipsPausedLearnersWhileManualSendUsesCurrentOwnerSettings()
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: false);
        const string operatorWebhook = "https://discord.com/api/webhooks/100/synthetic-operator";
        const string learnerWebhook = "https://discord.com/api/webhooks/200/synthetic-learner";
        var owner = await db.UserSettings.SingleAsync(settings => settings.UserId == UserId);
        var learner = await db.UserSettings.SingleAsync(settings => settings.UserId == OtherUserId);
        owner.DiscordWebhookUrl = operatorWebhook;
        learner.DiscordWebhookUrl = learnerWebhook;
        owner.DiscordWeeklyReportEnabled = true;
        learner.DiscordWeeklyReportEnabled = true;
        await db.SaveChangesAsync();
        harness.Web.Fail(operatorWebhook, HttpStatusCode.NoContent);
        harness.Web.Fail(learnerWebhook, HttpStatusCode.NoContent);
        var service = new DiscordReportService(db, new StubClientFactory(harness.Web), NullLogger<DiscordReportService>.Instance,
            accountRuntime: runtime);

        var scheduled = await service.SendDueWeeklyReportsAsync(new DiscordReportOptions { Enabled = true }, harness.Now,
            forceSend: true, CancellationToken.None);

        Assert.Equal(1, scheduled.TargetCount);
        Assert.Equal(1, scheduled.SentCount);
        Assert.Null(learner.DiscordWeeklyReportLastSentAt);
        Assert.True((await service.SendReportForUserAsync(learner, harness.Now.AddDays(-7), harness.Now, false, CancellationToken.None)).Skipped);

        owner.DiscordWeeklyReportEnabled = false;
        await db.SaveChangesAsync();
        Assert.True((await service.SendReportForUserAsync(owner, harness.Now.AddDays(-7), harness.Now, false, CancellationToken.None)).Sent);
        var stale = new UserSettings { UserId = UserId, DiscordWebhookUrl = learnerWebhook };
        Assert.True((await service.SendReportForUserAsync(stale, harness.Now.AddDays(-7), harness.Now, false, CancellationToken.None)).Skipped);
        Assert.Equal([operatorWebhook, operatorWebhook], harness.Web.Requests);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public async Task FinishBookOnlyQueuesHardcoverForOptedInAccountsWhenWritesAreEnabled(bool syncEnabled, bool externalWritesDisabled, bool queues)
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: true);
        var settings = await db.UserSettings.SingleAsync(row => row.UserId == OtherUserId);
        settings.HardcoverApiToken = "synthetic-token";
        settings.HardcoverSyncEnabled = syncEnabled;
        var book = new Book { UserId = OtherUserId, LanguageId = PortugueseId, Title = "Synthetic book" };
        db.Books.Add(book);
        await db.SaveChangesAsync();
        var channel = new HardcoverSyncChannel();
        var services = new ServiceCollection();
        services.AddSingleton(runtime);
        services.AddSingleton(Options.Create(new ExternalWritesOptions { Disabled = externalWritesDisabled }));
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = provider,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, OtherUserId.ToString())], "Test"))
        };
        http.Features.Set(new VerifiedAccountSession(await db.AccountInstallations.SingleAsync(),
            await db.AccountAccess.SingleAsync(row => row.UserId == OtherUserId), await db.Users.SingleAsync(user => user.Id == OtherUserId),
            new AccountBrowserSession { Stamp = "synthetic" }));
        var controller = new BooksController(db, NullLogger<BooksController>.Instance, new ChapterDetectionService(), hardcoverSyncChannel: channel)
        {
            ControllerContext = new ControllerContext { HttpContext = http },
        };

        Assert.IsType<NoContentResult>(await controller.FinishBook(book.BookId, new FinishBookRequest { Rating = 4.5m }));

        var finished = await db.Books.AsNoTracking().SingleAsync();
        Assert.True(finished.IsFinished);
        Assert.Equal(queues ? 4.5m : (decimal?)null, finished.HardcoverPendingRating);
        Assert.Equal(queues, finished.HardcoverPendingFinishAfterReadId.HasValue);
        Assert.Equal(queues, channel.TryDequeue(out var request));
        if (queues) Assert.Equal(new HardcoverSyncRequest(OtherUserId, book.BookId), request);
    }

    [Fact]
    public async Task ScheduledNewsImport_EnforcesAccountTextQuota()
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: true);
        var feedId = await harness.AddFeedAsync(userId: OtherUserId);
        var chunk = new string('a', 10_000_000);
        for (var i = 0; i < 10; i++)
        {
            db.Texts.Add(new Text { UserId = OtherUserId, LanguageId = PortugueseId, Title = $"Big {i}", Content = chunk });
        }
        await db.SaveChangesAsync();

        var articleBody = ArticleBody("Blocked Article", paragraphs: 8);
        var rss = Rss("Quota", new Item("Blocked Article", "https://news.example.com/a1", harness.Time.GetUtcNow(), articleBody));
        using var client = new HttpClient(new CallbackHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(rss, Encoding.UTF8, "application/rss+xml")
            })));
        var importer = CreateImporter(harness, db, runtime, new NewsFetcher(client));
        var result = await importer.ImportAsync(feedId, default, OtherUserId, scheduled: true);

        Assert.True(result.Success);
        Assert.Equal(0, result.Imported);
        Assert.False(await db.Texts.AnyAsync(t => t.Title == "Blocked Article"));
    }

    [Fact]
    public async Task WordLinkingBackgroundService_SkipsWorkWhenInstallationIsNotReady()
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: true);
        var installation = await db.AccountInstallations.SingleAsync();
        installation.Ready = false;
        db.Texts.Add(new Text
        {
            UserId = UserId,
            LanguageId = PortugueseId,
            Title = "Pending text",
            Content = "uma frase simples",
            WordLinkingStatus = "processing"
        });
        await db.SaveChangesAsync();

        var services = new ServiceCollection().BuildServiceProvider();
        var statsRecompute = new StatsRecomputeService(services, NullLogger<StatsRecomputeService>.Instance, new MigrationSignal());
        var processed = await WordLinkingBackgroundService.ProcessPendingBatchAsync(
            db, statsRecompute, NullLogger.Instance, runtime, default);

        Assert.Equal(0, processed);
        Assert.Equal("processing", (await db.Texts.SingleAsync()).WordLinkingStatus);
    }

    [Fact]
    public async Task AccountScopedAiAndHardcoverErrors_RedactInternalExceptionMessages()
    {
        await using var harness = await CreateAsync();
        await using var db = harness.NewContext();
        var runtime = await SeedOnlineAccountsAsync(db, learnersEnabled: true);
        var learnerSettings = await db.UserSettings.SingleAsync(s => s.UserId == OtherUserId);
        learnerSettings.HardcoverApiToken = "synthetic-token";
        learnerSettings.HardcoverSyncEnabled = true;
        await db.SaveChangesAsync();

        var failingFactory = new StubClientFactory(new CallbackHandler((_, _) =>
            throw new HttpRequestException("secret-internal-host.lan:8080 refused")));
        var hardcover = new HardcoverService(db, failingFactory, new TestWebHostEnvironment(harness.WebRoot),
            NullLogger<HardcoverService>.Instance, accountRuntime: runtime);
        var status = await hardcover.GetStatusAsync(OtherUserId);
        Assert.False(status.Connected);
        Assert.DoesNotContain("secret-internal-host", status.Message);
        Assert.Equal("Could not reach Hardcover API.", status.Message);

        var chatClient = new LinguaReadApi.Services.Ai.OpenAiCompatibleChatClient(failingFactory,
            NullLogger<LinguaReadApi.Services.Ai.OpenAiCompatibleChatClient>.Instance);
        var providerDef = LinguaReadApi.Services.Ai.AiProviderCatalog.Find("deepseek")!;
        var connection = LinguaReadApi.Services.Ai.AiProviderConnection.TryCreate(
            providerDef,
            new UserAiProvider { UserId = OtherUserId, Provider = providerDef.Id, ApiKey = "test-key", Model = providerDef.DefaultModel },
            learnerSettings,
            out _,
            accountScoped: true)!;
        var storyService = new LinguaReadApi.Services.Ai.OpenAiCompatibleStoryGenerationService(chatClient,
            NullLogger<LinguaReadApi.Services.Ai.OpenAiCompatibleStoryGenerationService>.Instance);
        var story = await storyService.GenerateStoryAsync("prompt", 200, connection);
        Assert.DoesNotContain("secret-internal-host", story);
        Assert.Equal("Story generation error: The provider could not be reached.", story);
    }

    private sealed class TestWebHostEnvironment(string webRoot) : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Tests";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public string WebRootPath { get; set; } = webRoot;
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = webRoot;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    internal static async Task<AccountRuntime> SeedOnlineAccountsAsync(AppDbContext db, bool learnersEnabled)
    {
        var installation = new AccountInstallation
        {
            Id = Guid.NewGuid(), Mode = AccountMode.Online, Generation = Guid.NewGuid(), Ready = true,
            LearnerAccessEnabled = learnersEnabled,
        };
        db.AccountInstallations.Add(installation);
        db.AccountAccess.AddRange(
            new AccountAccess { UserId = UserId, Mode = installation.Mode, Role = AccountAccess.Operator, Enabled = true, DisplayName = "Operator" },
            new AccountAccess { UserId = OtherUserId, Mode = installation.Mode, Role = AccountAccess.Learner, Enabled = true, DisplayName = "Learner" });
        await db.SaveChangesAsync();
        return new AccountRuntime { Mode = installation.Mode, InstallationId = installation.Id };
    }

    private static NewsFeedImporter CreateImporter(NewsTestHarness harness, AppDbContext db, AccountRuntime runtime, NewsFetcher fetcher) =>
        new(db, fetcher, harness.Channel, harness.Locks, NullLogger<NewsFeedImporter>.Instance, harness.Time, accountRuntime: runtime)
        { WebRoot = harness.WebRoot };

    private static Text StaleArticle(Guid owner, int feed, DateTime now) => new()
    {
        UserId = owner, NewsFeedId = feed, CreatedAt = now.AddDays(-20), Title = "Old article", Content = "Texto.", LanguageId = PortugueseId,
    };

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T> where T : class
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class CallbackHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await send(request, cancellationToken);
            response.RequestMessage = request;
            return response;
        }
    }

    private sealed class StubClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
