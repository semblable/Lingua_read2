using System.Net;
using System.Net.Http.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    private const string SharedPath = "/api/accounts/shared-deepl";
    private const string OperatorKey = "synthetic-operator:fx";

    [Fact]
    public async Task SharedDeepL_OnlinePolicyAndCounters() => await CheckSharing(null);

    [PostgresStudyFact]
    public async Task SharedDeepL_ConcurrentPoolReservations()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await using var db = target.Context();
        await db.Database.MigrateAsync();
        await CheckSharing(target.ConnectionString);
    }

    private static async Task CheckSharing(string? connection)
    {
        using var handler = new QuotaHandler();
        using var fixture = new Fixture(AccountMode.Online, connection, providerHandler: handler);
        using var browser = fixture.Client();
        var (owner, learner) = await EnrollOnlineAccountsAsync(fixture, browser);
        var other = await EnrollOnlineLearnerAsync(fixture, browser, owner, "other@example.test");
        async Task<SharedDeepLStatus> Status(SignedIn account)
        {
            var response = await Send(browser, HttpMethod.Get, SharedPath, session: account);
            response.EnsureSuccessStatusCode();
            Assert.DoesNotContain(OperatorKey, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<SharedDeepLStatus>())!;
        }
        async Task<HttpStatusCode> Save(SignedIn account, bool enabled, int per, int all) =>
            (await Send(browser, HttpMethod.Put, SharedPath, new SharedDeepLPolicy(enabled, per, all), account)).StatusCode;

        Assert.Equal(new SharedDeepLStatus(false, 50000, 0, false, 250000), await Status(owner));
        Assert.Equal(HttpStatusCode.Forbidden, await Save(learner, true, 1, 2));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(owner, true, 2, 3));
        Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/usersettings",
            new { deepLApiKey = OperatorKey }, owner)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, await Save(owner, true, 0, 3));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(owner, true, 4, 3));

        async Task<bool> Lookup(SignedIn user, string text, bool batch = false)
        {
            using var scope = fixture.Services.CreateScope();
            var factory = scope.ServiceProvider.GetRequiredService<IWordTranslationServiceFactory>();
            var service = await factory.GetServiceForUserAsync(user.Status.UserId!.Value);
            try
            {
                if (batch) await service.TranslateBatchAsync([text], "EN");
                else await service.TranslateTextAsync(text, null, "EN", "private context");
                return true;
            }
            catch (TranslationProviderNotConfiguredException) { return false; }
        }

        Assert.False(await Lookup(learner, "a"));
        Assert.Equal(HttpStatusCode.OK, await Save(owner, true, 2, 3));
        Assert.False(await Lookup(learner, "a", batch: true));
        Assert.False(await Lookup(learner, "a\nb"));
        var translated = await Send(browser, HttpMethod.Post, "/api/translation", new
        {
            text = "𠮷a", sourceLanguageCode = "JA", targetLanguageCode = "EN", sentenceContext = "private context"
        }, learner);
        translated.EnsureSuccessStatusCode();
        var body = await translated.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("lucky", body.GetProperty("translatedText").GetString());
        Assert.False(await Lookup(learner, "a"));
        Assert.Equal(new SharedDeepLStatus(true, 2, 2, true, null), await Status(learner));
        Assert.Equal(0, (await Status(other)).Used);
        Assert.Equal(2, (await Status(owner)).Used);
        Assert.Equal(HttpStatusCode.OK, await Save(owner, false, 2, 3));
        Assert.False(await Lookup(other, "a"));
        Assert.Equal(HttpStatusCode.OK, await Save(owner, true, 2, 3));
        Assert.False(await Lookup(other, "ab"));
        Assert.True(await Lookup(other, "a"));
        Assert.False(await Lookup(other, "a"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal("DeepL-Auth-Key " + OperatorKey, r.Key);
            Assert.DoesNotContain("context", r.Body);
        });

        fixture.Clock.Advance(TimeSpan.FromDays(32));
        if (connection != null)
        {
            var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Lookup(i % 2 == 0 ? learner : other, "a")));
            Assert.Equal(3, attempts.Count(x => x));
            Assert.Equal(5, handler.Requests.Count);
        }
        else
        {
            Assert.True(await Lookup(learner, "ab"));
            var signedIn = await Login(browser, "learner@example.test", Password);
            Assert.Equal(HttpStatusCode.OK, (await Send(browser, HttpMethod.Put, "/api/usersettings",
                new { deepLApiKey = "personal" }, signedIn)).StatusCode);
            Assert.True(await Lookup(signedIn, "abc"));
            Assert.Equal("DeepL-Auth-Key personal", handler.Requests.Last().Key);
            Assert.Equal(2, (await Status(signedIn)).Used);
        }
    }

    private sealed class QuotaHandler : HttpMessageHandler
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Key, string Body)> Requests { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var key = request.Headers.GetValues("Authorization").Single();
            var body = await request.Content!.ReadAsStringAsync(ct);
            Requests.Enqueue((key, body));
            if (body.Contains("source_lang=JA"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { translations = new[] { new { text = "lucky" } } })
                };
            return new HttpResponseMessage(key.Contains(OperatorKey) ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Forbidden);
        }
    }
}
