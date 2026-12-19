using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Services;

public interface IDatabaseAdminService
{
    Task<string?> BackupDatabaseAsync();
    Task<bool> RestoreDatabaseAsync(Stream backupStream);
}

public sealed class DatabaseAdminService(IServiceProvider services, IConfiguration configuration,
    IWebHostEnvironment environment, AccountRuntime runtime, ILogger<DatabaseAdminService> logger) : IDatabaseAdminService
{
    public async Task<string?> BackupDatabaseAsync()
    {
        if (runtime.IsNewMode) return null;
        var directory = Directory.CreateDirectory(Path.Combine(environment.ContentRootPath, "temp_backups")).FullName;
        var output = Path.Combine(directory, $"linguaread_backup_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}.backup");
        try
        {
            await WithLegacyInstallationAsync((db, _) => HostBackup.CreateAsync(db, configuration, output, CancellationToken.None));
            return output;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Legacy database backup failed.");
            return null;
        }
    }

    public async Task<bool> RestoreDatabaseAsync(Stream backupStream)
    {
        if (runtime.IsNewMode) return false;
        var directory = Directory.CreateTempSubdirectory("linguaread-legacy-restore-");
        var archive = Path.Combine(directory.FullName, "archive.backup");
        try
        {
            await using (var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await backupStream.CopyToAsync(file);
            await WithLegacyInstallationAsync((db, marker) =>
                StagedDatabaseRestore.RestoreAsync(db, configuration, marker, archive, CancellationToken.None));
            (services.GetService<ILanguageService>() as LanguageService)?.InvalidateLanguagesCache();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Legacy database restore failed.");
            return false;
        }
        finally
        {
            try { File.Delete(archive); } catch { }
            try { directory.Delete(recursive: true); } catch { }
        }
    }

    private Task WithLegacyInstallationAsync(Func<AppDbContext, AccountInstallation, Task> action) =>
        InstallationStartup.WithLockAsync(services, configuration, environment.ContentRootPath,
            async (db, sql, recordPath, target) =>
            {
                var host = InstallationStartup.ReadRecord(recordPath);
                var observed = await InstallationStartup.ObserveAsync(sql, CancellationToken.None);
                if (runtime.IsNewMode || host is not { Ready: true, Mode: AccountMode.Legacy, PendingMode: null } ||
                    host.Target != target || host.Id != runtime.InstallationId ||
                    observed.Marker is not { Ready: true, Mode: AccountMode.Legacy } marker || marker.Id != host.Id ||
                    !observed.Users.SequenceEqual([LocalMode.OwnerId]))
                    throw new InvalidOperationException("The legacy database does not match the recorded installation.");
                var history = db.Database.GetMigrations().ToArray();
                if (!history.SequenceEqual(observed.History))
                    throw new InvalidOperationException("The legacy database has unexpected migration history.");
                InstallationStartup.CheckSchema(db, observed, history);
                await action(db, marker);
            }, CancellationToken.None);
}
