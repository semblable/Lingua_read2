using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [Fact]
    public void AccountThrottles_FailsClosedWhenExhausted_IsolatesOperations_AndSweepsExpired()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        using var throttles = new AccountThrottles(clock, maxOperationBuckets: 2, maxTotalBuckets: 3);

        HttpContext FromIp(string ip)
        {
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            return ctx;
        }

        // Fill op-a up to maxOperationBuckets (2).
        Assert.True(throttles.Admit(FromIp("198.51.100.1"), "op-a", null, perSource: 5, perTarget: 5));
        Assert.True(throttles.Admit(FromIp("198.51.100.2"), "op-a", null, perSource: 5, perTarget: 5));
        // 3rd source in op-a fails closed (not silently admitted).
        Assert.False(throttles.Admit(FromIp("198.51.100.3"), "op-a", null, perSource: 5, perTarget: 5));

        // op-b is isolated from op-a's per-operation cap and can still use the remaining total slot (1 of 3).
        Assert.True(throttles.Admit(FromIp("198.51.100.4"), "op-b", null, perSource: 5, perTarget: 5));
        // Total cap (3) is now exhausted: fail closed across new buckets.
        Assert.False(throttles.Admit(FromIp("198.51.100.5"), "op-c", null, perSource: 5, perTarget: 5));

        // Advance past default 10-minute window -> synchronous sweep clears expired buckets.
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True(throttles.Admit(FromIp("198.51.100.3"), "op-a", null, perSource: 5, perTarget: 5));
        Assert.True(throttles.Admit(FromIp("198.51.100.5"), "op-c", null, perSource: 5, perTarget: 5));
    }

    [Fact]
    public void AccountAddress_TryNormalize_RejectsTrailingDnsDot()
    {
        Assert.Null(AccountAddress.TryNormalize("user@example.com."));
        Assert.NotNull(AccountAddress.TryNormalize("user@example.com"));
    }

    [PostgresStudyFact]
    public async Task Online_StartEmailChange_AntiEnumeration_OperatorPreemption_AndResendDeliveryFailedAudit()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var initDb = target.Context()) await initDb.Database.MigrateAsync();

        using var fixture = new Fixture(AccountMode.Online, target.ConnectionString);
        using var browser = fixture.Client();
        var (@operator, learner) = await EnrollOnlineAccountsAsync(fixture, browser);

        // Issue a pending invitation so both verified (operator) and pending (enrollment) claims exist.
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/accounts/invites",
            new { email = "invited-pending@example.test" }, @operator)).StatusCode);
        await fixture.Mail.TokenAsync("invited-pending@example.test", "enroll");

        // Anti-enumeration oracle check: learner starts a valid email change (T1), then tries an unavailable
        // target address -> T1 MUST be revoked so previewing T1 cannot distinguish taken vs free addresses.
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
            new { email = "probe-oracle@example.test", currentPassword = Password }, learner)).StatusCode);
        var probeToken = await fixture.Mail.TokenAsync("probe-oracle@example.test", "verify-email");

        // Anti-enumeration: learner attempting to change email to operator's verified address OR pending invitation
        // receives uniform 204 with zero mail sent and an "unavailable" audit entry.
        var mailBefore = fixture.Mail.SentCount;
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
            new { email = "operator@example.test", currentPassword = Password }, learner)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/preview",
            new { purpose = "verify-email", token = probeToken })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
            new { email = "invited-pending@example.test", currentPassword = Password }, learner)).StatusCode);
        Assert.Equal(mailBefore, fixture.Mail.SentCount);

        await using (var db = target.Context())
        {
            Assert.Equal(2, await db.AccountAudits.CountAsync(a =>
                a.ActorId == learner.Status.UserId &&
                a.Action == "request-email-change" &&
                a.Result == "unavailable"));
        }

        // Operator invite preemption: learner starts change-email to an unverified address,
        // then operator invites that address -> succeeds and revokes learner's VerifyAddress grant.
        const string contested = "contested@example.test";
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
            new { email = contested, currentPassword = Password }, learner)).StatusCode);
        var verifyChangeToken = await fixture.Mail.TokenAsync(contested, "verify-email");

        var inviteRes = await Send(browser, HttpMethod.Post, "/api/accounts/invites", new { email = contested }, @operator);
        Assert.Equal(HttpStatusCode.OK, inviteRes.StatusCode);
        var inviteToken = await fixture.Mail.TokenAsync(contested, "enroll");

        // Displaced VerifyAddress grant is revoked; old change-email token is invalid.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify-email",
            new { token = verifyChangeToken })).StatusCode);

        // Resend mail failure: start enrollment then fail resend -> logs deliver-enrollment-mail / delivery_failed.
        fixture.Clock.Advance(TimeSpan.FromMinutes(65));
        Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/enroll",
            new { token = inviteToken })).StatusCode);
        var expiredProof = await fixture.Mail.TokenAsync(contested, "verify");
        fixture.Clock.Advance(TimeSpan.FromHours(2));

        fixture.Mail.FailSends = true;
        var failedResend = await Send(browser, HttpMethod.Post, "/api/auth/online/resend", new { token = expiredProof });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedResend.StatusCode);
        fixture.Mail.FailSends = false;

        await using (var db = target.Context())
        {
            Assert.Contains(await db.AccountAudits.ToListAsync(),
                a => a.Action == "deliver-enrollment-mail" && a.Result == "delivery_failed");
        }
    }

    [PostgresStudyFact]
    public async Task StudyImportFilter_BodySize_SlotBeforeThrottle_AndShrinkPutQuota()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var initDb = target.Context()) await initDb.Database.MigrateAsync();

        using var fixture = new Fixture(AccountMode.SharedLocal, target.ConnectionString);
        using var browser = fixture.Client();
        var profile = await Create(browser, "QuotaReader", null);
        var session = await Select(browser, profile.Id);

        int langId;
        int targetTextId;
        await using (var db = target.Context())
        {
            var lang = new Language { Name = "English", Code = "en" };
            db.Languages.Add(lang);
            await db.SaveChangesAsync();
            langId = lang.LanguageId;

            var fillerText = new Text
            {
                Title = "HugeFiller",
                Content = "x",
                LanguageId = langId,
                UserId = session.Status.UserId!.Value,
                CreatedAt = DateTime.UtcNow
            };
            var targetText = new Text
            {
                Title = "Target",
                Content = "hello world",
                LanguageId = langId,
                UserId = session.Status.UserId!.Value,
                CreatedAt = DateTime.UtcNow
            };
            db.Texts.AddRange(fillerText, targetText);
            await db.SaveChangesAsync();
            targetTextId = targetText.TextId;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""UPDATE "Texts" SET "Content" = repeat('a', 100000000) WHERE "TextId" = {fillerText.TextId}""");
        }

        // Saturate both StudyImportSlots externally.
        var slots = fixture.Services.GetRequiredService<StudyImportSlots>();
        var holder1 = Guid.NewGuid();
        var holder2 = Guid.NewGuid();
        Assert.True(slots.TryEnter(holder1));
        Assert.True(slots.TryEnter(holder2));
        try
        {
            // 413 check in OnResourceExecutionAsync rejects oversized body BEFORE slot acquisition.
            using var oversizedReq = new HttpRequestMessage(HttpMethod.Post, "/api/texts");
            oversizedReq.Headers.Add(AccountSessions.ProtocolHeader, AccountSessions.ProtocolVersion);
            oversizedReq.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
            oversizedReq.Headers.Add("X-Requested-With", "XMLHttpRequest");
            oversizedReq.Headers.Add("Cookie", session.Cookie);
            oversizedReq.Headers.Add(AccountSessions.ContextHeader, session.Context.ToString("D"));
            oversizedReq.Content = new StringContent(new string('x', 10 * 1024 * 1024 + 512), Encoding.UTF8, "application/json");
            var oversizedResp = await browser.SendAsync(oversizedReq);
            Assert.Equal((HttpStatusCode)413, oversizedResp.StatusCode);

            // Slot contention returns 429 BEFORE ModelStateInvalidFilter (400) on malformed/missing-field payloads
            // and WITHOUT burning AccountThrottles budget (> 60 attempts).
            Assert.Equal((HttpStatusCode)429, (await Send(browser, HttpMethod.Post, "/api/texts", new { }, session)).StatusCode);
            for (var i = 0; i < 65; i++)
            {
                var busy = await Send(browser, HttpMethod.Put, $"/api/texts/{targetTextId}",
                    new { textId = targetTextId, title = "Target", content = "short" }, session);
                Assert.Equal((HttpStatusCode)429, busy.StatusCode);
            }
        }
        finally
        {
            slots.Leave(holder1);
            slots.Leave(holder2);
        }

        // After releasing slots: growing PUT /api/texts/{id} is rejected by the 100M text quota.
        var growResp = await Send(browser, HttpMethod.Put, $"/api/texts/{targetTextId}",
            new { textId = targetTextId, title = "Target", content = "hello world grown!" }, session);
        Assert.Equal(HttpStatusCode.Conflict, growResp.StatusCode);

        // Shrinking PUT /api/texts/{id} succeeds even when user was at the 100M text quota, proving throttle was intact.
        var shrinkResp = await Send(browser, HttpMethod.Put, $"/api/texts/{targetTextId}",
            new { textId = targetTextId, title = "Shrunk", content = "hello" }, session);
        Assert.Equal(HttpStatusCode.NoContent, shrinkResp.StatusCode);
    }

    [PostgresStudyFact]
    public async Task AccountSessions_Touch_EpubProtocol_ProxyBoundary_AndNewModeAuthContracts()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using (var initDb = target.Context()) await initDb.Database.MigrateAsync();

        // Part 1: Shared-local TouchAsync on Postgres + New-mode disabled legacy endpoints + profiles/me & change-password & wrong-mode login
        using (var fixture = new Fixture(AccountMode.SharedLocal, target.ConnectionString))
        using (var browser = fixture.Client())
        {
            var profile = await Create(browser, "Touched", Password);
            var session = await Select(browser, profile.Id, Password);

            // Advance 20 min (within 30m idle window) and send activity header -> TouchAsync persists new LastActivityAt.
            fixture.Clock.Advance(TimeSpan.FromMinutes(20));
            var touched = await Send(browser, HttpMethod.Get, "/api/books", session: session,
                configure: req => req.Headers.Add(AccountSessions.ActivityHeader, "1"));
            Assert.Equal(HttpStatusCode.OK, touched.StatusCode);

            // Advance another 15 min (35m since login, 15m since Touch) -> still alive!
            fixture.Clock.Advance(TimeSpan.FromMinutes(15));
            Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Get, "/api/auth/status", session: session)).StatusCode);

            await using (var db = target.Context())
            {
                var row = await db.AccountBrowserSessions.SingleAsync(s => s.Context == session.Context);
                Assert.True(row.LastActivityAt > row.CreatedAt);
            }

            // Authenticated /epub_assets without ProtocolHeader -> 409 obsolete_client; anonymous -> 401 session_required.
            var anonMedia = await browser.GetAsync("/epub_assets/missing.png");
            Assert.Equal(HttpStatusCode.Unauthorized, anonMedia.StatusCode);
            var noProtocolMedia = await Send(browser, HttpMethod.Get, "/epub_assets/missing.png", session: session,
                configure: req => req.Headers.Remove(AccountSessions.ProtocolHeader));
            Assert.Equal(HttpStatusCode.Conflict, noProtocolMedia.StatusCode);
            Assert.Equal("obsolete_client", (await noProtocolMedia.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

            // Legacy setup and MPV endpoints are blocked at the route gate (403) and return 404 in AuthController defense-in-depth.
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Post, "/api/auth/setup", new { password = Password })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Post, "/api/auth/mpv-token", new { }, session)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Post, "/api/auth/mpv-token/revoke", new { }, session)).StatusCode);

            using (var scope = fixture.Services.CreateScope())
            {
                var controller = new LinguaReadApi.Controllers.AuthController(
                    scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                    scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<LinguaReadApi.Controllers.AuthController>.Instance,
                    scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>(),
                    scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>())
                {
                    ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
                    {
                        HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider }
                    }
                };
                Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await controller.Setup(new LinguaReadApi.Controllers.SetupRequest { Password = Password }));
                Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await controller.CreateMpvToken());
                Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await controller.RevokeMpvTokens());
            }

            // Wrong-mode login is blocked by AccountEndpointGate (403 capability_unavailable).
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Post, "/api/auth/login",
                new { email = "any@example.test", password = Password })).StatusCode);

            // Profile rename (PATCH /api/auth/profiles/me).
            var renamed = await Send(browser, HttpMethod.Patch, "/api/auth/profiles/me",
                new { displayName = "RenamedProfile" }, session);
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.Equal("RenamedProfile", (await renamed.Content.ReadFromJsonAsync<ProfileSummary>())?.DisplayName);

            // Change password revokes current session cleanly.
            Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Post, "/api/auth/change-password",
                new { currentPassword = Password, newPassword = Replacement }, session)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/books", session: session)).StatusCode);

            // Repeated failed password attempts trigger 15m lockout; 6th attempt with right password fails during lockout.
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Post, "/api/auth/profiles/select",
                    new { profileId = profile.Id, password = "wrong-password" })).StatusCode);
            }
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Post, "/api/auth/profiles/select",
                new { profileId = profile.Id, password = Replacement })).StatusCode);
            fixture.Clock.Advance(TimeSpan.FromMinutes(16));
            var unlocked = await Select(browser, profile.Id, Replacement);
            Assert.Equal(profile.Id, unlocked.Status.UserId);

            // Throttling: create-profile perSource = 20 -> 21st request returns 429.
            HttpStatusCode? throttledStatus = null;
            for (var i = 0; i < 21; i++)
            {
                var r = await Send(browser, HttpMethod.Post, "/api/auth/profiles", new { displayName = $"ThrottleP{i}" });
                if (r.StatusCode == (HttpStatusCode)429)
                {
                    throttledStatus = r.StatusCode;
                    break;
                }
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            }
            Assert.Equal((HttpStatusCode)429, throttledStatus);
        }

        // Part 2: TrustedProxy missing X-Forwarded-Proto returns 403 request_boundary with no-store & no-referrer
        using (var proxyFixture = new Fixture(AccountMode.Online, useTrustedProxy: true))
        using (var proxyClient = proxyFixture.Client())
        {
            var blocked = await Send(proxyClient, HttpMethod.Get, "/api/auth/status", configure: req =>
                req.Headers.Add("X-Forwarded-For", "203.0.113.10"));
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Equal("request_boundary", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.True(blocked.Headers.CacheControl?.NoStore == true);
            Assert.True(blocked.Headers.TryGetValues("Referrer-Policy", out var refPolicy) &&
                refPolicy.Contains("no-referrer", StringComparer.Ordinal));
            Assert.True(blocked.Headers.TryGetValues("X-Content-Type-Options", out var nosniff) &&
                nosniff.Contains("nosniff", StringComparer.Ordinal));
        }
    }

    [PostgresStudyFact]
    public async Task HostAccounts_PendingEmailUpgrade_BlocksMutatingCommands_AndProfileRevokeAll()
    {
        // Part 1: SharedLocal host CLI profile retirement, reinstatement, and revoke-all
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await target.StartAsync(target.Configuration("initialize", AccountMode.SharedLocal), new AccountRuntime());
        var hostId = InstallationStartup.ReadRecord(target.RecordFile)!.Id.ToString("D");

        using var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(TimeProvider.System)
            .AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>()
            .AddMemoryCache()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(target.ConnectionString, pg => pg.EnableRetryOnFailure()))
            .BuildServiceProvider();
        var hostConfig = target.Configuration("start", AccountMode.SharedLocal);

        Guid profileId;
        Guid sessionContext;
        using (var fixture = new Fixture(AccountMode.SharedLocal, target.ConnectionString,
            existing: InstallationStartup.ReadRecord(target.RecordFile)))
        using (var browser = fixture.Client())
        {
            var created = await Create(browser, "ManagedProfile", Password);
            profileId = created.Id;
            var signedIn = await Select(browser, profileId, Password);
            sessionContext = signedIn.Context;

            await HostAccounts.RunAsync(services, hostConfig, Directory.GetCurrentDirectory(),
                ["retire-profile", hostId, profileId.ToString("D")]);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/books", session: signedIn)).StatusCode);

            await HostAccounts.RunAsync(services, hostConfig, Directory.GetCurrentDirectory(),
                ["reinstate-profile", hostId, profileId.ToString("D")]);
            var secondSession = await Select(browser, profileId, Password);
            await HostAccounts.RunAsync(services, hostConfig, Directory.GetCurrentDirectory(),
                ["revoke-all", hostId]);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(browser, HttpMethod.Get, "/api/books", session: secondSession)).StatusCode);
            Assert.NotEqual(Guid.Empty, sessionContext);
        }

        // Part 2: Pending online email normalization upgrade prints status and refuses mutating host commands except restore
        await using var target2 = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        var initOnline = target2.Configuration("initialize", AccountMode.Online);
        initOnline["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority);
        await target2.StartAsync(initOnline, new AccountRuntime());
        var onlineId = InstallationStartup.ReadRecord(target2.RecordFile)!.Id.ToString("D");
        await using (var db2 = target2.Context())
        {
            var inst = await db2.AccountInstallations.SingleAsync();
            inst.EmailNormalizationVersion = 0;
            await db2.SaveChangesAsync();
        }
        using var services2 = new ServiceCollection()
            .AddSingleton<TimeProvider>(TimeProvider.System)
            .AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>()
            .AddMemoryCache()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(target2.ConnectionString, pg => pg.EnableRetryOnFailure()))
            .BuildServiceProvider();
        var onlineConfig = target2.Configuration("start", AccountMode.Online);
        onlineConfig["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority);
        onlineConfig["PGDUMP_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGDUMP");

        var originalOut = Console.Out;
        using var capture = new StringWriter();
        Console.SetOut(capture);
        try
        {
            await HostAccounts.RunAsync(services2, onlineConfig, Directory.GetCurrentDirectory(), ["status"]);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
        Assert.Contains("Pending online email normalization upgrade", capture.ToString());

        var err = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HostAccounts.RunAsync(services2, onlineConfig, Directory.GetCurrentDirectory(), ["revoke-all", onlineId]));
        Assert.Contains("email normalization upgrade", err.Message);

        // Read-only backup remains permitted while the email normalization upgrade is pending.
        var backupFile = Path.Combine(Path.GetTempPath(), $"lingua-pending-upgrade-{Guid.NewGuid():N}.backup");
        try
        {
            await HostAccounts.RunAsync(services2, onlineConfig, Directory.GetCurrentDirectory(), ["backup", onlineId, backupFile]);
            Assert.True(File.Exists(backupFile) && new FileInfo(backupFile).Length > 0);
        }
        finally
        {
            if (File.Exists(backupFile)) File.Delete(backupFile);
        }
    }
}
