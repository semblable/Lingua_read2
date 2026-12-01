using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Services.News;
using LinguaReadApi.Services.Srs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

public class DiscordReportServiceTests
{
    [Fact]
    public async Task SendDueWeeklyReportsAsync_WhenFeatureDisabled_PostsNothing()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, Email = "disabled@example.com", UserName = "disabled@example.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        });
        await context.SaveChangesAsync();

        var result = await service.SendDueWeeklyReportsAsync(
            new DiscordReportOptions(),
            new DateTime(2026, 1, 26, 10, 0, 0, DateTimeKind.Utc),
            forceSend: true,
            CancellationToken.None);

        Assert.Equal(0, result.TargetCount);
        Assert.Equal(0, result.SentCount);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SendDueWeeklyReportsAsync_SendsWhenDue_UpdatesLastSent()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var language = new Language { Name = "Spanish", Code = "es" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        context.Users.Add(new User { Id = userId, Email = "user@example.com", UserName = "user@example.com" });
        context.Languages.Add(language);
        context.UserSettings.Add(settings);
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            Language = language,
            LanguageId = language.LanguageId,
            ActivityType = "Reading",
            WordCount = 120,
            ListeningDurationSeconds = 0,
            Timestamp = new DateTime(2026, 1, 25, 9, 0, 0, DateTimeKind.Utc)
        });
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            Language = language,
            LanguageId = language.LanguageId,
            ActivityType = "Listening",
            WordCount = 0,
            ListeningDurationSeconds = 3600,
            Timestamp = new DateTime(2026, 1, 26, 7, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var nowUtc = new DateTime(2026, 1, 26, 10, 0, 0, DateTimeKind.Utc);
        var options = new DiscordReportOptions { Enabled = true };

        var result = await service.SendDueWeeklyReportsAsync(options, nowUtc, false, CancellationToken.None);

        Assert.Equal(1, result.SentCount);
        Assert.NotNull(handler.FirstPayloadContent);

        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        var fields = GetEmbedFields(embed);
        Assert.Equal("120 (new)\nAvg 60/day", fields["Words Read"]);
        Assert.Equal("1h (new)\nAvg 30m/day", fields["Listening"]);

        var updatedSettings = await context.UserSettings.SingleAsync(us => us.UserId == userId);
        Assert.Equal(new DateTime(2026, 1, 26, 8, 0, 0, DateTimeKind.Utc), updatedSettings.DiscordWeeklyReportLastSentAt);
    }

    [Fact]
    public async Task SendDueWeeklyReportsAsync_WhenExternalWritesDisabled_PostsNothing()
    {
        // Staging runs on a copy of production's data; its weekly job must never post.
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = CreateServiceWithExternalWritesDisabled(context, handler);
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, Email = "staging@example.com", UserName = "staging@example.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        });
        await context.SaveChangesAsync();

        var result = await service.SendDueWeeklyReportsAsync(
            new DiscordReportOptions { Enabled = true },
            new DateTime(2026, 1, 26, 10, 0, 0, DateTimeKind.Utc),
            forceSend: true,
            CancellationToken.None);

        Assert.Equal(0, result.SentCount);
        Assert.Empty(handler.Requests);
        Assert.Null((await context.UserSettings.SingleAsync()).DiscordWeeklyReportLastSentAt);
    }

    [Fact]
    public async Task SendReportForUserAsync_WhenExternalWritesDisabled_SkipsWithoutPosting()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = CreateServiceWithExternalWritesDisabled(context, handler);
        var settings = new UserSettings
        {
            UserId = Guid.NewGuid(),
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };

        var result = await service.SendReportForUserAsync(
            settings, new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 22, 0, 0, 0, DateTimeKind.Utc),
            dryRun: false, CancellationToken.None);

        Assert.False(result.Sent);
        Assert.True(result.Skipped);
        Assert.Equal(ExternalWritesOptions.DisabledMessage, result.Reason);
        Assert.Empty(handler.Requests);
    }

    private static DiscordReportService CreateServiceWithExternalWritesDisabled(AppDbContext context, CapturingHttpMessageHandler handler) =>
        new(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance,
            Microsoft.Extensions.Options.Options.Create(new ExternalWritesOptions { Disabled = true }));

    [Fact]
    public async Task SendDueWeeklyReportsAsync_SkipsIfAlreadySentForSchedule()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, Email = "user2@example.com", UserName = "user2@example.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0,
            DiscordWeeklyReportLastSentAt = new DateTime(2026, 1, 19, 8, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var nowUtc = new DateTime(2026, 1, 26, 6, 0, 0, DateTimeKind.Utc);
        var options = new DiscordReportOptions { Enabled = true };

        var result = await service.SendDueWeeklyReportsAsync(options, nowUtc, false, CancellationToken.None);

        Assert.Equal(0, result.SentCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Null(handler.LastPayloadContent);
    }

    [Fact]
    public async Task SendDueWeeklyReportsAsync_ForceSend_BypassesSchedule()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, Email = "user3@example.com", UserName = "user3@example.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Wednesday",
            DiscordWeeklyReportHourLocal = 20,
            DiscordTimezoneOffsetMinutes = 120,
            DiscordWeeklyReportLastSentAt = new DateTime(2026, 1, 22, 18, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var nowUtc = new DateTime(2026, 1, 26, 10, 0, 0, DateTimeKind.Utc);
        var options = new DiscordReportOptions { Enabled = true };

        var result = await service.SendDueWeeklyReportsAsync(options, nowUtc, true, CancellationToken.None);

        Assert.Equal(1, result.SentCount);
        Assert.NotNull(handler.FirstPayloadContent);
    }

    [Fact]
    public async Task SendReportForUserAsync_UsesCustomRange()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var language = new Language { Name = "French", Code = "fr" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        context.Users.Add(new User { Id = userId, Email = "user4@example.com", UserName = "user4@example.com" });
        context.Languages.Add(language);
        context.UserSettings.Add(settings);
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            Language = language,
            LanguageId = language.LanguageId,
            ActivityType = "Reading",
            WordCount = 50,
            ListeningDurationSeconds = 0,
            Timestamp = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc)
        });
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            Language = language,
            LanguageId = language.LanguageId,
            ActivityType = "Reading",
            WordCount = 200,
            ListeningDurationSeconds = 0,
            Timestamp = new DateTime(2026, 1, 20, 10, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 1, 22, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        Assert.NotNull(handler.FirstPayloadContent);

        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        var fields = GetEmbedFields(embed);
        Assert.Equal("200 (new)\nAvg 200/day", fields["Words Read"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_GroupsListeningAcrossShortBreaks()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var language = new Language { Name = "Portuguese", Code = "pt" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        context.Users.Add(new User { Id = userId, Email = "grouped@example.com", UserName = "grouped@example.com" });
        context.Languages.Add(language);
        context.UserSettings.Add(settings);
        context.UserActivities.AddRange(
            new UserActivity
            {
                UserId = userId,
                Language = language,
                LanguageId = language.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 600,
                Timestamp = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc)
            },
            new UserActivity
            {
                UserId = userId,
                Language = language,
                LanguageId = language.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 600,
                Timestamp = new DateTime(2026, 3, 20, 10, 12, 0, DateTimeKind.Utc)
            },
            new UserActivity
            {
                UserId = userId,
                Language = language,
                LanguageId = language.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 600,
                Timestamp = new DateTime(2026, 3, 20, 10, 24, 0, DateTimeKind.Utc)
            });
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        Assert.NotNull(handler.FirstPayloadContent);

        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        var fields = GetEmbedFields(embed);
        Assert.Contains("Portuguese", fields["Languages"]);
        Assert.Contains("30m", fields["Languages"]);
        Assert.Contains("1 session", fields["Languages"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_StartsNewListeningSessionAfterLongGap()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var language = new Language { Name = "Portuguese", Code = "pt" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        context.Users.Add(new User { Id = userId, Email = "split@example.com", UserName = "split@example.com" });
        context.Languages.Add(language);
        context.UserSettings.Add(settings);
        context.UserActivities.AddRange(
            new UserActivity
            {
                UserId = userId,
                Language = language,
                LanguageId = language.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 600,
                Timestamp = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc)
            },
            new UserActivity
            {
                UserId = userId,
                Language = language,
                LanguageId = language.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 600,
                Timestamp = new DateTime(2026, 3, 20, 11, 0, 0, DateTimeKind.Utc)
            });
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        Assert.NotNull(handler.FirstPayloadContent);

        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        var fields = GetEmbedFields(embed);
        Assert.Contains("Portuguese", fields["Languages"]);
        Assert.Contains("20m", fields["Languages"]);
        Assert.Contains("2 sessions", fields["Languages"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_SendsJsonPayloadWithEmbeds()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        context.Users.Add(new User { Id = userId, Email = "embed@example.com", UserName = "embed@example.com" });
        context.UserSettings.Add(settings);
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);

        // Verify it's plain JSON, not multipart
        var request = handler.Requests[0];
        Assert.Contains("application/json", request.ContentType);

        // Verify embed structure
        using var doc = JsonDocument.Parse(handler.FirstPayloadContent!);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("embeds", out var embeds));
        Assert.Equal(1, embeds.GetArrayLength());

        var embed = embeds[0];
        Assert.Equal(0x6366F1, embed.GetProperty("color").GetInt32());
        Assert.True(embed.TryGetProperty("title", out _));
        Assert.True(embed.TryGetProperty("footer", out _));
        Assert.True(embed.TryGetProperty("timestamp", out _));
    }

    [Theory]
    [InlineData("https://example.com/not-a-webhook")]
    [InlineData("http://discord.com/api/webhooks/test/test")]
    [InlineData("https://discord.com:8443/api/webhooks/test/test")]
    [InlineData("https://name:password@discord.com/api/webhooks/test/test")]
    [InlineData("https://discord.com/api/webhooks/test/test#fragment")]
    [InlineData("https://127.0.0.1/webhook/report/token")]
    [InlineData("https://relay.example/webhook/report/token")]
    public async Task SendReportForUserAsync_RejectsUnsupportedWebhookUrls(string url)
    {
        using var context = CreateDbContext();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(new CapturingHttpMessageHandler()),
            NullLogger<DiscordReportService>.Instance);

        var settings = new UserSettings
        {
            UserId = Guid.NewGuid(),
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = url,
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.False(result.Sent);
        Assert.False(result.Skipped);
        Assert.Equal("Discord webhook URL is invalid.", result.Reason);
    }

    [Fact]
    public async Task SendReportForUserAsync_OnlyExplicitRelayHostAllowed()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance,
            reportOptions: Microsoft.Extensions.Options.Options.Create(new DiscordReportOptions
            { AllowedReportRelayHosts = ["relay.example"] }));
        var settings = new UserSettings { UserId = Guid.NewGuid(), DiscordWebhookUrl = "https://relay.example/webhook/report/token" };
        var result = await service.SendReportForUserAsync(settings, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, false, CancellationToken.None);
        Assert.True(result.Sent);
        Assert.Single(handler.Requests);
        settings.DiscordWebhookUrl = "https://relay.example.attacker.test/webhook/report/token";
        Assert.False((await service.SendReportForUserAsync(settings, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, false, CancellationToken.None)).Sent);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendReportForUserAsync_AllowsConfiguredCustomRelayHost()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance,
            reportOptions: Microsoft.Extensions.Options.Options.Create(new DiscordReportOptions
            { AllowedReportRelayHosts = ["relay.custom-bot.test"] }));
        var settings = new UserSettings
        {
            UserId = Guid.NewGuid(),
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://relay.custom-bot.test/webhook/report/CNO2D7jljxbtVbO3dL6pMOBqgb29Yq6FNBC2KAx7W3Q"
        };
        var result = await service.SendReportForUserAsync(settings, DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, false, CancellationToken.None);
        Assert.True(result.Sent);
        Assert.Single(handler.Requests);
        Assert.Equal("https://relay.custom-bot.test/webhook/report/CNO2D7jljxbtVbO3dL6pMOBqgb29Yq6FNBC2KAx7W3Q", handler.Requests[0].RequestUri?.ToString());
    }

    [Fact]
    public async Task SendReportForUserAsync_ZeroActivity_ShowsStatusField()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0
        };

        context.Users.Add(new User { Id = userId, Email = "zero@example.com", UserName = "zero@example.com" });
        context.UserSettings.Add(settings);
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);

        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        var fields = GetEmbedFields(embed);
        Assert.Contains("No activity", fields["Status"]);
        Assert.False(fields.ContainsKey("SRS Queue"));
    }

    [Fact]
    public async Task SendReportForUserAsync_IncludesDeltasVocabSrsQueueStreakCompletedAndGoals()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var spanish = new Language { LanguageId = 1, Name = "Spanish", Code = "es" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordWeeklyReportDayOfWeek = "Monday",
            DiscordWeeklyReportHourLocal = 8,
            DiscordTimezoneOffsetMinutes = 0,
            SrsDayStartHour = 4
        };

        var startUtc = new DateTime(2026, 3, 16, 8, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 23, 8, 0, 0, DateTimeKind.Utc);

        context.Users.Add(new User { Id = userId, Email = "full@example.com", UserName = "full@example.com" });
        context.Languages.Add(spanish);
        context.UserSettings.Add(settings);

        // Previous period: 1000 words, 30m listening, 2 reviews
        context.UserActivities.AddRange(
            new UserActivity
            {
                UserId = userId,
                LanguageId = spanish.LanguageId,
                ActivityType = "Reading",
                WordCount = 1000,
                Timestamp = new DateTime(2026, 3, 12, 12, 0, 0, DateTimeKind.Utc)
            },
            new UserActivity
            {
                UserId = userId,
                LanguageId = spanish.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 1800,
                Timestamp = new DateTime(2026, 3, 12, 13, 0, 0, DateTimeKind.Utc)
            },
            // Current period: 1500 words (+50%), 3600s (+100%) across 2 consecutive days for streak
            new UserActivity
            {
                UserId = userId,
                LanguageId = spanish.LanguageId,
                ActivityType = "Reading",
                WordCount = 1000,
                Timestamp = new DateTime(2026, 3, 21, 10, 0, 0, DateTimeKind.Utc)
            },
            new UserActivity
            {
                UserId = userId,
                LanguageId = spanish.LanguageId,
                ActivityType = "Reading",
                WordCount = 500,
                Timestamp = new DateTime(2026, 3, 22, 10, 0, 0, DateTimeKind.Utc)
            },
            new UserActivity
            {
                UserId = userId,
                LanguageId = spanish.LanguageId,
                ActivityType = "Listening",
                WordCount = 0,
                ListeningDurationSeconds = 3600,
                Timestamp = new DateTime(2026, 3, 22, 11, 0, 0, DateTimeKind.Utc)
            });

        // Words: 1 older known word + 2 newly known words in period + 1 newly saved learning word
        var w1 = new Word { WordId = 1, UserId = userId, LanguageId = spanish.LanguageId, Term = "hola", Status = 5, CreatedAt = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc) };
        var w2 = new Word { WordId = 2, UserId = userId, LanguageId = spanish.LanguageId, Term = "libro", Status = 4, CreatedAt = new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc), LastStatusEditedAt = new DateTime(2026, 3, 18, 12, 0, 0, DateTimeKind.Utc) };
        var w3 = new Word { WordId = 3, UserId = userId, LanguageId = spanish.LanguageId, Term = "sol", Status = 5, CreatedAt = new DateTime(2026, 3, 19, 12, 0, 0, DateTimeKind.Utc) };
        var w4 = new Word { WordId = 4, UserId = userId, LanguageId = spanish.LanguageId, Term = "nuevo", Status = 2, CreatedAt = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc) };
        context.Words.AddRange(w1, w2, w3, w4);

        // SRS cards: 1 due review, 1 due learning, 1 new card, 1 suspended due (excluded)
        var c1 = new SrsCardReview { SrsCardReviewId = 1, UserId = userId, WordId = w1.WordId, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 22, 4, 0, 0, DateTimeKind.Utc) };
        var c2 = new SrsCardReview { SrsCardReviewId = 2, UserId = userId, WordId = w2.WordId, IsLearning = true, LastReviewedAt = new DateTime(2026, 3, 22, 10, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 23, 7, 0, 0, DateTimeKind.Utc) };
        var c3 = new SrsCardReview { SrsCardReviewId = 3, UserId = userId, WordId = w3.WordId, IsLearning = false, LastReviewedAt = null, NextReviewAt = new DateTime(2026, 3, 22, 0, 0, 0, DateTimeKind.Utc) };
        var c4 = new SrsCardReview { SrsCardReviewId = 4, UserId = userId, WordId = w4.WordId, IsSuspended = true, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 20, 0, 0, 0, DateTimeKind.Utc) };
        context.SrsCardReviews.AddRange(c1, c2, c3, c4);

        // SRS logs:
        // Previous period: 2 reviews
        // Current period:
        //   - c1 first review on 2026-03-21: Review, Grade 0 (fail) -> counts for retention (0/1)
        //   - c1 second review same StudyDay 2026-03-21: Review, Grade 2 -> ignored by first-review retention rule
        //   - c2 on 2026-03-22: Review, Grade 2, 10 -> 25 days (matured! counts for retention 1/2 = 50%)
        //   - Reading credit log -> must be excluded from all SRS review stats
        context.SrsReviewLogs.AddRange(
            new SrsReviewLog { UserId = userId, SrsCardReviewId = c1.SrsCardReviewId, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 5, NewInterval = 10, ReviewedAt = new DateTime(2026, 3, 12, 9, 0, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = c2.SrsCardReviewId, Kind = (int)SrsReviewKind.Learn, Grade = 2, OldInterval = 0, NewInterval = 1, ReviewedAt = new DateTime(2026, 3, 12, 9, 5, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = c1.SrsCardReviewId, Kind = (int)SrsReviewKind.Review, Grade = 0, OldInterval = 10, NewInterval = 1, DurationMs = 60000, StudyDay = new DateOnly(2026, 3, 21), ReviewedAt = new DateTime(2026, 3, 21, 9, 0, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = c1.SrsCardReviewId, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 1, NewInterval = 4, DurationMs = 30000, StudyDay = new DateOnly(2026, 3, 21), ReviewedAt = new DateTime(2026, 3, 21, 9, 5, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = c2.SrsCardReviewId, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 10, NewInterval = 25, DurationMs = 30000, StudyDay = new DateOnly(2026, 3, 22), ReviewedAt = new DateTime(2026, 3, 22, 9, 0, 0, DateTimeKind.Utc) },
            new SrsReviewLog { UserId = userId, SrsCardReviewId = c3.SrsCardReviewId, Kind = (int)SrsReviewKind.Reading, Grade = 2, OldInterval = 1, NewInterval = 2, DurationMs = 60000, ReviewedAt = new DateTime(2026, 3, 22, 12, 0, 0, DateTimeKind.Utc) });

        // Completed items
        context.Books.Add(new Book { BookId = 1, UserId = userId, LanguageId = spanish.LanguageId, Title = "El Principito", IsFinished = true, LastReadAt = new DateTime(2026, 3, 20, 15, 0, 0, DateTimeKind.Utc) });
        context.Texts.Add(new Text { TextId = 1, UserId = userId, LanguageId = spanish.LanguageId, Title = "Podcast 1", IsAudioLesson = true, IsFinished = true, LastCompletedAt = new DateTime(2026, 3, 21, 16, 0, 0, DateTimeKind.Utc) });

        // Goals (must NOT be mutated by report generation)
        context.UserGoals.AddRange(
            new UserGoal { GoalId = 1, UserId = userId, LanguageId = spanish.LanguageId, GoalType = GoalType.WordsRead, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Weekly, TargetValue = 1000, CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) },
            new UserGoal { GoalId = 2, UserId = userId, GoalType = GoalType.WordsKnown, Mode = GoalMode.Milestone, Recurrence = GoalRecurrence.None, TargetValue = 10, Title = "First 10 Known", CreatedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) });

        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None, isScheduledWeeklyReport: true);

        Assert.True(result.Sent);
        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        var fields = GetEmbedFields(embed);

        Assert.Equal("1,500 (+50%)\nAvg 750/day", fields["Words Read"]);
        Assert.Equal("1h (+100%)\nAvg 30m/day", fields["Listening"]);
        Assert.Equal("2/7 days\nStreak: 2d", fields["Consistency"]);
        Assert.Equal("3 (+50%)\n50% ret \u00b7 2m \u00b7 1 matured", fields["SRS Reviews"]);
        Assert.Equal("+2 known\n3 total \u00b7 +2 saved", fields["Vocabulary"]);
        Assert.Equal("2 due\n1 new waiting", fields["SRS Queue"]);
        Assert.Contains("3 sessions (2 read, 1 listened)", fields["Highlights"]);
        Assert.Contains("Top day: 2026-03-21", fields["Highlights"]);
        Assert.Contains("Books: El Principito", fields["Completed"]);
        Assert.Contains("1 lesson finished", fields["Completed"]);
        Assert.Contains("Weekly Words (Spanish): 1,500 / 1,000 (150%)", fields["Goals"]);
        Assert.Contains("First 10 Known: 3 / 10 (30%)", fields["Goals"]);
        Assert.Contains("**Spanish** \u2014 1,500 words, 1h, 3 sessions, 3 reviews, +2 known", fields["Languages"]);

        // Ensure read-only goal computation did not write period rollover rows
        Assert.Empty(await context.UserGoalPeriods.ToListAsync());
    }

    [Fact]
    public async Task SendReportForUserAsync_SrsOnlyActivity_DoesNotShowZeroActivityStatus()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var german = new Language { LanguageId = 2, Name = "German", Code = "de" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };

        context.Users.Add(new User { Id = userId, Email = "srs@example.com", UserName = "srs@example.com" });
        context.Languages.Add(german);
        context.UserSettings.Add(settings);
        var word = new Word { WordId = 10, UserId = userId, LanguageId = german.LanguageId, Term = "Haus", Status = 3 };
        var card = new SrsCardReview { SrsCardReviewId = 10, UserId = userId, WordId = word.WordId, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 28, 0, 0, 0, DateTimeKind.Utc) };
        context.Words.Add(word);
        context.SrsCardReviews.Add(card);
        context.SrsReviewLogs.Add(new SrsReviewLog
        {
            UserId = userId,
            SrsCardReviewId = card.SrsCardReviewId,
            Kind = (int)SrsReviewKind.Review,
            Grade = 2,
            OldInterval = 3,
            NewInterval = 8,
            DurationMs = 60000,
            ReviewedAt = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.False(fields.ContainsKey("Status"));
        Assert.Contains("1 (new)", fields["SRS Reviews"]);
        Assert.Contains("100% ret", fields["SRS Reviews"]);
        Assert.Equal("All caught up", fields["SRS Queue"]);
        Assert.Contains("**German**", fields["Languages"]);
        Assert.Contains("1 review", fields["Languages"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_ZeroActivityWithDueCards_ShowsDueQueueNudge()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var spanish = new Language { LanguageId = 1, Name = "Spanish", Code = "es" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };

        context.Users.Add(new User { Id = userId, Email = "idle@example.com", UserName = "idle@example.com" });
        context.Languages.Add(spanish);
        context.UserSettings.Add(settings);
        var w1 = new Word { WordId = 1, UserId = userId, LanguageId = spanish.LanguageId, Term = "uno", Status = 2 };
        var w2 = new Word { WordId = 2, UserId = userId, LanguageId = spanish.LanguageId, Term = "dos", Status = 2 };
        context.Words.AddRange(w1, w2);
        context.SrsCardReviews.AddRange(
            new SrsCardReview { SrsCardReviewId = 1, UserId = userId, WordId = w1.WordId, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc) },
            new SrsCardReview { SrsCardReviewId = 2, UserId = userId, WordId = w2.WordId, IsLearning = false, LastReviewedAt = null, NextReviewAt = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc) });
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.Contains("No activity", fields["Status"]);
        Assert.Equal("1 card due for review, 1 new waiting", fields["SRS Queue"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_BucketsDaysAndTopDayInUserLocalTimezone()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var french = new Language { LanguageId = 1, Name = "French", Code = "fr" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordTimezoneOffsetMinutes = 120 // UTC+2
        };

        context.Users.Add(new User { Id = userId, Email = "tz@example.com", UserName = "tz@example.com" });
        context.Languages.Add(french);
        context.UserSettings.Add(settings);
        // 2026-03-20 23:30 UTC is 2026-03-21 01:30 local (UTC+2)
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            LanguageId = french.LanguageId,
            ActivityType = "Reading",
            WordCount = 500,
            Timestamp = new DateTime(2026, 3, 20, 23, 30, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 22, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 22, 0, 0, DateTimeKind.Utc);

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        Assert.Equal("2026-03-15 \u2014 2026-03-21", embed.GetProperty("description").GetString());
        var fields = GetEmbedFields(embed);
        Assert.Contains("Top day: 2026-03-21 (500 words)", fields["Highlights"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_AllTimeWithNegativeTimezoneOffset_DoesNotThrow()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordTimezoneOffsetMinutes = -300 // UTC-5
        };

        context.Users.Add(new User { Id = userId, Email = "alltime@example.com", UserName = "alltime@example.com" });
        context.UserSettings.Add(settings);
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(
            settings,
            DateTime.MinValue,
            new DateTime(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);

        Assert.True(result.Sent);
        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        Assert.Equal("All time", embed.GetProperty("description").GetString());
    }

    [Fact]
    public async Task SendReportForUserAsync_WebhookFailure_DoesNotEchoResponseBody()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler
        {
            ResponseStatusCode = HttpStatusCode.InternalServerError,
            ResponseReasonPhrase = "Internal Server Error",
            ResponseBody = "SENSITIVE_INTERNAL_DEBUG_BODY"
        };
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };
        context.Users.Add(new User { Id = userId, Email = "fail@example.com", UserName = "fail@example.com" });
        context.UserSettings.Add(settings);
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(
            settings,
            new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);

        Assert.False(result.Sent);
        Assert.False(result.Skipped);
        Assert.NotNull(result.Reason);
        Assert.Contains("500", result.Reason);
        Assert.DoesNotContain("SENSITIVE_INTERNAL_DEBUG_BODY", result.Reason);

        // Empty HTTP/2-style ReasonPhrase must not leave a trailing space before the period
        handler.ResponseReasonPhrase = string.Empty;
        var emptyReasonResult = await service.SendReportForUserAsync(
            settings,
            new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);
        Assert.False(emptyReasonResult.Sent);
        Assert.Equal("Discord webhook returned 500.", emptyReasonResult.Reason);
    }

    [Fact]
    public async Task SendDueWeeklyReportsAsync_NullOrUnreadableWebhookAndPerUserFailure_IsolatesFailuresAndSavesEarlierUsers()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .EnableServiceProviderCaching(false)
            .Options;

        var provider1 = new EphemeralDataProtectionProvider();
        var provider2 = new EphemeralDataProtectionProvider();

        var user1 = Guid.NewGuid();
        var user2Unreadable = Guid.NewGuid();
        var user3Fails = Guid.NewGuid();

        await using (var seedCtx = new AppDbContext(options))
        {
            await seedCtx.Database.EnsureCreatedAsync();
            seedCtx.Users.AddRange(
                new User { Id = user1, Email = "u1@example.com", UserName = "u1@example.com" },
                new User { Id = user2Unreadable, Email = "u2@example.com", UserName = "u2@example.com" },
                new User { Id = user3Fails, Email = "u3@example.com", UserName = "u3@example.com" });
            seedCtx.UserSettings.Add(new UserSettings
            {
                UserId = user2Unreadable,
                DiscordWeeklyReportEnabled = true,
                DiscordWebhookUrl = UserSettingsSecretProtector.Protect(
                    provider1.CreateProtector(UserSettingsSecretProtector.Purpose),
                    "https://discord.com/api/webhooks/unreadable/token")
            });
            await seedCtx.SaveChangesAsync();
        }

        // With provider2, user2's encrypted URL fails decryption -> null in C#;
        // user1 and user3 use URLs encrypted under provider2.
        await using (var ctx = new AppDbContext(options, provider2))
        {
            ctx.UserSettings.AddRange(
                new UserSettings
                {
                    UserId = user1,
                    DiscordWeeklyReportEnabled = true,
                    DiscordWebhookUrl = "https://discord.com/api/webhooks/u1/good"
                },
                new UserSettings
                {
                    UserId = user3Fails,
                    DiscordWeeklyReportEnabled = true,
                    DiscordWebhookUrl = "https://discord.com/api/webhooks/u3/fail"
                });
            await ctx.SaveChangesAsync();

            var handler = new CapturingHttpMessageHandler
            {
                OnSendAsync = (req, _) =>
                {
                    if (req.RequestUri?.ToString().Contains("/u3/fail", StringComparison.Ordinal) == true)
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                    }
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
                }
            };
            var loggedErrors = new List<string>();
            var service = new DiscordReportService(
                ctx,
                new StubHttpClientFactory(handler),
                new ListLogger<DiscordReportService>(loggedErrors));

            var nowUtc = new DateTime(2026, 3, 23, 10, 0, 0, DateTimeKind.Utc); // Monday
            var result = await service.SendDueWeeklyReportsAsync(
                new DiscordReportOptions { Enabled = true },
                nowUtc,
                forceSend: false,
                CancellationToken.None);

            Assert.True(result.SentCount == 1, $"Sent={result.SentCount}, Skipped={result.SkippedCount}, Failed={result.FailedCount}, Errors={string.Join(" | ", loggedErrors)}");
            Assert.Equal(3, result.TargetCount);
            Assert.Equal(1, result.SkippedCount); // user2 unreadable webhook
            Assert.Equal(1, result.SentCount);    // user1 sent
            Assert.Equal(1, result.FailedCount);  // user3 HTTP 500
        }

        await using (var verifyCtx = new AppDbContext(options, provider2))
        {
            var s1 = await verifyCtx.UserSettings.SingleAsync(us => us.UserId == user1);
            var s3 = await verifyCtx.UserSettings.SingleAsync(us => us.UserId == user3Fails);
            Assert.Equal(new DateTime(2026, 3, 23, 8, 0, 0, DateTimeKind.Utc), s1.DiscordWeeklyReportLastSentAt);
            Assert.Null(s3.DiscordWeeklyReportLastSentAt);
        }
    }

    [Fact]
    public async Task SendDueWeeklyReportsAsync_DryRun_DoesNotMutateWebhookOrLastSentAt()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        const string originalUrl = "  https://DISCORD.com/api/webhooks/123/abc  ";
        context.Users.Add(new User { Id = userId, Email = "dry@example.com", UserName = "dry@example.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = originalUrl
        });
        await context.SaveChangesAsync();

        var result = await service.SendDueWeeklyReportsAsync(
            new DiscordReportOptions { Enabled = true, DryRun = true },
            new DateTime(2026, 3, 23, 10, 0, 0, DateTimeKind.Utc),
            forceSend: true,
            CancellationToken.None);

        Assert.Equal(1, result.PreparedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Equal(0, result.SentCount);
        Assert.Empty(handler.Requests);

        var saved = await context.UserSettings.AsNoTracking().SingleAsync(us => us.UserId == userId);
        Assert.Equal(originalUrl, saved.DiscordWebhookUrl);
        Assert.Null(saved.DiscordWeeklyReportLastSentAt);
    }

    [Fact]
    public async Task SendReportForUserAsync_NegativeAndHugeDeltas_DoNotDivideByZeroInvertSignOrOverflow()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var spanish = new Language { LanguageId = 1, Name = "Spanish", Code = "es" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };
        context.Users.Add(new User { Id = userId, Email = "delta@example.com", UserName = "delta@example.com" });
        context.Languages.Add(spanish);
        context.UserSettings.Add(settings);

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        // Case 1: previous words = 0, current words = -50; previous listening = -100s, current = +500s
        context.UserActivities.AddRange(
            new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "ManualListening", WordCount = 0, ListeningDurationSeconds = -100, Timestamp = new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "ManualReading", WordCount = -50, Timestamp = new DateTime(2026, 3, 18, 10, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "ManualListening", WordCount = 0, ListeningDurationSeconds = 500, Timestamp = new DateTime(2026, 3, 18, 11, 0, 0, DateTimeKind.Utc) },
            // Huge goal progress ratio (25,000,000 / 1 -> 2,500,000,000% > int.MaxValue)
            new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "Reading", WordCount = 25_000_000, Timestamp = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc) });

        context.UserGoals.Add(new UserGoal
        {
            GoalId = 1,
            UserId = userId,
            GoalType = GoalType.WordsRead,
            Mode = GoalMode.Milestone,
            Recurrence = GoalRecurrence.None,
            TargetValue = 1,
            Title = "Huge Goal"
        });
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);

        Assert.True(result.Sent);
        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.Equal("-50", fields["Words Read"]); // no (-2147483648%) or (new)
        Assert.DoesNotContain("-600%", fields["Listening"]); // negative baseline omits inverted %
        Assert.DoesNotContain("-2147483648", fields["Goals"]);
        Assert.Contains("Huge Goal:", fields["Goals"]);
        Assert.DoesNotContain("(0%)", fields["Goals"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_ReopenedOldFinishedBook_NotReportedAsCompleted()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var spanish = new Language { LanguageId = 1, Name = "Spanish", Code = "es" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };
        context.Users.Add(new User { Id = userId, Email = "reopen@example.com", UserName = "reopen@example.com" });
        context.Languages.Add(spanish);
        context.UserSettings.Add(settings);

        // Finished 2 months ago, but opened in the current week (LastReadAt bumped)
        var oldBook = new Book
        {
            BookId = 10,
            UserId = userId,
            LanguageId = 1,
            Title = "Old Finished Book",
            IsFinished = true,
            LastReadAt = new DateTime(2026, 3, 19, 12, 0, 0, DateTimeKind.Utc)
        };
        context.Books.Add(oldBook);
        context.Texts.Add(new Text
        {
            TextId = 10,
            BookId = 10,
            UserId = userId,
            LanguageId = 1,
            Title = "Ch 1",
            IsFinished = true,
            LastCompletedAt = new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc)
        });
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            LanguageId = 1,
            ActivityType = "Reading",
            WordCount = 100,
            Timestamp = new DateTime(2026, 3, 19, 12, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(
            settings,
            new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);

        Assert.True(result.Sent);
        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.False(fields.ContainsKey("Completed"));
    }

    [Fact]
    public async Task SendReportForUserAsync_FormatsInvariantlyUnderNonEnglishCulture()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var deCulture = CultureInfo.GetCultureInfo("de-DE");
            CultureInfo.CurrentCulture = deCulture;
            CultureInfo.CurrentUICulture = deCulture;

            using var context = CreateDbContext();
            var handler = new CapturingHttpMessageHandler();
            var service = new DiscordReportService(
                context,
                new StubHttpClientFactory(handler),
                NullLogger<DiscordReportService>.Instance);

            var userId = Guid.NewGuid();
            var lang = new Language { LanguageId = 1, Name = "German", Code = "de" };
            var settings = new UserSettings { UserId = userId, DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test" };
            context.Users.Add(new User { Id = userId, Email = "de@example.com", UserName = "de@example.com" });
            context.Languages.Add(lang);
            context.UserSettings.Add(settings);
            context.UserActivities.Add(new UserActivity
            {
                UserId = userId,
                LanguageId = 1,
                ActivityType = "Reading",
                WordCount = 1500,
                Timestamp = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc)
            });

            var word = new Word { WordId = 1, UserId = userId, LanguageId = 1, Term = "der", Status = 3 };
            var c1 = new SrsCardReview { SrsCardReviewId = 1, UserId = userId, WordId = 1, IsLearning = false, LastReviewedAt = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc), NextReviewAt = new DateTime(2026, 3, 25, 0, 0, 0, DateTimeKind.Utc) };
            context.Words.Add(word);
            context.SrsCardReviews.Add(c1);
            context.SrsReviewLogs.AddRange(
                new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Kind = (int)SrsReviewKind.Review, Grade = 2, OldInterval = 2, NewInterval = 5, StudyDay = new DateOnly(2026, 3, 19), ReviewedAt = new DateTime(2026, 3, 19, 12, 0, 0, DateTimeKind.Utc) },
                new SrsReviewLog { UserId = userId, SrsCardReviewId = 1, Kind = (int)SrsReviewKind.Review, Grade = 0, OldInterval = 5, NewInterval = 1, StudyDay = new DateOnly(2026, 3, 20), ReviewedAt = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc) });
            await context.SaveChangesAsync();

            var result = await service.SendReportForUserAsync(
                settings,
                new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc),
                false,
                CancellationToken.None);

            Assert.True(result.Sent);
            var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
            Assert.Equal("2026-03-21T00:00:00Z", embed.GetProperty("timestamp").GetString());
            var fields = GetEmbedFields(embed);
            Assert.StartsWith("1,500", fields["Words Read"]);
            Assert.Contains("50% ret", fields["SRS Reviews"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    [Fact]
    public async Task SendReportForUserAsync_WebhookExceptions_SanitizeErrorsAndPropagateCancellation()
    {
        using var context = CreateDbContext();
        var userId = Guid.NewGuid();
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test"
        };
        context.Users.Add(new User { Id = userId, Email = "ex@example.com", UserName = "ex@example.com" });
        context.UserSettings.Add(settings);
        await context.SaveChangesAsync();

        var startUtc = new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc);

        // Generic exception must not leak internal details
        var genericService = new DiscordReportService(
            context,
            new StubHttpClientFactory(new CapturingHttpMessageHandler
            {
                OnSendAsync = (_, _) => throw new HttpRequestException("INTERNAL_DNS_SOCKET_DETAIL")
            }),
            NullLogger<DiscordReportService>.Instance);
        var genericResult = await genericService.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);
        Assert.False(genericResult.Sent);
        Assert.Equal("Failed to send Discord webhook.", genericResult.Reason);
        Assert.DoesNotContain("INTERNAL_DNS_SOCKET_DETAIL", genericResult.Reason);

        // PublicAddressGuard rejection maps cleanly (direct and SocketsHttpHandler-wrapped)
        var guardService = new DiscordReportService(
            context,
            new StubHttpClientFactory(new CapturingHttpMessageHandler
            {
                OnSendAsync = (_, _) => throw new NotPublicAddressException("10.0.0.5 is private")
            }),
            NullLogger<DiscordReportService>.Instance);
        var guardResult = await guardService.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None);
        Assert.False(guardResult.Sent);
        Assert.Equal("Discord webhook host is not a public internet address.", guardResult.Reason);

        using var realGuardHandler = PublicAddressGuard.CreateHandler();
        var realGuardService = new DiscordReportService(
            context,
            new StubHttpClientFactory(realGuardHandler),
            NullLogger<DiscordReportService>.Instance,
            reportOptions: Microsoft.Extensions.Options.Options.Create(new DiscordReportOptions
            {
                AllowedReportRelayHosts = ["localhost"]
            }));
        var localhostSettings = new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://localhost/webhook/report/tok"
        };
        var realGuardResult = await realGuardService.SendReportForUserAsync(localhostSettings, startUtc, endUtc, false, CancellationToken.None);
        Assert.False(realGuardResult.Sent);
        Assert.Equal("Discord webhook host is not a public internet address.", realGuardResult.Reason);

        // Caller cancellation propagates
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelService = new DiscordReportService(
            context,
            new StubHttpClientFactory(new CapturingHttpMessageHandler
            {
                OnSendAsync = (_, ct) => Task.FromCanceled<HttpResponseMessage>(ct)
            }),
            NullLogger<DiscordReportService>.Instance);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelService.SendReportForUserAsync(settings, startUtc, endUtc, false, cts.Token));
    }

    [Fact]
    public async Task SendReportForUserAsync_AllTimeWithData_ShowsEarliestDateAndOmitsDeltas()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var lang = new Language { LanguageId = 1, Name = "Japanese", Code = "ja" };
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
            DiscordTimezoneOffsetMinutes = -300
        };
        context.Users.Add(new User { Id = userId, Email = "alldata@example.com", UserName = "alldata@example.com" });
        context.Languages.Add(lang);
        context.UserSettings.Add(settings);
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            LanguageId = 1,
            ActivityType = "Reading",
            WordCount = 800,
            Timestamp = new DateTime(2025, 11, 2, 15, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(
            settings,
            DateTime.MinValue,
            new DateTime(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);

        Assert.True(result.Sent);
        var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
        Assert.Equal("All time (2025-11-02 \u2014 2026-03-21)", embed.GetProperty("description").GetString());
        var fields = GetEmbedFields(embed);
        Assert.Equal("800\nAvg 800/day", fields["Words Read"]);
        Assert.Equal("1 active day", fields["Consistency"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_SubMinuteDuration_FormatsAsLessThanOneMinute()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var lang = new Language { LanguageId = 1, Name = "Italian", Code = "it" };
        var settings = new UserSettings { UserId = userId, DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test" };
        context.Users.Add(new User { Id = userId, Email = "sub@example.com", UserName = "sub@example.com" });
        context.Languages.Add(lang);
        context.UserSettings.Add(settings);
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            LanguageId = 1,
            ActivityType = "Listening",
            WordCount = 0,
            ListeningDurationSeconds = 35,
            Timestamp = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc)
        });
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(
            settings,
            new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);

        Assert.True(result.Sent);
        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.StartsWith("<1m (new)", fields["Listening"]);
    }

    [Fact]
    public async Task SendReportForUserAsync_MidWeekGoalsTruncationAndRelayContent()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance,
            reportOptions: Microsoft.Extensions.Options.Options.Create(new DiscordReportOptions
            {
                AllowedReportRelayHosts = ["relay.example"]
            }));

        var userId = Guid.NewGuid();
        var settings = new UserSettings
        {
            UserId = userId,
            DiscordWebhookUrl = "https://relay.example/webhook/report/tok"
        };
        context.Users.Add(new User { Id = userId, Email = "relay@example.com", UserName = "relay@example.com" });

        // 10 languages so Languages field exceeds 8 and tests truncation
        for (int i = 1; i <= 10; i++)
        {
            context.Languages.Add(new Language { LanguageId = i, Name = $"LanguageWithAVeryLongDisplayNameNumber{i:D2}_{new string('X', 80)}", Code = $"l{i}" });
            context.UserActivities.Add(new UserActivity
            {
                UserId = userId,
                LanguageId = i,
                ActivityType = "Reading",
                WordCount = 100 * i,
                Timestamp = new DateTime(2026, 3, 18, 10, 0, 0, DateTimeKind.Utc)
            });
        }
        // Plus one activity on Sunday (before Monday 2026-03-16 ISO week start) for a Thursday manual report
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            LanguageId = 1,
            ActivityType = "Reading",
            WordCount = 5000,
            Timestamp = new DateTime(2026, 3, 15, 10, 0, 0, DateTimeKind.Utc)
        });
        context.UserActivities.Add(new UserActivity
        {
            UserId = userId,
            LanguageId = 1,
            ActivityType = "Listening",
            WordCount = 0,
            ListeningDurationSeconds = 1800,
            Timestamp = new DateTime(2026, 3, 18, 12, 0, 0, DateTimeKind.Utc)
        });

        // 4 finished books (tests >3 cap)
        for (int b = 1; b <= 4; b++)
        {
            context.Books.Add(new Book { BookId = b, UserId = userId, LanguageId = 1, Title = $"Book {b}", IsFinished = true, LastReadAt = new DateTime(2026, 3, 18, 10 + b, 0, 0, DateTimeKind.Utc) });
        }

        // 6 goals (tests >5 cap, Monthly, Weekly ISO week vs rolling, Delta, ListeningSeconds)
        context.UserGoals.AddRange(
            new UserGoal { GoalId = 1, UserId = userId, LanguageId = 1, GoalType = GoalType.WordsRead, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Weekly, TargetValue = 1000, Title = "Weekly L1" },
            new UserGoal { GoalId = 2, UserId = userId, LanguageId = 1, GoalType = GoalType.ListeningSeconds, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.Monthly, TargetValue = 3600, Title = "Monthly Listen" },
            new UserGoal { GoalId = 3, UserId = userId, LanguageId = 1, GoalType = GoalType.WordsRead, Mode = GoalMode.Delta, Recurrence = GoalRecurrence.None, TargetValue = 1000, BaselineValue = 6000, Title = "Delta Negative" },
            new UserGoal { GoalId = 4, UserId = userId, GoalType = GoalType.WordsRead, Mode = GoalMode.Milestone, Recurrence = GoalRecurrence.None, TargetValue = 10000 },
            new UserGoal { GoalId = 5, UserId = userId, GoalType = GoalType.WordsKnown, Mode = GoalMode.Milestone, Recurrence = GoalRecurrence.None, TargetValue = 100 },
            new UserGoal { GoalId = 6, UserId = userId, GoalType = GoalType.ListeningSeconds, Mode = GoalMode.Milestone, Recurrence = GoalRecurrence.None, TargetValue = 7200 });

        context.UserSettings.Add(settings);
        await context.SaveChangesAsync();

        // Manual 7-day report ending Thursday 2026-03-19 12:00 UTC -> ISO week started Monday 2026-03-16 (excludes Sunday 2026-03-15's 5000 words)
        var result = await service.SendReportForUserAsync(
            settings,
            new DateTime(2026, 3, 12, 12, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 19, 12, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None,
            isScheduledWeeklyReport: false);

        Assert.True(result.Sent);
        using var doc = JsonDocument.Parse(handler.FirstPayloadContent!);
        var content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("Activity report:", content);
        Assert.Contains("words", content);
        Assert.Contains("30m listening", content);

        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.Contains("Weekly L1: 100 / 1,000 (10%)", fields["Goals"]);
        Assert.Contains("Monthly Listen: 30m / 1h (50%)", fields["Goals"]);
        Assert.Contains("Delta Negative: -900 / 1,000 (0%)", fields["Goals"]);
        Assert.Contains("...and 1 more", fields["Goals"]);
        Assert.Contains("(+1 more)", fields["Completed"]);
        Assert.True(fields["Languages"].Length <= 1024);
    }

    [Fact]
    public async Task SendReportForUserAsync_UnrecognizedAndZeroWordActivities_DoNotInflateSessionsOrLanguages()
    {
        using var context = CreateDbContext();
        var handler = new CapturingHttpMessageHandler();
        var service = new DiscordReportService(
            context,
            new StubHttpClientFactory(handler),
            NullLogger<DiscordReportService>.Instance);

        var userId = Guid.NewGuid();
        var lang = new Language { LanguageId = 1, Name = "Polish", Code = "pl" };
        var settings = new UserSettings { UserId = userId, DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test" };
        context.Users.Add(new User { Id = userId, Email = "zeroact@example.com", UserName = "zeroact@example.com" });
        context.Languages.Add(lang);
        context.UserSettings.Add(settings);
        context.UserActivities.AddRange(
            new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "BookFinished", WordCount = 0, Timestamp = new DateTime(2026, 3, 18, 10, 0, 0, DateTimeKind.Utc) },
            new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "UnknownType", WordCount = 50, Timestamp = new DateTime(2026, 3, 18, 11, 0, 0, DateTimeKind.Utc) });
        await context.SaveChangesAsync();

        var result = await service.SendReportForUserAsync(
            settings,
            new DateTime(2026, 3, 14, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 21, 0, 0, 0, DateTimeKind.Utc),
            false,
            CancellationToken.None);

        Assert.True(result.Sent);
        var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
        Assert.Contains("No activity recorded", fields["Status"]);
        Assert.False(fields.ContainsKey("Languages"));
    }

    [Fact]
    public async Task SendReportForUserAsync_MidnightScheduledReport_DoesNotGrantExtraGraceDayForStreak()
    {
        // Monday 00:00 UTC+2 -> startUtc = 2026-03-15 22:00Z, endUtc = 2026-03-22 22:00Z.
        // Display period covers 2026-03-16 .. 2026-03-22, and Sunday (2026-03-22) has fully ended.
        var startUtc = new DateTime(2026, 3, 15, 22, 0, 0, DateTimeKind.Utc);
        var endUtc = new DateTime(2026, 3, 22, 22, 0, 0, DateTimeKind.Utc);

        // Case 1: Studied Friday & Saturday local, missed Sunday local -> streak must be 0.
        using (var context = CreateDbContext())
        {
            var handler = new CapturingHttpMessageHandler();
            var service = new DiscordReportService(context, new StubHttpClientFactory(handler), NullLogger<DiscordReportService>.Instance);
            var userId = Guid.NewGuid();
            var settings = new UserSettings
            {
                UserId = userId,
                DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
                DiscordTimezoneOffsetMinutes = 120,
                DiscordWeeklyReportHourLocal = 0
            };
            context.Users.Add(new User { Id = userId, Email = "midnight1@example.com", UserName = "midnight1@example.com" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
            context.UserSettings.Add(settings);
            context.UserActivities.AddRange(
                new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "Reading", WordCount = 100, Timestamp = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc) },
                new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "Reading", WordCount = 100, Timestamp = new DateTime(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc) });
            await context.SaveChangesAsync();

            var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None, isScheduledWeeklyReport: true);

            Assert.True(result.Sent);
            var embed = ExtractFirstEmbed(handler.FirstPayloadContent);
            Assert.Equal("2026-03-16 \u2014 2026-03-22", embed.GetProperty("description").GetString());
            var fields = GetEmbedFields(embed);
            Assert.DoesNotContain("Streak:", fields["Consistency"]);
        }

        // Case 2: Studied Saturday & Sunday local (23:00 local = 21:00 UTC) -> streak must be 2d.
        using (var context = CreateDbContext())
        {
            var handler = new CapturingHttpMessageHandler();
            var service = new DiscordReportService(context, new StubHttpClientFactory(handler), NullLogger<DiscordReportService>.Instance);
            var userId = Guid.NewGuid();
            var settings = new UserSettings
            {
                UserId = userId,
                DiscordWebhookUrl = "https://discord.com/api/webhooks/test/test",
                DiscordTimezoneOffsetMinutes = 120,
                DiscordWeeklyReportHourLocal = 0
            };
            context.Users.Add(new User { Id = userId, Email = "midnight2@example.com", UserName = "midnight2@example.com" });
            context.Languages.Add(new Language { LanguageId = 1, Name = "Spanish", Code = "es" });
            context.UserSettings.Add(settings);
            context.UserActivities.AddRange(
                new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "Reading", WordCount = 100, Timestamp = new DateTime(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc) },
                new UserActivity { UserId = userId, LanguageId = 1, ActivityType = "Reading", WordCount = 100, Timestamp = new DateTime(2026, 3, 22, 21, 0, 0, DateTimeKind.Utc) });
            await context.SaveChangesAsync();

            var result = await service.SendReportForUserAsync(settings, startUtc, endUtc, false, CancellationToken.None, isScheduledWeeklyReport: true);

            Assert.True(result.Sent);
            var fields = GetEmbedFields(ExtractFirstEmbed(handler.FirstPayloadContent));
            Assert.Contains("Streak: 2d", fields["Consistency"]);
        }
    }

    private static AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CapturingHttpMessageHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? OnSendAsync { get; set; }
        public HttpStatusCode ResponseStatusCode { get; set; } = HttpStatusCode.NoContent;
        public string? ResponseReasonPhrase { get; set; }
        public string ResponseBody { get; set; } = string.Empty;
        public string? FirstPayloadContent { get; private set; }
        public string? LastPayloadContent { get; private set; }
        public List<CapturedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content != null)
            {
                LastPayloadContent = await request.Content.ReadAsStringAsync(cancellationToken);
                FirstPayloadContent ??= LastPayloadContent;
                Requests.Add(new CapturedRequest(
                    request.RequestUri?.ToString(),
                    request.Content.Headers.ContentType?.ToString(),
                    LastPayloadContent));
            }
            else
            {
                Requests.Add(new CapturedRequest(
                    request.RequestUri?.ToString(),
                    null,
                    null));
            }

            if (OnSendAsync != null)
            {
                return await OnSendAsync(request, cancellationToken);
            }

            var response = new HttpResponseMessage(ResponseStatusCode)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json")
            };
            if (ResponseReasonPhrase != null)
            {
                response.ReasonPhrase = ResponseReasonPhrase;
            }
            return response;
        }
    }

    private static JsonElement ExtractFirstEmbed(string? rawPayload)
    {
        Assert.NotNull(rawPayload);
        using var doc = JsonDocument.Parse(rawPayload!);
        var embeds = doc.RootElement.GetProperty("embeds");
        Assert.True(embeds.GetArrayLength() > 0, "Expected at least one embed");
        return embeds[0].Clone();
    }

    private static Dictionary<string, string> GetEmbedFields(JsonElement embed)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (embed.TryGetProperty("fields", out var fields))
        {
            foreach (var field in fields.EnumerateArray())
            {
                var name = field.GetProperty("name").GetString()!;
                var value = field.GetProperty("value").GetString()!;
                result[name] = value;
            }
        }
        return result;
    }

    private sealed record CapturedRequest(string? RequestUri, string? ContentType, string? Body);

    private sealed class ListLogger<T>(List<string> entries) : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= Microsoft.Extensions.Logging.LogLevel.Warning)
            {
                entries.Add($"{logLevel}: {formatter(state, exception)} {exception?.GetType().Name}: {exception?.Message}");
            }
        }
    }
}
