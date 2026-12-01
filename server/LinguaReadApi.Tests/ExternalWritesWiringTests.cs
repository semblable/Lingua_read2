using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace LinguaReadApi.Tests;

/// <summary>
/// Staging turns outside writes off with ExternalWrites__Disabled=true (written by _deploy.yml).
/// The service tests construct the services by hand; these resolve them from the real app's DI
/// container, so they fail if the setting stops reaching the services the app actually uses.
/// </summary>
public class ExternalWritesWiringTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ExternalWritesWiringTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Fact]
    public async Task DisabledSetting_ReachesHardcoverAndDiscordServices()
    {
        using var scope = CreateApp(disabled: true).Services.CreateScope();
        var hardcover = scope.ServiceProvider.GetRequiredService<IHardcoverService>();
        var discord = scope.ServiceProvider.GetRequiredService<DiscordReportService>();

        var sync = await hardcover.SyncAllAsync(Guid.NewGuid());
        var report = await discord.SendReportForUserAsync(
            new UserSettings { UserId = Guid.NewGuid(), DiscordWebhookUrl = "https://discord.com/api/webhooks/1/abc" },
            DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, dryRun: false, CancellationToken.None);

        Assert.Equal(ExternalWritesOptions.DisabledMessage, sync.Message);
        Assert.True(report.Skipped);
        Assert.Equal(ExternalWritesOptions.DisabledMessage, report.Reason);
    }

    [Fact]
    public void ExternalWrites_AreEnabledByDefault()
    {
        using var scope = CreateApp(disabled: null).Services.CreateScope();

        Assert.False(scope.ServiceProvider.GetRequiredService<IOptions<ExternalWritesOptions>>().Value.Disabled);
    }

    [Fact]
    public void HardcoverServicesAndClients_AreRegisteredWithExpectedLifetimesAndOptions()
    {
        var app = CreateApp(disabled: null);
        using var scope1 = app.Services.CreateScope();
        using var scope2 = app.Services.CreateScope();

        var limiter1 = scope1.ServiceProvider.GetRequiredService<HardcoverRateLimiter>();
        var limiter2 = scope2.ServiceProvider.GetRequiredService<HardcoverRateLimiter>();
        Assert.Same(limiter1, limiter2);

        var channel1 = scope1.ServiceProvider.GetRequiredService<HardcoverSyncChannel>();
        var channel2 = scope2.ServiceProvider.GetRequiredService<HardcoverSyncChannel>();
        Assert.Same(channel1, channel2);

        var lock1 = scope1.ServiceProvider.GetRequiredService<HardcoverOperationLock>();
        var lock2 = scope2.ServiceProvider.GetRequiredService<HardcoverOperationLock>();
        Assert.Same(lock1, lock2);

        var httpClientFactory = scope1.ServiceProvider.GetRequiredService<IHttpClientFactory>();
        using var apiClient = httpClientFactory.CreateClient(HardcoverService.ApiClientName);
        Assert.Equal(new Uri("https://api.hardcover.app/"), apiClient.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(30), apiClient.Timeout);
        Assert.Contains("LinguaRead/1.0", apiClient.DefaultRequestHeaders.UserAgent.ToString());

        using var coverClient = httpClientFactory.CreateClient("HardcoverCover");
        Assert.Equal(TimeSpan.FromSeconds(20), coverClient.Timeout);

        var hostedServices = scope1.ServiceProvider.GetServices<IHostedService>().ToList();
        Assert.DoesNotContain(hostedServices, s => s is HardcoverSyncBackgroundService);
    }

    [Fact]
    public void DiscordReports_AreDisabledAndHostedServiceOmittedByDefault()
    {
        using var scope = CreateApp(disabled: null).Services.CreateScope();

        Assert.False(scope.ServiceProvider.GetRequiredService<IOptions<DiscordReportOptions>>().Value.Enabled);
        var hostedServices = scope.ServiceProvider.GetServices<IHostedService>().ToList();
        Assert.DoesNotContain(hostedServices, s => s is WeeklyDiscordReportHostedService);
    }

    [Fact]
    public void DiscordReports_WhenEnabled_RegistersHostedServiceAndOptions()
    {
        using var scope = CreateApp(disabled: null, discordReportsEnabled: true).Services.CreateScope();

        Assert.True(scope.ServiceProvider.GetRequiredService<IOptions<DiscordReportOptions>>().Value.Enabled);
        var hostedServices = scope.ServiceProvider.GetServices<IHostedService>().ToList();
        Assert.Contains(hostedServices, s => s is WeeklyDiscordReportHostedService);
    }

    [Fact]
    public void DiscordReports_WhenEnabledViaEnvAlias_RegistersHostedServiceAndOptions()
    {
        using var scope = CreateApp(disabled: null, discordEnvAlias: "true").Services.CreateScope();

        Assert.True(scope.ServiceProvider.GetRequiredService<IOptions<DiscordReportOptions>>().Value.Enabled);
        var hostedServices = scope.ServiceProvider.GetServices<IHostedService>().ToList();
        Assert.Contains(hostedServices, s => s is WeeklyDiscordReportHostedService);
    }

    private WebApplicationFactory<Program> CreateApp(
        bool? disabled,
        bool? discordReportsEnabled = null,
        string? discordEnvAlias = null) =>
        _factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            if (discordReportsEnabled.HasValue)
            {
                builder.UseSetting("Discord:Enabled", discordReportsEnabled.Value ? "true" : "false");
            }
            else if (discordEnvAlias != null)
            {
                builder.UseSetting("Discord:Enabled", "");
                builder.UseSetting("DISCORD_REPORTS_ENABLED", discordEnvAlias);
            }
            else
            {
                builder.UseSetting("Discord:Enabled", "");
                builder.UseSetting("DISCORD_REPORTS_ENABLED", "");
            }
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["Jwt:Key"] = "test-jwt-key-1234567890",
                    ["Jwt:Issuer"] = "LinguaRead.Tests",
                    ["Jwt:Audience"] = "LinguaRead.Tests",
                    ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=tests;Username=tests;Password=tests",
                    ["PGDATABASE"] = "tests",
                    ["PGUSER"] = "tests",
                    ["PGPASSWORD"] = "tests"
                };
                if (disabled.HasValue)
                {
                    settings["ExternalWrites:Disabled"] = disabled.Value ? "true" : "false";
                }
                if (discordReportsEnabled.HasValue)
                {
                    settings["Discord:Enabled"] = discordReportsEnabled.Value ? "true" : "false";
                }
                else if (discordEnvAlias != null)
                {
                    settings["Discord:Enabled"] = "";
                    settings["DISCORD_REPORTS_ENABLED"] = discordEnvAlias;
                }
                else
                {
                    settings["Discord:Enabled"] = "";
                    settings["DISCORD_REPORTS_ENABLED"] = "";
                }
                config.AddInMemoryCollection(settings);
            });
            builder.ConfigureServices(services =>
            {
                // Same swap as CompressionPipelineTests: drop every Npgsql registration, not just the options.
                var efDescriptors = services
                    .Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                             || d.ServiceType == typeof(DbContextOptions)
                             || (d.ServiceType.IsGenericType
                                 && d.ServiceType.GetGenericTypeDefinition().Name
                                     .StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal)))
                    .ToList();
                foreach (var d in efDescriptors)
                {
                    services.Remove(d);
                }
                services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase("LinguaReadExternalWritesTests"));
            });
        });
}
