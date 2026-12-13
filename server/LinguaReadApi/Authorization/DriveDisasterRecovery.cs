using System.Security.Cryptography;
using LinguaReadApi.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Authorization;

internal sealed record InstallationRecovery(Guid Generation, string ArchiveDigest);

internal static class DriveDisasterRecovery
{
    internal static async Task RunAsync(AppDbContext db, NpgsqlConnection sql, IConfiguration configuration,
        string recordPath, string target, InstallationRecord? host, string[] command, CancellationToken ct)
    {
        if (command is not ["recover-installation", var id, var mode, var database, var path, "RESTORE"] ||
            !Guid.TryParseExact(id, "D", out var installationId) || installationId == Guid.Empty ||
            mode is not (AccountMode.Legacy or AccountMode.SharedLocal or AccountMode.Online) ||
            !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Supply the saved installation ID, account mode, destination database, absolute archive path and RESTORE.");

        var connection = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        if (connection.Database != database || connection.SearchPath is not (null or "" or "public"))
            throw new InvalidOperationException("The selected database does not match the confirmed destination and public schema.");
        if (host != null && (host.Id != installationId || host.Mode != mode || host.Target != target ||
            host.PendingMode != null ||
            host is { Ready: false, Recovery: null } or { Ready: true, Recovery: not null }))
            throw new InvalidOperationException("The saved host record does not match the recovery target or has a pending transition.");
        var exposure = AccountMode.Read(configuration, "Auth:Exposure");
        if (AccountMode.Requested(configuration) is { } requested && requested != mode ||
            exposure is not (null or "loopback" or "network") ||
            mode == AccountMode.Online && exposure == "loopback" ||
            mode == AccountMode.SharedLocal && exposure == "network")
            throw new InvalidOperationException("Set the deployment's account mode and exposure to match the verified recovery mode.");

        var empty = await IsEmptyTargetAsync(sql, ct);
        if (!empty && host?.Recovery == null)
            throw new InvalidOperationException("Offline recovery requires an empty destination database.");

        await using var archive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(archive, ct));
        if (host?.Recovery is { } saved && (saved.Generation == Guid.Empty || saved.ArchiveDigest != digest))
            throw new InvalidOperationException("The pending recovery requires the originally selected archive.");

        var key = host?.Recovery != null
            ? InstallationStartup.ResolveSigningKey(configuration, host, mode)
            : InstallationStartup.ResolveSigningKey(configuration, null, mode);
        if (key != null && host is { Recovery: null, SigningKey: { } oldKey } &&
            CryptographicOperations.FixedTimeEquals(key, Convert.FromBase64String(oldKey)))
            throw new InvalidOperationException("Set a new Auth:ProfileSigningKey before recovering this installation.");
        new AccountRuntime().Configure(mode, configuration, installationId, key);
        if (mode == AccountMode.Legacy && !LocalMode.IsEnabled(configuration))
            JwtKeyValidation.Validate(configuration["Jwt:Key"]);

        var recovery = host?.Recovery ?? new InstallationRecovery(Guid.NewGuid(), digest);
        var pending = new InstallationRecord(installationId, target, mode, Ready: false,
            key == null ? null : Convert.ToBase64String(key), Checkpoint: host?.Checkpoint, Recovery: recovery);

        if (empty)
        {
            await StagedDatabaseRestore.RecoverEmptyAsync(db, configuration, installationId, mode, path,
                recovery.Generation, async () =>
                {
                    if (!await IsEmptyTargetAsync(sql, ct))
                        throw new InvalidOperationException("The destination changed during archive verification.");

                    // Fail closed on ordinary startup until the restore has fully committed.
                    InstallationStartup.WriteRecord(recordPath, pending);
                }, ct);
        }
        else
        {
            // The archive restore is one transaction. A persisted recovery
            // generation identifies its commit if we lost the final host write.
            var observed = await InstallationStartup.ObserveAsync(sql, ct);
            if (observed.Marker is not { Ready: true } marker || marker.Id != installationId ||
                marker.Mode != mode || marker.Generation != recovery.Generation ||
                !db.Database.GetMigrations().SequenceEqual(observed.History))
                throw new InvalidOperationException("The destination does not contain the committed offline recovery.");
            await InstallationStartup.VerifyReadyAsync(db, marker, ct);
        }
        InstallationStartup.WriteRecord(recordPath, pending with { Ready = true, Recovery = null });
        Console.WriteLine($"Recovered installation {installationId:D} ({mode}) into database {database}.");
    }

    private static async Task<bool> IsEmptyTargetAsync(NpgsqlConnection target, CancellationToken ct)
    {
        await using var query = new NpgsqlCommand("""
            SELECT COALESCE(current_schema() = 'public', false)
                AND NOT EXISTS (SELECT 1 FROM pg_namespace
                    WHERE nspname NOT IN ('information_schema', 'public') AND left(nspname, 3) <> 'pg_')
                AND NOT EXISTS (SELECT 1 FROM pg_depend
                    WHERE refclassid = 'pg_namespace'::regclass
                    AND refobjid = to_regnamespace('public'))
            """, target);
        return (bool)(await query.ExecuteScalarAsync(ct))!;
    }
}
