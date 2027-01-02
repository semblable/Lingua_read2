using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services.Tokenization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.LegacyBackupImport;

internal sealed record StagedFixupReport(
    string LatestSourceMigration,
    int DuplicateTranslationsFixed,
    int CollidingTagsMerged,
    int BlankTagsRemoved,
    int LegacyTermsRekeyed);

internal sealed class StagedLegacyBackup : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private readonly string _stageDbName;
    private readonly string? _stageRoleName;
    private readonly ILogger _logger;

    public StagedLegacyBackup(
        string adminConnectionString,
        string stageDbName,
        string? stageRoleName,
        AppDbContext db,
        StagedFixupReport fixups,
        ILogger logger)
    {
        _adminConnectionString = adminConnectionString;
        _stageDbName = stageDbName;
        _stageRoleName = stageRoleName;
        Db = db;
        Fixups = fixups;
        _logger = logger;
    }

    public AppDbContext Db { get; }
    public StagedFixupReport Fixups { get; }

    public async ValueTask DisposeAsync()
    {
        try { await Db.DisposeAsync(); } catch { }
        await LegacyBackupStager.CleanupStageResourcesAsync(_adminConnectionString, _stageDbName, _stageRoleName, _logger);
    }
}

internal static partial class LegacyBackupStager
{
    private const string OptimizeSchemaMigration = "20260205135241_OptimizeDatabaseSchema";
    private const string AccountModesMigration = "20261212202735_AddAccountModes";
    private const string UpgradeTagsMigration = "20261213202634_UpgradeAccountKeysAndTags";
    private const string InitialCreateMigration = "20250422070243_InitialCreate";
    private const long MaxStagedDatabaseBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxTocLines = 50_000;
    private const int MaxTocBytes = 16 * 1024 * 1024;
    private static readonly TimeSpan PgRestoreTimeout = TimeSpan.FromMinutes(3);

    // Quota bounds are checked separately against the exact PostgreSQL definition,
    // so the original vocabulary does not need new operators or identifiers.
    private const string QuotaCheckDefinition =
        """CHECK ((("LearnerLimit" >= 1) AND ("TotalLimit" >= "LearnerLimit") AND ("Used" >= 0) AND ("Month" >= 0)))""";

    // The four original constraints from 20261212202735_AddAccountModes.
    private static readonly HashSet<(string Table, string Constraint)> AllowedAccountCheckConstraints = new()
    {
        ("AccountInstallations", "CK_AccountInstallations_Singleton"),
        ("AccountInstallations", "CK_AccountInstallations_Mode"),
        ("AccountAccess", "CK_AccountAccess_RoleAndProfileName"),
        ("AccountEmailClaims", "CK_AccountEmailClaims_Purpose")
    };

