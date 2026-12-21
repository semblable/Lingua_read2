using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LinguaReadApi.LegacyBackupImport;

public sealed class LegacyBackupImportService : IDisposable
{
    internal const long MultipartFramingOverheadBytes = 1024L * 1024L;
    private const int MaxMultipartSections = 16;
    private sealed record PendingPreview(
        Guid PreviewId,
        Guid UserId,
        string Sha256,
        string TempFilePath,
        bool CanImport,
        DateTimeOffset ExpiresAt);

    // Publishes immutable LegacyBackupJobResponse snapshots atomically so concurrent
    // pollers can never observe torn status/summary/error pairs.
    private sealed class JobEntry
    {
        private LegacyBackupJobResponse _snapshot;
        public Guid UserId { get; }
        public string TempFilePath { get; }

        public JobEntry(Guid jobId, Guid userId, string tempFilePath, DateTimeOffset now)
        {
            UserId = userId;
            TempFilePath = tempFilePath;
            _snapshot = new LegacyBackupJobResponse(jobId, "queued", "Queued for import", now, now, null, null);
        }

        public LegacyBackupJobResponse Snapshot => Volatile.Read(ref _snapshot);

        public void Publish(string status, string stage, DateTimeOffset now, string? error = null, LegacyBackupImportSummary? summary = null)
        {
            var cur = Volatile.Read(ref _snapshot);
            var next = new LegacyBackupJobResponse(cur.JobId, status, stage, cur.CreatedAt, now, error, summary);
            Volatile.Write(ref _snapshot, next);
        }
    }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly LegacyBackupImportOptions _options;
    private readonly TimeProvider _clock;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<LegacyBackupImportService> _logger;

    private readonly SemaphoreSlim _stageGate = new(1, 1);
    private readonly object _previewLock = new();
    private readonly object _tempRootLock = new();
    private readonly Dictionary<Guid, PendingPreview> _previewsByUser = [];
    private readonly ConcurrentDictionary<Guid, JobEntry> _jobs = new();
    private readonly Channel<Guid> _jobQueue = Channel.CreateUnbounded<Guid>(
        new UnboundedChannelOptions { SingleReader = true });
    private string? _tempRoot;

