using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace LinguaReadApi.Tests;

public class SrsCardTranslationsTests
{
    private static AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static SrsController CreateController(
        AppDbContext context,
        Guid userId,
        IStoryGenerationServiceFactory storyFactory) =>
        new(context, storyFactory)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "TestAuth"))
                }
            }
        };

    private static (Guid UserId, int CardId) SeedCard(AppDbContext context, string targetLanguageCode = "PL")
    {
        var userId = Guid.NewGuid();
        context.Languages.Add(new Language { LanguageId = 1, Name = "Portuguese", Code = "pt" });
        context.Words.Add(new Word { WordId = 10, UserId = userId, LanguageId = 1, Term = "velas", Status = 2 });
        context.UserSettings.Add(new UserSettings { UserId = userId, TranslationTargetLanguageCode = targetLanguageCode });
        var card = new SrsCardReview
        {
            WordId = 10,
            UserId = userId,
            NextReviewAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow.AddDays(-1)
        };
        context.SrsCardReviews.Add(card);
        context.SaveChanges();
        return (userId, card.SrsCardReviewId);
    }

    [Fact]
    public async Task GenerateCardTranslations_ReturnsParsedDistinctSuggestions_AndPassesContextAndTargetLang()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context, "PL");

        string? capturedPrompt = null;
        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, int>((prompt, _) => capturedPrompt = prompt)
            .ReturnsAsync("[\"1. świeczki\", \"żagle\", \"ŚWIECZKI\", \"czuwanie\", \"warta\", \"extra\"]");

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var controller = CreateController(context, userId, factory.Object);
        var result = await controller.GenerateCardTranslations(
            cardId,
            new SrsCardTranslationGenerationDto("Acendi as velas na sala."));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsType<List<string>>(ok.Value);
        Assert.Equal(new[] { "świeczki", "żagle", "czuwanie", "warta" }, items);
        Assert.NotNull(capturedPrompt);
        Assert.Contains("\"targetLanguageCode\":\"PL\"", capturedPrompt);
        Assert.Contains("Acendi as velas na sala.", capturedPrompt);
    }

    [Theory]
    [InlineData("Acendi as velas.", "[1]", "candles")]
    [InlineData("O barco abriu as velas.", "```json\n[2]\n```", "sails")]
    [InlineData("Vi as velas.", "[]", null)]
    public async Task GenerateCardTranslations_SelectsOnlyAnOfferedSenseOrReturnsNoMatch(
        string sentence, string providerResponse, string? expected)
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context, "EN");
        string? capturedPrompt = null;
        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, int>((prompt, _) => capturedPrompt = prompt)
            .ReturnsAsync(providerResponse);
        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var result = await CreateController(context, userId, factory.Object).GenerateCardTranslations(
            cardId, new SrsCardTranslationGenerationDto(sentence, [new("candles", "Noun"), new("sails", "Noun")]));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsType<List<string>>(ok.Value);
        if (expected == null) Assert.Empty(items);
        else Assert.Equal(expected, Assert.Single(items));
        Assert.NotNull(capturedPrompt);
        Assert.Contains(sentence, capturedPrompt);
        Assert.Contains("\"text\":\"sails\",\"partOfSpeech\":\"Noun\"", capturedPrompt);
    }

    [Theory]
    [InlineData("[0]")]
    [InlineData("[3]")]
    [InlineData("[1,2]")]
    [InlineData("[[1],[2]]")]
    [InlineData("[2] or [1]")]
    [InlineData("{\"choices\":[2]}")]
    [InlineData("[\"a meaning outside the dictionary\"]")]
    public async Task GenerateCardTranslations_RejectsInvalidDictionarySelection(string providerResponse)
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context, "EN");
        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(providerResponse);
        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var result = await CreateController(context, userId, factory.Object).GenerateCardTranslations(cardId,
            new SrsCardTranslationGenerationDto("O barco abriu as velas.", [new("candles", "Noun"), new("sails", "Noun")]));

        Assert.Equal(502, Assert.IsType<ObjectResult>(result.Result).StatusCode);
    }

    [Fact]
    public async Task GenerateCardTranslations_ParsesFencedOrObjectJsonFallback()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context, "EN");

        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync("Here you go:\n```json\n[{\"translation\": \"candles\"}, {\"gloss\": \"sails\"}, {\"sense\": \"vigil\"}]\n```");

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var controller = CreateController(context, userId, factory.Object);
        var result = await controller.GenerateCardTranslations(cardId);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsType<List<string>>(ok.Value);
        Assert.Equal(new[] { "candles", "sails", "vigil" }, items);
    }

    [Fact]
    public async Task GenerateCardTranslations_ReturnsBadRequestWhenAiNotConfigured()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context);

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId))
            .ThrowsAsync(new TranslationProviderNotConfiguredException("Configure an AI provider in Settings."));

        var controller = CreateController(context, userId, factory.Object);
        var result = await controller.GenerateCardTranslations(cardId);

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task GenerateCardTranslations_Returns429OnRateLimit_And502OnUnusableReply()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context);

        var service = new Mock<IStoryGenerationService>();
        service.SetupSequence(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync("Story generation error: TooManyRequests")
            .ReturnsAsync("not json at all");

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var controller = CreateController(context, userId, factory.Object);

        var rateLimited = await controller.GenerateCardTranslations(cardId);
        var status429 = Assert.IsType<ObjectResult>(rateLimited.Result);
        Assert.Equal(429, status429.StatusCode);

        var badGateway = await controller.GenerateCardTranslations(cardId);
        var status502 = Assert.IsType<ObjectResult>(badGateway.Result);
        Assert.Equal(502, status502.StatusCode);
    }

    [Fact]
    public async Task GenerateCardTranslations_ReturnsNotFoundForMissingOrOtherUsersCard()
    {
        using var context = CreateContext();
        var (_, cardId) = SeedCard(context);
        var otherUserId = Guid.NewGuid();
        var factory = new Mock<IStoryGenerationServiceFactory>();

        var controller = CreateController(context, otherUserId, factory.Object);

        Assert.IsType<NotFoundResult>((await controller.GenerateCardTranslations(cardId)).Result);
        Assert.IsType<NotFoundResult>((await controller.GenerateCardTranslations(99999)).Result);
    }

    [Fact]
    public async Task GenerateCardTranslations_ErrorPrefixContainingJsonArray_ReturnsErrorNot200()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context);

        var service = new Mock<IStoryGenerationService>();
        service.SetupSequence(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync("Story generation error: BadRequest (allowed values: [\"low\", \"medium\"])")
            .ReturnsAsync("Story generation failed: TooManyRequests ({\"errors\": [\"Rate limit\"]})");

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var controller = CreateController(context, userId, factory.Object);

        var badGateway = await controller.GenerateCardTranslations(cardId);
        Assert.Equal(502, Assert.IsType<ObjectResult>(badGateway.Result).StatusCode);

        var rateLimited = await controller.GenerateCardTranslations(cardId);
        Assert.Equal(429, Assert.IsType<ObjectResult>(rateLimited.Result).StatusCode);
    }

    [Fact]
    public async Task GenerateCardTranslations_ParsesArrayWithBracketedCommentary_AndCollapsesWhitespace()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context, " ");

        string? capturedPrompt = null;
        var service = new Mock<IStoryGenerationService>();
        service.Setup(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, int>((prompt, _) => capturedPrompt = prompt)
            .ReturnsAsync("Translations for [velas]: [\"candles\\n  (wax)\", \"sails\"] (note: [nautical])");

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var controller = CreateController(context, userId, factory.Object);
        var longContext = new string('x', 1200);
        var result = await controller.GenerateCardTranslations(cardId, new SrsCardTranslationGenerationDto(longContext));

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsType<List<string>>(ok.Value);
        Assert.Equal(new[] { "candles (wax)", "sails" }, items);
        Assert.NotNull(capturedPrompt);
        Assert.Contains("\"targetLanguageCode\":\"EN\"", capturedPrompt);
        Assert.DoesNotContain(new string('x', 1001), capturedPrompt);
    }

    [Fact]
    public async Task GenerateCardTranslations_ExtractsArrayAfterProseQuotesUnclosedBracketAndSingleLineFence()
    {
        using var context = CreateContext();
        var (userId, cardId) = SeedCard(context, "EN");

        var tooLong = new string('a', 121);
        var service = new Mock<IStoryGenerationService>();
        service.SetupSequence(s => s.GenerateStoryAsync(It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync("Here are translations for 5\" pipe:\n[\"pipe\", \"tube\"]")
            .ReturnsAsync("[Note: Portuguese\n[\"candles\", \"sails\"]")
            .ReturnsAsync($"```[\"{tooLong}\", \"candles\", \"wax\"]```\nThose are the most common senses.");

        var factory = new Mock<IStoryGenerationServiceFactory>();
        factory.Setup(f => f.GetServiceForUserAsync(userId)).ReturnsAsync(service.Object);

        var controller = CreateController(context, userId, factory.Object);

        var proseQuotes = Assert.IsType<OkObjectResult>((await controller.GenerateCardTranslations(cardId)).Result);
        Assert.Equal(new[] { "pipe", "tube" }, Assert.IsType<List<string>>(proseQuotes.Value));

        var unclosedBracket = Assert.IsType<OkObjectResult>((await controller.GenerateCardTranslations(cardId)).Result);
        Assert.Equal(new[] { "candles", "sails" }, Assert.IsType<List<string>>(unclosedBracket.Value));

        var singleLineFence = Assert.IsType<OkObjectResult>((await controller.GenerateCardTranslations(cardId)).Result);
        Assert.Equal(new[] { "candles", "wax" }, Assert.IsType<List<string>>(singleLineFence.Value));
    }

    [Fact]
    public void ParseTranslationSuggestions_SkipsInvalidUnicodeWithoutDroppingUsableSuggestions()
    {
        var result = SrsController.ParseTranslationSuggestions(
            """["\uD800", {"translation":"\uD800", "\uD800":"noise", "gloss":"sails"}, "wax"]""");

        Assert.Equal(new[] { "sails", "wax" }, result);
    }
}
