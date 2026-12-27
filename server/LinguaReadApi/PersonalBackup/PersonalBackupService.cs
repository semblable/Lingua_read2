using System.Data;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.LegacyBackupImport;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static LinguaReadApi.PersonalBackup.PersonalBackupSchema;

namespace LinguaReadApi.PersonalBackup;

public sealed class PersonalBackupService(
    AppDbContext db,
    AccountRuntime runtime,
    PersonalBackupStorage storage,
    IDataProtectionProvider protection,
    TimeProvider clock,
    ILogger<PersonalBackupService> logger,
    IConfiguration? configuration = null)
{
    private const string PreviewRecord = "preview.json";
    private const string JournalRecord = "restore.json";
    private const string Archive = "backup.zip";
    private const string Unpacked = "files";
    private const int PendingLimit = 4;
    private const long AccountEpubQuotaBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan UploadReadTimeout = TimeSpan.FromSeconds(60);

    internal sealed record Download(FileStream Stream, IDisposable Lease);
    internal sealed record PreviewResponse(Guid? PreviewId, DateTimeOffset? ExpiresAt,
        Dictionary<string, int> Counts, string[] Languages, int MediaFiles, long MediaBytes, string[] Blockers);
    internal sealed record RestoreResponse(bool Completed);

    internal async Task<Download> ExportAsync(VerifiedAccountSession account, CancellationToken ct)
    {
        var owner = account.User.Id;
        string? directory = null;
        IDisposable? transferLease = null;
        try
        {
            string archivePath;
            using (var lease = await storage.EnterAsync(ct))
            {
                var remainingExportBytes = storage.CheckExportCapacity(owner);
                await using var live = OpenDatabase();
                directory = storage.Create($"export-{Guid.NewGuid():N}");
                archivePath = Path.Combine(directory, Archive);
                Rows rows;
                await using (var tx = await live.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
                {
                    await VerifySessionAsync(live, account, lockForCommit: false, ct);
                    var data = await LoadAsync(live, owner, ct);
                    // Drop empty/whitespace-only legacy translations that cannot pass restore validation.
                    data[typeof(WordTranslation)].RemoveAll(item => string.IsNullOrWhiteSpace(((WordTranslation)item).Translation));
                    var revisions = data[typeof(Text)].Cast<Text>().ToDictionary(text => text.TextId,
                        text => LessonStudyActivity.Revision(text.Content, text.LanguageId, text.AudioFilePath));
                    var presets = await PersonalBackupDatabase.ReadPresetsAsync(live, ct);
                    rows = new Rows(new PortableBackup(PersonalBackupSchema.Version, presets, [], revisions), data);
                    if (rows.Get<UserSettings>().SingleOrDefault() is { } settings)
                    {
                        if (settings.DefaultLanguageId != 0 && !presets.ContainsKey(settings.DefaultLanguageId))
                            settings.DefaultLanguageId = 0;
                        if (settings.CurrentAudiobookTrackId is int currentTrackId &&
                            !rows.Get<AudiobookTrack>().Any(track => track.Id == currentTrackId))
                        {
                            settings.CurrentAudiobookTrackId = null;
                            settings.CurrentAudiobookPosition = null;
                        }
                    }
                    // Clear missing Hardcover covers so accounts with historically purged cache files can still export.
                    foreach (var book in rows.Get<Book>())
                    {
                        if (book.CoverImagePath is { Length: > 0 } cover &&
                            cover.TrimStart('/').StartsWith("hardcover-covers/", StringComparison.Ordinal))
                        {
                            var use = new PersonalBackupMedia.Use("epub_assets", $"epub_assets/{owner:D}/{book.BookId}",
                                $"hardcover-covers/{owner:N}", BookId: book.BookId);
                            if (PersonalBackupMedia.TryFindOwnedFile(storage.WebRoot, cover, use) == null)
                                book.CoverImagePath = null;
                        }
                    }
                    var used = ReferencedLanguages(live, rows);
                    Check(used.Count <= 250 && used.All(presets.ContainsKey), "One or more study records use a missing language preset.");
                    foreach (var unused in presets.Keys.Where(id => !used.Contains(id)).ToArray()) presets.Remove(unused);
                    ValidateReferences(live, rows);
                    Check(PersonalBackupDatabase.MapLanguages(presets, presets).Blockers.Count == 0,
                        "This account uses ambiguous or unsupported language presets.");
                    await tx.CommitAsync(ct);
                }
                // Release the RepeatableRead snapshot before potentially multi-GB ZIP I/O.
                await PersonalBackupArchive.ExportAsync(archivePath, rows, storage.WebRoot, owner,
                    Math.Min(storage.Limit, remainingExportBytes), ct);
                await VerifySessionAsync(live, account, lockForCommit: false, ct);
                transferLease = storage.RegisterExport(owner, directory, new FileInfo(archivePath).Length);
            }
            return new Download(new FileStream(archivePath, FileMode.Open, FileAccess.Read,
                FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan), transferLease);
        }
        catch
        {
            if (transferLease != null) transferLease.Dispose();
            else if (directory != null) storage.DeleteDirectory(directory);
            throw;
        }
    }

    internal async Task<PreviewResponse> PreviewAsync(VerifiedAccountSession account, Stream upload, CancellationToken ct)
    {
        var owner = account.User.Id;
        var id = Guid.NewGuid();
        string uploadDirectory;
        IDisposable uploadLease;
        long uploadBudget;
        using (var lease = await storage.EnterAsync(ct))
        {
            await using var live = OpenDatabase();
            await VerifySessionAsync(live, account, lockForCommit: false, ct);
            if (!await PersonalBackupDatabase.IsEmptyAsync(live, owner, ct))
                throw new PersonalBackupConflict(409, "Restore is available for an empty account. Choose a new profile and try again.");
            await SweepLockedAsync(live, ct, replaceOwner: owner);
            var (storedCount, storedBytes) = CountStagedPreviews();
            if (storedCount >= PendingLimit || storedBytes >= storage.Limit)
                throw new PersonalBackupConflict(429, "Backup staging is busy. Try again after other previews expire.");
            (uploadDirectory, uploadLease) = storage.BeginUpload(owner, id, storedCount, PendingLimit, storedBytes);
            uploadBudget = storage.Limit - storedBytes;
        }

        var uploadArchivePath = Path.Combine(uploadDirectory, Archive);
        var promoted = false;
        try
        {
            // Stream the request body without holding the global staging semaphore so a slow
            // client cannot block other users' backups or background staging cleanup.
            await using (var file = new FileStream(uploadArchivePath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 128 * 1024, FileOptions.Asynchronous))
                await PersonalBackupMedia.CopyBoundedAsync(upload, file, uploadBudget, ct, readTimeout: UploadReadTimeout,
                    reserveBytes: bytes => storage.ReserveUploadBytes(uploadDirectory, bytes));

            using var lease = await storage.EnterAsync(ct, TimeSpan.FromSeconds(10));
            await using var live = OpenDatabase();
            await VerifySessionAsync(live, account, lockForCommit: false, ct);
            await SweepLockedAsync(live, ct);
            var (storedCount, storedBytes) = CountStagedPreviews();
            var uploadedLength = new FileInfo(uploadArchivePath).Length;
            if (storedCount >= PendingLimit || uploadedLength > storage.Limit - storedBytes)
                throw new PersonalBackupConflict(429, "Backup staging is busy. Try again after other previews expire.");

            Dictionary<string, int> counts;
            string[] languageCodes;
            int mediaCount;
            long mediaBytes;
            List<string> blockers;
            await using (var archive = await PersonalBackupArchive.OpenAsync(live, uploadArchivePath, owner, storage.Limit, ct))
            {
                var required = archive.Rows.Manifest.Languages;
                (_, blockers) = PersonalBackupDatabase.MapLanguages(required, await PersonalBackupDatabase.ReadPresetsAsync(live, ct));
                AddMediaQuotaBlockers(archive.EpubBytes, archive.AudioBytes, AudioQuotaGiB, blockers);
                if (await StudyStorageQuotas.DatabaseFullAsync(live, ct))
                    blockers.Add("The destination database has reached its storage limit. Contact the host before restoring.");
                await archive.VerifyMediaAsync(ct);
                if (!await PersonalBackupDatabase.IsEmptyAsync(live, owner, ct))
                    blockers.Add("This account acquired study data while the backup was being checked.");
                counts = archive.Rows.Counts();
                languageCodes = required.Values.Select(language => language.Code).Order(StringComparer.Ordinal).ToArray();
                mediaCount = archive.MediaCount;
                mediaBytes = archive.MediaBytes;
            }

            var expires = clock.GetUtcNow() + PreviewLifetime;
            if (blockers.Count == 0)
            {
                await VerifySessionAsync(live, account, lockForCommit: false, ct);
                var previewDirectory = storage.Stage(id);
                Directory.Move(uploadDirectory, previewDirectory);
                promoted = true;
                storage.MarkUploadStaged(uploadDirectory);
                try
                {
                    await PersonalBackupStorage.WriteAsync(previewDirectory, PreviewRecord, new PersonalBackupStorage.Preview(
                        owner, account.Installation.Generation, account.Session.Context, expires), ct);
                }
                catch
                {
                    storage.DeleteDirectory(previewDirectory);
                    throw;
                }
            }
            return new PreviewResponse(promoted ? id : null, promoted ? expires : null, counts,
                languageCodes, mediaCount, mediaBytes, [.. blockers]);
        }
        finally
        {
            try { if (!promoted) storage.DeleteDirectory(uploadDirectory); }
            finally { uploadLease.Dispose(); }
        }
    }

    private (int Count, long Bytes) CountStagedPreviews()
    {
        long storedBytes = 0;
        var storedCount = 0;
        foreach (var directory in Directory.EnumerateDirectories(storage.Root, "preview-*"))
        {
            var file = new FileInfo(Path.Combine(directory, Archive));
            if (file.Exists) storedBytes += file.Length;
            storedCount++;
        }
        return (storedCount, storedBytes);
    }

    private int AudioQuotaGiB => configuration?.GetValue("AccountMedia:QuotaGiB", 16) ?? 16;

    internal static void AddMediaQuotaBlockers(long imageBytes, long audioBytes, int audioQuotaGiB, List<string> blockers)
    {
        if (audioQuotaGiB < 1)
            throw new InvalidOperationException("AccountMedia:QuotaGiB must be a positive whole number.");
        if (imageBytes > AccountEpubQuotaBytes)
            blockers.Add("This backup exceeds the 512 MiB image limit for personal restores. Keep the original account and archive.");
        if (audioBytes > audioQuotaGiB * 1024L * 1024 * 1024)
            blockers.Add($"This backup exceeds the destination's {audioQuotaGiB} GiB audio limit. Keep the original account and archive.");
    }

    internal async Task<RestoreResponse> RestoreAsync(VerifiedAccountSession account, Guid id, CancellationToken ct)
    {
        var owner = account.User.Id;
        using var lease = await storage.EnterAsync(ct);
        await using var live = OpenDatabase();
        await VerifySessionAsync(live, account, lockForCommit: false, ct);
        if (await CompletedAsync(live, owner, id, ct)) return new RestoreResponse(true);

        var directory = storage.Stage(id);
        if (Directory.Exists(directory))
        {
            Check(!PersonalBackupMedia.IsLink(directory), "The staged backup is unsafe.");
            var pending = await PersonalBackupStorage.ReadAsync<PersonalBackupStorage.Preview>(directory, PreviewRecord, ct);
            if (pending?.Owner == owner && pending.ExpiresAt > clock.GetUtcNow() &&
                pending.Generation == account.Installation.Generation && pending.SessionContext == account.Session.Context)
            {
                if (await RecoverAsync(live, id, directory, ct)) return new RestoreResponse(true);
                await RestoreStagedAsync(live, account, id, directory, ct);
                return new RestoreResponse(true);
            }
        }
        throw new PersonalBackupConflict(404, "The backup preview expired or is unavailable. Upload the backup to preview it again.");
    }

    private async Task RestoreStagedAsync(AppDbContext live, VerifiedAccountSession account, Guid id, string directory, CancellationToken ct)
    {
        var owner = account.User.Id;
        var unpacked = Path.Combine(directory, Unpacked);
        var commitAttempted = false;
        var committed = false;
        var invalidatePreview = false;
        try
        {
            if (!await PersonalBackupDatabase.IsEmptyAsync(live, owner, ct))
                throw new PersonalBackupConflict(409, "This account already has study data. Choose a new profile and try again.");
            await using var archive = await PersonalBackupArchive.OpenAsync(live, Path.Combine(directory, Archive), owner, storage.Limit, ct);
            var required = archive.Rows.Manifest.Languages;
            var (languages, blockers) = PersonalBackupDatabase.MapLanguages(required, await PersonalBackupDatabase.ReadPresetsAsync(live, ct));
            AddMediaQuotaBlockers(archive.EpubBytes, archive.AudioBytes, AudioQuotaGiB, blockers);
            if (await StudyStorageQuotas.DatabaseFullAsync(live, ct))
                blockers.Add("The destination database has reached its storage limit. Contact the host before restoring.");
            if (blockers.Count > 0) throw new PersonalBackupConflict(409, string.Join(" ", blockers));
            await archive.ExtractMediaAsync(unpacked, ct);

            await using var tx = await live.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await LessonStudyActivity.LockAsync(live, owner);
            if (await CompletedAsync(live, owner, id, ct)) return;
            var paths = new Dictionary<string, PersonalBackupStorage.Publication>(StringComparer.Ordinal);
            await PersonalBackupDatabase.RemapAsync(live, archive.Rows, languages, owner, (entry, use) =>
            {
                var path = PersonalBackupMedia.Destination(entry, use.DestinationRoot, id, use.NewsTextId);
                if (!paths.TryAdd(path, new PersonalBackupStorage.Publication(entry, path)))
                    Check(paths[path].Entry == entry, "Media files have conflicting destinations.");
                return path;
            }, ct);
            foreach (var destination in paths.Keys)
            {
                var path = storage.MediaPath(destination, create: false);
                Check(!File.Exists(path) && !Directory.Exists(path), "A restore media destination already exists. Try again.");
            }

            // Write the recovery journal before touching served storage. Reads still resolve only
            // committed account rows, and any uncommitted file can be removed using this journal.
            await PersonalBackupStorage.WriteAsync(directory, JournalRecord, new PersonalBackupStorage.Journal(owner, [.. paths.Keys]), ct);
            await storage.InstallAsync(unpacked, paths.Values, ct);
            await PersonalBackupDatabase.LockContentWritesAsync(live, owner, ct);
            await VerifySessionAsync(live, account, lockForCommit: true, ct);
            if (!await PersonalBackupDatabase.IsEmptyAsync(live, owner, ct))
                throw new PersonalBackupConflict(409, "Study data was added while the backup was restoring. Choose a new profile and try again.");

            var (finalMap, finalBlockers) = PersonalBackupDatabase.MapLanguages(required, await PersonalBackupDatabase.ReadPresetsAsync(live, ct));
            if (finalBlockers.Count != 0 || !languages.All(pair => finalMap.GetValueOrDefault(pair.Key) == pair.Value))
                throw new PersonalBackupConflict(409, "Language presets changed during restore. Check the presets and preview the backup again.");

            await PersonalBackupDatabase.InsertAsync(live, archive.Rows, owner, ct);
            live.AccountAudits.Add(new AccountAudit
            {
                ActorId = owner, TargetId = owner, Action = CompletedAction(id), Result = "completed", At = clock.GetUtcNow()
            });
            await live.SaveChangesAsync(ct);
            commitAttempted = true;
            await tx.CommitAsync(CancellationToken.None);
            committed = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or DbUpdateException)
        {
            invalidatePreview = !commitAttempted;
            throw;
        }
        finally
        {
            // On an ambiguous commit outcome, preserve restore.json until the background sweep
            // or a subsequent retry can verify whether PostgreSQL finished committing.
            if (commitAttempted && !committed)
            {
                logger.LogWarning("Personal backup commit outcome was uncertain; leaving recovery journal for deferred sweep.");
            }
            else
            {
                try
                {
                    await using var recoveryDb = OpenDatabase();
                    await RecoverAsync(recoveryDb, id, directory, CancellationToken.None);
                    if (invalidatePreview && !File.Exists(Path.Combine(directory, JournalRecord)))
                        storage.DeleteDirectory(directory);
                }
                catch (Exception ex) { logger.LogWarning(ex, "Personal backup staging will be recovered by the next sweep."); }
            }
        }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        using var lease = await storage.EnterAsync(ct);
        await using var live = OpenDatabase();
        await SweepLockedAsync(live, ct);
    }

    private async Task SweepLockedAsync(AppDbContext live, CancellationToken ct, Guid? replaceOwner = null)
    {
        foreach (var export in Directory.EnumerateDirectories(storage.Root, "export-*"))
            if (!storage.IsActiveTransfer(export)) storage.DeleteDirectory(export);
        foreach (var upload in Directory.EnumerateDirectories(storage.Root, "upload-*"))
            if (!storage.IsActiveTransfer(upload)) storage.DeleteDirectory(upload);
        foreach (var directory in Directory.EnumerateDirectories(storage.Root, "preview-*"))
        {
            var name = Path.GetFileName(directory);
            if (!Guid.TryParseExact(name["preview-".Length..], "N", out var id) || PersonalBackupMedia.IsLink(directory)) continue;
            try
            {
                if (await RecoverAsync(live, id, directory, ct)) continue;
                PersonalBackupStorage.Preview? pending;
                try
                {
                    pending = await PersonalBackupStorage.ReadAsync<PersonalBackupStorage.Preview>(directory, PreviewRecord, ct);
                }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
                {
                    // No restore.json exists (RecoverAsync checked it above); drop corrupted preview metadata so the slot is reclaimed.
                    logger.LogWarning(ex, "Removing corrupted personal backup preview directory {Directory}.", name);
                    storage.DeleteDirectory(directory);
                    continue;
                }
                // Only replace an owner's preview after its rollback journal was handled.
                if (pending == null || pending.ExpiresAt <= clock.GetUtcNow() || pending.Owner == replaceOwner)
                    storage.DeleteDirectory(directory);
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException)
            {
                logger.LogWarning(ex, "Could not inspect or recover personal backup preview directory {Directory}.", name);
            }
        }
    }

    private async Task<bool> RecoverAsync(AppDbContext live, Guid id, string directory, CancellationToken ct)
    {
        var record = await PersonalBackupStorage.ReadAsync<PersonalBackupStorage.Journal>(directory, JournalRecord, ct);
        if (record != null)
        {
            if (await CompletedAsync(live, record.Owner, id, ct))
            {
                storage.DeleteDirectory(directory);
                return true;
            }
            storage.RemoveFiles(record);
            File.Delete(Path.Combine(directory, JournalRecord));
        }
        storage.DeleteDirectory(Path.Combine(directory, Unpacked));
        return false;
    }

    private static string CompletedAction(Guid id) => $"personal-restore:{id:N}";

    private async Task VerifySessionAsync(AppDbContext live, VerifiedAccountSession account, bool lockForCommit, CancellationToken ct)
    {
        await LegacyBackupImportService.VerifyAccountEligibleAsync(live, runtime, account.User.Id, lockForCommit, ct);
        var now = clock.GetUtcNow();
        var cutoff = account.IdleLimit is { } idle ? now - idle : DateTimeOffset.MinValue;
        if (lockForCommit)
        {
            var verified = await live.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value"
                FROM "AccountBrowserSessions" s
                JOIN "Users" u ON u."Id" = s."UserId" AND u."SecurityStamp" = s."Stamp"
                JOIN "AccountInstallations" i ON i."Id" = {runtime.InstallationId} AND i."Generation" = s."Generation"
                WHERE s."Id" = {account.Session.Id} AND s."Context" = {account.Session.Context}
                  AND s."UserId" = {account.User.Id} AND s."Generation" = {account.Installation.Generation}
                  AND s."RevokedAt" IS NULL AND s."ExpiresAt" > {now} AND s."LastActivityAt" > {cutoff}
                FOR SHARE OF s, u, i
                """).ToListAsync(ct);
            if (verified.Count != 0) return;
        }
        else if (await live.AccountBrowserSessions.AsNoTracking().AnyAsync(session =>
            session.Id == account.Session.Id && session.Context == account.Session.Context &&
            session.UserId == account.User.Id && session.Generation == account.Installation.Generation &&
            session.RevokedAt == null && session.ExpiresAt > now && session.LastActivityAt > cutoff &&
            live.Users.Any(user => user.Id == session.UserId && user.SecurityStamp == session.Stamp) &&
            live.AccountInstallations.Any(installation => installation.Id == runtime.InstallationId && installation.Generation == session.Generation), ct))
        {
            return;
        }
        throw new PersonalBackupConflict(401, "The session ended. Sign in again to continue.");
    }

    private static Task<bool> CompletedAsync(AppDbContext live, Guid owner, Guid id, CancellationToken ct)
    {
        var action = CompletedAction(id);
        return live.AccountAudits.AsNoTracking().AnyAsync(row => row.TargetId == owner && row.Action == action && row.Result == "completed", ct);
    }

    private AppDbContext OpenDatabase()
    {
        if (!runtime.IsNewMode || !db.Database.IsNpgsql())
            throw new PersonalBackupConflict(503, "Personal backups are unavailable.");
        // No automatic retries around the DB transaction that publishes disk changes.
        // Completion is checked with a fresh context following an uncertain response.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(
            db.Database.GetConnectionString()!, provider => provider.CommandTimeout(60)).Options;
        return new AppDbContext(options, protection);
    }
}
