using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Utilities;
using Microsoft.Extensions.Options;
using static LinguaReadApi.PersonalBackup.PersonalBackupSchema;

namespace LinguaReadApi.PersonalBackup;

internal sealed class PersonalBackupConflict(int status, string message) : Exception(message)
{
    internal int Status { get; } = status;
}

public sealed class PersonalBackupStorage(IWebHostEnvironment host, IOptions<PersonalBackupOptions> options, ILogger<PersonalBackupStorage> logger)
{
    internal sealed record Preview(Guid Owner, Guid Generation, Guid SessionContext, DateTimeOffset ExpiresAt);
    internal sealed record Journal(Guid Owner, List<string> Destinations);
    internal sealed record Publication(string Entry, string Destination);

    internal const int MaxRecordBytes = 8 * 1024 * 1024;
    internal const int MaxActiveExports = 4;
    internal const int MaxActiveUploads = 4;

    private readonly SemaphoreSlim _slot = new(1, 1);
    private readonly object _transfersGate = new();
    private readonly Dictionary<string, (Guid Owner, long Bytes)> _activeExports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Guid Owner, long Bytes)> _activeUploads = new(StringComparer.Ordinal);
    private long _stagedBytes;
    internal string WebRoot { get; } = Path.GetFullPath(BookAssetStorage.ResolveWebRoot(environment: host));
    internal string Root { get; } = Path.GetFullPath(options.Value.StagingPath is { Length: > 0 } custom
        ? custom : Path.Combine(host.ContentRootPath, ".personal-backup"));
    internal long Limit => options.Value.MaxBytes;

    internal async Task<Lease> EnterAsync(CancellationToken ct, TimeSpan? wait = null)
    {
        if (!await _slot.WaitAsync(wait ?? TimeSpan.Zero, ct))
            throw new PersonalBackupConflict(429, "Another backup operation is running. Try again shortly.");
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (SameOrBelow(Root, WebRoot, comparison) || SameOrBelow(WebRoot, Root, comparison))
                throw new InvalidOperationException("The private personal backup staging must be outside the web root.");
            EnsurePrivateDirectory(Root);
            return new Lease(_slot);
        }
        catch
        {
            _slot.Release();
            throw;
        }
    }

    internal long CheckExportCapacity(Guid owner)
    {
        lock (_transfersGate)
        {
            if (_activeExports.Values.Any(entry => entry.Owner == owner))
                throw new PersonalBackupConflict(429, "A backup download is already in progress for this account.");
            var used = _activeExports.Values.Sum(entry => entry.Bytes);
            if (_activeExports.Count >= MaxActiveExports || used >= Limit)
                throw new PersonalBackupConflict(429, "Backup downloads are busy. Try again shortly.");
            return Limit - used;
        }
    }

    internal IDisposable RegisterExport(Guid owner, string directory, long bytes)
    {
        var name = Path.GetFileName(directory);
        lock (_transfersGate)
        {
            if (_activeExports.Values.Any(entry => entry.Owner == owner) ||
                _activeExports.Count >= MaxActiveExports ||
                _activeExports.Values.Sum(entry => entry.Bytes) + bytes > Limit)
                throw new PersonalBackupConflict(429, "Backup downloads are busy. Try again shortly.");
            _activeExports.Add(name, (owner, bytes));
        }
        return new TransferLease(() =>
        {
            try { DeleteDirectory(directory); }
            finally { lock (_transfersGate) _activeExports.Remove(name); }
        });
    }

    internal (string Directory, IDisposable Lease) BeginUpload(Guid owner, Guid id, int stagedCount, int pendingLimit, long stagedBytes)
    {
        var name = $"upload-{id:N}";
        lock (_transfersGate)
        {
            if (_activeUploads.Values.Any(upload => upload.Owner == owner))
                throw new PersonalBackupConflict(429, "A backup upload is already in progress for this account.");
            if (_activeUploads.Count >= MaxActiveUploads || stagedCount + _activeUploads.Count >= pendingLimit)
                throw new PersonalBackupConflict(429, "Backup staging is busy. Try again after other previews expire.");
            // The staging semaphore protects the disk census and promotion. HTTP
            // streams share only this short lock and reserve each chunk before I/O.
            _stagedBytes = stagedBytes;
            _activeUploads.Add(name, (owner, 0));
        }
        try
        {
            var directory = Create(name);
            return (directory, new TransferLease(() => { lock (_transfersGate) _activeUploads.Remove(name); }));
        }
        catch
        {
            lock (_transfersGate) _activeUploads.Remove(name);
            throw;
        }
    }

    internal void ReserveUploadBytes(string directory, int bytes)
    {
        var name = Path.GetFileName(directory);
        lock (_transfersGate)
        {
            if (bytes > Limit - _stagedBytes - _activeUploads.Values.Sum(upload => upload.Bytes))
                throw new PersonalBackupConflict(429, "Backup staging is busy. Try again after other previews expire.");
            var upload = _activeUploads[name];
            _activeUploads[name] = (upload.Owner, upload.Bytes + bytes);
        }
    }

    internal void MarkUploadStaged(string directory)
    {
        lock (_transfersGate)
        {
            // Keep the reservation charged to the preview after the transfer ends.
            if (_activeUploads.Remove(Path.GetFileName(directory), out var upload))
                _stagedBytes += upload.Bytes;
        }
    }

    internal bool IsActiveTransfer(string directory)
    {
        var name = Path.GetFileName(directory);
        lock (_transfersGate) return _activeExports.ContainsKey(name) || _activeUploads.ContainsKey(name);
    }

    internal string Create(string name)
    {
        var path = Path.Combine(Root, name);
        Check(!Directory.Exists(path) && !File.Exists(path), "A staging folder already exists.");
        EnsurePrivateDirectory(path);
        return path;
    }

    internal string Stage(Guid id) => Path.Combine(Root, $"preview-{id:N}");

    internal static async Task<T?> ReadAsync<T>(string directory, string name, CancellationToken ct) where T : class
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path)) return null;
        await using var file = File.OpenRead(path);
        Check(file.Length <= MaxRecordBytes, "Invalid personal backup staging record.");
        return await JsonSerializer.DeserializeAsync<T>(file, Json, ct)
            ?? throw new InvalidDataException("Invalid personal backup staging record.");
    }

    internal static async Task WriteAsync<T>(string directory, string name, T record, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, Json);
        Check(bytes.Length <= MaxRecordBytes, "The personal backup staging record exceeds the size limit.");
        var temporary = Path.Combine(directory, $"{name}.tmp");
        await using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await file.WriteAsync(bytes, ct);
            await file.FlushAsync(ct);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, Path.Combine(directory, name), overwrite: true);
    }

    internal string MediaPath(string relativePath, bool create)
    {
        var parts = relativePath.Split('/');
        Check(parts.Length is 3 or 4 && parts[0] is "audio_lessons" or "audiobooks" or "epub_assets" &&
            parts.Skip(1).All(part => part.Length > 0 && part is not ("." or "..") &&
                part.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-')),
            "The staged media destination is invalid.");
        var directory = WebRoot;
        foreach (var part in parts[..^1])
        {
            directory = Path.Combine(directory, part);
            if (create) Directory.CreateDirectory(directory);
            if (Directory.Exists(directory)) Check(!PersonalBackupMedia.IsLink(directory), "The media destination is unsafe.");
        }
        return Path.Combine(directory, parts[^1]);
    }

    internal async Task InstallAsync(string staging, IEnumerable<Publication> media, CancellationToken ct)
    {
        foreach (var (entry, destination) in media)
        {
            var fullPath = MediaPath(destination, create: true);
            var sourcePath = Path.Combine(staging, Path.GetFileName(entry));
            await using (var input = File.OpenRead(sourcePath))
            await using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous))
            {
                await input.CopyToAsync(output, ct);
                await output.FlushAsync(ct);
                output.Flush(flushToDisk: true);
            }
            // Each validated entry has one destination. Keep the ZIP for retry,
            // but release its unpacked copy as soon as the new file is durable.
            File.Delete(sourcePath);
        }
    }

    internal void RemoveFiles(Journal journal)
    {
        var candidateDirectories = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var file in journal.Destinations)
        {
            var path = MediaPath(file, create: false);
            if (File.Exists(path))
            {
                Check(!PersonalBackupMedia.IsLink(path), "The media destination is unsafe.");
                File.Delete(path);
            }
            var parts = file.Split('/');
            if ((parts.Length == 3 && parts[0] == "audiobooks") ||
                (parts.Length == 4 && parts[0] == "epub_assets" && parts[2] != BookAssetStorage.NewsImageFolder))
            {
                if (Path.GetDirectoryName(path) is { Length: > 0 } dir)
                    candidateDirectories.Add(dir);
            }
        }
        foreach (var dir in candidateDirectories)
        {
            try
            {
                if (Directory.Exists(dir) && !PersonalBackupMedia.IsLink(dir) &&
                    !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch (IOException ex) { logger.LogWarning(ex, "Could not remove empty restore media directory."); }
            catch (UnauthorizedAccessException ex) { logger.LogWarning(ex, "Could not remove empty restore media directory."); }
        }
    }

    internal void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !PersonalBackupMedia.IsLink(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException ex) { logger.LogWarning(ex, "Could not remove private personal backup staging."); }
        catch (UnauthorizedAccessException ex) { logger.LogWarning(ex, "Could not remove private personal backup staging."); }
    }

    private static bool SameOrBelow(string value, string directory, StringComparison comparison)
    {
        value = Path.TrimEndingDirectorySeparator(value);
        directory = Path.TrimEndingDirectorySeparator(directory);
        return value.Equals(directory, comparison) || value.StartsWith(directory + Path.DirectorySeparatorChar, comparison);
    }

    private static void EnsurePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Check(!PersonalBackupMedia.IsLink(path), "Personal backup staging uses an unsafe directory.");
    }

    internal sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;
        internal Action? Cleanup { get; set; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            try { Cleanup?.Invoke(); }
            finally { semaphore.Release(); }
        }
    }

    internal sealed class TransferLease(Action cleanup) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            cleanup();
        }
    }
}

internal sealed class PersonalBackupCleanup(
    AccountRuntime runtime, IServiceScopeFactory scopes, ILogger<PersonalBackupCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!runtime.IsNewMode) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<PersonalBackupService>().SweepAsync(stoppingToken);
            }
            catch (PersonalBackupConflict) { /* Another operation owns staging. */ }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "Could not sweep personal backup staging."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
