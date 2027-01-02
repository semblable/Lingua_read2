using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [Fact]
    public async Task Mpv_UsesOnlyCompanionEndpoints_AndRevokeKeepsInitiatingBrowser()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var client = fixture.Client();
        var owner = await Create(client, "Owner", Password);
        var browser = await Select(client, owner.Id, Password);
        var other = await Select(client, owner.Id, Password);
        var issued = await Send(client, HttpMethod.Post, "/api/auth/mpv-token", new { }, browser);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var token = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Task<HttpResponseMessage> Device(string path, HttpMethod? method = null, SignedIn? session = null) =>
            Send(client, method ?? HttpMethod.Get, path, session: session, configure: req =>
            {
                req.Headers.Remove(AccountSessions.ProtocolHeader);
                req.Headers.Add("Authorization", "Bearer " + token);
            });

        Assert.Equal(HttpStatusCode.OK, (await Device("/api/mpv/languages")).StatusCode);
        foreach (var provider in new[] { "wiktionary", "deepl", "azure", "google" })
        {
            var change = await Send(client, HttpMethod.Put, "/api/usersettings",
                new { wordTranslationProvider = provider, autoTranslateOnOpen = true }, browser);
            change.EnsureSuccessStatusCode();
            var languages = await Device("/api/mpv/languages");
            Assert.False((await languages.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoTranslateOnOpen").GetBoolean());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Send(client, HttpMethod.Get, SharedPath, session: browser)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Device("/api/mpv/languages", session: browser)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Device("/api/usersettings")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Device("/api/auth/mpv-token", HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, HttpMethod.Get, "/api/mpv/languages", session: browser)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, HttpMethod.Get, "/api/mpv/languages", configure:
            req => req.Headers.Add("Authorization", "Bearer " + browser.Cookie.Split('=')[1]))).StatusCode);
        var source = new Text { Title = "Private lesson", Content = "term", UserId = owner.Id,
            Language = new Language { Name = "synthetic", Code = "en" }, IsAudioLesson = true };
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Texts.Add(source);
            await db.SaveChangesAsync();
        }
        void SendBearer(HttpRequestMessage req) => req.Headers.Add("Authorization", "Bearer " + token);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(client, HttpMethod.Post, "/api/words",
            new { textId = source.TextId, term = "term", status = 1 }, configure: SendBearer)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(client, HttpMethod.Put, "/api/activity/audiolessonprogress",
            new { textId = source.TextId, currentPosition = 3 }, configure: SendBearer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, HttpMethod.Put, "/api/activity/audiolessonprogress",
            new { textId = source.TextId, currentPosition = 3 }, session: browser)).StatusCode);

        var revoked = await Send(client, HttpMethod.Post, "/api/auth/mpv-token/revoke", new { }, browser);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        var refreshed = browser with { Cookie = Assert.Single(revoked.Headers.GetValues("Set-Cookie")).Split(';')[0] };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Device("/api/mpv/languages")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, HttpMethod.Get, "/api/usersettings", session: other)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(client, HttpMethod.Get, "/api/usersettings", session: browser)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(client, HttpMethod.Get, "/api/usersettings", session: refreshed)).StatusCode);
    }
}