    private static readonly HashSet<string> AllowedAccountCheckTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "CHECK", "AND", "OR", "IS", "NOT", "NULL", "IN", "ANY", "ARRAY",
        "character", "varying", "text", "Slot", "Mode", "Role", "NormalizedProfileName",
        "Purpose", "ExpiresAt", "legacy-owner", "shared-local", "online",
        "profile", "operator", "learner", "verified", "enrollment", "email-change", "1"
    };

    [GeneratedRegex(@"^linguaread_legacy_import_[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex StageDbNameRegex();

    [GeneratedRegex(@"^linguaread_stage_[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex StageRoleNameRegex();

    [GeneratedRegex(@"""[^""]*""|'[^']*'|[A-Za-z_][A-Za-z0-9_-]*|\d+|[()\[\],=]|::", RegexOptions.CultureInvariant)]
    private static partial Regex CheckConstraintTokenRegex();

    // Additional abandoned/reverted migrations seen in real post-April-2025 backups whose
    // extra nullable columns do not collide with any subsequent schema migration.
    private static readonly HashSet<string> ExtraRetiredLegacyMigrations = new(StringComparer.Ordinal)
    {
        "20250425133705_AddOpenLibraryFields"
    };

    // Strict TOC allowlist for pg_restore --list (longest multi-word descriptions first).
    private static readonly string[] AllowedPublicTocTypes =
    [
        "SEQUENCE OWNED BY",
        "SEQUENCE SET",
        "FK CONSTRAINT",
        "TABLE DATA",
        "CONSTRAINT",
        "SEQUENCE",
        "DEFAULT",
        "INDEX",
        "TABLE"
    ];

    [GeneratedRegex(@"^\d+;\s+\d+\s+\d+\s+(?<rest>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TocEntryRegex();

    internal static async Task<StagedLegacyBackup> StageAndUpgradeAsync(
        string liveConnectionString,
        IConfiguration configuration,
        string archivePath,
        ILogger logger,
        CancellationToken ct)
    {
        if (!File.Exists(archivePath))
            throw new LegacyBackupImportException(400, "archive_missing", "The uploaded backup file could not be found.");

        await VerifyPgCustomHeaderAsync(archivePath, ct);

        var liveSettings = new NpgsqlConnectionStringBuilder(liveConnectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(liveSettings.Database) ||
            liveSettings.Database.Contains('=') ||
            liveSettings.Database.Contains("://", StringComparison.Ordinal))
            throw new LegacyBackupImportException(500, "invalid_database", "The database connection is not compatible with staged restore.");
        if (!string.IsNullOrWhiteSpace(liveSettings.SearchPath) && liveSettings.SearchPath != "public")
            throw new LegacyBackupImportException(500, "invalid_database", "Legacy backup import requires the standard public schema.");

        // 1. Inspect and strictly filter the pg_restore TOC BEFORE touching PostgreSQL.
        var tocListPath = await BuildValidatedTocListAsync(configuration, archivePath, logger, ct);

        var stageId = Guid.NewGuid().ToString("N");
        var stageName = $"linguaread_legacy_import_{stageId}";
        var stageRole = $"linguaread_stage_{stageId}";
        var stageRolePassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var stageAdminPreRestoreSettings = new NpgsqlConnectionStringBuilder(liveSettings.ConnectionString) { Database = stageName };
        var unprivilegedSettings = new NpgsqlConnectionStringBuilder(liveSettings.ConnectionString)
        {
            Database = stageName,
            Username = stageRole,
            Password = stageRolePassword
        };

        AppDbContext? stage = null;
        var roleCreated = false;
        var dbCreated = false;
        try
        {
            await using (var creator = new NpgsqlConnection(liveSettings.ConnectionString))
            {
                await creator.OpenAsync(ct);

                // Create a locked-down ephemeral role with zero superuser/DDL escalation privileges.
                await ExecuteSqlAsync(creator, $"""
                    CREATE ROLE "{stageRole}" LOGIN PASSWORD '{stageRolePassword}'
                    NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS
                    """, ct);
                roleCreated = true;
                await ExecuteSqlAsync(creator, $"""ALTER ROLE "{stageRole}" SET statement_timeout = '10min'""", ct);
                await ExecuteSqlAsync(creator, $"""ALTER ROLE "{stageRole}" SET lock_timeout = '30s'""", ct);
                try
                {
                    await ExecuteSqlAsync(creator, $"""ALTER ROLE "{stageRole}" SET temp_file_limit = '256MB'""", ct);
                }
                catch (PostgresException ex) when (ex.SqlState == "42501")
                {
                    logger.LogDebug(ex, "Could not set temp_file_limit on ephemeral role {RoleName} (insufficient privilege).", stageRole);
                }

                var createSql = await BuildCreateStageDatabaseSqlAsync(creator, stageName, stageRole, ct);
                await ExecuteSqlAsync(creator, createSql, ct);
                dbCreated = true;
            }

            // Prepare the clean empty template0 DB BEFORE pg_restore starts, then close the admin
            // connection to stageName permanently — never reconnect to stageName as liveSettings.Username.
            await using (var stageAdmin = new NpgsqlConnection(stageAdminPreRestoreSettings.ConnectionString))
            {
                await stageAdmin.OpenAsync(ct);
                await ExecuteSqlAsync(stageAdmin, $"""ALTER SCHEMA public OWNER TO "{stageRole}" """, ct);
                await ExecuteSqlAsync(stageAdmin, "CREATE EXTENSION IF NOT EXISTS unaccent", ct);
            }

            // 2. Restore ONLY the allowlisted TOC entries under the unprivileged ephemeral role,
            //    with an active live-admin size watchdog and bounded timeout.
            await RunPgRestoreAsync(unprivilegedSettings, liveSettings, stageName, configuration, archivePath, tocListPath, logger, ct);

            // 3. Verify final staged DB size from the LIVE admin connection (never connecting to stageName as admin).
            await using (var liveAdmin = new NpgsqlConnection(liveSettings.ConnectionString))
            {
                await liveAdmin.OpenAsync(ct);
                var stageSize = await QueryStageDatabaseSizeAsync(liveAdmin, stageName, ct);
                if (stageSize > MaxStagedDatabaseBytes)
                {
                    throw new LegacyBackupImportException(400, "backup_too_large",
                        "This backup expands beyond the maximum allowed staging database size.");
                }
            }

            // 4. Verify staged catalogs strictly as the unprivileged role with search_path pinned to pg_catalog.
            await using (var verifyConn = new NpgsqlConnection(unprivilegedSettings.ConnectionString))
            {
                await verifyConn.OpenAsync(ct);
                await VerifyStageHasNoExecutableObjectsAsync(verifyConn, ct);
            }

            // Construct AppDbContext as the unprivileged role WITHOUT IDataProtectionProvider so encrypted
            // secret columns are read raw (never throwing CryptographicException when old DP keys are absent).
            stage = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(unprivilegedSettings.ConnectionString)
                .Options);

            InstallationObservation observed;
            try
            {
                observed = await InspectStageAsync(unprivilegedSettings, ct);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "Staged legacy backup failed observation check.");
                throw new LegacyBackupImportException(400, "invalid_backup",
                    "This archive does not contain a valid single-owner LinguaRead database.");
            }

            var normalizedHistory = observed.History
                .Where((id, idx) => idx == 0 || !ExtraRetiredLegacyMigrations.Contains(id))
                .ToList();
            var normalizedObserved = observed with { History = normalizedHistory };
            var knownMigrations = stage.Database.GetMigrations().ToArray();

            if (normalizedHistory.Count == 0)
            {
                throw new LegacyBackupImportException(400, "invalid_backup",
                    "This file does not appear to be a LinguaRead database backup (missing EF migration history).");
            }

            if (normalizedHistory[0] != InitialCreateMigration)
            {
                throw new LegacyBackupImportException(400, "unsupported_backup_era",
                    "This backup predates April 22, 2025 (its migration history starts before InitialCreate) and cannot be imported automatically.");
            }

            if (!knownMigrations.Take(normalizedHistory.Count).SequenceEqual(normalizedHistory))
            {
                var unexpected = normalizedHistory.Except(knownMigrations, StringComparer.Ordinal).Take(3).ToArray();
                var detail = unexpected.Length > 0 ? $" Unexpected migrations: {string.Join(", ", unexpected)}." : "";
                throw new LegacyBackupImportException(400, "unknown_migration_history",
                    $"This backup has an unrecognized or newer migration history and cannot be imported.{detail}");
            }

            if (observed.Marker is { } marker && marker.Mode != AccountMode.Legacy)
            {
                throw new LegacyBackupImportException(400, "multi_user_backup_not_supported",
                    $"This archive belongs to a multi-user ({marker.Mode}) installation. Only single-owner legacy backups can be imported here.");
            }

            if (!observed.Users.SequenceEqual([LocalMode.OwnerId]))
            {
                throw new LegacyBackupImportException(400, "unexpected_owner",
                    "This backup does not contain the single legacy owner account expected from post–April 22, 2025 installations.");
            }

            try
            {
                InstallationStartup.CheckSchema(stage, normalizedObserved, knownMigrations);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "Staged legacy backup failed schema validation.");
                throw new LegacyBackupImportException(400, "unexpected_schema",
                    "The backup's database tables do not match a supported LinguaRead release.");
            }

            var latestSourceMigration = normalizedHistory[^1];
            var duplicateTranslationsFixed = 0;
            var collidingTagsMerged = 0;
            var blankTagsRemoved = 0;

            await using (var conn = new NpgsqlConnection(unprivilegedSettings.ConnectionString))
            {
                await conn.OpenAsync(ct);

                // Fixup 1: Pre-Feb-2026 backups can hit PK/unique violations inside
                // 20260205135241_OptimizeDatabaseSchema when 3+ duplicate words exist and
                // MIN(WordId) lacks a WordTranslation or TextWord row while 2+ duplicates have one.
                if (string.CompareOrdinal(latestSourceMigration, OptimizeSchemaMigration) < 0 &&
                    observed.Tables.Contains("Words"))
                {
                    if (observed.Tables.Contains("WordTranslations"))
                        duplicateTranslationsFixed = await FixDuplicateWordTranslationsAsync(conn, ct);
                    if (observed.Tables.Contains("TextWords"))
                        await FixDuplicateTextWordsAsync(conn, ct);
                }

                // Fixup 2: Clean and deduplicate colliding/blank/overlong book tags on BOTH
                // pre-AddAccountModes and post-AddAccountModes single-owner backups.
                if (observed.Tables.Contains("Tags"))
                {
                    var hasUserIdColumn = string.CompareOrdinal(latestSourceMigration, AccountModesMigration) >= 0;
                    (collidingTagsMerged, blankTagsRemoved) = await FixLegacyTagsAsync(
                        conn,
                        hasBookTags: observed.Tables.Contains("BookTags"),
                        hasNormalizedNameColumn: hasUserIdColumn,
                        ct);
                }
            }

            stage.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            try
            {
                await stage.Database.MigrateAsync(ct);
                await InstallationStartup.ReconcileTagKeysAsync(stage, ct);
            }
            catch (Exception ex) when (ex is PostgresException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Failed to migrate staged legacy backup to current schema.");
                throw new LegacyBackupImportException(400, "migration_failed",
                    "Could not upgrade this backup to the current schema. Verify the backup file is intact.");
            }

            var legacyTermsRekeyed = await WordLinker.RekeyLegacyTermsAsync(stage, ct);

            var fixups = new StagedFixupReport(
                latestSourceMigration,
                duplicateTranslationsFixed,
                collidingTagsMerged,
                blankTagsRemoved,
                legacyTermsRekeyed);

            var result = new StagedLegacyBackup(
                liveSettings.ConnectionString, stageName, roleCreated ? stageRole : null, stage, fixups, logger);
            stage = null;
            return result;
        }
        catch
        {
            if (stage != null)
            {
                try { await stage.DisposeAsync(); } catch { }
            }
            if (dbCreated || roleCreated)
            {
                await CleanupStageResourcesAsync(
                    liveSettings.ConnectionString,
                    dbCreated ? stageName : null,
                    roleCreated ? stageRole : null,
                    logger);
            }
            throw;
        }
        finally
        {
            TryDeleteFile(tocListPath);
        }
    }

    internal static async Task SweepOrphanedStageResourcesAsync(
        string liveConnectionString, ILogger logger, CancellationToken ct)
    {
        var liveSettings = new NpgsqlConnectionStringBuilder(liveConnectionString) { Pooling = false };
        await using var conn = new NpgsqlConnection(liveSettings.ConnectionString);
        await conn.OpenAsync(ct);

        var orphanDbs = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT d.datname
            FROM pg_catalog.pg_database d
            WHERE d.datname LIKE 'linguaread\_legacy\_import\_%' ESCAPE '\'
              AND NOT EXISTS (
                  SELECT 1 FROM pg_catalog.pg_stat_activity a WHERE a.datname = d.datname
              )
            """, conn))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (StageDbNameRegex().IsMatch(name))
                    orphanDbs.Add(name);
            }
        }

        foreach (var dbName in orphanDbs)
        {
            try
            {
                await ExecuteSqlAsync(conn, $"""DROP DATABASE IF EXISTS "{dbName}" """, ct);
                logger.LogInformation("Swept orphaned legacy import staging database {StageDb}.", dbName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not sweep orphaned legacy import staging database {StageDb}.", dbName);
            }
        }

        var orphanRoles = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT r.rolname
            FROM pg_catalog.pg_roles r
            WHERE r.rolname LIKE 'linguaread\_stage\_%' ESCAPE '\'
              AND NOT EXISTS (
                  SELECT 1 FROM pg_catalog.pg_stat_activity a WHERE a.usename = r.rolname
              )
              AND NOT EXISTS (
                  SELECT 1 FROM pg_catalog.pg_database d
                  WHERE d.datname = 'linguaread_legacy_import_' || pg_catalog.substr(r.rolname, pg_catalog.length('linguaread_stage_') + 1)
              )
            """, conn))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var name = reader.GetString(0);
                if (StageRoleNameRegex().IsMatch(name))
                    orphanRoles.Add(name);
            }
        }

        foreach (var roleName in orphanRoles)
        {
            try
            {
                await ExecuteSqlAsync(conn, $"""DROP ROLE IF EXISTS "{roleName}" """, ct);
                logger.LogInformation("Swept orphaned legacy import staging role {RoleName}.", roleName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not sweep orphaned legacy import staging role {RoleName}.", roleName);
            }
        }
    }

    internal static async Task CleanupStageResourcesAsync(
        string adminConnectionString, string? stageDbName, string? stageRoleName, ILogger logger)
    {
        if (!string.IsNullOrEmpty(stageDbName))
        {
            try
            {
                await using var cleanup = new NpgsqlConnection(adminConnectionString);
                await cleanup.OpenAsync(CancellationToken.None);
                await ExecuteSqlAsync(cleanup, $"""DROP DATABASE IF EXISTS "{stageDbName}" WITH (FORCE)""", CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to drop legacy import staging DB {StageDb}.", stageDbName);
            }
        }

        if (!string.IsNullOrEmpty(stageRoleName))
            await DropRoleBestEffortAsync(adminConnectionString, stageRoleName, logger);
    }

    private static async Task DropRoleBestEffortAsync(string adminConnectionString, string roleName, ILogger logger)
    {
        try
        {
            await using var cleanup = new NpgsqlConnection(adminConnectionString);
            await cleanup.OpenAsync(CancellationToken.None);
            await ExecuteSqlAsync(cleanup, $"""DROP ROLE IF EXISTS "{roleName}" """, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to drop ephemeral legacy import role {RoleName}.", roleName);
        }
    }

    private static async Task VerifyPgCustomHeaderAsync(string path, CancellationToken ct)
    {
        var header = new byte[5];
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var read = await stream.ReadAsync(header, ct);
        if (read >= 5 && header[0] == (byte)'P' && header[1] == (byte)'G' &&
            header[2] == (byte)'D' && header[3] == (byte)'M' && header[4] == (byte)'P')
            return;

        throw new LegacyBackupImportException(400, "invalid_backup_format",
            "Unsupported file format. Upload a LinguaRead PostgreSQL custom-format .backup file.");
    }

    // Runs `pg_restore --list` offline (no DB connection) and filters out comments/extensions
    // while hard-rejecting any executable or non-public objects (functions, triggers, views,
    // rules, foreign wrappers, other extensions, or non-public schemas).
    private static async Task<string> BuildValidatedTocListAsync(
        IConfiguration configuration, string archivePath, ILogger logger, CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            FileName = configuration["PGRESTORE_PATH"] ?? "pg_restore",
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        start.ArgumentList.Add("--list");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(Path.GetFullPath(archivePath));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var process = Process.Start(start)
            ?? throw new LegacyBackupImportException(500, "pg_restore_missing", "Could not start pg_restore.");
        var tocReadTask = ReadTocLinesBoundedAsync(process.StandardOutput, MaxTocLines, MaxTocBytes, timeout.Token);
        var stderrTask = ReadBoundedAsync(process.StandardError, 2048, timeout.Token);
        try
        {
            var (lines, exceeded) = await tocReadTask;
            if (exceeded)
            {
                logger.LogWarning("Rejected oversized pg_restore --list output exceeding {MaxLines} lines or {MaxBytes} bytes.",
                    MaxTocLines, MaxTocBytes);
                throw new LegacyBackupImportException(400, "invalid_backup",
                    "The backup table of contents exceeds the maximum supported size.");
            }
            await process.WaitForExitAsync(timeout.Token);
            var stderr = (await stderrTask).Trim();
            if (process.ExitCode != 0)
            {
                logger.LogWarning("pg_restore --list failed (exit {Code}): {Stderr}", process.ExitCode, stderr);
                throw new LegacyBackupImportException(400, "invalid_backup_format",
                    "Could not read the backup archive. Ensure it is a valid LinguaRead .backup file.");
            }

            var filteredLines = new List<string>();
            var sawEntry = false;
            foreach (var rawLine in lines)
            {
                var line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith(';')) continue;
                sawEntry = true;

                var match = TocEntryRegex().Match(line);
                if (!match.Success)
                {
                    logger.LogWarning("Rejected unparseable pg_restore TOC line: {Line}", line);
                    throw new LegacyBackupImportException(400, "unsafe_backup_contents",
                        "This backup archive contains unsupported entries and cannot be imported.");
                }

                var rest = match.Groups["rest"].Value.TrimStart();

                // Skip harmless metadata comments, privilege ACLs (--no-privileges is used),
                // and trusted unaccent extension (pre-created by stager).
                if (rest.StartsWith("COMMENT ", StringComparison.Ordinal) ||
                    rest.StartsWith("ACL ", StringComparison.Ordinal) ||
                    rest.StartsWith("DEFAULT ACL ", StringComparison.Ordinal))
                    continue;
                if (rest == "EXTENSION - unaccent" || rest.StartsWith("EXTENSION - unaccent ", StringComparison.Ordinal))
                    continue;
                if (rest == "SCHEMA - public" || rest.StartsWith("SCHEMA - public ", StringComparison.Ordinal))
                    continue;

                var allowedType = AllowedPublicTocTypes.FirstOrDefault(t =>
                    rest.StartsWith(t + " ", StringComparison.Ordinal));
                if (allowedType == null)
                {
                    logger.LogWarning("Rejected disallowed pg_restore TOC entry: {Entry}", rest);
                    throw new LegacyBackupImportException(400, "unsafe_backup_contents",
                        "This backup archive contains unsupported database objects (such as functions, triggers, views, or extensions) and cannot be imported.");
                }

                var afterType = rest[(allowedType.Length + 1)..].TrimStart();
                var schemaEnd = afterType.IndexOf(' ');
                var schema = schemaEnd > 0 ? afterType[..schemaEnd] : afterType;
                if (!string.Equals(schema, "public", StringComparison.Ordinal))
                {
                    logger.LogWarning("Rejected non-public pg_restore TOC entry: {Entry}", rest);
                    throw new LegacyBackupImportException(400, "unexpected_schemas",
                        "The uploaded archive contains objects outside the standard public schema.");
                }

                filteredLines.Add(line);
            }

            if (!sawEntry || filteredLines.Count == 0)
            {
                throw new LegacyBackupImportException(400, "invalid_backup",
                    "The backup archive contains no restorable LinguaRead tables.");
            }

            var tocPath = Path.Combine(Path.GetTempPath(), $"linguaread-toc-{Guid.NewGuid():N}.list");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var writer = new StreamWriter(new FileStream(tocPath, options), new UTF8Encoding(false)))
            {
                foreach (var l in filteredLines)
                    await writer.WriteLineAsync(l);
            }
            return tocPath;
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

    private static async Task VerifyStageHasNoExecutableObjectsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await ExecuteSqlAsync(conn, "SET search_path = pg_catalog", ct);

        const string sql = """
            SELECT EXISTS (
                SELECT 1
                FROM pg_catalog.pg_proc p
                JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND NOT EXISTS (
                      SELECT 1 FROM pg_catalog.pg_depend d
                      WHERE d.classid = 'pg_catalog.pg_proc'::pg_catalog.regclass
                        AND d.objid = p.oid AND d.deptype = 'e'
                  )
            )
            OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_extension
                WHERE extname NOT IN ('plpgsql', 'unaccent')
            )
            OR EXISTS (
                SELECT 1
                FROM pg_catalog.pg_trigger t
                JOIN pg_catalog.pg_class c ON c.oid = t.tgrelid
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND NOT t.tgisinternal
            )
            OR EXISTS (
                SELECT 1
                FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND c.relkind IN ('v', 'm', 'f', 'c')
            )
            OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_rules
                WHERE schemaname NOT IN ('pg_catalog', 'information_schema')
            )
            OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_db_role_setting s
                WHERE s.setdatabase = (
                    SELECT oid FROM pg_catalog.pg_database WHERE datname = pg_catalog.current_database()
                )
            )
            OR EXISTS (
                SELECT 1 FROM pg_catalog.pg_db_role_setting s
                JOIN pg_catalog.pg_roles r ON r.oid = s.setrole
                CROSS JOIN LATERAL pg_catalog.unnest(s.setconfig) AS cfg(val)
                WHERE r.rolname = current_user
                  AND cfg.val NOT LIKE 'statement\_timeout=%' ESCAPE '\'
                  AND cfg.val NOT LIKE 'lock\_timeout=%' ESCAPE '\'
                  AND cfg.val NOT LIKE 'temp\_file\_limit=%' ESCAPE '\'
            )
            OR EXISTS (SELECT 1 FROM pg_catalog.pg_policy)
            OR EXISTS (SELECT 1 FROM pg_catalog.pg_event_trigger)
            OR EXISTS (
                SELECT 1
                FROM pg_catalog.pg_operator o
                JOIN pg_catalog.pg_namespace n ON n.oid = o.oprnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND NOT EXISTS (
                      SELECT 1 FROM pg_catalog.pg_depend d
                      WHERE d.classid = 'pg_catalog.pg_operator'::pg_catalog.regclass
                        AND d.objid = o.oid AND d.deptype = 'e'
                  )
            )
            OR EXISTS (
                SELECT 1
                FROM pg_catalog.pg_type t
                JOIN pg_catalog.pg_namespace n ON n.oid = t.typnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND t.typtype IN ('d', 'e', 'r', 'm')
                  AND NOT EXISTS (
                      SELECT 1 FROM pg_catalog.pg_depend d
                      WHERE d.classid = 'pg_catalog.pg_type'::pg_catalog.regclass
                        AND d.objid = t.oid AND d.deptype = 'e'
                  )
            )
            OR EXISTS (
                SELECT 1
                FROM pg_catalog.pg_attrdef ad
                JOIN pg_catalog.pg_class c ON c.oid = ad.adrelid
                JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                JOIN pg_catalog.pg_depend d
                  ON d.classid = 'pg_catalog.pg_attrdef'::pg_catalog.regclass
                 AND d.objid = ad.oid
                 AND d.refclassid = 'pg_catalog.pg_proc'::pg_catalog.regclass
                JOIN pg_catalog.pg_proc p ON p.oid = d.refobjid
                JOIN pg_catalog.pg_namespace pn ON pn.oid = p.pronamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
                  AND (pn.nspname <> 'pg_catalog'
                       OR p.proname NOT IN ('nextval', 'now', 'clock_timestamp', 'statement_timestamp', 'transaction_timestamp', 'timezone'))
            );
            """;
        await using (var cmd = new NpgsqlCommand(sql, conn))
        {
            if (await cmd.ExecuteScalarAsync(ct) is true)
            {
                throw new LegacyBackupImportException(400, "unsafe_backup_contents",
                    "This backup archive contains unsupported executable objects and cannot be imported.");
            }
        }

        // Only known constraints on public account tables with no function dependencies.
        const string checkSql = """
            SELECT n.nspname, COALESCE(c.relname, ''), con.conname,
                   pg_catalog.pg_get_constraintdef(con.oid),
                   EXISTS (
                       SELECT 1 FROM pg_catalog.pg_depend d
                       WHERE d.classid = 'pg_catalog.pg_constraint'::pg_catalog.regclass
                         AND d.objid = con.oid
                         AND d.refclassid = 'pg_catalog.pg_proc'::pg_catalog.regclass
                   ) AS has_proc_dep
            FROM pg_catalog.pg_constraint con
            JOIN pg_catalog.pg_namespace n ON n.oid = con.connamespace
            LEFT JOIN pg_catalog.pg_class c ON c.oid = con.conrelid
            WHERE con.contype = 'c'
              AND n.nspname NOT IN ('pg_catalog', 'information_schema');
            """;
        await using var checkCmd = new NpgsqlCommand(checkSql, conn);
        await using var reader = await checkCmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var schema = reader.GetString(0);
            var table = reader.GetString(1);
            var name = reader.GetString(2);
            var def = reader.GetString(3);
            var hasProcDep = reader.GetBoolean(4);

            var known = (table, name) == ("AccountDeepLQuotas", "CK_AccountDeepLQuotas_Bounds")
                ? def == QuotaCheckDefinition
                : AllowedAccountCheckConstraints.Contains((table, name)) && IsSafeAllowedAccountCheckDefinition(def);
            if (!string.Equals(schema, "public", StringComparison.Ordinal) || hasProcDep || !known)
            {
                throw new LegacyBackupImportException(400, "unsafe_backup_contents",
                    "This backup archive contains unsupported constraint definitions and cannot be imported.");
            }
        }
    }

    private static bool IsSafeAllowedAccountCheckDefinition(string definition)
    {
        if (string.IsNullOrWhiteSpace(definition) || definition.Length > 512)
            return false;

        var pos = 0;
        foreach (Match match in CheckConstraintTokenRegex().Matches(definition))
        {
            // Only whitespace is allowed between matched tokens.
            for (var i = pos; i < match.Index; i++)
            {
                if (!char.IsWhiteSpace(definition[i]))
                    return false;
            }
            pos = match.Index + match.Length;

            var token = match.Value;
            if (token is "(" or ")" or "[" or "]" or "," or "=" or "::")
                continue;
            var unquoted = token.Length >= 2 && ((token[0] == '"' && token[^1] == '"') || (token[0] == '\'' && token[^1] == '\''))
                ? token[1..^1]
                : token;
            if (!AllowedAccountCheckTokens.Contains(unquoted))
                return false;
        }
        for (var i = pos; i < definition.Length; i++)
        {
            if (!char.IsWhiteSpace(definition[i]))
                return false;
        }
        return true;
    }

    // Resolves duplicate WordTranslations before 20260205135241_OptimizeDatabaseSchema runs:
    // for any duplicate (UserId, LanguageId, TRIM(LOWER(Term))) group, moves the single best
    // non-empty translation onto MIN(WordId) and drops redundant duplicates so the migration
    // never throws 23505 on PK_WordTranslations and never loses a good translation.
    private static async Task<int> FixDuplicateWordTranslationsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        const string sql = """
            WITH dup_groups AS (
                SELECT "UserId", "LanguageId", TRIM(LOWER("Term")) AS norm_term, MIN("WordId") AS min_id
                FROM "Words"
                GROUP BY "UserId", "LanguageId", TRIM(LOWER("Term"))
                HAVING COUNT(*) > 1
            ),
            ranked_translations AS (
                SELECT
                    wt."WordId",
                    g.min_id,
                    wt."Translation",
                    wt."CreatedAt",
                    wt."UpdatedAt",
                    ROW_NUMBER() OVER (
                        PARTITION BY g.min_id
                        ORDER BY
                            CASE WHEN LENGTH(TRIM(COALESCE(wt."Translation", ''))) > 0 THEN 0 ELSE 1 END,
                            LENGTH(TRIM(COALESCE(wt."Translation", ''))) DESC,
                            COALESCE(wt."UpdatedAt", wt."CreatedAt") DESC,
                            wt."WordId" ASC
                    ) AS rn
                FROM "WordTranslations" wt
                JOIN "Words" w ON w."WordId" = wt."WordId"
                JOIN dup_groups g
                  ON g."UserId" = w."UserId"
                 AND g."LanguageId" = w."LanguageId"
                 AND g.norm_term = TRIM(LOWER(w."Term"))
            ),
            winners AS (
                SELECT min_id, "WordId" AS winner_word_id, "Translation", "CreatedAt", "UpdatedAt"
                FROM ranked_translations
                WHERE rn = 1
            ),
            updated_existing AS (
                UPDATE "WordTranslations" target
                SET "Translation" = w."Translation",
                    "UpdatedAt" = COALESCE(w."UpdatedAt", target."UpdatedAt")
                FROM winners w
                WHERE target."WordId" = w.min_id
                  AND w.winner_word_id <> w.min_id
                RETURNING target."WordId" AS group_min_id
            ),
            deleted_losers AS (
                DELETE FROM "WordTranslations" wt
                USING ranked_translations rt
                WHERE wt."WordId" = rt."WordId"
                  AND rt."WordId" <> rt.min_id
                  AND (rt.rn > 1 OR EXISTS (SELECT 1 FROM "WordTranslations" e WHERE e."WordId" = rt.min_id))
                RETURNING rt.min_id AS group_min_id
            )
            SELECT COUNT(DISTINCT group_min_id)
            FROM (
                SELECT group_min_id FROM updated_existing
                UNION ALL
                SELECT group_min_id FROM deleted_losers
            ) repaired;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx) { CommandTimeout = 300 };
        var count = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        await tx.CommitAsync(ct);
        return count;
    }

    // Prevents the symmetric 23505 crash on IX_TextWords_TextId_WordId in 20260205135241_OptimizeDatabaseSchema
    // when 3+ duplicate words exist, MIN(WordId) has no TextWord row for TextId T, and 2+ duplicates do.
    private static async Task FixDuplicateTextWordsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct);
        const string sql = """
            WITH dup_groups AS (
                SELECT "UserId", "LanguageId", TRIM(LOWER("Term")) AS norm_term, MIN("WordId") AS min_id
                FROM "Words"
                GROUP BY "UserId", "LanguageId", TRIM(LOWER("Term"))
                HAVING COUNT(*) > 1
            ),
            ranked_links AS (
                SELECT
                    tw."TextWordId",
                    ROW_NUMBER() OVER (
                        PARTITION BY tw."TextId", g.min_id
                        ORDER BY
                            CASE WHEN tw."WordId" = g.min_id THEN 0 ELSE 1 END,
                            tw."TextWordId" ASC
                    ) AS rn
                FROM "TextWords" tw
                JOIN "Words" w ON w."WordId" = tw."WordId"
                JOIN dup_groups g
                  ON g."UserId" = w."UserId"
                 AND g."LanguageId" = w."LanguageId"
                 AND g.norm_term = TRIM(LOWER(w."Term"))
            )
            DELETE FROM "TextWords" tw
            USING ranked_links rl
            WHERE tw."TextWordId" = rl."TextWordId"
              AND rl.rn > 1;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn, tx) { CommandTimeout = 300 };
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<(int Merged, int BlankRemoved)> FixLegacyTagsAsync(
        NpgsqlConnection conn, bool hasBookTags, bool hasNormalizedNameColumn, CancellationToken ct)
    {
        var tags = new List<(int TagId, string Name)>();
        await using (var read = new NpgsqlCommand("""SELECT "TagId", "Name" FROM "Tags" ORDER BY "TagId" """, conn))
        await using (var reader = await read.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                tags.Add((reader.GetInt32(0), reader.IsDBNull(1) ? "" : reader.GetString(1)));
        }

        if (tags.Count == 0) return (0, 0);

        var blankIds = new List<int>();
        var canonicalByNorm = new Dictionary<string, int>(StringComparer.Ordinal);
        var merges = new List<(int DuplicateId, int CanonicalId)>();
        var canonicalUpdates = new List<(int TagId, string CleanName, string Normalized)>();

        foreach (var (tagId, rawName) in tags)
        {
            var trimmed = rawName.Trim();
            if (trimmed.Length > 50) trimmed = trimmed[..50].Trim();
            var norm = Tag.NormalizeName(trimmed);
            if (norm.Length == 0)
            {
                blankIds.Add(tagId);
                continue;
            }

            if (canonicalByNorm.TryGetValue(norm, out var canonicalId))
            {
                merges.Add((tagId, canonicalId));
            }
            else
            {
                canonicalByNorm[norm] = tagId;
                canonicalUpdates.Add((tagId, trimmed, norm));
            }
        }

        await using var tx = await conn.BeginTransactionAsync(ct);

        if (hasNormalizedNameColumn)
        {
            // Two-pass placeholder avoids unique swap collisions during both our cleanup and UpgradeAccountKeysAndTags.
            await using var prep = new NpgsqlCommand(
                """UPDATE "Tags" SET "NormalizedName" = '__PREUPGRADE_' || "TagId"::text""", conn, tx);
            await prep.ExecuteNonQueryAsync(ct);
        }

        foreach (var blankId in blankIds)
        {
            if (hasBookTags)
                await ExecuteParameterizedAsync(conn, tx, """DELETE FROM "BookTags" WHERE "TagId" = @id""", ("id", blankId), ct);
            await ExecuteParameterizedAsync(conn, tx, """DELETE FROM "Tags" WHERE "TagId" = @id""", ("id", blankId), ct);
        }

        foreach (var (dupId, canonicalId) in merges)
        {
            if (hasBookTags)
            {
                await ExecuteParameterizedAsync(conn, tx, """
                    INSERT INTO "BookTags" ("BookId", "TagId")
                    SELECT "BookId", @canonical FROM "BookTags" WHERE "TagId" = @dup
                    ON CONFLICT DO NOTHING
                    """, ("canonical", canonicalId), ("dup", dupId), ct);
                await ExecuteParameterizedAsync(conn, tx, """DELETE FROM "BookTags" WHERE "TagId" = @dup""", ("dup", dupId), ct);
            }
            await ExecuteParameterizedAsync(conn, tx, """DELETE FROM "Tags" WHERE "TagId" = @dup""", ("dup", dupId), ct);
        }

        foreach (var (tagId, cleanName, normalized) in canonicalUpdates)
        {
            if (hasNormalizedNameColumn)
            {
                await ExecuteParameterizedAsync(conn, tx,
                    """UPDATE "Tags" SET "Name" = @name, "NormalizedName" = @norm WHERE "TagId" = @id""",
                    ("name", cleanName), ("norm", normalized), ("id", tagId), ct);
            }
            else
            {
                await ExecuteParameterizedAsync(conn, tx,
                    """UPDATE "Tags" SET "Name" = @name WHERE "TagId" = @id""",
                    ("name", cleanName), ("id", tagId), ct);
            }
        }

        await tx.CommitAsync(ct);
        return (merges.Count, blankIds.Count);
    }

    private static async Task ExecuteParameterizedAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sql, (string Name, object Value) p1, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(p1.Name, p1.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ExecuteParameterizedAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sql,
        (string Name, object Value) p1, (string Name, object Value) p2, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(p1.Name, p1.Value);
        cmd.Parameters.AddWithValue(p2.Name, p2.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ExecuteParameterizedAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sql,
        (string Name, object Value) p1, (string Name, object Value) p2, (string Name, object Value) p3, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(p1.Name, p1.Value);
        cmd.Parameters.AddWithValue(p2.Name, p2.Value);
        cmd.Parameters.AddWithValue(p3.Name, p3.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<InstallationObservation> InspectStageAsync(
        NpgsqlConnectionStringBuilder settings, CancellationToken ct)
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
        {
            throw new LegacyBackupImportException(400, "unexpected_schemas",
                "The uploaded archive contains unexpected PostgreSQL schemas.");
        }
        return await InstallationStartup.ObserveAsync(database, ct);
    }

    private static async Task RunPgRestoreAsync(
        NpgsqlConnectionStringBuilder connection,
        NpgsqlConnectionStringBuilder liveAdminSettings,
        string stageName,
        IConfiguration configuration,
        string source,
        string tocListPath,
        ILogger logger,
        CancellationToken ct)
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
            "--use-list", tocListPath,
            "--dbname", connection.Database ?? throw new InvalidOperationException("Staging database name missing.")
        }) start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(Path.GetFullPath(source));
        HostBackup.ApplyConnection(start, connection);

        using var restoreCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        restoreCts.CancelAfter(PgRestoreTimeout);
        using var watchdogStop = CancellationTokenSource.CreateLinkedTokenSource(restoreCts.Token);
        var sizeExceeded = 0;

        using var process = Process.Start(start)
            ?? throw new LegacyBackupImportException(500, "pg_restore_missing", "Could not start pg_restore.");
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, restoreCts.Token);
        var stderrTask = ReadBoundedAsync(process.StandardError, 2048, restoreCts.Token);
        var watchdogTask = Task.Run(async () =>
        {
            try
            {
                await using var monitor = new NpgsqlConnection(liveAdminSettings.ConnectionString);
                await monitor.OpenAsync(watchdogStop.Token);
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(watchdogStop.Token))
                {
                    var size = await QueryStageDatabaseSizeAsync(monitor, stageName, watchdogStop.Token);
                    if (size > MaxStagedDatabaseBytes)
                    {
                        Interlocked.Exchange(ref sizeExceeded, 1);
                        logger.LogWarning("Staged database {StageDb} exceeded {Limit} bytes ({Size} bytes) during pg_restore; aborting.",
                            stageName, MaxStagedDatabaseBytes, size);
                        await restoreCts.CancelAsync();
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Restore finished or was cancelled.
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Staging database size watchdog stopped early for {StageDb}.", stageName);
            }
        }, CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(restoreCts.Token);
            await stdout;
            var stderr = (await stderrTask).Trim();
            if (Volatile.Read(ref sizeExceeded) == 1)
            {
                throw new LegacyBackupImportException(400, "backup_too_large",
                    "This backup expands beyond the maximum allowed staging database size.");
            }
            if (process.ExitCode != 0)
            {
                logger.LogWarning("pg_restore failed (exit {Code}): {Stderr}", process.ExitCode, stderr);
                throw new LegacyBackupImportException(400, "pg_restore_failed",
                    "Could not read the backup archive. Ensure it is a valid, uncorrupted LinguaRead .backup file.");
            }
        }
        catch (OperationCanceledException) when (Volatile.Read(ref sizeExceeded) == 1)
        {
            throw new LegacyBackupImportException(400, "backup_too_large",
                "This backup expands beyond the maximum allowed staging database size.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("pg_restore timed out after {Timeout} on staging database {StageDb}.", PgRestoreTimeout, stageName);
            throw new LegacyBackupImportException(400, "pg_restore_timeout",
                "The backup took too long to inspect and could not be imported.");
        }
        finally
        {
            await watchdogStop.CancelAsync();
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
            }
            try { await watchdogTask; } catch { }
        }
    }

    private static async Task<string> BuildCreateStageDatabaseSqlAsync(
        NpgsqlConnection connection, string stageName, string stageRole, CancellationToken ct)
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
              FROM pg_database WHERE datname = current_database()
              """
            : versionNum >= 160000
                ? """
                  SELECT pg_encoding_to_char(encoding), datlocprovider::text, datcollate, datctype, daticulocale, daticurules
                  FROM pg_database WHERE datname = current_database()
                  """
                : versionNum >= 150000
                    ? """
                      SELECT pg_encoding_to_char(encoding), datlocprovider::text, datcollate, datctype, daticulocale, NULL::text
                      FROM pg_database WHERE datname = current_database()
                      """
                    : """
                      SELECT pg_encoding_to_char(encoding), 'c', datcollate, datctype, NULL::text, NULL::text
                      FROM pg_database WHERE datname = current_database()
                      """;

        await using var cmd = new NpgsqlCommand(metadataSql, connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return $"""CREATE DATABASE "{stageName}" WITH OWNER "{stageRole}" TEMPLATE template0""";

        var encoding = reader.GetString(0);
        var provider = reader.IsDBNull(1) ? "c" : reader.GetString(1);
        var collate = reader.GetString(2);
        var ctype = reader.GetString(3);
        var locale = reader.IsDBNull(4) ? null : reader.GetString(4);
        var icuRules = reader.IsDBNull(5) ? null : reader.GetString(5);

        if (versionNum < 150000)
            return $"""CREATE DATABASE "{stageName}" WITH OWNER "{stageRole}" TEMPLATE template0 ENCODING {QuoteLiteral(encoding)} LC_COLLATE {QuoteLiteral(collate)} LC_CTYPE {QuoteLiteral(ctype)}""";

        var providerName = provider switch
        {
            "i" => "icu",
            "b" => "builtin",
            _ => "libc"
        };
        var sb = new StringBuilder($"""CREATE DATABASE "{stageName}" WITH OWNER "{stageRole}" TEMPLATE template0 ENCODING {QuoteLiteral(encoding)} LOCALE_PROVIDER {providerName} LC_COLLATE {QuoteLiteral(collate)} LC_CTYPE {QuoteLiteral(ctype)}""");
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

    private static async Task ExecuteSqlAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> QueryStageDatabaseSizeAsync(NpgsqlConnection adminConn, string stageName, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_catalog.pg_database_size(@stageName)", adminConn);
        cmd.Parameters.AddWithValue("stageName", stageName);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    private static async Task<(List<string> Lines, bool Exceeded)> ReadTocLinesBoundedAsync(
        StreamReader reader, int maxLines, int maxBytes, CancellationToken ct)
    {
        var lines = new List<string>();
        long totalBytes = 0;
        var buffer = new char[4096];
        var currentLine = new StringBuilder();

        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0) break;

            totalBytes += Encoding.UTF8.GetByteCount(buffer, 0, read);
            if (totalBytes > maxBytes)
                return (lines, true);

            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    if (lines.Count >= maxLines)
                        return (lines, true);
                    lines.Add(currentLine.ToString());
                    currentLine.Clear();
                }
                else
                {
                    currentLine.Append(ch);
                }
            }
        }

        if (currentLine.Length > 0)
        {
            if (lines.Count >= maxLines)
                return (lines, true);
            lines.Add(currentLine.ToString());
        }

        return (lines, false);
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

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
