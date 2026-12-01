using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LinguaReadApi.Services
{
    public class WeeklyDiscordReportHostedService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IOptionsMonitor<DiscordReportOptions> _optionsMonitor;
        private readonly ILogger<WeeklyDiscordReportHostedService> _logger;

        public WeeklyDiscordReportHostedService(
            IServiceProvider serviceProvider,
            IOptionsMonitor<DiscordReportOptions> optionsMonitor,
            ILogger<WeeklyDiscordReportHostedService> logger)
        {
            _serviceProvider = serviceProvider;
            _optionsMonitor = optionsMonitor;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Discord weekly report service started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                var options = _optionsMonitor.CurrentValue;
                if (!options.Enabled)
                {
                    _logger.LogInformation("Discord weekly reports are disabled; exiting background service.");
                    break;
                }

                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var reportService = scope.ServiceProvider.GetRequiredService<DiscordReportService>();
                    var nowUtc = DateTime.UtcNow;
                    _logger.LogDebug(
                        "Discord weekly report poll at {NowUtc}, interval={PollMinutes}m",
                        nowUtc, options.PollIntervalMinutes);
                    var result = await reportService.SendDueWeeklyReportsAsync(options, nowUtc, false, stoppingToken);

                    _logger.LogInformation(
                        "Discord weekly report completed. Targets={Targets} Prepared={Prepared} Sent={Sent} Failed={Failed} Skipped={Skipped}",
                        result.TargetCount,
                        result.PreparedCount,
                        result.SentCount,
                        result.FailedCount,
                        result.SkippedCount);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Discord weekly report execution failed.");
                }

                var pollMinutes = options.PollIntervalMinutes;
                if (pollMinutes <= 0)
                {
                    pollMinutes = 30;
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(pollMinutes), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }
}
