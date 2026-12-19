using System.Diagnostics;
using LinguaReadApi.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Authorization;

internal static class HostBackup
{
    internal static async Task CreateAsync(AppDbContext db, IConfiguration configuration, string destination, CancellationToken ct)
    {
        var target = Path.GetFullPath(destination);
        if (!Path.IsPathFullyQualified(destination) || File.Exists(target))
            throw new InvalidOperationException("Supply an absolute path for a new host backup file.");
        var connection = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (new FileStream(temporary, fileOptions)) { }

            var start = new ProcessStartInfo
            {
                FileName = configuration["PGDUMP_PATH"] ?? "pg_dump",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var argument in new[] { "--no-password", "--format=custom", "--file", temporary })
                start.ArgumentList.Add(argument);
            ApplyConnection(start, connection);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start pg_dump.");
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var diagnostic = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(output, diagnostic);
                if (process.ExitCode != 0 || new FileInfo(temporary).Length == 0)
                    throw new InvalidOperationException($"pg_dump did not create an archive (exit code {process.ExitCode}).");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
            File.Move(temporary, target, overwrite: false);
        }
        finally { File.Delete(temporary); }
    }

    internal static void ApplyConnection(ProcessStartInfo start, NpgsqlConnectionStringBuilder connection)
    {
        // Keep the command-line client on the same target as the guarded connection.
        start.Environment.Remove("PGHOSTADDR");
        start.Environment.Remove("PGSERVICE");
        start.Environment.Remove("PGSERVICEFILE");
        start.Environment.Remove("PGOPTIONS");
        start.Environment.Remove("PGSSLROOTCERT");
        start.Environment.Remove("PGSSLCERT");
        start.Environment.Remove("PGSSLKEY");
        start.Environment.Remove("PGSSLCRL");
        start.Environment.Remove("PGPASSFILE");
        start.Environment.Remove("PGCHANNELBINDING");
        start.Environment["PGHOST"] = connection.Host;
        start.Environment["PGPORT"] = connection.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["PGDATABASE"] = connection.Database;
        start.Environment["PGUSER"] = connection.Username;
        start.Environment["PGPASSWORD"] = connection.Password;
        start.Environment["PGSSLMODE"] = connection.SslMode switch
        {
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            _ => connection.SslMode.ToString().ToLowerInvariant()
        };
        if (!string.IsNullOrEmpty(connection.RootCertificate))
            start.Environment["PGSSLROOTCERT"] = connection.RootCertificate;
        start.Environment["PGCONNECT_TIMEOUT"] = "15";
    }
}
