using System.Data;
using System.Diagnostics;
using System.Text;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Authorization;

internal static class StagedDatabaseRestore
{
    internal static async Task RestoreAsync(AppDbContext live, IConfiguration configuration, AccountInstallation expected,
        string source, CancellationToken ct, bool requireExclusiveLiveDb = false)
        => await RestoreAsync(live, configuration, expected.Id, expected.Mode, source, null, null, requireExclusiveLiveDb, ct);

    internal static async Task RecoverEmptyAsync(AppDbContext live, IConfiguration configuration,
        Guid expectedId, string expectedMode, string source, Guid generation, Func<Task> beginRecovery, CancellationToken ct)
        => await RestoreAsync(live, configuration, expectedId, expectedMode, source, generation, beginRecovery, false, ct);

    private static async Task RestoreAsync(AppDbContext live, IConfiguration configuration, Guid expectedId,
        string expectedMode, string source, Guid? recoveryGeneration, Func<Task>? beginRecovery,
        bool requireExclusiveLiveDb, CancellationToken ct)
    {
        if (!File.Exists(source)) throw new InvalidOperationException("The selected restore archive does not exist.");
        var connectionString = live.Database.GetConnectionString();
        var liveSettings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(liveSettings.Database) ||
            liveSettings.Database.Contains('=') || liveSettings.Database.Contains("://", StringComparison.Ordinal))
            throw new InvalidOperationException("The target database name is invalid for pg_restore.");
        if (!string.IsNullOrWhiteSpace(liveSettings.SearchPath) && liveSettings.SearchPath != "public")
            throw new InvalidOperationException("The host restore command requires the standard public application schema.");
        var stageName = $"linguaread_restore_{Guid.NewGuid():N}";
        var stageSettings = new NpgsqlConnectionStringBuilder(liveSettings.ConnectionString) { Database = stageName };
        var stageDump = Path.Combine(Path.GetTempPath(), stageName + ".backup");
        var replacingLive = recoveryGeneration == null;
        await using (var creator = new NpgsqlConnection(liveSettings.ConnectionString))
        {
            await creator.OpenAsync(ct);
            var createSql = await BuildCreateStageDatabaseSqlAsync(creator, stageName, ct);
            await ExecuteSqlAsync(creator, createSql, ct);
        }
        try
        {
            await RunRestoreAsync(stageSettings, configuration, source, clean: false, replacingLive, ct);
            await using (var stage = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(stageSettings.ConnectionString).Options))
            {
                var inspected = await InspectStageAsync(stageSettings, ct);
                var migrations = stage.Database.GetMigrations().ToArray();
                if (inspected.History.Count == 0 || !migrations.Take(inspected.History.Count).SequenceEqual(inspected.History))
                    throw new InvalidOperationException("The archive has missing or unknown migration history.");

                if (inspected.Marker is { } marker)
                {
                    if (marker.Id != expectedId || marker.Mode != expectedMode || !marker.Ready ||
                        marker.Generation == Guid.Empty)
                        throw new InvalidOperationException("The archive belongs to a different or incomplete installation.");
                }
                else if (!replacingLive || expectedMode != AccountMode.Legacy ||
                    inspected.Tables.Contains("AccountInstallations") ||
                    !inspected.Users.SequenceEqual([LocalMode.OwnerId]))
                {
                    throw new InvalidOperationException("The restore archive is missing the expected installation marker.");
                }

                if (expectedMode == AccountMode.Legacy && !inspected.Users.SequenceEqual([LocalMode.OwnerId]))
                    throw new InvalidOperationException("The archive does not contain the expected legacy owner.");
                InstallationStartup.CheckSchema(stage, inspected, migrations);
                var now = DateTimeOffset.UtcNow;
                // Discard transient enrollments, grants and unverified email-change claims BEFORE
                // email normalization preflight so historical unverified reservations cannot block recovery.
                if (inspected.Tables.Contains("AccountInstallations"))
                {
                    await stage.AccountEnrollments.Where(x => x.ClosedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosedAt, now), ct);
                    await stage.AccountGrants.Where(x => x.ClosedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosedAt, now), ct);
                    await stage.AccountEmailClaims.Where(x => x.Purpose != AccountEmailClaim.Verified)
                        .ExecuteDeleteAsync(ct);
                }
                var emailUpgradePending = inspected.Marker is { } marked && AccountEmailUpgrade.IsRequired(marked);
                if (emailUpgradePending)
                    await AccountEmailUpgrade.PreflightAsync(stage, inspected.Marker!, now, ct);
                if (inspected.Tables.Contains("Tags") && inspected.History.Count > 0 &&
                    string.CompareOrdinal(inspected.History[^1], "20261212202735_AddAccountModes") >= 0)
                    await InstallationStartup.PreflightTagsAsync(stage, ct);
                stage.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
                await stage.Database.MigrateAsync(ct);
                var installed = await stage.AccountInstallations.SingleOrDefaultAsync(ct);
                if (installed == null)
                {
                    installed = new AccountInstallation
                    {
                        Id = expectedId, Mode = expectedMode, Generation = Guid.NewGuid(), Ready = true,
                        EmailNormalizationVersion = AccountEmailUpgrade.CurrentVersion
                    };
                    stage.AccountInstallations.Add(installed);
                    await stage.SaveChangesAsync(ct);
                }
                if (emailUpgradePending)
                {
                    await AccountEmailUpgrade.ApplyAsync(stage, installed.Id, now, ct);
                    installed = await stage.AccountInstallations.SingleAsync(ct);
                }
                await InstallationStartup.ReconcileTagKeysAsync(stage, ct);
                await InstallationStartup.VerifyReadyAsync(stage, installed, ct);
                installed.Generation = recoveryGeneration ?? Guid.NewGuid();
                installed.IssuanceEnabled = false;
                installed.RedemptionEnabled = false;
                installed.LearnerAccessEnabled = false;
                foreach (var user in await stage.Users.ToListAsync(ct))
                {
                    await AccountSessions.RevokeAllAsync(stage, user, now, ct);
                    if (!await stage.UserSettings.AnyAsync(x => x.UserId == user.Id, ct))
                        stage.UserSettings.Add(ManualStudySettings.Create(user.Id, now, legacy: expectedMode == AccountMode.Legacy));
                }
                foreach (var enrollment in await stage.AccountEnrollments.Where(x => x.ClosedAt == null).ToListAsync(ct))
                    await OnlineAccounts.CloseEnrollmentAsync(stage, enrollment, now, ct);
                foreach (var grant in await stage.AccountGrants.Where(x => x.ClosedAt == null).ToListAsync(ct))
                    grant.ClosedAt = now;
                foreach (var claim in await stage.AccountEmailClaims.Where(x =>
                    x.Purpose != AccountEmailClaim.Verified).ToListAsync(ct))
                    stage.AccountEmailClaims.Remove(claim);
                AccountLifecycle.Audit(stage, null, installed.Id, "restore-installation", now);
                await stage.SaveChangesAsync(ct);
                await HostBackup.CreateAsync(stage, configuration, stageDump, ct);
            }

            // The archive was applied and checked against a separate database.
            // A single transaction leaves the original database intact on a
            // restore error. Release idle app connections before taking locks.
            if (beginRecovery != null) await beginRecovery();
            await live.Database.CloseConnectionAsync();
            NpgsqlConnection.ClearAllPools();
            if (requireExclusiveLiveDb)
                await EnsureNoOtherConnectionsAsync(liveSettings, ct);
            await RunRestoreAsync(liveSettings, configuration, stageDump, clean: replacingLive, replacingLive, ct);
        }
        finally
        {
            try { File.Delete(stageDump); } catch { }
            try
            {
                await using var cleanup = new NpgsqlConnection(liveSettings.ConnectionString);
                await cleanup.OpenAsync(CancellationToken.None);
                await ExecuteSqlAsync(cleanup, $"""DROP DATABASE IF EXISTS "{stageName}" WITH (FORCE)""", CancellationToken.None);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Warning: failed to drop temporary staging database {stageName}: {ex.Message}");
            }
        }
    }

    private static async Task<string> BuildCreateStageDatabaseSqlAsync(NpgsqlConnection connection, string stageName, CancellationToken ct)
    {
        static string QuoteLiteral(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";
        int versionNum;
        await using (var versionCmd = new NpgsqlCommand("SELECT current_setting('server_version_num')::int", connection))
        {
            versionNum = Convert.ToInt32(await versionCmd.ExecuteScalarAsync(ct));
        }

        var metadataSql = versionNum >= 170000
            ? """
              SELECT pg_encoding_to_char(encoding), datlocprovider::text, datcollate, datctype, datlocale, daticurules
              FROM pg_database
              WHERE datname = current_database()
              """
            : versionNum >= 160000
                ? """
                  SELECT pg_encoding_to_char(encoding), datlocprovider::text, datcollate, datctype, daticulocale, daticurules
                  FROM pg_database
                  WHERE datname = current_database()
                  """
                : versionNum >= 150000
                    ? """
                      SELECT pg_encoding_to_char(encoding), datlocprovider::text, datcollate, datctype, daticulocale, NULL::text
                      FROM pg_database
                      WHERE datname = current_database()
                      """
                    : """
                      SELECT pg_encoding_to_char(encoding), 'c', datcollate, datctype, NULL::text, NULL::text
                      FROM pg_database
                      WHERE datname = current_database()
                      """;

        await using var cmd = new NpgsqlCommand(metadataSql, connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return $"""CREATE DATABASE "{stageName}" WITH TEMPLATE template0""";

        var encoding = reader.GetString(0);
        var provider = reader.IsDBNull(1) ? "c" : reader.GetString(1);
        var collate = reader.GetString(2);
        var ctype = reader.GetString(3);
        var locale = reader.IsDBNull(4) ? null : reader.GetString(4);
        var icuRules = reader.IsDBNull(5) ? null : reader.GetString(5);

        if (versionNum < 150000)
            return $"""CREATE DATABASE "{stageName}" WITH TEMPLATE template0 ENCODING {QuoteLiteral(encoding)} LC_COLLATE {QuoteLiteral(collate)} LC_CTYPE {QuoteLiteral(ctype)}""";

        var providerName = provider switch
        {
            "i" => "icu",
            "b" => "builtin",
            _ => "libc"
        };
        var sb = new StringBuilder($"""CREATE DATABASE "{stageName}" WITH TEMPLATE template0 ENCODING {QuoteLiteral(encoding)} LOCALE_PROVIDER {providerName} LC_COLLATE {QuoteLiteral(collate)} LC_CTYPE {QuoteLiteral(ctype)}""");
        if (provider == "b" && !string.IsNullOrWhiteSpace(locale))
            sb.Append($" BUILTIN_LOCALE {QuoteLiteral(locale)}");
        else if (provider == "i")
        {
            if (!string.IsNullOrWhiteSpace(locale))
                sb.Append($" ICU_LOCALE {QuoteLiteral(locale)}");
            if (!string.IsNullOrWhiteSpace(icuRules))
                sb.Append($" ICU_RULES {QuoteLiteral(icuRules)}");
        }
        return sb.ToString();
    }

    internal static async Task EnsureNoOtherConnectionsAsync(NpgsqlConnectionStringBuilder liveSettings, CancellationToken ct,
        string operation = "host restore")
    {
        var unpooled = new NpgsqlConnectionStringBuilder(liveSettings.ConnectionString) { Pooling = false };
        await using var check = new NpgsqlConnection(unpooled.ConnectionString);
        await check.OpenAsync(ct);
        var lockClassId = (long)((ulong)InstallationStartup.AdvisoryLockKey >> 32);
        var lockObjId = (long)((ulong)InstallationStartup.AdvisoryLockKey & 0xFFFFFFFFUL);
        await using var cmd = new NpgsqlCommand("""
            SELECT count(*)
            FROM pg_stat_activity a
            WHERE a.datname = current_database()
              AND a.backend_type = 'client backend'
              AND a.pid <> pg_backend_pid()
              AND NOT EXISTS (
                  SELECT 1 FROM pg_locks l
                  WHERE l.pid = a.pid AND l.granted AND l.locktype = 'advisory'
                    AND l.classid::bigint = @classId AND l.objid::bigint = @objId AND l.objsubid = 1
              )
            """, check);
        cmd.Parameters.AddWithValue("classId", lockClassId);
        cmd.Parameters.AddWithValue("objId", lockObjId);
        var active = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        if (active > 0)
            throw new InvalidOperationException($"Stop the running API and other database connections before running {operation}.");
    }

    private static async Task<InstallationObservation> InspectStageAsync(NpgsqlConnectionStringBuilder settings,
        CancellationToken ct)
    {
        await using var database = new NpgsqlConnection(settings.ConnectionString);
        await database.OpenAsync(ct);
        await using var schemaCheck = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_namespace
                WHERE nspname NOT IN ('public', 'pg_catalog', 'information_schema')
                  AND nspname NOT LIKE 'pg_toast%' AND nspname NOT LIKE 'pg_temp%'
            )
            """, database);
        if (await schemaCheck.ExecuteScalarAsync(ct) is true)
            throw new InvalidOperationException("The archive contains unexpected database schemas.");
        return await InstallationStartup.ObserveAsync(database, ct);
    }

    private static async Task ExecuteSqlAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task RunRestoreAsync(NpgsqlConnectionStringBuilder connection, IConfiguration configuration,
        string source, bool clean, bool reportDetails, CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            FileName = configuration["PGRESTORE_PATH"] ?? "pg_restore",
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var argument in new[]
        {
            "--no-password", "--no-owner", "--no-privileges", "--exit-on-error", "--single-transaction",
            "--dbname", connection.Database ?? throw new InvalidOperationException("The restore database must be explicit.")
        }) start.ArgumentList.Add(argument);
        if (clean)
        {
            start.ArgumentList.Add("--clean");
            start.ArgumentList.Add("--if-exists");
        }
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(Path.GetFullPath(source));
        HostBackup.ApplyConnection(start, connection);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start pg_restore.");
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        var stderrTask = ReadBoundedAsync(process.StandardError, 4096, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await stdout;
            var stderr = (await stderrTask).Trim();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(!reportDetails || string.IsNullOrEmpty(stderr)
                    ? $"pg_restore exited with code {process.ExitCode}."
                    : $"pg_restore exited with code {process.ExitCode}: {stderr}");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var buffer = new char[1024];
        var builder = new StringBuilder();
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0) break;
            var remaining = maxChars - builder.Length;
            if (remaining > 0)
                builder.Append(buffer, 0, Math.Min(read, remaining));
        }
        return builder.ToString();
    }
}
