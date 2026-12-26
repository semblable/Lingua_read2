using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [Fact]
    public async Task MpvSession_UsesAccountImportLimitsAndOnlyResyncsMpvAudio()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var client = fixture.Client();
        var owner = await Create(client, "Subtitle reader", null);
        var other = await Create(client, "Other subtitle reader", null);
        var browser = await Select(client, owner.Id);
        using var issued = await Send(client, HttpMethod.Post, "/api/auth/mpv-token", new { }, browser);
        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        var token = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();

        Task<HttpResponseMessage> Device(string route, object body) =>
            Send(client, HttpMethod.Post, "/api/mpv/" + route, body, configure: req =>
            {
                req.Headers.Remove(AccountSessions.ProtocolHeader);
                req.Headers.Add("Authorization", "Bearer " + token);
            });

        const string title = "Episode";
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var language = new Language { Name = "English", Code = "en", WordCharacters = Language.LatinWordCharacters };
        var otherLanguage = new Language { Name = "Spanish", Code = "es" };
        var folder = new Folder { Name = "mpv", UserId = owner.Id };
        var otherFolder = new Folder { Name = "mpv", UserId = other.Id };
        var ordinaryText = new Text { Title = title, Content = "ordinary", Tag = "mpv", Language = language,
            Folder = folder, UserId = owner.Id };
        var uploadedAudio = new Text { Title = title, Content = "uploaded", IsAudioLesson = true, Language = language,
            Folder = folder, UserId = owner.Id };
        var otherTranscript = new Text { Title = title, Content = "private", IsAudioLesson = true, Tag = "mpv",
            Language = language, Folder = otherFolder, UserId = other.Id };
        db.Languages.Add(otherLanguage);
        db.Texts.AddRange(ordinaryText, uploadedAudio, otherTranscript);
        await db.SaveChangesAsync();

        object Session(params string[] cues) => new
        {
            languageId = language.LanguageId,
            title,
            cues = cues.Select(text => new { startSeconds = 1, endSeconds = 2, text }).ToArray()
        };

        var slots = fixture.Services.GetRequiredService<StudyImportSlots>();
        Assert.True(slots.TryEnter(owner.Id));
        try
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, (await Device("session", Session("Hello."))).StatusCode);
        }
        finally
        {
            slots.Leave(owner.Id);
        }

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await Device("session", Session(new string('é', 16_385)))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await Device("session", Session(Enumerable.Repeat(new string('a', 32_768), 129).ToArray()))).StatusCode);

        using var created = await Device("session", Session("Hello."));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var textId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("textId").GetInt32();
        Assert.DoesNotContain(textId, new[] { ordinaryText.TextId, uploadedAudio.TextId, otherTranscript.TextId });
        using var synced = await Device("session", Session("Hello again."));
        Assert.Equal(HttpStatusCode.OK, synced.StatusCode);
        Assert.Equal(textId, (await synced.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("textId").GetInt32());

        var stored = await db.Texts.AsNoTracking().ToDictionaryAsync(t => t.TextId, t => t.Content);
        Assert.Equal("ordinary", stored[ordinaryText.TextId]);
        Assert.Equal("uploaded", stored[uploadedAudio.TextId]);
        Assert.Equal("private", stored[otherTranscript.TextId]);
        Assert.Equal("Hello again.", stored[textId]);

        foreach (var invalidTextId in new[] { ordinaryText.TextId, uploadedAudio.TextId, otherTranscript.TextId })
        {
            Assert.Equal(HttpStatusCode.NotFound,
                (await Device("auto-translate", new { textId = invalidTextId })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await Device("lookup", new { textId = invalidTextId, languageId = language.LanguageId, term = "hello" })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound,
            (await Device("lookup", new { textId, languageId = otherLanguage.LanguageId, term = "hello" })).StatusCode);
        using var skipped = await Device("auto-translate", new { textId });
        Assert.Equal(HttpStatusCode.OK, skipped.StatusCode);
        Assert.True((await skipped.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("skipped").GetBoolean());

        var quotaContent = new string('a', 1_000_000);
        db.Texts.AddRange(Enumerable.Range(0, 100).Select(index => new Text
        {
            Title = $"Quota filler {index}",
            Content = quotaContent,
            LanguageId = language.LanguageId,
            UserId = owner.Id
        }));
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await Device("session", Session("Hello again!"))).StatusCode);
    }

    [Fact]
    public async Task MpvAutoTranslate_CapsProviderBatchForAccountDevices()
    {
        using var fixture = new Fixture(AccountMode.SharedLocal);
        using var client = fixture.Client();
        var owner = await Create(client, "Subtitle translator", null);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var terms = Enumerable.Range(0, 201)
            .Select(index => $"term{(char)('a' + index / 26)}{(char)('a' + index % 26)}")
            .ToArray();
        var text = new Text
        {
            Title = "Episode",
            Content = string.Join(' ', terms),
            IsAudioLesson = true,
            Tag = "mpv",
            Language = new Language { Name = "English", Code = "en", WordCharacters = Language.LatinWordCharacters },
            UserId = owner.Id
        };
        db.Texts.Add(text);
        await db.SaveChangesAsync();

        var provider = new Mock<ITranslationService>(MockBehavior.Strict);
        provider.Setup(p => p.TranslateBatchAsync(It.Is<List<string>>(batch => batch.SequenceEqual(terms.Take(200))), "EN", "en"))
            .ReturnsAsync(new Dictionary<string, string>()).Verifiable();
        var factory = new Mock<IWordTranslationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(owner.Id)).ReturnsAsync(provider.Object);
        var controller = new MpvController(db, factory.Object, Mock.Of<ITranslationServiceFactory>(), NullLogger<MpvController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, owner.Id.ToString("D")),
                        new Claim("scope", "mpv")
                    }, AccountSessions.Scheme))
                }
            }
        };

        var translated = await controller.AutoTranslate(new MpvAutoTranslateRequestDto { TextId = text.TextId, Force = true }, default);
        var result = Assert.IsType<OkObjectResult>(translated.Result);
        Assert.True(Assert.IsType<MpvAutoTranslateResponseDto>(result.Value).Capped);
        provider.Verify();

        var throttles = new AccountThrottles(TimeProvider.System);
        var throttledController = new MpvController(db, factory.Object, Mock.Of<ITranslationServiceFactory>(),
            NullLogger<MpvController>.Instance, throttles)
        {
            ControllerContext = controller.ControllerContext
        };
        for (var i = 0; i < 30; i++)
        {
            var ok = await throttledController.AutoTranslate(new MpvAutoTranslateRequestDto { TextId = text.TextId, Force = true }, default);
            Assert.IsType<OkObjectResult>(ok.Result);
        }
        var limited = await throttledController.AutoTranslate(new MpvAutoTranslateRequestDto { TextId = text.TextId, Force = true }, default);
        var tooMany = Assert.IsType<ObjectResult>(limited.Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, tooMany.StatusCode);
    }
}
