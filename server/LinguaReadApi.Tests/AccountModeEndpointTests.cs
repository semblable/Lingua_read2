using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public partial class AccountModeEndpointTests
{
    private const string Password = "synthetic-protected-password";
    private const string Replacement = "synthetic-replacement-password";
    private static readonly Uri Origin = new("https://localhost:7443");

    [Fact]
    public void AccountRoutes_MatchReviewedInventory()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        var actual = fixture.Endpoints.OfType<RouteEndpoint>().SelectMany(endpoint =>
            (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(method =>
            {
                var policy = AccountRouteInventory.TryGet(method, endpoint, out var access)
                    ? access.ToString() : "Blocked";
                return $"{method} {endpoint.RoutePattern.RawText} {policy}";
            })).Order(StringComparer.Ordinal).ToArray();
        var path = Path.Combine(AppContext.BaseDirectory, "AccountRoutes.txt");
        Assert.Equal(File.ReadAllLines(path), actual);
    }

    [Fact]
    public async Task SharedLocal_RequiresExplicitSelection_AndSwitchRevokesOnlyTheInitiator()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var browser = fixture.Client();
        using var otherBrowser = fixture.Client();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/Health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await browser.GetAsync("/api/auth/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings")).StatusCode);
        Assert.Empty(await (await Send(browser, HttpMethod.Get, "/api/auth/profiles")).Content.ReadFromJsonAsync<ProfileSummary[]>() ?? []);

        var a = await Create(browser, "Unprotected editor", null);
        var b = await Create(browser, "Protected reader", Password);
        var list = await (await Send(browser, HttpMethod.Get, "/api/auth/profiles")).Content.ReadFromJsonAsync<ProfileSummary[]>();
        Assert.Equal(new[] { b, a }, list);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(browser, HttpMethod.Post, "/api/auth/profiles",
            new { displayName = "unprotected editor" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Post, "/api/auth/profiles/select",
            new { profileId = b.Id })).StatusCode);

        var first = await Select(browser, a.Id);
        var independent = await Select(otherBrowser, a.Id);
        var firstSettings = await Send(browser, HttpMethod.Put, "/api/usersettings",
            new { theme = "dark", autoTranslateWords = true, discordWebhookUrl = "https://example.test/hidden" }, first);
        Assert.Equal(HttpStatusCode.OK, firstSettings.StatusCode);
        var saved = await firstSettings.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("dark", saved.GetProperty("theme").GetString());
        Assert.True(saved.GetProperty("autoTranslateWords").GetBoolean());
        Assert.True(saved.GetProperty("hasDiscordWebhookUrl").GetBoolean());
        Assert.False(saved.TryGetProperty("discordWebhookUrl", out _));
        Assert.DoesNotContain("example.test/hidden", saved.GetRawText());
        Assert.True(firstSettings.Headers.CacheControl?.NoStore == true);

        var wrong = await Send(browser, HttpMethod.Post, "/api/auth/profiles/select",
            new { profileId = b.Id, password = Password }, first,
            request => request.Headers.Remove(AccountSessions.ContextHeader));
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.False(wrong.Headers.Contains("Set-Cookie"));
        var second = await Select(browser, b.Id, Password, first);
        Assert.NotEqual(first.Context, second.Context);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: first)).StatusCode);
        var stale = await Send(browser, HttpMethod.Put, "/api/usersettings", new { theme = "wrong" }, second with { Context = first.Context });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("stale_context", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var otherSettings = await (await Send(browser, HttpMethod.Get, "/api/usersettings", session: second))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("light", otherSettings.GetProperty("theme").GetString());
        Assert.False(otherSettings.GetProperty("hasDiscordWebhookUrl").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Send(otherBrowser, HttpMethod.Get, "/api/usersettings", session: independent)).StatusCode);

        foreach (var path in new[] { "/api/words/export/?FORMAT=anki", "/api/words/export?format=context", "/api/srs/stories" })
        {
            Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, path, session: second)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Send(browser, HttpMethod.Get, path,
                session: second with { Context = first.Context })).StatusCode);
        }
        var bearer = await Send(browser, HttpMethod.Get, "/api/auth/status", session: second,
            configure: request => request.Headers.TryAddWithoutValidation("Authorization", "Bearer synthetic"));
        Assert.Equal(HttpStatusCode.Unauthorized, bearer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Post, "/api/admin/backup", new { }, second)).StatusCode);

        fixture.Clock.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/auth/status", session: second)).StatusCode);
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: second)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(otherBrowser, HttpMethod.Post, "/api/auth/logout", new { }, independent)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(otherBrowser, HttpMethod.Get, "/api/usersettings", session: independent)).StatusCode);
    }

    [Fact]
    public async Task SharedLocal_MutationsRequireExactBrowserOriginAndRequestHeader()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var client = fixture.Client();
        var create = new { displayName = "Profile" };
        var wrongPort = await Send(client, HttpMethod.Post, "/api/auth/profiles", create,
            configure: request => { request.Headers.Remove("Origin"); request.Headers.TryAddWithoutValidation("Origin", "https://localhost:7444"); });
        Assert.Equal(HttpStatusCode.Forbidden, wrongPort.StatusCode);
        var wrongHeader = await Send(client, HttpMethod.Post, "/api/auth/profiles", create,
            configure: request => request.Headers.Remove("X-Requested-With"));
        Assert.Equal(HttpStatusCode.Forbidden, wrongHeader.StatusCode);
        var wrongHost = await Send(client, HttpMethod.Get, "/api/auth/status",
            configure: request => request.Headers.Host = "different.example:7443");
        Assert.Equal(HttpStatusCode.Forbidden, wrongHost.StatusCode);
        Assert.Empty(await (await Send(client, HttpMethod.Get, "/api/auth/profiles")).Content.ReadFromJsonAsync<ProfileSummary[]>() ?? []);
    }

    [Fact]
    public Task Online_VerifiesOperatorAndLearner_ResetPreservesUnrelatedSession() =>
        VerifyEnrollmentAndReset(null);

    [PostgresStudyFact]
    public async Task Postgres_ConcurrentInvitationAndPasswordReset_ConsumeEachProofOnce()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        await VerifyEnrollmentAndReset(target.ConnectionString);
        Assert.Equal(2, await db.Users.CountAsync());
        Assert.Equal(2, await db.UserSettings.CountAsync());
    }

    [Fact]
    public async Task Online_UpgradeDoesNotReviveIdleExpiredSessionsOrExtendRevokedSessions()
    {
        using var fixture = new Fixture(AccountMode.Online);
        using var browser = fixture.Client();
        var (owner, learner) = await EnrollOnlineAccountsAsync(fixture, browser);
        var start = fixture.Clock.GetUtcNow();
        Assert.Equal(start.AddDays(90), owner.Status.AbsoluteExpiresAt);
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var old = await db.AccountBrowserSessions.SingleAsync(s => s.Context == learner.Context);
            old.PersistentOnline = false;
            old.ExpiresAt = old.CreatedAt.AddDays(7);
            await db.SaveChangesAsync();
        }
        fixture.Clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: learner)).StatusCode);
        fixture.Clock.Advance(TimeSpan.FromDays(60));
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: owner)).StatusCode);
        var logout = await Send(browser, HttpMethod.Post, "/api/auth/logout", new { }, owner);
        logout.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: owner)).StatusCode);
    }

    [PostgresStudyFact]
    public async Task Postgres_OnlineSessionsSurviveInactivityAndExpireAtNinetyDays()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var (_, idle) = await EnrollOnlineAccountsAsync(fixture, browser);
        var active = await Login(browser, "learner@example.test", Password);
        var start = fixture.Clock.GetUtcNow();
        Assert.Null(idle.Status.IdleExpiresAt);
        Assert.Equal(start.AddDays(90), active.Status.AbsoluteExpiresAt);

        async Task AssertActivity(SignedIn session, HttpStatusCode expected)
        {
            using var response = await Send(browser, HttpMethod.Get, "/api/usersettings", session: session,
                configure: request => request.Headers.Add(AccountSessions.ActivityHeader, "1"));
            Assert.Equal(expected, response.StatusCode);
        }

        fixture.Clock.Advance(TimeSpan.FromDays(8));
        await AssertActivity(active, HttpStatusCode.OK);
        fixture.Clock.SetUtcNow(start.AddDays(90).AddSeconds(-1));
        await AssertActivity(idle, HttpStatusCode.OK);
        await AssertActivity(active, HttpStatusCode.OK);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await AssertActivity(active, HttpStatusCode.Unauthorized);
        await AssertActivity(idle, HttpStatusCode.Unauthorized);
        var renewed = await Login(browser, "learner@example.test", Password);
        Assert.NotEqual(active.Context, renewed.Context);
        await AssertActivity(renewed, HttpStatusCode.OK);
    }

    [PostgresStudyFact]
    public async Task Postgres_ResetRevokesExistingSessionsAndRejectsAnInFlightSignIn()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var (@operator, learner) = await EnrollOnlineAccountsAsync(fixture, browser);
        var anotherLearnerSession = await Login(browser, "learner@example.test", Password);
        var reset = await RequestResetAsync(fixture, browser);

        using var verification = new PasswordPause();
        fixture.Passwords.BeforeVerify = verification.Pause;
        var pendingLogin = Send(browser, HttpMethod.Post, "/api/auth/login",
            new { email = "learner@example.test", password = Password });
        await verification.Entered;
        try
        {
            var applied = await Send(browser, HttpMethod.Post, "/api/auth/online/reset-password",
                    new { token = reset, password = Replacement }, @operator)
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.NoContent, applied.StatusCode);
            Assert.False(applied.Headers.Contains("Set-Cookie"));
        }
        finally
        {
            verification.Release();
            fixture.Passwords.BeforeVerify = null;
        }

        var rejected = await pendingLogin;
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.False(rejected.Headers.Contains("Set-Cookie"));
        Assert.Equal(0, await db.Users.Where(x => x.Id == learner.Status.UserId).Select(x => x.AccessFailedCount).SingleAsync());
        foreach (var oldSession in new[] { learner, anotherLearnerSession })
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await Send(browser, HttpMethod.Get, "/api/usersettings", session: oldSession)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: @operator)).StatusCode);
        Assert.Equal(learner.Status.UserId, (await Login(browser, "learner@example.test", Replacement)).Status.UserId);
    }

    [PostgresStudyFact]
    public async Task Postgres_SuspensionAndVerifiedAddressChangeRejectInFlightResets()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var (@operator, learner) = await EnrollOnlineAccountsAsync(fixture, browser);
        var learnerId = learner.Status.UserId!.Value;

        async Task<string> StartAddressChange(SignedIn session, string address)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
                new { email = address, currentPassword = Password }, session)).StatusCode);
            return await fixture.Mail.TokenAsync(address, "verify-email");
        }

        async Task RejectDelayedReset(string token, Func<Task<HttpResponseMessage>> invalidate)
        {
            using var hashing = new PasswordPause();
            fixture.Passwords.BeforeHash = hashing.Pause;
            var pendingReset = Send(browser, HttpMethod.Post, "/api/auth/online/reset-password",
                new { token, password = Replacement });
            await hashing.Entered;
            try
            {
                var invalidated = await invalidate().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(HttpStatusCode.NoContent, invalidated.StatusCode);
            }
            finally
            {
                hashing.Release();
                fixture.Passwords.BeforeHash = null;
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await pendingReset).StatusCode);
        }

        var suspendedAddressProof = await StartAddressChange(learner, "suspended@example.test");
        await RejectDelayedReset(await RequestResetAsync(fixture, browser), () => Send(browser, HttpMethod.Post,
            $"/api/accounts/learners/{learnerId:D}/suspend", new { }, @operator));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: learner)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post,
            $"/api/accounts/learners/{learnerId:D}/reinstate", new { }, @operator)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify-email",
            new { token = suspendedAddressProof })).StatusCode);
        Assert.False(await db.AccountEmailClaims.AnyAsync(x => x.Address == "suspended@example.test"));

        learner = await Login(browser, "learner@example.test", Password);
        var nextAddressProof = await StartAddressChange(learner, "replacement@example.test");
        var previousReset = await fixture.Mail.TokenAsync("learner@example.test", "reset-password");
        await RejectDelayedReset(await RequestResetAsync(fixture, browser, previousReset), () => Send(browser, HttpMethod.Post,
            "/api/auth/online/verify-email", new { token = nextAddressProof }, @operator));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: learner)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Post, "/api/auth/login",
            new { email = "learner@example.test", password = Password })).StatusCode);
        Assert.Equal(learnerId, (await Login(browser, "replacement@example.test", Password)).Status.UserId);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: @operator)).StatusCode);
        Assert.False(await db.AccountGrants.AnyAsync(x => x.TargetId == learnerId && x.ClosedAt == null));
    }

    [Fact]
    public async Task Online_ResetLinkRequiresTheRightPurposeAndExpires()
    {
        using var fixture = new Fixture(AccountMode.Online);
        using var browser = fixture.Client();
        var (_, learner) = await EnrollOnlineAccountsAsync(fixture, browser);
        var reset = await RequestResetAsync(fixture, browser);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = reset, password = Replacement })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/auth/online/preview",
            new { token = reset, purpose = "reset-password" })).StatusCode);
        fixture.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/reset-password",
            new { token = reset, password = Replacement })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: learner)).StatusCode);
        Assert.Equal(learner.Status.UserId, (await Login(browser, "learner@example.test", Password)).Status.UserId);
    }

    [PostgresStudyFact]
    public async Task Postgres_InvitationVerificationDeliveredAfterCancellationIsInvalid()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var @operator = await OpenOnlineEnrollmentAsync(fixture, browser);
        const string email = "canceled@example.test";
        var issued = await Send(browser, HttpMethod.Post, "/api/accounts/invites", new { email }, @operator);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var invitation = (await issued.Content.ReadFromJsonAsync<LearnerInvitation>())!;
        var invite = await fixture.Mail.TokenAsync(email, "enroll");

        var inTransit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Mail.BeforeSend = async () =>
        {
            inTransit.TrySetResult();
            await deliver.Task.WaitAsync(TimeSpan.FromSeconds(20));
        };
        var enrollment = Send(browser, HttpMethod.Post, "/api/auth/online/enroll", new { token = invite });
        await inTransit.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var canceled = await Send(browser, HttpMethod.Post, $"/api/accounts/invites/{invitation.Id:D}/cancel",
                new { }, @operator).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.NoContent, canceled.StatusCode);
        }
        finally
        {
            deliver.TrySetResult();
        }
        Assert.Equal(HttpStatusCode.NoContent, (await enrollment).StatusCode);
        var lateProof = await fixture.Mail.TokenAsync(email, "verify");
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = lateProof, password = Password })).StatusCode);
        Assert.False(await db.AccountEmailClaims.AnyAsync(x => x.Address == email));
        Assert.Equal(1, await db.Users.CountAsync());
    }

    private static async Task<(SignedIn Operator, SignedIn Learner)> EnrollOnlineAccountsAsync(Fixture fixture, HttpClient browser)
    {
        var @operator = await OpenOnlineEnrollmentAsync(fixture, browser);
        return (@operator, await EnrollOnlineLearnerAsync(fixture, browser, @operator, "learner@example.test"));
    }

    private static async Task<SignedIn> EnrollOnlineLearnerAsync(Fixture fixture, HttpClient browser, SignedIn @operator,
        string learnerAddress)
    {
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = learnerAddress }, @operator)).StatusCode);
        var invite = await fixture.Mail.TokenAsync(learnerAddress, "enroll");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/enroll",
            new { token = invite })).StatusCode);
        var learnerGrant = await fixture.Mail.TokenAsync(learnerAddress, "verify");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = learnerGrant, password = Password })).StatusCode);
        return await Login(browser, learnerAddress, Password);
    }

    [PostgresStudyFact]
    public async Task LegacyLocalOwner_ConvertsToVerifiedOperatorAndRecoversAgainstSameUser()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        var original = new AccountRuntime();
        var local = target.Configuration("initialize", AccountMode.Legacy);
        local["Auth:LocalMode"] = "true";
        await target.StartAsync(local, original);
        var owner = LocalMode.OwnerId.ToString("D");
        var id = original.InstallationId.ToString("D");
        var online = target.Configuration("start", AccountMode.Online);
        online["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 16, 0, 0, TimeSpan.Zero));
        async Task<string> Host(params string[] args)
        {
            await using var services = new ServiceCollection()
                .AddSingleton<TimeProvider>(clock)
                .AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>()
                .AddDbContext<AppDbContext>(o => o.UseNpgsql(target.ConnectionString, pg => pg.EnableRetryOnFailure()))
                .BuildServiceProvider();
            await using var scope = services.CreateAsyncScope();
            using var output = new StringWriter();
            await HostAccounts.RunAsync(scope.ServiceProvider, online, Path.GetDirectoryName(target.RecordFile)!,
                args, grantOutput: output);
            return output.ToString().Trim();
        }

        await using (var seed = target.Context())
        {
            var settings = await seed.UserSettings.SingleOrDefaultAsync();
            if (settings == null)
            {
                settings = ManualStudySettings.Create(LocalMode.OwnerId, clock.GetUtcNow());
                seed.UserSettings.Add(settings);
            }
            settings.Theme = "dark";
            settings.NewsImportEnabled = settings.HardcoverSyncEnabled = settings.DiscordWeeklyReportEnabled = true;
            settings.HardcoverApiToken = "synthetic-token";
            var language = await seed.Languages.SingleAsync(x => x.Code == "fr");
            var book = new Book { UserId = LocalMode.OwnerId, Language = language, Title = "Personal library" };
            seed.Texts.Add(new Text { UserId = LocalMode.OwnerId, Language = language, Book = book, Title = "Converted",
                Content = "Bonjour", IsAudioLesson = true, AudioFilePath = $"audio_lessons/{owner}/example.mp3" });
            await seed.SaveChangesAsync();
        }
        Npgsql.NpgsqlConnection.ClearAllPools();
        await using (var openConnection = new Npgsql.NpgsqlConnection(target.ConnectionString))
        {
            await openConnection.OpenAsync();
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Host("convert", id, owner, AccountMode.Online, "verified-fixture"));
            Assert.Contains("Stop the running API and other database connections", busy.Message);
        }
        Npgsql.NpgsqlConnection.ClearAllPools();
        await Host("convert", id, owner, AccountMode.Online, "verified-fixture");
        var migrated = InstallationStartup.ReadRecord(target.RecordFile)!;
        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString, existing: migrated);
        using var browser = fixture.Client();
        async Task<SignedIn> Complete(string link, string email)
        {
            var proof = new Uri(link);
            Assert.Equal(Origin.Authority, proof.Authority);
            var token = proof.Fragment.Split("&token=")[1];
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/bootstrap",
                new { token, email })).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Post, "/api/auth/login",
                new { email, password = Password })).StatusCode);
            var verify = await fixture.Mail.TokenAsync(email, "verify");
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
                new { token = verify, password = Password })).StatusCode);
            var signedIn = await Login(browser, email, Password);
            Assert.Equal(LocalMode.OwnerId, signedIn.Status.UserId);
            Assert.Contains("manage-accounts", signedIn.Status.Capabilities!);
            return signedIn;
        }

        var before = await Complete(await Host("bootstrap", id), "original@example.test");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Host("bootstrap", id));
        var recovery = await Host("recover-operator", id, owner);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: before)).StatusCode);
        await Complete(recovery, "replacement@example.test");
        await target.StartAsync(online, new AccountRuntime());
        await using var db = target.Context();
        Assert.Equal("replacement@example.test", (await db.Users.SingleAsync()).Email);
        var retained = await db.UserSettings.SingleAsync();
        Assert.Equal(LocalMode.OwnerId, retained.UserId);
        Assert.Equal("dark", retained.Theme);
        Assert.Equal("synthetic-token", retained.HardcoverApiToken);
        Assert.False(retained.NewsImportEnabled);
        Assert.False(retained.HardcoverSyncEnabled);
        Assert.False(retained.DiscordWeeklyReportEnabled);
        var text = await db.Texts.Include(t => t.Book).SingleAsync(t => t.Title == "Converted");
        Assert.Equal(LocalMode.OwnerId, text.UserId);
        Assert.Equal(LocalMode.OwnerId, text.Book!.UserId);
        Assert.Equal("Personal library", text.Book.Title);
        Assert.Equal($"audio_lessons/{owner}/example.mp3", text.AudioFilePath);
        Assert.Equal(LocalMode.OwnerId, (await db.AccountEmailClaims.SingleAsync()).HolderId);
    }

    private static async Task<SignedIn> OpenOnlineEnrollmentAsync(Fixture fixture, HttpClient browser)
    {
        const string email = "operator@example.test";
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/bootstrap",
            new { token = fixture.Bootstrap(), email })).StatusCode);
        var grant = await fixture.Mail.TokenAsync(email, "verify");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = grant, password = Password })).StatusCode);
        var @operator = await Login(browser, email, Password);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/accounts/controls",
            new AccountControls(true, true, true), @operator)).StatusCode);
        return @operator;
    }

    private static async Task<string> RequestResetAsync(Fixture fixture, HttpClient browser, string? previous = null)
    {
        const string email = "learner@example.test";
        Assert.Equal(HttpStatusCode.Accepted, (await Send(browser, HttpMethod.Post, "/api/auth/online/forgot-password",
            new { email })).StatusCode);
        return await fixture.Mail.TokenAsync(email, "reset-password", previous);
    }

    private static async Task VerifyEnrollmentAndReset(string? connection)
    {
        using var fixture = new Fixture(AccountMode.Online, connection);
        using var browser = fixture.Client();
        using var independentBrowser = fixture.Client();
        var status = await (await Send(browser, HttpMethod.Get, "/api/auth/status")).Content.ReadFromJsonAsync<AccountStatus>();
        Assert.Equal("operator-enrollment", status?.SetupState);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Get, "/api/auth/profiles")).StatusCode);

        var bootstrap = fixture.Bootstrap();
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/bootstrap",
            new { token = bootstrap, email = "operator@example.test" })).StatusCode);
        var operatorGrant = await fixture.Mail.TokenAsync("operator@example.test", "verify");
        var preview = await Send(browser, HttpMethod.Post, "/api/auth/online/preview", new { purpose = "verify", token = operatorGrant });
        Assert.Equal("operator@example.test", (await preview.Content.ReadFromJsonAsync<AccountGrantPreview>())?.Email);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = operatorGrant, password = Password })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = operatorGrant, password = Password })).StatusCode);
        var @operator = await Login(browser, "operator@example.test", Password);
        Assert.Contains("manage-accounts", @operator.Status.Capabilities!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = "learner@example.test" }, @operator)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/accounts/controls",
            new AccountControls(true, true, true), @operator)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = "learner@example.test" }, @operator)).StatusCode);
        var invite = await fixture.Mail.TokenAsync("learner@example.test", "enroll");
        async Task<HttpResponseMessage> Redeem(string route, object body)
        {
            Task<HttpResponseMessage> Submit() => Send(browser, HttpMethod.Post, "/api/auth/online/" + route, body, @operator);
            if (connection == null) return await Submit();
            var results = await Task.WhenAll(Submit(), Submit());
            Assert.Single(results, r => r.StatusCode == HttpStatusCode.BadRequest);
            return Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await Redeem("enroll", new { token = invite })).StatusCode);
        var learnerGrant = await fixture.Mail.TokenAsync("learner@example.test", "verify");
        var verified = await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = learnerGrant, password = Password }, @operator);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        Assert.False(verified.Headers.Contains("Set-Cookie"));
        var learner = await Login(independentBrowser, "LEARNER@example.test", Password);
        Assert.DoesNotContain("manage-accounts", learner.Status.Capabilities!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Get, "/api/accounts/learners", session: learner)).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await Send(browser, HttpMethod.Post, "/api/auth/online/forgot-password",
            new { email = "learner@example.test" }, @operator)).StatusCode);
        var reset = await fixture.Mail.TokenAsync("learner@example.test", "reset-password");
        var submitted = await Redeem("reset-password", new { token = reset, password = Replacement });
        Assert.Equal(HttpStatusCode.NoContent, submitted.StatusCode);
        Assert.False(submitted.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/usersettings", session: @operator)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(independentBrowser, HttpMethod.Get, "/api/usersettings", session: learner)).StatusCode);
        var renewed = await Login(independentBrowser, "learner@example.test", Replacement);
        Assert.Equal(learner.Status.UserId, renewed.Status.UserId);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post,
            $"/api/accounts/learners/{learner.Status.UserId:D}/suspend", new { }, @operator)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(independentBrowser, HttpMethod.Get, "/api/usersettings", session: renewed)).StatusCode);
    }

    [Fact]
    public async Task Online_MailFailure_RollsBackGrantsSoRetriesSucceed()
    {
        using var fixture = new Fixture(AccountMode.Online);
        using var browser = fixture.Client();

        var bootstrap = fixture.Bootstrap();
        fixture.Mail.FailSends = true;
        var failedBootstrap = await Send(browser, HttpMethod.Post, "/api/auth/online/bootstrap",
            new { token = bootstrap, email = "operator@example.test" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedBootstrap.StatusCode);
        Assert.Equal("mail_unavailable", (await failedBootstrap.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        fixture.Mail.FailSends = false;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/bootstrap",
            new { token = bootstrap, email = "operator@example.test" })).StatusCode);

        var operatorVerify = await fixture.Mail.TokenAsync("operator@example.test", "verify");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = operatorVerify, password = Password })).StatusCode);
        var @operator = await Login(browser, "operator@example.test", Password);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/accounts/controls",
            new AccountControls(true, true, true), @operator)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = "learner@example.test" }, @operator)).StatusCode);
        var invite = await fixture.Mail.TokenAsync("learner@example.test", "enroll");

        fixture.Mail.FailSends = true;
        var failedEnroll = await Send(browser, HttpMethod.Post, "/api/auth/online/enroll", new { token = invite });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedEnroll.StatusCode);
        Assert.Equal("mail_unavailable", (await failedEnroll.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        fixture.Mail.FailSends = false;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/enroll",
            new { token = invite })).StatusCode);
        var verifyToken = await fixture.Mail.TokenAsync("learner@example.test", "verify");

        fixture.Mail.FailSends = true;
        var failedResend = await Send(browser, HttpMethod.Post, "/api/auth/online/resend", new { token = verifyToken });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedResend.StatusCode);
        Assert.Equal("mail_unavailable", (await failedResend.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        fixture.Mail.FailSends = false;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/resend",
            new { token = verifyToken })).StatusCode);
        var replacementVerify = await fixture.Mail.TokenAsync("learner@example.test", "verify");
        Assert.NotEqual(verifyToken, replacementVerify);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = replacementVerify, password = Password })).StatusCode);
    }

    [Fact]
    public async Task Online_Invitations_ReportRevokedAfterLearnerAccessPaused()
    {
        using var fixture = new Fixture(AccountMode.Online);
        using var browser = fixture.Client();

        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/bootstrap",
            new { token = fixture.Bootstrap(), email = "operator@example.test" })).StatusCode);
        var operatorVerify = await fixture.Mail.TokenAsync("operator@example.test", "verify");
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
            new { token = operatorVerify, password = Password })).StatusCode);
        var @operator = await Login(browser, "operator@example.test", Password);

        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/accounts/controls",
            new AccountControls(true, true, true), @operator)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = "learner@example.test" }, @operator)).StatusCode);

        var pending = await (await Send(browser, HttpMethod.Get, "/api/accounts/invites", session: @operator))
            .Content.ReadFromJsonAsync<LearnerInvitation[]>();
        Assert.Equal("pending", Assert.Single(pending!).State);

        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/accounts/controls",
            new AccountControls(true, true, false), @operator)).StatusCode);

        var revoked = await (await Send(browser, HttpMethod.Get, "/api/accounts/invites", session: @operator))
            .Content.ReadFromJsonAsync<LearnerInvitation[]>();
        Assert.Equal("revoked", Assert.Single(revoked!).State);
    }

    [Fact]
    public void AccountThrottles_CanonicalizesIpv6PrefixAndMappedIpv4()
    {
        using var throttles = new AccountThrottles();

        var v6First = new DefaultHttpContext();
        v6First.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:abcd:1::1");
        var v6Rotated = new DefaultHttpContext();
        v6Rotated.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:abcd:1::9999");
        var v6OtherSubnet = new DefaultHttpContext();
        v6OtherSubnet.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:abcd:2::1");

        Assert.True(throttles.Admit(v6First, "sign-in", null, perSource: 1, perTarget: 10));
        Assert.False(throttles.Admit(v6Rotated, "sign-in", null, perSource: 1, perTarget: 10));
        Assert.True(throttles.Admit(v6OtherSubnet, "sign-in", null, perSource: 1, perTarget: 10));

        var mappedV4 = new DefaultHttpContext();
        mappedV4.Connection.RemoteIpAddress = IPAddress.Parse("::ffff:203.0.113.5");
        var plainV4 = new DefaultHttpContext();
        plainV4.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.5");

        Assert.True(throttles.Admit(mappedV4, "sign-in", null, perSource: 1, perTarget: 10));
        Assert.False(throttles.Admit(plainV4, "sign-in", null, perSource: 1, perTarget: 10));
    }

    [Fact]
    public async Task TrustedProxyBoundary_RejectsMalformedForwardedForEvenWithSpoofedOriginalHeaders()
    {
        using var fixture = new Fixture(AccountMode.Online, useTrustedProxy: true);
        using var client = fixture.Client();

        var valid = await Send(client, HttpMethod.Get, "/api/auth/status", configure: request =>
        {
            request.Headers.Add("X-Forwarded-For", "203.0.113.10");
            request.Headers.Add("X-Forwarded-Proto", "https");
        });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);

        var malformed = await Send(client, HttpMethod.Get, "/api/auth/status", configure: request =>
        {
            request.Headers.Add("X-Forwarded-For", "not-an-ip");
            request.Headers.Add("X-Forwarded-Proto", "https");
            request.Headers.Add("X-Original-For", "127.0.0.1");
            request.Headers.Add("X-Original-Proto", "https");
        });
        Assert.Equal(HttpStatusCode.Forbidden, malformed.StatusCode);
    }

    [Fact]
    public async Task SharedLocal_RejectsNonLoopbackForwardedFor()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var client = fixture.Client();

        var remote = await Send(client, HttpMethod.Get, "/api/auth/status", configure: request =>
            request.Headers.Add("X-Forwarded-For", "127.0.0.1, 198.51.100.9"));
        Assert.Equal(HttpStatusCode.Forbidden, remote.StatusCode);

        var local = await Send(client, HttpMethod.Get, "/api/auth/status", configure: request =>
            request.Headers.Add("X-Forwarded-For", "::1"));
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
    }

    private static async Task<ProfileSummary> Create(HttpClient client, string name, string? password)
    {
        var response = await Send(client, HttpMethod.Post, "/api/auth/profiles", new { displayName = name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProfileSummary>())!;
    }

    private static Task<SignedIn> Select(HttpClient client, Guid id, string? password = null, SignedIn? initiating = null) =>
        ReadSession(Send(client, HttpMethod.Post, "/api/auth/profiles/select", new { profileId = id, password }, initiating));

    private static Task<SignedIn> Login(HttpClient client, string email, string password) =>
        ReadSession(Send(client, HttpMethod.Post, "/api/auth/login", new { email, password }));

    private static async Task<SignedIn> ReadSession(Task<HttpResponseMessage> pending)
    {
        var response = await pending;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HttpOnly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=Lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Domain=", cookie, StringComparison.OrdinalIgnoreCase);
        var status = (await response.Content.ReadFromJsonAsync<AccountStatus>())!;
        if (status.AccountMode == AccountMode.Online)
        {
            var parsed = Microsoft.Net.Http.Headers.SetCookieHeaderValue.Parse(cookie);
            Assert.Equal(TimeSpan.FromDays(90), parsed.MaxAge);
            Assert.Equal(status.AbsoluteExpiresAt!.Value.ToUnixTimeSeconds(), parsed.Expires?.ToUnixTimeSeconds());
        }
        else Assert.DoesNotContain("Expires=", cookie, StringComparison.OrdinalIgnoreCase);
        return new(cookie.Split(';')[0], status.SessionContext!.Value, status);
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path,
        object? body = null, SignedIn? session = null, Action<HttpRequestMessage>? configure = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add(AccountSessions.ProtocolHeader, AccountSessions.ProtocolVersion);
        if (body != null) request.Content = JsonContent.Create(body);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }
        if (session != null)
        {
            request.Headers.Add("Cookie", session.Cookie);
            request.Headers.Add(AccountSessions.ContextHeader, session.Context.ToString("D"));
        }
        configure?.Invoke(request);
        return await client.SendAsync(request);
    }

    private sealed record SignedIn(string Cookie, Guid Context, AccountStatus Status);

    private sealed class Fixture : IDisposable
    {
        public readonly FakeTimeProvider Clock = new(new DateTimeOffset(2026, 12, 12, 16, 0, 0, TimeSpan.Zero));
        public readonly RecordingMail Mail = new();
        public readonly PausablePasswordHasher Passwords = new();
        private readonly WebApplicationFactory<Program> _factory;
        private readonly Guid _installation = Guid.NewGuid();

        public Fixture(string mode, string? connection = null, bool useTrustedProxy = false, InstallationRecord? existing = null,
            string? webRootPath = null, HttpMessageHandler? providerHandler = null)
        {
            if (existing != null) _installation = existing.Id;
            var dbName = Guid.NewGuid().ToString();
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                if (!string.IsNullOrEmpty(webRootPath))
                {
                    builder.UseWebRoot(webRootPath);
                }
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Auth:AccountMode"] = mode,
                    ["Auth:TestInstallationId"] = _installation.ToString(),
                    ["Auth:ProfileSigningKey"] = existing?.SigningKey,
                    ["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority),
                    ["Auth:UseTrustedProxy"] = useTrustedProxy ? "true" : "false",
                    ["Auth:LocalMode"] = "false",
                    ["Auth:LocalProxy"] = "false",
                    ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused"
                }));
                builder.ConfigureServices(services =>
                {
                    foreach (var descriptor in services.Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                        d.ServiceType == typeof(DbContextOptions) || (d.ServiceType.IsGenericType &&
                        d.ServiceType.GetGenericTypeDefinition().Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal))).ToList())
                        services.Remove(descriptor);
                    services.AddDbContext<AppDbContext>(options =>
                    {
                        if (connection == null) options.UseInMemoryDatabase(dbName);
                        else options.UseNpgsql(connection, pg => pg.EnableRetryOnFailure());
                    });
                    if (providerHandler != null)
                        services.AddHttpClient("AiProvider").ConfigurePrimaryHttpMessageHandler(() => providerHandler);
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(Clock);
                    services.RemoveAll<IAccountMail>();
                    services.AddSingleton<IAccountMail>(Mail);
                    services.RemoveAll<IPasswordHasher<User>>();
                    services.AddSingleton<IPasswordHasher<User>>(Passwords);
                    services.AddSingleton<IStartupFilter, LoopbackFilter>();
                });
            });
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (existing != null) return;
            db.AccountInstallations.Add(new AccountInstallation { Id = _installation, Mode = mode, Ready = true, Generation = Guid.NewGuid() });
            db.SaveChanges();
        }

        public string Bootstrap()
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var installation = db.AccountInstallations.Single();
            var token = OnlineAccounts.MakeGrant(db, installation, OnlineAccounts.Bootstrap, installation.Id, null,
                Clock.GetUtcNow().AddMinutes(30));
            db.SaveChanges();
            return token;
        }

        public IReadOnlyList<Microsoft.AspNetCore.Http.Endpoint> Endpoints =>
            _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        public IServiceProvider Services => _factory.Services;

        public HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = Origin, HandleCookies = false
        });

        public void Dispose() => _factory.Dispose();
    }

    private sealed class RecordingMail : IAccountMail
    {
        private readonly ConcurrentQueue<AccountMessage> _messages = new();
        private readonly SemaphoreSlim _signal = new(0);
        public int SentCount => _messages.Count;
        public bool FailSends { get; set; }
        public Func<Task>? BeforeSend { get; set; }

        public async Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken)
        {
            if (BeforeSend is { } pause) await pause();
            if (FailSends) return false;
            _messages.Enqueue(message);
            _signal.Release();
            return true;
        }

        public async Task<string> TokenAsync(string recipient, string purpose, string? previous = null)
        {
            var marker = $"#account={purpose}&token=";
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (true)
            {
                var matching = _messages.LastOrDefault(x => x.Recipient == recipient && x.Body.Contains(marker));
                if (matching != null)
                {
                    var value = matching.Body[(matching.Body.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..];
                    var token = value.Split('\n')[0].Trim();
                    if (token != previous) return token;
                }
                var remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero || !await _signal.WaitAsync(remaining))
                    throw new InvalidOperationException("The synthetic email did not arrive.");
            }
        }
    }

    private sealed class PausablePasswordHasher : IPasswordHasher<User>
    {
        private readonly PasswordHasher<User> _hasher = new();
        public Action? BeforeHash { get; set; }
        public Action? BeforeVerify { get; set; }

        public string HashPassword(User user, string password)
        {
            BeforeHash?.Invoke();
            return _hasher.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(User user, string hashedPassword, string providedPassword)
        {
            BeforeVerify?.Invoke();
            return _hasher.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    private sealed class PasswordPause : IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        public void Pause()
        {
            _entered.TrySetResult();
            _released.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        }

        public void Release() => _released.TrySetResult();
        public void Dispose() => Release();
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
}
