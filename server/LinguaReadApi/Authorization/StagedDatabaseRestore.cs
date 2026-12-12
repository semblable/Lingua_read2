using System.Diagnostics;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Authorization;

internal static class StagedDatabaseRestore
{
    internal static async Task RestoreAsync(AppDbContext live, IConfiguration configuration, AccountInstallation expected,
        string source, CancellationToken ct)
    {
        if (!File.Exists(source)) throw new InvalidOperationException("The selected restore archive does not exist.");
        var connectionString = live.Database.GetConnectionString();
        var liveSettings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        if (!string.IsNullOrWhiteSpace(liveSettings.SearchPath) && liveSettings.SearchPath != "public")
            throw new InvalidOperationException("The host restore command requires the standard public application schema.");
        var stageName = $"linguaread_restore_{Guid.NewGuid():N}";
        var stageSettings = new NpgsqlConnectionStringBuilder(liveSettings.ConnectionString) { Database = stageName };
        var stageDump = Path.Combine(Path.GetTempPath(), stageName + ".backup");
        await using var coordinator = new NpgsqlConnection(liveSettings.ConnectionString);
        await coordinator.OpenAsync(ct);
        await ExecuteSqlAsync(coordinator, $"""CREATE DATABASE "{stageName}" WITH TEMPLATE template0""", ct);
        try
        {
            await RunRestoreAsync(stageSettings, configuration, source, clean: false, ct);
            await using (var stage = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(stageSettings.ConnectionString).Options))
            {
                var inspected = await InspectStageAsync(stageSettings, ct);
                var migrations = stage.Database.GetMigrations().ToArray();
                if (inspected.History.Count == 0 || !migrations.Take(inspected.History.Count).SequenceEqual(inspected.History))
                    throw new InvalidOperationException("The archive has missing or unknown migration history.");

                if (inspected.Marker is { } marker)
                {
                    if (marker.Id != expected.Id || marker.Mode != expected.Mode || !marker.Ready)
                        throw new InvalidOperationException("The archive belongs to a different or incomplete installation.");
                }
                else if (expected.Mode != AccountMode.Legacy ||
                    !inspected.Users.SequenceEqual([LocalMode.OwnerId]))
                {
                    throw new InvalidOperationException("The restore archive is missing the expected installation marker.");
                }

                if (expected.Mode == AccountMode.Legacy && !inspected.Users.SequenceEqual([LocalMode.OwnerId]))
                    throw new InvalidOperationException("The archive does not contain the expected legacy owner.");
                InstallationStartup.CheckSchema(stage, inspected, migrations);
                stage.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
                await stage.Database.MigrateAsync(ct);
                var installed = await stage.AccountInstallations.SingleOrDefaultAsync(ct);
                if (installed == null)
                {
                    installed = new AccountInstallation
                    {
                        Id = expected.Id, Mode = expected.Mode, Generation = Guid.NewGuid(), Ready = true
                    };
                    stage.AccountInstallations.Add(installed);
                    await stage.SaveChangesAsync(ct);
                }
                await InstallationStartup.VerifyReadyAsync(stage, installed, ct);
                var now = DateTimeOffset.UtcNow;
                installed.Generation = Guid.NewGuid();
                installed.IssuanceEnabled = false;
                installed.RedemptionEnabled = false;
                installed.LearnerAccessEnabled = false;
                foreach (var user in await stage.Users.ToListAsync(ct))
                {
                    await AccountSessions.RevokeAllAsync(stage, user, now, ct);
                    if (!await stage.UserSettings.AnyAsync(x => x.UserId == user.Id, ct))
                        stage.UserSettings.Add(ManualStudySettings.Create(user.Id, now, legacy: expected.Mode == AccountMode.Legacy));
                }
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
            NpgsqlConnection.ClearAllPools();
            await RunRestoreAsync(liveSettings, configuration, stageDump, clean: true, ct);
        }
        finally
        {
            File.Delete(stageDump);
            await ExecuteSqlAsync(coordinator, $"""DROP DATABASE "{stageName}" WITH (FORCE)""", CancellationToken.None);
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
        string source, bool clean, CancellationToken ct)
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
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"pg_restore exited with code {process.ExitCode}.");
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
}
