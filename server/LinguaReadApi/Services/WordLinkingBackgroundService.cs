using LinguaReadApi.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Tokenization;

namespace LinguaReadApi.Services
{
    public class WordLinkingBackgroundService : BackgroundService
    {
        // Debounce window for the post-link stats sweep. Long enough
        // that a multi-text import (e.g. 247 parts) coalesces into a
        // single sweep at the end, short enough that a one-off import
        // shows its % within a few seconds.
        private static readonly TimeSpan PostLinkSweepDebounce = TimeSpan.FromSeconds(15);

        private readonly WordLinkingChannel _channel;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<WordLinkingBackgroundService> _logger;
        private readonly StatsRecomputeService _statsRecompute;

        public WordLinkingBackgroundService(
            WordLinkingChannel channel,
            IServiceProvider serviceProvider,
            ILogger<WordLinkingBackgroundService> logger,
            StatsRecomputeService statsRecompute)
        {
            _channel = channel;
            _serviceProvider = serviceProvider;
            _logger = logger;
            _statsRecompute = statsRecompute;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("WordLinkingBackgroundService started.");

            var runtime = _serviceProvider.GetRequiredService<AccountRuntime>();
            if (runtime.IsNewMode)
            {
                await ProcessPendingAsync(runtime, stoppingToken);
                return;
            }

            await foreach (var request in _channel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    _logger.LogInformation(
                        "Processing word linking for TextId={TextId}, UserId={UserId}",
                        request.TextId, request.UserId);

                    using var scope = _serviceProvider.CreateScope();
                    var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                    await LinkWordsToText(context, request);

                    // Mark as completed
                    var text = await context.Texts.SingleOrDefaultAsync(t => t.TextId == request.TextId && t.UserId == request.UserId, stoppingToken);
                    if (text != null)
                    {
                        text.WordLinkingStatus = "completed";
                        await context.SaveChangesAsync(stoppingToken);
                    }

                    _logger.LogInformation("Word linking completed for TextId={TextId}", request.TextId);

                    // Re-arm the debounced stats sweep so the new
                    // TextWord rows are picked up without waiting for
                    // 03:00 UTC. Coalesces across bursty imports.
                    _statsRecompute.RequestSweep(PostLinkSweepDebounce);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Word linking failed for TextId={TextId}", request.TextId);

                    // Mark as failed
                    try
                    {
                        using var scope = _serviceProvider.CreateScope();
                        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                        var text = await context.Texts.SingleOrDefaultAsync(t => t.TextId == request.TextId && t.UserId == request.UserId, stoppingToken);
                        if (text != null)
                        {
                            text.WordLinkingStatus = "failed";
                            await context.SaveChangesAsync(stoppingToken);
                        }
                    }
                    catch (Exception innerEx)
                    {
                        _logger.LogError(innerEx, "Failed to update WordLinkingStatus to 'failed' for TextId={TextId}", request.TextId);
                    }
                }
            }
        }

        // Use the committed Text row as the queue. Always reload the latest
        // content under the same advisory lock that serializes reader edits.
        private async Task ProcessPendingAsync(AccountRuntime runtime, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    while (_channel.Reader.TryRead(out _)) { }
                    using var scope = _serviceProvider.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var pending = db.Texts.Where(t => t.WordLinkingStatus == "processing" &&
                        db.AccountAccess.Any(a => a.UserId == t.UserId && a.Enabled && a.Mode == runtime.Mode &&
                            (a.Role != AccountAccess.Learner || db.AccountInstallations.Any(i => i.LearnerAccessEnabled))));
                    var batch = await pending.OrderBy(t => t.TextId)
                        .Select(t => new { t.UserId, t.TextId }).Take(32).ToListAsync(stop);
                    if (batch.Count == 0)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        try { await _channel.Reader.WaitToReadAsync(timeout.Token); }
                        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                        continue;
                    }
                    foreach (var item in batch)
                    {
                        string? content = null;
                        int language = 0;
                        try
                        {
                            await LessonStudyActivity.AtomicAsync(db, item.UserId, async () =>
                            {
                                var text = await pending.SingleOrDefaultAsync(t => t.TextId == item.TextId &&
                                    t.UserId == item.UserId, stop);
                                if (text == null) return false;
                                content = text.Content;
                                language = text.LanguageId;
                                await WordLinker.LinkAsync(db, item.TextId, content, language, item.UserId, stop);
                                await pending.Where(t => t.TextId == item.TextId && t.UserId == item.UserId &&
                                    t.LanguageId == language)
                                    .ExecuteUpdateAsync(set => set.SetProperty(t => t.WordLinkingStatus, "completed"), stop);
                                return true;
                            });
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogError(ex, "Unable to link text {TextId}", item.TextId);
                            if (content != null)
                            {
                                try
                                {
                                    await pending.Where(t => t.TextId == item.TextId && t.UserId == item.UserId &&
                                        t.LanguageId == language)
                                        .ExecuteUpdateAsync(set => set.SetProperty(t => t.WordLinkingStatus, "failed"), stop);
                                }
                                catch (Exception innerEx) when (innerEx is not OperationCanceledException)
                                {
                                    _logger.LogError(innerEx, "Failed to update WordLinkingStatus to 'failed' for TextId={TextId}", item.TextId);
                                }
                            }
                        }
                    }
                    foreach (var owner in batch.Select(x => x.UserId).Distinct())
                    {
                        try
                        {
                            await _statsRecompute.RecomputeAllAsync(stop, owner);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogError(ex, "Failed to recompute stats for owner {UserId}", owner);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Could not process pending word links. Retrying.");
                    await Task.Delay(TimeSpan.FromSeconds(10), stop);
                }
            }
        }

        private static Task LinkWordsToText(AppDbContext context, WordLinkingRequest request)
        {
            return WordLinker.LinkAsync(
                context, request.TextId, request.Content, request.LanguageId, request.UserId);
        }
    }
}
