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
        string source, CancellationToken ct)
        => await RestoreAsync(live, configuration, expected.Id, expected.Mode, source, null, null, ct);

    internal static async Task RecoverEmptyAsync(AppDbContext live, IConfiguration configuration,
        Guid expectedId, string expectedMode, string source, Guid generation, Func<Task> beginRecovery, CancellationToken ct)
        => await RestoreAsync(live, configuration, expectedId, expectedMode, source, generation, beginRecovery, ct);

    private static async Task RestoreAsync(AppDbContext live, IConfiguration configuration, Guid expectedId,
        string expectedMode, string source, Guid? recoveryGeneration, Func<Task>? beginRecovery, CancellationToken ct)
    {
        if (!File.Exists(source)) throw new InvalidOperationException("The selected restore archive does not exist.");
        var connectionString = live.Database.GetConnectionString();
        var liveSettings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        if (!string.IsNullOrWhiteSpace(liveSettings.SearchPath) && liveSettings.SearchPath != "public")
            throw new InvalidOperationException("The host restore command requires the standard public application schema.");
        var stageName = $"linguaread_restore_{Guid.NewGuid():N}";
        var stageSettings = new NpgsqlConnectionStringBuilder(liveSettings.ConnectionString) { Database = stageName };
        var stageDump = Path.Combine(Path.GetTempPath(), stageName + ".backup");
        var replacingLive = recoveryGeneration == null;
        await using var coordinator = new NpgsqlConnection(liveSettings.ConnectionString);
        await coordinator.OpenAsync(ct);
        await ExecuteSqlAsync(coordinator, $"""CREATE DATABASE "{stageName}" WITH TEMPLATE template0""", ct);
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
                var emailUpgradePending = inspected.Marker is { } marked && AccountEmailUpgrade.IsRequired(marked);
                if (emailUpgradePending)
                    await AccountEmailUpgrade.PreflightAsync(stage, inspected.Marker!, now, ct);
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
                    x.Purpose == AccountEmailClaim.EmailChange).ToListAsync(ct))
                    stage.AccountEmailClaims.Remove(claim);
                AccountLifecycle.Audit(stage, null, installed.Id, "restore-installation", now);
                await stage.SaveChangesAsync(ct);
                await HostBackup.CreateAsync(stage, configuration, stageDump, ct);
            }

            // The archive was applied and checked against a separate database.
            // A single transaction leaves the original database intact on a
            // restore error. Release idle app connections before taking locks.
            if (beginRecovery != null) await beginRecovery();
            NpgsqlConnection.ClearAllPools();
            await RunRestoreAsync(liveSettings, configuration, stageDump, clean: replacingLive, replacingLive, ct);
        }
        finally
        {
            try { File.Delete(stageDump); } catch { }
            try
            {
                var target = coordinator;
                await using NpgsqlConnection? fresh = coordinator.State == ConnectionState.Open
                    ? null
                    : new NpgsqlConnection(liveSettings.ConnectionString);
                if (fresh != null)
                {
                    await fresh.OpenAsync(CancellationToken.None);
                    target = fresh;
                }
                await ExecuteSqlAsync(target, $"""DROP DATABASE IF EXISTS "{stageName}" WITH (FORCE)""", CancellationToken.None);
            }
            catch { }
        }
    }

    private static async Task<InstallationObservation> InspectStageAsync(NpgsqlConnectionStringBuilder settings,
        CancellationToken ct)
    {
        await using var database = new NpgsqlConnection(settings.ConnectionString);
        await database.OpenAsync(ct);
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
