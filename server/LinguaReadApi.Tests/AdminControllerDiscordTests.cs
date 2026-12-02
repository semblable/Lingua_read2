using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LinguaReadApi.Controllers;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LinguaReadApi.Tests;

public class AdminControllerDiscordTests
{
    [Fact]
    public async Task SendWeeklyDiscordReport_WhenFeatureDisabled_ReturnsNotFound()
    {
        await using var context = CreateContext();
        var controller = CreateController(context, enabled: false, new StubHttpClientFactory());

        var result = await controller.SendWeeklyDiscordReport(dryRun: true, force: true);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task SendWeeklyDiscordReport_WhenFeatureEnabled_ReturnsOkWithCounts()
    {
        await using var context = CreateContext();
        var userId = Guid.NewGuid();
        context.Users.Add(new User { Id = userId, UserName = "admin-test", Email = "admin@example.com" });
        context.UserSettings.Add(new UserSettings
        {
            UserId = userId,
            DiscordWeeklyReportEnabled = true,
            DiscordWebhookUrl = "https://discord.com/api/webhooks/123/abc"
        });
        await context.SaveChangesAsync();

        var handler = new StubHttpClientFactory();
        var controller = CreateController(context, enabled: true, handler);

        var result = await controller.SendWeeklyDiscordReport(dryRun: false, force: true);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.NotNull(ok.Value);
        var targetCount = (int)ok.Value!.GetType().GetProperty("TargetCount")!.GetValue(ok.Value)!;
        var sentCount = (int)ok.Value!.GetType().GetProperty("SentCount")!.GetValue(ok.Value)!;
        Assert.Equal(1, targetCount);
        Assert.Equal(1, sentCount);
        Assert.Equal(1, handler.PostCount);
    }

    private static AdminController CreateController(
        AppDbContext context,
        bool enabled,
        IHttpClientFactory httpClientFactory)
    {
        var options = Options.Create(new DiscordReportOptions { Enabled = enabled });
        var reportService = new DiscordReportService(
            context,
            httpClientFactory,
            NullLogger<DiscordReportService>.Instance,
            reportOptions: options);

        return new AdminController(
            new StubDatabaseAdminService(),
            reportService,
            options,
            NullLogger<AdminController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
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

    private sealed class StubDatabaseAdminService : IDatabaseAdminService
    {
        public Task<string?> BackupDatabaseAsync() => Task.FromResult<string?>(null);
        public Task<bool> RestoreDatabaseAsync(Stream backupStream) => Task.FromResult(true);
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly CountingHandler _handler = new();
        public int PostCount => _handler.PostCount;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class CountingHandler : HttpMessageHandler
        {
            public int PostCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                PostCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)
                {
                    Content = new StringContent(string.Empty, Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
