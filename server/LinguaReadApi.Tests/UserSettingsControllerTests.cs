using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Ai;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

public class UserSettingsControllerTests
{
    [Fact]
    public async Task AccountProviderKeysAreEncryptedWriteOnlyAndScopedToTheProfile()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var accountId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await using var db = new AppDbContext(dbOptions, new EphemeralDataProtectionProvider());
        await db.Database.EnsureCreatedAsync();
        db.Users.AddRange(
            new User { Id = accountId, UserName = "account" },
            new User { Id = otherId, UserName = "other" });
        db.UserSettings.AddRange(new UserSettings { UserId = accountId }, new UserSettings { UserId = otherId });
        await db.SaveChangesAsync();

        UserSettingsController AccountController(Guid userId)
        {
            var controller = CreateController(db, userId);
            controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], AccountSessions.Scheme));
            return controller;
        }

        var account = AccountController(accountId);
        var update = await account.UpdateUserSettings(new UpdateUserSettingsDto
        {
            DeepLApiKey = "account-fake-deepL-key",
            AiProvider = "deepseek",
            AiApiKeys = new() { ["deepseek"] = "account-fake-ai-key" }
        });
        var updateJson = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(update.Result).Value);
        Assert.Contains("\"hasDeepLApiKey\":true", updateJson);
        Assert.Contains("\"aiProvidersWithApiKey\":[\"deepseek\"]", updateJson);
        Assert.DoesNotContain("account-fake-", updateJson);

        var other = await AccountController(otherId).GetUserSettings();
        var otherJson = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(other.Result).Value);
        Assert.Contains("\"hasDeepLApiKey\":false", otherJson);
        Assert.Contains("\"aiProvidersWithApiKey\":[]", otherJson);

        await using var raw = new AppDbContext(dbOptions);
        var storedDeepL = await raw.UserSettings.Where(s => s.UserId == accountId).Select(s => s.DeepLApiKey).SingleAsync();
        var storedAi = await raw.UserAiProviders.Where(p => p.UserId == accountId).Select(p => p.ApiKey).SingleAsync();
        Assert.StartsWith(UserSettingsSecretProtector.DataProtectionPayloadPrefix, storedDeepL);
        Assert.StartsWith(UserSettingsSecretProtector.DataProtectionPayloadPrefix, storedAi);

        var invalid = await account.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new() { ["deepseek"] = new AiProviderConfigDto { BaseUrl = "http://host.invalid" } }
        });
        Assert.IsType<BadRequestObjectResult>(invalid.Result);
        var cleared = await account.UpdateUserSettings(new UpdateUserSettingsDto
        {
            DeepLApiKey = "", AiApiKeys = new() { ["deepseek"] = "" }
        });
        var clearedJson = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(cleared.Result).Value);
        Assert.Contains("\"hasDeepLApiKey\":false", clearedJson);
        Assert.Contains("\"aiProvidersWithApiKey\":[]", clearedJson);
    }

    [Fact]
    public async Task GetUserSettings_FirstCall_CreatesRowWithDefaults()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        var result = await controller.GetUserSettings();

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal("light", dto.Theme);
        Assert.Equal("default", dto.TextFont);
        Assert.Equal(19, dto.TextSize);
        Assert.Equal(680, dto.ReaderContentWidth);
        Assert.False(dto.ReaderParagraphIndent);
        Assert.Equal("left", dto.ReaderTextAlignment);
        Assert.Equal("balanced", dto.ReadingDensity);
        Assert.Equal(1.75, dto.LineSpacing);
        Assert.Equal(1.0, dto.ParagraphSpacing);
        Assert.Equal(5, dto.AutoTranslateWordStatus);
        Assert.True(dto.ReaderCharacterShortcutsEnabled);
        Assert.False(dto.ReaderStatusMarkersEnabled);
        Assert.True(dto.SrsAutoCaptureExampleSentence);
        Assert.Equal(SrsExampleSentenceDisplay.Front, dto.SrsExampleSentenceDisplay);
        Assert.Equal("google", dto.AiProvider);
        Assert.Empty(dto.AiProviders);
        Assert.Empty(dto.AiProvidersWithApiKey);

        Assert.Equal(1, await context.UserSettings.CountAsync());
        var row = await context.UserSettings.SingleAsync();
        Assert.Equal(userId, row.UserId);
        Assert.False(row.AutoMoveFinishedLessons);
        Assert.Equal(85, row.LeftPanelWidth);
        Assert.True(row.ReaderCharacterShortcutsEnabled);
        Assert.False(row.ReaderStatusMarkersEnabled);
    }

    [Fact]
    public async Task GetUserSettings_SecondCall_DoesNotCreateDuplicateRow()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        await controller.GetUserSettings();
        await controller.GetUserSettings();

        Assert.Equal(1, await context.UserSettings.CountAsync());
    }

    [Fact]
    public async Task UpdateUserSettings_PersistsRepresentativeFields()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        var update = new UpdateUserSettingsDto
        {
            Theme = "dark",
            TextSize = 20,
            AiProvider = "openrouter",
            AiProviders = new() { ["openrouter"] = new AiProviderConfigDto { Model = "anthropic/claude-3-haiku" } },
            AutoTranslateWords = false,
            AutoTranslateOnOpen = true,
            PauseOnWordClick = true,
            LineSpacing = 1.75,
            ParagraphSpacing = 1.6,
            AutoTranslateWordStatus = 1,
            LeftPanelWidth = 72
        };

        var result = await controller.UpdateUserSettings(update);

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal("dark", dto.Theme);
        Assert.Equal(20, dto.TextSize);
        Assert.Equal("openrouter", dto.AiProvider);
        Assert.Equal("anthropic/claude-3-haiku", dto.AiProviders["openrouter"].Model);
        Assert.False(dto.AutoTranslateWords);
        Assert.True(dto.AutoTranslateOnOpen);
        Assert.True(dto.PauseOnWordClick);
        Assert.Equal(1.75, dto.LineSpacing);
        Assert.Equal(1.6, dto.ParagraphSpacing);
        Assert.Equal(1, dto.AutoTranslateWordStatus);
        Assert.Equal(72, dto.LeftPanelWidth);

        var row = await context.UserSettings.SingleAsync();
        Assert.Equal("dark", row.Theme);
        Assert.Equal("openrouter", row.AiProvider);
        Assert.True(row.AutoTranslateOnOpen);
        Assert.Equal(1.75, row.LineSpacing);
        Assert.Equal(1.6, row.ParagraphSpacing);
        Assert.Equal(1, row.AutoTranslateWordStatus);
        Assert.Equal(72, row.LeftPanelWidth);
    }

    [Fact]
    public async Task UpdateUserSettings_PatchWithoutParagraphSpacing_KeepsTheStoredValue()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { ParagraphSpacing = 0.6 });

        // The reader sends one setting at a time; a later patch must not reset this one.
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto { LeftPanelWidth = 60 });

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal(0.6, dto.ParagraphSpacing);
        Assert.Equal(0.6, (await context.UserSettings.SingleAsync()).ParagraphSpacing);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("custom")]
    [InlineData("an invalid name that exceeds the length limit")]
    public void RejectsUnknownReaderFonts(string key)
    {
        var dto = new UpdateUserSettingsDto { TextFont = key };
        Assert.False(Validator.TryValidateObject(dto, new ValidationContext(dto), null, true));
    }

    [Fact]
    public void BackupReaderBoundsMatchSettings()
    {
        foreach (var row in new UserSettings[] { new() { TextSize = -1 }, new() { ReaderContentWidth = 1 },
            new() { LeftPanelWidth = 110 }, new() { Theme = new string('a', 33) }, new() { TextFont = new string('a', 33) } })
            Assert.False(Validator.TryValidateObject(row, new ValidationContext(row), null, true));
    }

    [Theory]
    [InlineData("justify", false, 620)]
    [InlineData("left", true, 1543)]
    [InlineData("left", true, 0)]
    public async Task ReaderSettings_SurviveUnrelatedPatchesAndReload(string alignment, bool indent, int width)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            TextFont = " EB-Garamond ",
            ReaderTextAlignment = alignment,
            ReaderParagraphIndent = indent,
            ReaderContentWidth = width,
            ReadingDensity = "compact",
            ReadingUiMode = "modern",
            LineSpacing = 1.75,
            ParagraphSpacing = 1.6
        });
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { TextSize = 20 });
        context.ChangeTracker.Clear();

        var reloaded = (await CreateController(context, userId).GetUserSettings()).Value!;
        Assert.Equal("eb-garamond", reloaded.TextFont);
        Assert.Equal(alignment, reloaded.ReaderTextAlignment);
        Assert.Equal(indent, reloaded.ReaderParagraphIndent);
        Assert.Equal(width, reloaded.ReaderContentWidth);
        Assert.Equal("compact", reloaded.ReadingDensity);
        Assert.Equal("modern", reloaded.ReadingUiMode);
        Assert.Equal(1.75, reloaded.LineSpacing);
        Assert.Equal(1.6, reloaded.ParagraphSpacing);
        Assert.Equal(20, reloaded.TextSize);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(519, false)]
    [InlineData(520, true)]
    [InlineData(1543, true)]
    [InlineData(2560, true)]
    [InlineData(2561, false)]
    public void ReaderWidth_ValidatesUpdateRequest(int? width, bool isValid)
    {
        var dto = new UpdateUserSettingsDto { ReaderContentWidth = width };
        var results = new List<ValidationResult>();
        Assert.Equal(isValid, Validator.TryValidateObject(dto, new ValidationContext(dto), results, validateAllProperties: true));
        if (!isValid)
        {
            Assert.Equal([nameof(dto.ReaderContentWidth)], Assert.Single(results).MemberNames);
        }
    }

    [Theory]
    [InlineData("high-contrast-light", false, false)]
    [InlineData("high-contrast-dark", false, true)]
    [InlineData("system", true, false)]
    public async Task AccessibilityPreferences_SurviveUnrelatedPatchesAndReload(string theme, bool shortcuts, bool markers)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var saved = (await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            Theme = theme,
            ReaderCharacterShortcutsEnabled = shortcuts,
            ReaderStatusMarkersEnabled = markers
        })).Value!;
        Assert.Equal(theme, saved.Theme);
        Assert.Equal(shortcuts, saved.ReaderCharacterShortcutsEnabled);
        Assert.Equal(markers, saved.ReaderStatusMarkersEnabled);
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { TextSize = 21 });
        context.ChangeTracker.Clear();

        var reloaded = (await CreateController(context, userId).GetUserSettings()).Value!;
        Assert.Equal(theme, reloaded.Theme);
        Assert.Equal(shortcuts, reloaded.ReaderCharacterShortcutsEnabled);
        Assert.Equal(markers, reloaded.ReaderStatusMarkersEnabled);
        Assert.Equal(21, reloaded.TextSize);
    }

    [Fact]
    public void AccessibilityMigration_AddsOnlyPreferencesWithCompatibleDefaults()
    {
        var migration = new LinguaReadApi.Data.Migrations.ReaderAccessibilityPreferences();
        var additions = migration.UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation>().ToList();
        Assert.Equal(2, migration.UpOperations.Count);
        Assert.Equal(2, additions.Count);
        var shortcuts = Assert.Single(additions, column => column.Name == "ReaderCharacterShortcutsEnabled");
        var markers = Assert.Single(additions, column => column.Name == "ReaderStatusMarkersEnabled");
        Assert.Equal("UserSettings", shortcuts.Table);
        Assert.Equal("UserSettings", markers.Table);
        Assert.False(shortcuts.IsNullable);
        Assert.False(markers.IsNullable);
        Assert.Equal(true, shortcuts.DefaultValue);
        Assert.Equal(false, markers.DefaultValue);
    }

    [Fact]
    public async Task AccessibilityPreferences_FirstWriteCanDisableShortcutsInRelationalStorage()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var userId = Guid.NewGuid();
        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
            await context.SaveChangesAsync();
            // Insert with false before a settings row exists: the DB's true default must not
            // replace an explicit user choice (EF uses a different sentinel for this field).
            await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto
            {
                Theme = "high-contrast-light",
                ReaderCharacterShortcutsEnabled = false,
                ReaderStatusMarkersEnabled = true
            });
        }

        await using var reloadedContext = new AppDbContext(options);
        var reloaded = (await CreateController(reloadedContext, userId).GetUserSettings()).Value!;
        Assert.Equal("high-contrast-light", reloaded.Theme);
        Assert.False(reloaded.ReaderCharacterShortcutsEnabled);
        Assert.True(reloaded.ReaderStatusMarkersEnabled);
    }

    [Fact]
    public async Task NewsSettings_DefaultOff_AndAPatchChangesOnlyWhatItSends()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var defaults = (await controller.GetUserSettings()).Value!;
        Assert.False(defaults.NewsImportEnabled);
        Assert.Equal(3, defaults.NewsArticlesPerFeedPerDay);
        Assert.Equal(14, defaults.NewsDeleteUnreadAfterDays);

        var enabled = (await controller.UpdateUserSettings(new UpdateUserSettingsDto { NewsImportEnabled = true })).Value!;
        Assert.True(enabled.NewsImportEnabled);
        Assert.Equal(3, enabled.NewsArticlesPerFeedPerDay);

        var changed = (await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            NewsArticlesPerFeedPerDay = 5,
            NewsDeleteUnreadAfterDays = 0
        })).Value!;
        Assert.True(changed.NewsImportEnabled);
        Assert.Equal(5, changed.NewsArticlesPerFeedPerDay);
        Assert.Equal(0, changed.NewsDeleteUnreadAfterDays);
    }

    [Fact]
    public async Task UpdateUserSettings_TrimsAiApiKeyAndDiscordWebhook_AndClearsWhenWhitespaceOnly()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.UserSettings.AddAsync(new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "old",
            CreatedAt = DateTime.UtcNow
        });
        context.UserAiProviders.Add(new UserAiProvider { UserId = userId, Provider = "openrouter", ApiKey = "oldkey" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            DiscordWebhookUrl = "  https://discord.example/webhook  ",
            AiApiKeys = new() { ["openrouter"] = "  secret-key  " }
        });

        var row = await context.UserSettings.SingleAsync();
        Assert.Equal("https://discord.example/webhook", row.DiscordWebhookUrl);
        Assert.Equal("secret-key", (await context.UserAiProviders.SingleAsync()).ApiKey);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            DiscordWebhookUrl = "   ",
            AiApiKeys = new() { ["openrouter"] = "  " }
        });

        row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Null(row.DiscordWebhookUrl);
        Assert.Null((await context.UserAiProviders.AsNoTracking().SingleAsync()).ApiKey);
    }

    [Fact]
    public async Task UpdateUserSettings_StoresDiscordWebhookButOnlyReturnsPresenceFlag()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // Set the webhook URL (a posting capability, so treated as a write-only secret).
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            DiscordWebhookUrl = "  https://discord.example/webhook  ",
            DiscordWeeklyReportEnabled = true
        });

        // The response exposes only a presence flag — the URL itself is never returned to the
        // client (the DTO no longer has a DiscordWebhookUrl property).
        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.True(dto.HasDiscordWebhookUrl);
        Assert.True(dto.DiscordWeeklyReportEnabled);

        // The trimmed URL is still stored server-side for the report sender.
        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal("https://discord.example/webhook", row.DiscordWebhookUrl);

        // GET returns only the flag too.
        var getResult = await controller.GetUserSettings();
        Assert.True(Assert.IsType<UserSettingsDto>(getResult.Value).HasDiscordWebhookUrl);

        // Clearing (empty string) flips the flag off and nulls the stored value.
        var cleared = await controller.UpdateUserSettings(new UpdateUserSettingsDto { DiscordWebhookUrl = "" });
        Assert.False(Assert.IsType<UserSettingsDto>(cleared.Value).HasDiscordWebhookUrl);
        row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Null(row.DiscordWebhookUrl);
    }

    [Fact]
    public async Task UpdateUserSettings_StoresHardcoverTokenButOnlyReturnsPresenceFlag()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            HardcoverApiToken = "  hardcover-secret  ",
            HardcoverSyncEnabled = true
        });

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.True(dto.HasHardcoverApiToken);
        Assert.True(dto.HardcoverSyncEnabled);

        var row = await context.UserSettings.SingleAsync();
        Assert.Equal("hardcover-secret", row.HardcoverApiToken);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto { ClearHardcoverApiToken = true });
        row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Null(row.HardcoverApiToken);
        Assert.False(row.HardcoverSyncEnabled);
    }

    [Fact]
    public async Task UpdateUserSettings_StoresProviderKeysButOnlyReturnsPresenceFlags()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        // Set the per-user word-translation provider keys.
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AzureTranslatorKey = "  azure-secret  ",
            GoogleTranslateApiKey = "google-secret",
            WiktionaryAccessToken = "wiki-token"
        });

        // The response exposes only presence flags — the DTO no longer has the raw key properties.
        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.True(dto.HasAzureTranslatorKey);
        Assert.True(dto.HasGoogleTranslateApiKey);
        Assert.True(dto.HasWiktionaryAccessToken);

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal("azure-secret", row.AzureTranslatorKey); // trimmed + stored
        Assert.Equal("google-secret", row.GoogleTranslateApiKey);

        // A later bulk save that omits the key fields (null) must NOT wipe stored keys.
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { Theme = "dark" });
        row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal("azure-secret", row.AzureTranslatorKey);
        Assert.Equal("google-secret", row.GoogleTranslateApiKey);
        Assert.Equal("wiki-token", row.WiktionaryAccessToken);

        // Clearing sends an empty string (Clear button).
        var cleared = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AzureTranslatorKey = "",
            GoogleTranslateApiKey = "",
            WiktionaryAccessToken = ""
        });
        var clearedDto = Assert.IsType<UserSettingsDto>(cleared.Value);
        Assert.False(clearedDto.HasAzureTranslatorKey);
        Assert.False(clearedDto.HasGoogleTranslateApiKey);
        Assert.False(clearedDto.HasWiktionaryAccessToken);

        row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Null(row.AzureTranslatorKey);
        Assert.Null(row.GoogleTranslateApiKey);
        Assert.Null(row.WiktionaryAccessToken);
    }

    [Fact]
    public async Task UpdateUserSettings_PersistsPerTaskProviderModelsAndPrompts()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        var update = new UpdateUserSettingsDto
        {
            AiProviders = new()
            {
                ["openrouter"] = new AiProviderConfigDto
                {
                    TranslationModel = "anthropic/claude-3.5-sonnet",
                    ExplanationModel = "openai/gpt-4o",
                    StoryModel = "google/gemini-pro-1.5",
                    SummarizationModel = "meta-llama/llama-3.3-8b-instruct:free"
                }
            },
            CustomTranslationPrompt = "Translate {text} to {targetLanguage}.",
            CustomExplanationPrompt = "Explain {text} in {explanationLanguage}.",
            CustomStoryPrompt = "Write a {level} {language} story about {prompt} in {maxLength} words.",
            CustomSummarizationPrompt = "Summarize {text} in under {maxSummaryWords} words in {targetLanguage}."
        };

        var result = await controller.UpdateUserSettings(update);

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        var openRouter = dto.AiProviders["openrouter"];
        Assert.Equal("anthropic/claude-3.5-sonnet", openRouter.TranslationModel);
        Assert.Equal("openai/gpt-4o", openRouter.ExplanationModel);
        Assert.Equal("google/gemini-pro-1.5", openRouter.StoryModel);
        Assert.Equal("meta-llama/llama-3.3-8b-instruct:free", openRouter.SummarizationModel);
        Assert.Equal("Translate {text} to {targetLanguage}.", dto.CustomTranslationPrompt);
        Assert.Equal("Explain {text} in {explanationLanguage}.", dto.CustomExplanationPrompt);
        Assert.Equal("Write a {level} {language} story about {prompt} in {maxLength} words.", dto.CustomStoryPrompt);
        Assert.Equal("Summarize {text} in under {maxSummaryWords} words in {targetLanguage}.", dto.CustomSummarizationPrompt);

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal("anthropic/claude-3.5-sonnet", (await context.UserAiProviders.AsNoTracking().SingleAsync()).TranslationModel);
        Assert.Equal("Explain {text} in {explanationLanguage}.", row.CustomExplanationPrompt);

        // GET should round-trip the same values.
        var getResult = await controller.GetUserSettings();
        var getDto = Assert.IsType<UserSettingsDto>(getResult.Value);
        Assert.Equal("google/gemini-pro-1.5", getDto.AiProviders["openrouter"].StoryModel);
        Assert.Equal("Summarize {text} in under {maxSummaryWords} words in {targetLanguage}.", getDto.CustomSummarizationPrompt);
    }

    [Fact]
    public async Task UpdateUserSettings_ClearsPerTaskFields_WhenWhitespaceOnly()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserAiProviders.Add(new UserAiProvider
        {
            UserId = userId,
            Provider = "openrouter",
            TranslationModel = "previous/model",
            ExplanationModel = "previous/exp",
            StoryModel = "previous/story",
            SummarizationModel = "previous/sum"
        });
        await context.UserSettings.AddAsync(new UserSettings
        {
            UserId = userId,
            CustomTranslationPrompt = "old translation prompt",
            CustomExplanationPrompt = "old explanation prompt",
            CustomStoryPrompt = "old story prompt",
            CustomSummarizationPrompt = "old summary prompt",
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new()
            {
                ["openrouter"] = new AiProviderConfigDto
                {
                    TranslationModel = "   ",
                    ExplanationModel = "",
                    StoryModel = "  ",
                    SummarizationModel = "\t"
                }
            },
            CustomTranslationPrompt = "   ",
            CustomExplanationPrompt = "",
            CustomStoryPrompt = "  ",
            CustomSummarizationPrompt = "\n"
        });

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        var provider = await context.UserAiProviders.AsNoTracking().SingleAsync();
        Assert.Null(provider.TranslationModel);
        Assert.Null(provider.ExplanationModel);
        Assert.Null(provider.StoryModel);
        Assert.Null(provider.SummarizationModel);
        Assert.Null(row.CustomTranslationPrompt);
        Assert.Null(row.CustomExplanationPrompt);
        Assert.Null(row.CustomStoryPrompt);
        Assert.Null(row.CustomSummarizationPrompt);
    }

    // --- AI providers ---

    [Fact]
    public async Task UpdateUserSettings_KeepsEachProvidersKeyAndModels_AcrossSwitches()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProvider = "openrouter",
            AiProviders = new() { ["openrouter"] = new AiProviderConfigDto { Model = "mistralai/mistral-small-2603" } },
            AiApiKeys = new() { ["openrouter"] = "sk-or-1" }
        });
        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProvider = "DeepSeek ", // normalized
            AiProviders = new() { ["deepseek"] = new AiProviderConfigDto { Model = "deepseek-v4-pro" } },
            AiApiKeys = new() { ["deepseek"] = "sk-ds" }
        });

        var dto = Assert.IsType<UserSettingsDto>((await controller.GetUserSettings()).Value);
        Assert.Equal("deepseek", dto.AiProvider);
        Assert.Equal("mistralai/mistral-small-2603", dto.AiProviders["openrouter"].Model);
        Assert.Equal("deepseek-v4-pro", dto.AiProviders["deepseek"].Model);
        Assert.Equal(new[] { "deepseek", "openrouter" }, dto.AiProvidersWithApiKey);

        // Switching back touches nothing else.
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { AiProvider = "openrouter" });
        var rows = await context.UserAiProviders.AsNoTracking().OrderBy(p => p.Provider).ToListAsync();
        Assert.Equal(new[] { "sk-ds", "sk-or-1" }, rows.Select(r => r.ApiKey));
        Assert.Equal("openrouter", (await context.UserSettings.AsNoTracking().SingleAsync()).AiProvider);
    }

    [Fact]
    public async Task UpdateUserSettings_NeverReturnsAiApiKeys()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiApiKeys = new() { ["deepseek"] = "sk-secret-value" }
        });

        var json = System.Text.Json.JsonSerializer.Serialize(result.Value);
        Assert.DoesNotContain("sk-secret-value", json);
        Assert.Equal(new[] { "deepseek" }, Assert.IsType<UserSettingsDto>(result.Value).AiProvidersWithApiKey);
    }

    [Fact]
    public async Task LegacyGeminiSelection_RequiresOptInBeforeUsingTheUsersGoogleKey()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserSettings.Add(new UserSettings { UserId = userId, AiProvider = "gemini" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var before = Assert.IsType<UserSettingsDto>((await controller.GetUserSettings()).Value);
        Assert.Equal("none", before.AiProvider);
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProvider = "google",
            AiApiKeys = new() { ["google"] = "gemini-key-for-test" }
        });

        var after = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal("google", after.AiProvider);
        Assert.Equal(new[] { "google" }, after.AiProvidersWithApiKey);
        Assert.DoesNotContain("gemini-key-for-test", System.Text.Json.JsonSerializer.Serialize(after));
        Assert.Equal("google", (await context.UserSettings.AsNoTracking().SingleAsync()).AiProvider);
    }

    [Theory]
    [InlineData("anthropic")]
    [InlineData("")]
    [InlineData("xai")]
    public async Task UpdateUserSettings_RejectsUnknownAiProviderSelection(string selection)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto { AiProvider = selection });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task UpdateUserSettings_RejectsUnknownProviderInConfigsOrKeys_WithoutChangingAnything()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserSettings.Add(new UserSettings { UserId = userId, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var badConfig = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new()
            {
                ["deepseek"] = new AiProviderConfigDto { Model = "deepseek-flash" },
                ["nope"] = new AiProviderConfigDto { Model = "x" }
            }
        });
        var badKey = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiApiKeys = new() { ["openai"] = "sk", ["nope"] = "sk" }
        });

        Assert.IsType<BadRequestObjectResult>(badConfig.Result);
        Assert.IsType<BadRequestObjectResult>(badKey.Result);
        Assert.Empty(await context.UserAiProviders.ToListAsync());
    }

    [Fact]
    public async Task UpdateUserSettings_RejectsOverlongModelOrKey()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserSettings.Add(new UserSettings { UserId = userId, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var longModel = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new() { ["openai"] = new AiProviderConfigDto { StoryModel = new string('m', 201) } }
        });
        var longKey = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiApiKeys = new() { ["openai"] = new string('k', 1025) }
        });

        Assert.IsType<BadRequestObjectResult>(longModel.Result);
        Assert.IsType<BadRequestObjectResult>(longKey.Result);
    }

    [Theory]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1")]
    [InlineData("  http://localhost:11434/v1/  ", "http://localhost:11434/v1")]
    [InlineData("https://llm.example.com/v1/chat/completions", "https://llm.example.com/v1")]
    [InlineData("", null)]
    public async Task UpdateUserSettings_NormalizesCustomBaseUrl(string input, string? expected)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new() { ["custom"] = new AiProviderConfigDto { BaseUrl = input, Model = "llama3" } }
        });

        Assert.Equal(expected, Assert.IsType<UserSettingsDto>(result.Value).AiProviders["custom"].BaseUrl);
    }

    [Theory]
    [InlineData("localhost:11434")]
    [InlineData("ftp://example.com/v1")]
    [InlineData("https://user:pass@example.com/v1")]
    [InlineData("https://example.com/v1?key=1")]
    public async Task UpdateUserSettings_RejectsInvalidCustomBaseUrl(string input)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new() { ["custom"] = new AiProviderConfigDto { BaseUrl = input } }
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task UpdateUserSettings_IgnoresBaseUrlForCatalogProviders()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new() { ["deepseek"] = new AiProviderConfigDto { BaseUrl = "http://evil.example", Model = "deepseek-flash" } }
        });

        Assert.Null((await context.UserAiProviders.AsNoTracking().SingleAsync()).BaseUrl);
    }

    [Fact]
    public async Task UpdateUserSettings_NullConfigFieldsLeaveValuesUnchanged()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserAiProviders.Add(new UserAiProvider { UserId = userId, Provider = "groq", ApiKey = "gsk", Model = "old", StoryModel = "story" });
        await context.SaveChangesAsync();
        var controller = CreateController(context, userId);

        await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            AiProviders = new() { ["groq"] = new AiProviderConfigDto { Model = "new" } }
        });

        var row = await context.UserAiProviders.AsNoTracking().SingleAsync();
        Assert.Equal("new", row.Model);
        Assert.Equal("story", row.StoryModel);
        Assert.Equal("gsk", row.ApiKey);
    }

    // --- SrsCardType (Feature 1) ---

    [Fact]
    public async Task GetUserSettings_DefaultSrsCardType_IsTranslation()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var result = await controller.GetUserSettings();

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal("translation", dto.SrsCardType);
    }

    [Theory]
    [InlineData("translation")]
    [InlineData("cloze")]
    [InlineData("mixed")]
    public async Task UpdateUserSettings_AcceptsValidSrsCardType(string value)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsCardType = value });

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal(value, dto.SrsCardType);

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal(value, row.SrsCardType);
    }

    [Fact]
    public async Task UpdateUserSettings_RejectsUnknownSrsCardType_WithBadRequest_KeepingPriorValue()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsCardType = "cloze" });

        var rejected = await controller.UpdateUserSettings(
            new UpdateUserSettingsDto { SrsCardType = "nonsense" });

        // 400 instead of a silent 200-with-no-change so clients can detect
        // and surface the bad value rather than thinking the update applied.
        Assert.IsType<BadRequestObjectResult>(rejected.Result);

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal("cloze", row.SrsCardType);
    }

    [Fact]
    public async Task UpdateUserSettings_NormalizesCaseAndWhitespaceForSrsCardType()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsCardType = "  CLOZE  " });

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Equal("cloze", row.SrsCardType);
    }

    // ---- FSRS settings ----

    private static async Task<(AppDbContext Context, Guid UserId, int CardId)> SeedGraduatedCard()
    {
        var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserSettings.Add(new UserSettings { UserId = userId });
        var card = new SrsCardReview
        {
            WordId = 1, UserId = userId, HasEverGraduated = true, Stability = 30, Difficulty = 5,
            Interval = 30, Repetitions = 5, LastReviewedAt = DateTime.UtcNow.AddDays(-1),
            NextReviewAt = DateTime.UtcNow.AddDays(29),
        };
        context.SrsCardReviews.Add(card);
        await context.SaveChangesAsync();
        return (context, userId, card.SrsCardReviewId);
    }

    [Fact]
    public async Task UpdateUserSettings_RoundTripsFsrsSettings()
    {
        var (context, userId, _) = await SeedGraduatedCard();
        await using var _ctx = context;
        var weights = string.Join(",", LinguaReadApi.Services.Srs.FsrsParameters.DefaultWeights
            .Select(w => w.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var result = await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto
        {
            SrsDesiredRetention = 0.85,
            SrsRelearningStepMinutes = " 5, 20 ",
            SrsDayStartHour = 6,
            SrsFsrsWeights = weights,
        });

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal(0.85, dto.SrsDesiredRetention);
        Assert.Equal("5, 20", dto.SrsRelearningStepMinutes);
        Assert.Equal(6, dto.SrsDayStartHour);
        Assert.Equal(weights, dto.SrsFsrsWeights);

        await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto { SrsFsrsWeights = "" });
        Assert.Null((await context.UserSettings.AsNoTracking().SingleAsync()).SrsFsrsWeights);
    }

    [Fact]
    public async Task UpdateUserSettings_RejectsMalformedFsrsWeights()
    {
        var (context, userId, _) = await SeedGraduatedCard();
        await using var _ctx = context;

        var result = await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto { SrsFsrsWeights = "1,2,3" });

        Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Null((await context.UserSettings.AsNoTracking().SingleAsync()).SrsFsrsWeights);
    }

    [Fact]
    public async Task ChangingDesiredRetention_ReschedulesGraduatedCards()
    {
        var (context, userId, cardId) = await SeedGraduatedCard();
        await using var _ctx = context;

        await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto { SrsDesiredRetention = 0.95 });

        var card = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == cardId);
        var ideal = new LinguaReadApi.Services.Srs.FsrsAlgorithm().NextIntervalDays(30, 0.95, 36500);
        var (min, max) = LinguaReadApi.Services.Srs.FsrsAlgorithm.FuzzRange(ideal, 36500);
        Assert.InRange(card.Interval, min, max);
        Assert.True(card.Interval < 30, $"higher retention should shorten the interval, got {card.Interval}d");
        var lastDay = LinguaReadApi.Utilities.SrsDay.UserDay(card.LastReviewedAt!.Value, 0, 4);
        Assert.Equal(LinguaReadApi.Utilities.SrsDay.DayStartUtc(lastDay.AddDays(card.Interval), 0, 4), card.NextReviewAt);
    }

    [Theory]
    [InlineData("2026-03-10T17:00:00Z", -300, null, "2026-03-11T09:00:00Z")]
    [InlineData("2027-10-30T10:00:00Z", 120, "Europe/Warsaw", "2027-10-31T03:00:00Z")]
    public async Task ChangingDesiredRetention_ReschedulesOnTheUsersLocalDays(
        string reviewedAt, int offset, string? timeZoneId, string dueAt)
    {
        var (context, userId, cardId) = await SeedGraduatedCard();
        await using var _ctx = context;
        var card = await context.SrsCardReviews.SingleAsync(c => c.SrsCardReviewId == cardId);
        card.Stability = 1; // One-day interval, so fuzzing cannot affect the date.
        card.LastReviewedAt = DateTimeOffset.Parse(reviewedAt).UtcDateTime;
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        if (timeZoneId != null) controller.Request.QueryString = QueryString.Create("timeZoneId", timeZoneId);
        await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsDesiredRetention = 0.95 }, timezoneOffsetMinutes: offset);

        var rescheduled = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == cardId);
        Assert.Equal(1, rescheduled.Interval);
        Assert.Equal(DateTimeOffset.Parse(dueAt).UtcDateTime, rescheduled.NextReviewAt);
    }

    [Fact]
    public async Task RaisingTheDayStart_ReschedulesCardsOntoTheNewDayStart()
    {
        var (context, userId, cardId) = await SeedGraduatedCard();
        await using var _ctx = context;
        var card = await context.SrsCardReviews.SingleAsync(c => c.SrsCardReviewId == cardId);
        card.Stability = 1; // a 1-day interval, never fuzzed
        card.LastReviewedAt = new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc);
        await context.SaveChangesAsync();

        await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto { SrsDayStartHour = 6 });

        // Left at 04:00 on March 11, the card would belong to March 10 under a 06:00 day start.
        var rescheduled = await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == cardId);
        Assert.Equal(new DateTime(2026, 3, 11, 6, 0, 0, DateTimeKind.Utc), rescheduled.NextReviewAt);
    }

    [Fact]
    public async Task UpdateUserSettings_RoundTripsAndValidatesStatusSync()
    {
        var (context, userId, _) = await SeedGraduatedCard();
        await using var _ctx = context;
        var controller = CreateController(context, userId);

        var ok = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            SrsAutoCreateCards = " WITH_SENTENCE ",
            SrsStatusSyncMode = "promote_demote",
            SrsStatusLevel3Days = 5,
            SrsStatusLevel4Days = 15,
            SrsAutoKnownDays = 60,
            SrsKnownCardAction = "suspend",
        });
        var dto = Assert.IsType<UserSettingsDto>(ok.Value);
        Assert.Equal(("with_sentence", "promote_demote", 5, 15, 60, "suspend"),
            (dto.SrsAutoCreateCards, dto.SrsStatusSyncMode, dto.SrsStatusLevel3Days, dto.SrsStatusLevel4Days, dto.SrsAutoKnownDays, dto.SrsKnownCardAction));

        Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsStatusSyncMode = "sometimes" })).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsStatusLevel4Days = 3 })).Result);
        Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsAutoKnownDays = 10 })).Result);
        Assert.IsType<UserSettingsDto>((await controller.UpdateUserSettings(new UpdateUserSettingsDto { SrsAutoKnownDays = 0 })).Value);
    }

    [Fact]
    public async Task UnrelatedSettingChange_LeavesDueDatesAlone()
    {
        var (context, userId, cardId) = await SeedGraduatedCard();
        await using var _ctx = context;
        var before = (await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == cardId)).NextReviewAt;

        await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto { SrsMaxNewCards = 5, SrsDesiredRetention = 0.9 });

        Assert.Equal(before, (await context.SrsCardReviews.AsNoTracking().SingleAsync(c => c.SrsCardReviewId == cardId)).NextReviewAt);
    }

    [Fact]
    public async Task SrsNewCardOrderAndLimitGuardrails_DefaultRoundTripAndValidate()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var userId = Guid.NewGuid();
        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
            await context.SaveChangesAsync();

            var controller = CreateController(context, userId);
            var defaults = Assert.IsType<UserSettingsDto>((await controller.GetUserSettings()).Value);
            Assert.Equal("recent_frequent", defaults.SrsNewCardOrder);
            Assert.False(defaults.SrsNewCardsIgnoreReviewLimit);

            // First write setting SrsMaxNewCards = 0 must persist 0 cleanly in relational storage.
            var saved = Assert.IsType<UserSettingsDto>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsMaxNewCards = 0,
                SrsNewCardOrder = "  NEWEST ",
                SrsNewCardsIgnoreReviewLimit = true
            })).Value);
            Assert.Equal(0, saved.SrsMaxNewCards);
            Assert.Equal("newest", saved.SrsNewCardOrder);
            Assert.True(saved.SrsNewCardsIgnoreReviewLimit);

            Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsNewCardOrder = "random_magic"
            })).Result);
            Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsMaxNewCards = -1
            })).Result);
            Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsMaxNewCards = 10000
            })).Result);
            Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsMaxReviews = 0
            })).Result);
            Assert.IsType<BadRequestObjectResult>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsMaxReviews = 10000
            })).Result);

            // Toggle ignoreReviewLimit back from true to false and verify persistence.
            var toggledBack = Assert.IsType<UserSettingsDto>((await controller.UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsNewCardsIgnoreReviewLimit = false
            })).Value);
            Assert.False(toggledBack.SrsNewCardsIgnoreReviewLimit);
        }

        await using var verify = new AppDbContext(options);
        var reloaded = Assert.IsType<UserSettingsDto>((await CreateController(verify, userId).GetUserSettings()).Value);
        Assert.Equal(0, reloaded.SrsMaxNewCards);
        Assert.Equal("newest", reloaded.SrsNewCardOrder);
        Assert.False(reloaded.SrsNewCardsIgnoreReviewLimit);
    }

    [Fact]
    public async Task SrsMaxNewCardsZero_FirstWriteInsertPersistsZeroInRelationalStorage()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var userId = Guid.NewGuid();
        await using (var context = new AppDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.Users.Add(new User { Id = userId, UserName = "firstwrite", Email = "fw@test.com" });
            await context.SaveChangesAsync();

            // Do NOT call GetUserSettings() first — exercise the INSERT path directly with SrsMaxNewCards = 0.
            var inserted = Assert.IsType<UserSettingsDto>((await CreateController(context, userId).UpdateUserSettings(new UpdateUserSettingsDto
            {
                SrsMaxNewCards = 0,
                SrsNewCardOrder = "frequent",
                SrsNewCardsIgnoreReviewLimit = true,
                SrsAutoCaptureExampleSentence = false,
                SrsExampleSentenceDisplay = SrsExampleSentenceDisplay.Answer
            })).Value);
            Assert.Equal(0, inserted.SrsMaxNewCards);
            Assert.Equal("frequent", inserted.SrsNewCardOrder);
            Assert.True(inserted.SrsNewCardsIgnoreReviewLimit);
        }

        await using var verify = new AppDbContext(options);
        var row = await verify.UserSettings.AsNoTracking().SingleAsync(s => s.UserId == userId);
        Assert.Equal(0, row.SrsMaxNewCards);
        Assert.Equal("frequent", row.SrsNewCardOrder);
        Assert.True(row.SrsNewCardsIgnoreReviewLimit);
        Assert.False(row.SrsAutoCaptureExampleSentence);
        Assert.Equal(SrsExampleSentenceDisplay.Answer, row.SrsExampleSentenceDisplay);
    }

    [Fact]
    public void SrsNewCardOrderingMigration_AddsExpectedColumnsWithCompatibleDefaults()
    {
        var migration = new LinguaReadApi.Data.Migrations.AddSrsNewCardOrderingAndLimitGuardrails();
        var additions = migration.UpOperations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation>().ToList();
        Assert.Equal(2, migration.UpOperations.Count);
        Assert.Equal(2, additions.Count);
        var order = Assert.Single(additions, c => c.Name == "SrsNewCardOrder");
        var ignore = Assert.Single(additions, c => c.Name == "SrsNewCardsIgnoreReviewLimit");
        Assert.Equal("UserSettings", order.Table);
        Assert.Equal("recent_frequent", order.DefaultValue);
        Assert.Equal("UserSettings", ignore.Table);
        Assert.Equal(false, ignore.DefaultValue);
    }

    [Fact]
    public async Task UpdateUserSettings_ClearingHardcoverTokenViaWhitespace_ResetsTokenSyncAndLastSyncAt()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            HardcoverApiToken = "existing-token",
            HardcoverSyncEnabled = true,
            HardcoverLastSyncAt = DateTime.UtcNow.AddHours(-1)
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            HardcoverApiToken = "   \t  "
        });

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.False(dto.HasHardcoverApiToken);
        Assert.False(dto.HardcoverSyncEnabled);
        Assert.Null(dto.HardcoverLastSyncAt);

        var row = await context.UserSettings.AsNoTracking().SingleAsync();
        Assert.Null(row.HardcoverApiToken);
        Assert.False(row.HardcoverSyncEnabled);
        Assert.Null(row.HardcoverLastSyncAt);
    }

    [Theory]
    [InlineData("token\nwith-newline")]
    [InlineData("token\rwith-cr")]
    [InlineData("token with internal spaces")]
    [InlineData("Bearer token with spaces")]
    [InlineData("token\u0007control")]
    [InlineData("token-non-ascii-é")]
    public async Task UpdateUserSettings_RejectsHardcoverTokenWithInvalidCharacters(string invalidToken)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            HardcoverApiToken = invalidToken
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task UpdateUserSettings_EnablingHardcoverSyncWithoutToken_ReturnsBadRequest()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId);
        var result = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            HardcoverSyncEnabled = true
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);

        // Also fails if the same request clears an existing token while trying to enable sync.
        context.ChangeTracker.Clear();
        var existing = await context.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId);
        if (existing == null)
        {
            context.UserSettings.Add(new UserSettings { UserId = userId, HardcoverApiToken = "valid-token" });
        }
        else
        {
            existing.HardcoverApiToken = "valid-token";
        }
        await context.SaveChangesAsync();

        var clearAndEnable = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            ClearHardcoverApiToken = true,
            HardcoverSyncEnabled = true
        });
        Assert.IsType<BadRequestObjectResult>(clearAndEnable.Result);
    }

    [Fact]
    public async Task UpdateUserSettings_UpdatingOrClearingHardcoverToken_ClearsHardcoverRateLimiter()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var limiter = new HardcoverRateLimiter();
        var now = DateTimeOffset.UtcNow;

        void SeedThrottleState()
        {
            using var response = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("RateLimit", "\"daily\";r=0;t=3600");
            limiter.RecordResponse(userId, response.Headers, response.StatusCode, now);
            limiter.GetRequiredDelay(userId, now, out var exhausted, out _);
            Assert.True(exhausted);
        }

        var controller = CreateController(context, userId, limiter);

        // 1. Updating token clears rate limiter state for the user.
        SeedThrottleState();
        var setResult = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            HardcoverApiToken = "Bearer valid-token-123"
        });
        Assert.IsType<UserSettingsDto>(setResult.Value);
        limiter.GetRequiredDelay(userId, now, out var exhaustedAfterSet, out _);
        Assert.False(exhaustedAfterSet);

        // 2. Clearing token via whitespace clears rate limiter state for the user.
        SeedThrottleState();
        var clearResult = await controller.UpdateUserSettings(new UpdateUserSettingsDto
        {
            HardcoverApiToken = "   "
        });
        Assert.IsType<UserSettingsDto>(clearResult.Value);
        limiter.GetRequiredDelay(userId, now, out var exhaustedAfterClear, out _);
        Assert.False(exhaustedAfterClear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetUserSettings_ExposesDiscordReportsAvailableFlag(bool enabled)
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId, discordReportsEnabled: enabled);

        var result = await controller.GetUserSettings();

        var dto = Assert.IsType<UserSettingsDto>(result.Value);
        Assert.Equal(enabled, dto.DiscordReportsAvailable);
    }

    [Fact]
    public async Task SendDiscordReport_WhenFeatureDisabled_ReturnsNotFound()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId, discordReportsEnabled: false);

        var result = await controller.SendDiscordReport();

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task SendDiscordReport_WhenFeatureEnabled_SendsReportAndReturnsOk()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "u", Email = "u@test.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/123/abc"
        });
        await context.SaveChangesAsync();

        var handler = new StubHttpMessageHandler();
        var controller = CreateController(context, userId, discordReportsEnabled: true, httpHandler: handler);

        var result = await controller.SendDiscordReport(period: "week");

        var ok = Assert.IsType<OkObjectResult>(result);
        var message = ok.Value?.GetType().GetProperty("message")?.GetValue(ok.Value) as string;
        Assert.Equal("Report sent successfully.", message);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal("https://discord.com/api/webhooks/123/abc", handler.LastRequestUri);
        Assert.Equal("application/json", handler.LastMediaType);
        Assert.False(string.IsNullOrWhiteSpace(handler.LastBody));
    }

    private static UserSettingsController CreateController(
        AppDbContext context,
        Guid userId,
        HardcoverRateLimiter? hardcoverRateLimiter = null,
        bool discordReportsEnabled = false,
        HttpMessageHandler? httpHandler = null)
    {
        var discord = new DiscordReportService(
            context,
            httpHandler != null ? new StubHttpClientFactory(httpHandler) : new MinimalHttpClientFactory(),
            NullLogger<DiscordReportService>.Instance);

        return new UserSettingsController(
            context,
            discord,
            hardcoverRateLimiter,
            Microsoft.Extensions.Options.Options.Create(new DiscordReportOptions { Enabled = discordReportsEnabled }))
        {
            ControllerContext = BuildControllerContext(userId)
        };
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public HttpMethod? LastMethod { get; private set; }
        public string? LastRequestUri { get; private set; }
        public string? LastMediaType { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastMethod = request.Method;
            LastRequestUri = request.RequestUri?.ToString();
            LastMediaType = request.Content?.Headers.ContentType?.MediaType;
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
            return new HttpResponseMessage(HttpStatusCode.NoContent)
            {
                Content = new StringContent(string.Empty, Encoding.UTF8, "application/json")
            };
        }
    }

    private static ControllerContext BuildControllerContext(Guid userId)
    {
        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString())
                ], "TestAuth"))
            }
        };
    }

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new AppDbContext(options);
    }

    private sealed class MinimalHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new ThrowingHttpMessageHandler(), disposeHandler: true);

        private sealed class ThrowingHttpMessageHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new InvalidOperationException($"Unexpected outbound HTTP call in unit test to {request.RequestUri}.");
        }
    }
}
