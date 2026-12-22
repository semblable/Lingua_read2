using System.Net;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

public class AccountWordProviderTests
{
    [Theory]
    [InlineData("deepl", "account-fake-key:fx", "api-free.deepl.com", "Authorization", "DeepL-Auth-Key account-fake-key:fx")]
    [InlineData("deepl", "account-fake-key", "api.deepl.com", "Authorization", "DeepL-Auth-Key account-fake-key")]
    [InlineData("azure", "account-fake-key", "api.cognitive.microsofttranslator.com", "Ocp-Apim-Subscription-Key", "account-fake-key")]
    [InlineData("google", "account-fake-key", "translation.googleapis.com", "X-goog-api-key", "account-fake-key")]
    [InlineData("wiktionary", "account-fake-key", "en.wiktionary.org", "Authorization", "Bearer account-fake-key")]
    public async Task AccountTranslation_UsesOnlyTheActiveAccountsKeyAndPublicEndpoint(
        string provider, string key, string publicHost, string keyHeader, string expectedHeader)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var noKeyId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        db.UserSettings.AddRange(
            new UserSettings { UserId = noKeyId, WordTranslationProvider = provider },
            new UserSettings
            {
                UserId = accountId, WordTranslationProvider = provider, DeepLApiKey = key,
                AzureTranslatorKey = key, GoogleTranslateApiKey = key, WiktionaryAccessToken = key
            });
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DeepL:ApiKey"] = "host-fake-key",
            ["DeepL:TranslateUrl"] = "http://host.invalid/translate",
            ["Azure:Translator:Key"] = "host-fake-key",
            ["Azure:Translator:Region"] = "host-fake-region",
            ["Azure:Translator:Endpoint"] = "http://host.invalid",
            ["Google:Translate:ApiKey"] = "host-fake-key",
            ["Google:Translate:Endpoint"] = "http://host.invalid",
            ["Wiktionary:AccessToken"] = "host-fake-key",
            ["Wiktionary:BaseUrl"] = "http://host.invalid"
        }).Build();
        var runtime = new AccountRuntime { Mode = AccountMode.Online };
        using var providerHandler = new RecordingHandler(keyHeader);
        using var unusedClient = new HttpClient(new RecordingHandler(keyHeader));
        var clients = new PublicProviderClientFactory(providerHandler);
        var factory = new WordTranslationServiceFactory(
            new DeepLTranslationService(unusedClient, config, NullLogger<DeepLTranslationService>.Instance, Mock.Of<ILanguageService>(), runtime, clients),
            new WiktionaryTranslationService(unusedClient, config, NullLogger<WiktionaryTranslationService>.Instance, runtime, clients),
            new AzureTranslationService(unusedClient, config, NullLogger<AzureTranslationService>.Instance, runtime, clients),
            new GoogleTranslationService(unusedClient, config, NullLogger<GoogleTranslationService>.Instance, runtime, clients),
            db, runtime);

        var activeService = await factory.GetServiceForUserAsync(accountId);
        await activeService.TranslateTextAsync("house", null, "DE");
        var activeRequest = Assert.Single(providerHandler.Requests);
        Assert.Equal(publicHost, activeRequest.Host);
        Assert.Equal(expectedHeader, activeRequest.Key);
        Assert.Null(activeRequest.Region);

        var noKeyService = await factory.GetServiceForUserAsync(noKeyId);
        if (provider == "wiktionary")
        {
            await noKeyService.TranslateTextAsync("house", null, "DE");
            Assert.Equal((publicHost, null, null), providerHandler.Requests.Last());
        }
        else
        {
            await Assert.ThrowsAsync<TranslationProviderNotConfiguredException>(
                () => noKeyService.TranslateTextAsync("house", null, "DE"));
            Assert.Single(providerHandler.Requests);
        }
    }

    private sealed class PublicProviderClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("AiProvider", name);
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class RecordingHandler(string keyHeader) : HttpMessageHandler
    {
        public List<(string Host, string? Key, string? Region)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.TryGetValues(keyHeader, out var keys);
            request.Headers.TryGetValues("Ocp-Apim-Subscription-Region", out var regions);
            Requests.Add((request.RequestUri!.Host, keys?.Single(), regions?.Single()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