    public LegacyBackupImportService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IOptions<LegacyBackupImportOptions> options,
        TimeProvider clock,
        IHostEnvironment environment,
        ILogger<LegacyBackupImportService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _options = options.Value;
        _clock = clock;
        _environment = environment;
        _logger = logger;
    }

    internal ChannelReader<Guid> JobQueueReader => _jobQueue.Reader;
    internal SemaphoreSlim StageGate => _stageGate;

    public async Task<LegacyBackupPreviewResponse> PreviewMultipartAsync(
        Guid userId,
        string multipartBoundary,
        Stream requestBody,
        long? contentLength,
        Func<bool>? admitThrottle,
        CancellationToken ct)
    {
        PruneExpiredPreviews();
        if (HasActiveJobForUser(userId))
        {
            throw new LegacyBackupImportException(409, "import_in_progress",
                "An import is already running for your account. Wait for it to finish.");
        }

        var maxUploadBytes = _options.MaxUploadBytes;
        var maxRequestBodyBytes = maxUploadBytes + MultipartFramingOverheadBytes;
        if (contentLength is > 0 && contentLength > maxRequestBodyBytes)
        {
            throw new LegacyBackupImportException(413, "backup_too_large",
                $"Backup file exceeds the {Math.Max(1, maxUploadBytes / (1024 * 1024))} MiB upload limit.");
        }

        // Acquire the global staging gate non-blocking BEFORE charging throttle or reading any
        // multipart bytes, so retries after another user's 429 import_busy never burn throttle budget.
        if (!await _stageGate.WaitAsync(0, ct))
        {
            throw new LegacyBackupImportException(429, "import_busy",
                "Another backup preview or import is currently running. Please retry in a moment.");
        }

        string? tempFile = null;
        try
        {
            if (HasActiveJobForUser(userId))
            {
                throw new LegacyBackupImportException(409, "import_in_progress",
                    "An import is already running for your account. Wait for it to finish.");
            }

            using var scope = _scopeFactory.CreateScope();
            var live = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var runtime = scope.ServiceProvider.GetRequiredService<AccountRuntime>();

            await VerifyAccountEligibleAsync(live, runtime, userId, lockForCommit: false, ct);

            if (!await LegacyAccountRemapper.IsTargetAccountEmptyAsync(live, userId, ct))
            {
                throw new LegacyBackupImportException(409, "account_not_empty",
                    "This account already contains study data. Legacy backup import is only available for an empty account.");
            }

            if (admitThrottle != null && !admitThrottle())
            {
                throw new LegacyBackupImportException(429, "rate_limited",
                    "Too many backup import attempts. Wait a few minutes and try again.");
            }

            var previewId = Guid.NewGuid();
            tempFile = Path.Combine(EnsureTempRoot(), $"preview-{previewId:N}.backup");
            var sha256 = await ReadMultipartBackupFileAsync(
                multipartBoundary, requestBody, tempFile, maxUploadBytes, maxRequestBodyBytes, ct);

            var liveConn = live.Database.GetConnectionString()
                ?? throw new LegacyBackupImportException(500, "missing_connection", "Database connection is not configured.");

            await using var staged = await LegacyBackupStager.StageAndUpgradeAsync(
                liveConn, _configuration, tempFile, _logger, ct);

            var expiresAt = _clock.GetUtcNow().AddMinutes(Math.Max(1, _options.PreviewTtlMinutes));
            var response = await LegacyAccountRemapper.BuildPreviewAsync(
                live, staged.Db, userId, previewId, sha256, expiresAt, staged.Fixups, ct);

            if (response.CanImport)
            {
                StorePreview(new PendingPreview(previewId, userId, sha256, tempFile, true, expiresAt));
                tempFile = null; // Ownership transferred to preview store.
            }

            return response;
        }
        finally
        {
            if (tempFile != null) TryDeleteFile(tempFile);
            _stageGate.Release();
        }
    }

    public async Task<LegacyBackupJobResponse> EnqueueCommitAsync(
        Guid userId, Guid previewId, string sha256, CancellationToken ct)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            var live = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var runtime = scope.ServiceProvider.GetRequiredService<AccountRuntime>();
            await VerifyAccountEligibleAsync(live, runtime, userId, lockForCommit: false, ct);
        }

        PruneExpiredPreviews();

        JobEntry entry;
        lock (_previewLock)
        {
            if (HasActiveJobForUser(userId))
            {
                throw new LegacyBackupImportException(409, "import_in_progress",
                    "An import is already running for your account.");
            }

            if (!_previewsByUser.TryGetValue(userId, out var pending) ||
                pending.PreviewId != previewId ||
                !string.Equals(pending.Sha256, sha256?.Trim(), StringComparison.OrdinalIgnoreCase) ||
                pending.ExpiresAt <= _clock.GetUtcNow() ||
                !pending.CanImport ||
                !File.Exists(pending.TempFilePath))
            {
                throw new LegacyBackupImportException(409, "preview_expired",
                    "This backup preview has expired or no longer matches. Upload and preview the backup again.");
            }
            _previewsByUser.Remove(userId);

            var jobId = Guid.NewGuid();
            entry = new JobEntry(jobId, userId, pending.TempFilePath, _clock.GetUtcNow());
            _jobs[jobId] = entry;
        }

        _jobQueue.Writer.TryWrite(entry.Snapshot.JobId);
        return entry.Snapshot;
    }

    internal Guid SeedPreviewForTesting(Guid userId, string tempFilePath, string sha256, DateTimeOffset expiresAt)
    {
        var previewId = Guid.NewGuid();
        StorePreview(new PendingPreview(previewId, userId, sha256, tempFilePath, true, expiresAt));
        return previewId;
    }

    public LegacyBackupJobResponse? GetJob(Guid userId, Guid jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var job) || job.UserId != userId)
            return null;
        return job.Snapshot;
    }

    internal async Task ProcessJobAsync(Guid jobId, CancellationToken ct)
    {
        if (!_jobs.TryGetValue(jobId, out var job)) return;

        await _stageGate.WaitAsync(ct);
        try
        {
            job.Publish("running", "Staging and upgrading backup database", _clock.GetUtcNow());
            using var scope = _scopeFactory.CreateScope();
            var live = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var runtime = scope.ServiceProvider.GetRequiredService<AccountRuntime>();
            var wordLinkingChannel = scope.ServiceProvider.GetRequiredService<WordLinkingChannel>();
            var statsRecompute = scope.ServiceProvider.GetRequiredService<StatsRecomputeService>();

            await VerifyAccountEligibleAsync(live, runtime, job.UserId, lockForCommit: false, ct);

            var liveConn = live.Database.GetConnectionString()
                ?? throw new LegacyBackupImportException(500, "missing_connection", "Database connection is not configured.");

            await using var staged = await LegacyBackupStager.StageAndUpgradeAsync(
                liveConn, _configuration, job.TempFilePath, _logger, ct);

            job.Publish("running", "Copying books, vocabulary, and SRS history into your account", _clock.GetUtcNow());
            var summary = await LegacyAccountRemapper.ImportAsync(
                live,
                staged.Db,
                job.UserId,
                staged.Fixups,
                wordLinkingChannel,
                statsRecompute,
                _clock,
                _logger,
                ct,
                verifyEligibilityInTx: (txDb, lockForCommit, token) =>
                    VerifyAccountEligibleAsync(txDb, runtime, job.UserId, lockForCommit, token));

            job.Publish("completed", "Import completed", _clock.GetUtcNow(), summary: summary);
        }
        catch (LegacyBackupImportException ex)
        {
            job.Publish("failed", "Import failed", _clock.GetUtcNow(), error: ex.Message);
            _logger.LogWarning(ex, "Legacy backup import job {JobId} failed for user {UserId}.", jobId, job.UserId);
        }
        catch (OperationCanceledException)
        {
            job.Publish("failed", "Interrupted", _clock.GetUtcNow(),
                error: "The server shut down before the import finished. You can retry with a fresh preview.");
        }
        catch (Exception ex)
        {
            job.Publish("failed", "Import failed", _clock.GetUtcNow(),
                error: "An unexpected error occurred while importing the backup. Your account was not modified.");
            _logger.LogError(ex, "Unexpected failure in legacy backup import job {JobId} for user {UserId}.", jobId, job.UserId);
        }
        finally
        {
            TryDeleteFile(job.TempFilePath);
            _stageGate.Release();
            PruneOldJobs();
        }
    }

    internal static async Task VerifyAccountEligibleAsync(
        AppDbContext db, AccountRuntime runtime, Guid userId, bool lockForCommit, CancellationToken ct)
    {
        if (lockForCommit && db.Database.IsNpgsql() && db.Database.CurrentTransaction != null)
        {
            var rows = await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "AccountAccess" a
                JOIN "AccountInstallations" i ON i."Id" = {runtime.InstallationId}
                WHERE a."UserId" = {userId}
                  AND a."Enabled" = TRUE
                  AND a."Mode" = {runtime.Mode}
                  AND i."Ready" = TRUE
                  AND i."Mode" = {runtime.Mode}
                  AND (a."Role" <> {AccountAccess.Learner} OR i."LearnerAccessEnabled" = TRUE)
                FOR SHARE OF a, i
                """).ToListAsync(ct);
            if (rows.Count == 0)
            {
                throw new LegacyBackupImportException(403, "account_ineligible",
                    "Account access is currently paused or disabled.");
            }
            return;
        }

        var eligible = await db.AccountAccess.AsNoTracking().AnyAsync(a =>
            a.UserId == userId && a.Enabled && a.Mode == runtime.Mode &&
            db.AccountInstallations.Any(i =>
                i.Id == runtime.InstallationId && i.Ready && i.Mode == runtime.Mode &&
                (a.Role != AccountAccess.Learner || i.LearnerAccessEnabled)), ct);
        if (!eligible)
        {
            throw new LegacyBackupImportException(403, "account_ineligible",
                "Account access is currently paused or disabled.");
        }
    }

    internal async Task SweepOrphanedResourcesAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var live = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (live.Database.IsNpgsql() && live.Database.GetConnectionString() is { Length: > 0 } liveConn)
            {
                await LegacyBackupStager.SweepOrphanedStageResourcesAsync(liveConn, _logger, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort startup sweep of orphaned legacy import DB resources failed.");
        }

        if (_environment.IsEnvironment("Testing"))
            return;

        try
        {
            var tempBase = Path.GetTempPath();
            var currentRoot = _tempRoot;
            var cutoffUtc = _clock.GetUtcNow().UtcDateTime.AddMinutes(-30);

            foreach (var dir in Directory.EnumerateDirectories(tempBase, "linguaread-legacy-import-*"))
            {
                if (currentRoot != null && string.Equals(Path.GetFullPath(dir), Path.GetFullPath(currentRoot), StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < cutoffUtc)
                        Directory.Delete(dir, recursive: true);
                }
                catch { }
            }

            foreach (var file in Directory.EnumerateFiles(tempBase, "linguaread-toc-*.list"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                        File.Delete(file);
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort startup sweep of stale legacy import temp files failed.");
        }
    }

    private static async Task<string> ReadMultipartBackupFileAsync(
        string boundary,
        Stream requestBody,
        string destination,
        long maxUploadBytes,
        long maxRequestBodyBytes,
        CancellationToken ct)
    {
        var reader = new MultipartReader(boundary, requestBody)
        {
            HeadersCountLimit = 16,
            HeadersLengthLimit = 16 * 1024,
            BodyLengthLimit = maxRequestBodyBytes
        };

        var sectionsRead = 0;
        try
        {
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (++sectionsRead > MaxMultipartSections)
                {
                    throw new LegacyBackupImportException(400, "invalid_request",
                        "Too many form fields in the backup upload.");
                }

                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var contentDisposition))
                    continue;
                if (!contentDisposition.IsFileDisposition() && !contentDisposition.IsFormDisposition())
                    continue;

                var fieldName = HeaderUtilities.RemoveQuotes(contentDisposition.Name).Value;
                if (!string.Equals(fieldName, "backupFile", StringComparison.OrdinalIgnoreCase))
                    continue;

                return await SaveAndHashAsync(section.Body, destination, maxUploadBytes, ct);
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new LegacyBackupImportException(413, "backup_too_large",
                $"Backup file exceeds the {Math.Max(1, maxUploadBytes / (1024 * 1024))} MiB upload limit.");
        }
        catch (InvalidDataException ex)
        {
            if (ex.Message.Contains("length limit", StringComparison.OrdinalIgnoreCase))
            {
                throw new LegacyBackupImportException(413, "backup_too_large",
                    $"Backup file exceeds the {Math.Max(1, maxUploadBytes / (1024 * 1024))} MiB upload limit.");
            }
            throw new LegacyBackupImportException(400, "invalid_request",
                "Could not read the uploaded multipart backup form.");
        }

        throw new LegacyBackupImportException(400, "empty_file", "Choose a .backup file to preview.");
    }

    private string EnsureTempRoot()
    {
        lock (_tempRootLock)
        {
            if (_tempRoot != null && Directory.Exists(_tempRoot))
                return _tempRoot;

            var dir = Path.Combine(Path.GetTempPath(), $"linguaread-legacy-import-{Guid.NewGuid():N}");
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else
            {
                Directory.CreateDirectory(dir);
            }
            _tempRoot = dir;
            return dir;
        }
    }

    private bool HasActiveJobForUser(Guid userId) =>
        _jobs.Values.Any(j => j.UserId == userId && j.Snapshot.Status is "queued" or "running");

    private void StorePreview(PendingPreview preview)
    {
        string? replacedFile = null;
        lock (_previewLock)
        {
            if (HasActiveJobForUser(preview.UserId))
            {
                throw new LegacyBackupImportException(409, "import_in_progress",
                    "An import is already running for your account. Wait for it to finish.");
            }
            if (_previewsByUser.TryGetValue(preview.UserId, out var existing))
                replacedFile = existing.TempFilePath;
            _previewsByUser[preview.UserId] = preview;
        }
        if (replacedFile != null && replacedFile != preview.TempFilePath)
            TryDeleteFile(replacedFile);
    }

    internal void PruneExpiredPreviews()
    {
        var now = _clock.GetUtcNow();
        var expiredFiles = new List<string>();
        lock (_previewLock)
        {
            foreach (var (userId, preview) in _previewsByUser.ToList())
            {
                if (preview.ExpiresAt <= now)
                {
                    _previewsByUser.Remove(userId);
                    expiredFiles.Add(preview.TempFilePath);
                }
            }
        }
        foreach (var file in expiredFiles) TryDeleteFile(file);
    }

    internal void PruneOldJobs()
    {
        var cutoff = _clock.GetUtcNow().AddHours(-1);
        foreach (var (id, job) in _jobs)
        {
            var snap = job.Snapshot;
            if (snap.Status is "completed" or "failed" && snap.UpdatedAt < cutoff)
                _jobs.TryRemove(id, out _);
        }
    }

    private static async Task<string> SaveAndHashAsync(
        Stream source, string destination, long maxBytes, CancellationToken ct)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long total = 0;

        var fileOptions = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows())
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        await using var output = new FileStream(destination, fileOptions);
        while (true)
        {
            var read = await source.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new LegacyBackupImportException(413, "backup_too_large",
                    $"Backup file exceeds the {Math.Max(1, maxBytes / (1024 * 1024))} MiB upload limit.");
            }
            hasher.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        if (total == 0)
            throw new LegacyBackupImportException(400, "empty_file", "The uploaded backup file is empty.");

        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        _stageGate.Dispose();
        var root = _tempRoot;
        if (root != null)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }
}

public sealed class LegacyBackupImportWorker(
    LegacyBackupImportService service,
    AccountRuntime runtime,
    IOptions<LegacyBackupImportOptions> options,
    ILogger<LegacyBackupImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !runtime.IsNewMode)
            return;

        await service.SweepOrphanedResourcesAsync(stoppingToken);

        using var pruneCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var pruneTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
            try
            {
                while (await timer.WaitForNextTickAsync(pruneCts.Token))
                {
                    service.PruneExpiredPreviews();
                    service.PruneOldJobs();
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
        }, CancellationToken.None);

        try
        {
            await foreach (var jobId in service.JobQueueReader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await service.ProcessJobAsync(jobId, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "LegacyBackupImportWorker failed unexpectedly on job {JobId}.", jobId);
                }
            }
        }
        finally
        {
            await pruneCts.CancelAsync();
            try { await pruneTask; } catch { }
        }
    }
}
