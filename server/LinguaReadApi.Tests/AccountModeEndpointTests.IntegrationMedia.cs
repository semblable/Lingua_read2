using System.Net;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [Fact]
    public async Task Online_CustomEndpointIsOperatorOnlyAndChangingHostDiscardsTheOldSecret()
    {
        using var fixture = new Fixture(AccountMode.Online);
        using var client = fixture.Client();
        var (owner, learner) = await EnrollOnlineAccountsAsync(fixture, client);
        var config = new
        {
            aiProvider = "custom",
            aiProviders = new { custom = new { model = "personal", baseUrl = "https://first.example.test/v1" } },
            aiApiKeys = new { custom = "synthetic-only" }
        };
        var first = await Send(client, HttpMethod.Put, "/api/usersettings", config, owner);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.DoesNotContain("synthetic-only", await first.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, HttpMethod.Put, "/api/usersettings", config, learner)).StatusCode);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = await Services.Ai.AiProviderResolver.ResolveActiveAsync(db, owner.Status.UserId!.Value, accountScoped: true);
        Assert.True(connection.AccountScoped);
        Assert.Equal("synthetic-only", connection.ApiKey);
        var changed = new { aiProviders = new { custom = new { baseUrl = "https://next.example.test/v1" } } };
        Assert.Equal(HttpStatusCode.OK, (await Send(client, HttpMethod.Put, "/api/usersettings", changed, owner)).StatusCode);
        db.ChangeTracker.Clear();
        var next = await Services.Ai.AiProviderResolver.ResolveActiveAsync(db, owner.Status.UserId.Value, accountScoped: true);
        Assert.Equal("https://next.example.test/v1", next.BaseUrl);
        Assert.Null(next.ApiKey);
        var catalog = await Send(client, HttpMethod.Get, "/api/aiproviders", session: learner);
        Assert.DoesNotContain("custom", await catalog.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task IntegrationMedia_OnlyServesCommittedNewsAndCoversToTheirOwner()
    {
        var root = Directory.CreateTempSubdirectory("lingua-integration-media-");
        try
        {
            using var fixture = new Fixture(AccountMode.SharedLocal, webRootPath: root.FullName);
            using var client = fixture.Client();
            var reader = await Create(client, "Owner", Password);
            var peer = await Create(client, "Peer", Password);
            var first = await Select(client, reader.Id, Password);
            var second = await Select(client, peer.Id, Password);
            var cover = $"hardcover-covers/{reader.Id:N}/cover.jpg";
            var photo = $"epub_assets/{reader.Id:D}/news/405.jpg";
            var paths = new[] { cover, photo };
            foreach (var path in paths)
            {
                var full = Path.Combine(root.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllBytesAsync(full, [1, 2, 3]);
                Assert.Equal(HttpStatusCode.NotFound, (await Send(client, HttpMethod.Get, "/" + path, session: first)).StatusCode);
            }
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var language = new Language { Name = "Synthetic", Code = "en" };
                db.Books.Add(new Book { Title = "Cover", UserId = reader.Id, Language = language, CoverImagePath = cover });
                db.Texts.Add(new Text { TextId = 405, Title = "Article", Content = "Body", UserId = reader.Id,
                    Language = language, ImagePath = photo });
                await db.SaveChangesAsync();
            }
            foreach (var path in paths)
            {
                using var media = await Send(client, HttpMethod.Get, "/" + path, session: first);
                Assert.Equal(HttpStatusCode.OK, media.StatusCode);
                Assert.True(media.Headers.CacheControl?.NoStore == true);
                Assert.Equal(HttpStatusCode.NotFound, (await Send(client, HttpMethod.Get, "/" + path, session: second)).StatusCode);
                Assert.Equal(HttpStatusCode.Conflict, (await Send(client, HttpMethod.Get, "/" + path,
                    session: first with { Context = second.Context })).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/" + path)).StatusCode);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
