using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LinguaReadApi.Authorization;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LinguaReadApi.Data;

internal sealed record InstallationRecord(Guid Id, string Target, string Mode, bool Ready, string? SigningKey,
    string? PendingMode = null, string? Checkpoint = null, InstallationRecovery? Recovery = null);
internal sealed record InstallationObservation(
    IReadOnlyList<string> History, IReadOnlySet<string> Tables, IReadOnlyList<Guid> Users,
    AccountInstallation? Marker);
internal sealed record InstallationDecision(Guid Id, string Mode, bool IsPending);

internal static class InstallationStartup
{
        private const long StartupLock = 7310196457830185711;
    internal const long AdvisoryLockKey = StartupLock;
    private const string HistoryTable = "__EFMigrationsHistory";
    private const string MarkerTable = "AccountInstallations";
    private const string LegacyBaseline = "20261212095315_AddSrsCardRemoval";
    private const string AccountModesBaseline = "20261212202735_AddAccountModes";
    // Migrations applied to deployed databases before their feature was reverted in source.
    // Ignored only when their immediate predecessor is present, leaving __EFMigrationsHistory untouched.
    private static readonly KeyValuePair<string, string>[] RetiredMigrations =
    [
        new("20260428103043_AddLibraryUnknownIndicatorSetting", "20260425075632_AddUserGoals")
    ];

    internal static List<string> NormalizeHistory(IReadOnlyList<string> rawHistory)
    {
        if (rawHistory.Count == 0) return [];
        var present = rawHistory as HashSet<string> ?? new HashSet<string>(rawHistory, StringComparer.Ordinal);
        HashSet<string>? ignored = null;
        foreach (var (retired, prerequisite) in RetiredMigrations)
        {
            if (present.Contains(retired) && present.Contains(prerequisite))
            {
                ignored ??= new HashSet<string>(StringComparer.Ordinal);
                ignored.Add(retired);
            }
        }
        return ignored == null ? [.. rawHistory] : rawHistory.Where(id => !ignored.Contains(id)).ToList();
    }

    internal static InstallationDecision Classify(InstallationObservation observed, string[] knownHistory,
        InstallationRecord? host, string target, string? configuredMode, string intent, bool network)
    {
        static InvalidOperationException Mismatch(string reason) =>
            new($"Installation check failed before migration. {reason}");

        if (intent is not ("initialize" or "start" or "upgrade"))
            throw Mismatch("Auth:DeploymentIntent must be initialize, start or upgrade.");
        if (host != null && host.Target != target)
            throw Mismatch("The configured database target differs from the host installation record.");
        if (host?.Recovery != null)
            throw Mismatch("An offline installation recovery is pending. Re-run the recorded host recovery command.");
        if (host?.PendingMode != null)
            throw Mismatch("A host conversion is pending. Re-run the conversion command against the recorded checkpoint.");
        if (!knownHistory.Take(observed.History.Count).SequenceEqual(observed.History))
        {
            var extra = observed.History.Except(knownHistory, StringComparer.Ordinal).Take(5).ToArray();
            var missing = observed.History.Count == 0 ? [] :
                knownHistory.TakeWhile(m => string.CompareOrdinal(m, observed.History[^1]) <= 0)
                    .Except(observed.History, StringComparer.Ordinal).Take(5).ToArray();
            var details = new List<string>();
            if (extra.Length != 0) details.Add($"Unexpected: {string.Join(", ", extra)}.");
            if (missing.Length != 0) details.Add($"Missing: {string.Join(", ", missing)}.");
            throw Mismatch(details.Count == 0
                ? "The database has unknown or incomplete migration history."
                : $"The database has unknown or incomplete migration history. {string.Join(' ', details)}");
        }

        var knownLegacy = observed.History.Count != 0 &&
            string.CompareOrdinal(observed.History[^1], LegacyBaseline) <= 0;
        var empty = observed.History.Count == 0 && observed.Tables.All(t => t == HistoryTable);
        var hasOwner = observed.Users.SequenceEqual([LocalMode.OwnerId]);

        if (observed.Marker is { } marker)
        {
            if (host == null || marker.Id != host.Id || marker.Mode != host.Mode)
                throw Mismatch("The database marker differs from the host record or the host record is missing.");
            if (configuredMode != null && configuredMode != marker.Mode)
                throw Mismatch("Use an explicit host conversion to change the saved account mode.");
            if (marker.Id == Guid.Empty || marker.Generation == Guid.Empty || observed.History.Count == 0 || knownLegacy)
                throw Mismatch("The database marker or its migration history is incomplete.");
            if (marker.Mode == AccountMode.Legacy && !hasOwner &&
                (marker.Ready || host.Ready || observed.Users.Count != 0))
                throw Mismatch("The legacy installation must contain exactly the existing seeded owner.");
            if (marker.Mode != AccountMode.Legacy && !marker.Ready && observed.Users.Count != 0)
                throw Mismatch("Pending installation contains unexpected user rows.");
            if (host.Ready && !marker.Ready)
                throw Mismatch("The host record is ready but the database marker requires recovery.");
            return new(marker.Id, marker.Mode, !marker.Ready);
        }

        if (host is { Ready: true })
            throw Mismatch("The expected installation marker is missing. Verify the database volume.");
        if (host != null)
        {
            if (configuredMode != null && configuredMode != host.Mode)
                throw Mismatch("The requested mode differs from the recorded initialization.");
            var userStateMatches = host.Mode == AccountMode.Legacy
                ? observed.Users.Count == 0 || hasOwner : observed.Users.Count == 0;
            if ((!empty && observed.History.Count == 0) || !userStateMatches ||
                (knownLegacy && host.Mode != AccountMode.Legacy && observed.Users.Count != 0))
                throw Mismatch("The pending initialization does not match the observed database.");
            return new(host.Id, host.Mode, true);
        }

        if (empty && intent == "initialize")
        {
            var mode = configuredMode ?? (network ? null : AccountMode.SharedLocal);
            if (mode == null || (network && mode == AccountMode.SharedLocal) ||
                (!network && mode == AccountMode.Online))
                throw Mismatch("Choose an account mode compatible with the installation's loopback or network exposure.");
            return new(Guid.NewGuid(), mode, true);
        }
        if (knownLegacy && hasOwner && !observed.Tables.Contains(MarkerTable) &&
            (configuredMode == null || configuredMode == AccountMode.Legacy) && intent != "initialize")
            return new(Guid.NewGuid(), AccountMode.Legacy, true);

        throw Mismatch("The database is empty, unexpected, or incompatible with the requested installation.");
    }

    internal static async Task StartAsync(IServiceProvider services, IConfiguration configuration, AccountRuntime runtime,
        string contentRoot, CancellationToken cancellationToken = default)
    {
        await WithLockAsync(services, configuration, contentRoot, async (db, sql, recordPath, target) =>
        {
            var host = ReadRecord(recordPath);
            var knownHistory = db.Database.GetMigrations().ToArray();
            var observed = await ObserveAsync(sql, cancellationToken);
            var intent = AccountMode.Read(configuration, "Auth:DeploymentIntent") ?? "start";
            var requestedMode = AccountMode.Requested(configuration);
            var exposure = AccountMode.Read(configuration, "Auth:Exposure")
                ?? (requestedMode == AccountMode.Online ? "network" : "loopback");
            if (exposure is not ("loopback" or "network"))
                throw new InvalidOperationException("Auth:Exposure must be loopback or network.");
            var decision = Classify(observed, knownHistory, host, target, requestedMode, intent, exposure == "network");
            if (decision.Mode == AccountMode.SharedLocal && exposure == "network" ||
                decision.Mode == AccountMode.Online && AccountMode.Read(configuration, "Auth:Exposure") == "loopback")
                throw new InvalidOperationException("The saved account mode does not match Auth:Exposure.");

            CheckSchema(db, observed, knownHistory);
            if (decision.Mode == AccountMode.Legacy && observed.Marker == null &&
                observed.Tables.Contains("Tags") && observed.Users.SequenceEqual([LocalMode.OwnerId]))
                await CheckLegacyTagsAsync(sql, cancellationToken);
            if (observed.Tables.Contains("Tags") && observed.History.Count > 0 &&
                string.CompareOrdinal(observed.History[^1], AccountModesBaseline) >= 0)
                await PreflightTagsAsync(db, cancellationToken);
            var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
            var emailUpgradePending = false;
            if (observed.Marker is { Ready: true } ready)
            {
                emailUpgradePending = AccountEmailUpgrade.IsRequired(ready);
                if (emailUpgradePending)
                    await AccountEmailUpgrade.PreflightAsync(db, ready, clock.GetUtcNow(), cancellationToken);
                else if (observed.History.Count > 0 && observed.History[^1] == knownHistory[^1])
                    await VerifyReadyAsync(db, ready, cancellationToken);
            }

            var key = ResolveSigningKey(configuration, host, decision.Mode);
            runtime.Configure(decision.Mode, configuration, decision.Id, key);
            if (!runtime.IsNewMode && !LocalMode.IsEnabled(configuration))
                JwtKeyValidation.Validate(configuration["Jwt:Key"]);

            if (host == null)
            {
                host = new(decision.Id, target, decision.Mode, false, key == null ? null : Convert.ToBase64String(key));
                WriteRecord(recordPath, host);
            }

            // Only guarded startup takes this code path. A recorded ID exists
            // before migrations can modify the selected database.
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            await db.Database.MigrateAsync(cancellationToken);

            if (decision.IsPending)
            {
                var marker = await db.AccountInstallations.FindAsync([AccountInstallation.Singleton], cancellationToken);
                if (marker == null)
                {
                    marker = new AccountInstallation { Id = decision.Id, Mode = decision.Mode, Generation = Guid.NewGuid() };
                    db.AccountInstallations.Add(marker);
                    await db.SaveChangesAsync(cancellationToken);
                }
                DbInitializer.Initialize(services, seedOwner: !runtime.IsNewMode);
                await VerifyAndBackfillAsync(db, marker, cancellationToken);
                marker.EmailNormalizationVersion = AccountEmailUpgrade.CurrentVersion;
                marker.Ready = true;
                await db.SaveChangesAsync(cancellationToken);
            }
            else if (!runtime.IsNewMode)
            {
                // Preserve bootstrapping with an initial password on an
                // existing single-owner install.
                DbInitializer.Initialize(services);
            }
            if (emailUpgradePending)
                await AccountEmailUpgrade.ApplyAsync(db, decision.Id, clock.GetUtcNow(), cancellationToken);
            else if (observed.Marker is { Ready: true } upgradedReady &&
                (observed.History.Count == 0 || observed.History[^1] != knownHistory[^1]))
                await VerifyReadyAsync(db, upgradedReady, cancellationToken);
            await ReconcileTagKeysAsync(db, cancellationToken);
            if (!host.Ready) WriteRecord(recordPath, host with { Ready = true });
        }, cancellationToken);
    }

    // Mirror Tag.NormalizeName before writing even a pending host record. Only
    // the original owner can decide whether two equivalent labels should merge.
    private static async Task CheckLegacyTagsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var check = new NpgsqlCommand("""SELECT "Name" FROM "Tags" ORDER BY "TagId" """, connection);
        await using var reader = await check.ExecuteReaderAsync(ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            var normalized = Tag.NormalizeName(reader.IsDBNull(0) ? null : reader.GetString(0));
            if (normalized.Length is 0 or > 50 || !seen.Add(normalized))
                throw new InvalidOperationException("Installation check failed before migration. " +
                    "Rename invalid or colliding legacy book tags on the original installation before upgrading.");
        }
    }

    internal static async Task<List<(int TagId, Guid UserId, string NormalizedName)>> PreflightTagsAsync(
        AppDbContext db, CancellationToken ct)
    {
        var rows = await db.Tags.AsNoTracking()
            .Select(t => new { t.TagId, t.UserId, t.Name, t.NormalizedName })
            .OrderBy(t => t.TagId)
            .ToListAsync(ct);
        var mismatches = new List<(int TagId, Guid UserId, string NormalizedName)>();
        foreach (var ownerGroup in rows.GroupBy(r => r.UserId))
        {
            foreach (var keyGroup in ownerGroup.GroupBy(r => Tag.NormalizeName(r.Name), StringComparer.Ordinal))
            {
                if (keyGroup.Key.Length is 0 or > 50 || keyGroup.Count() > 1)
                {
                    var ids = string.Join(",", keyGroup.OrderBy(r => r.TagId).Select(r => r.TagId));
                    throw new InvalidOperationException(
                        $"Invalid or colliding book tags for owner {ownerGroup.Key:D}, tag IDs {{{ids}}}. Correct the names before retrying the upgrade.");
                }
                var row = keyGroup.First();
                if (!string.Equals(row.NormalizedName, keyGroup.Key, StringComparison.Ordinal))
                    mismatches.Add((row.TagId, row.UserId, keyGroup.Key));
            }
        }
        return mismatches;
    }

    internal static async Task ReconcileTagKeysAsync(AppDbContext db, CancellationToken ct)
    {
        var mismatches = await PreflightTagsAsync(db, ct);
        if (mismatches.Count == 0) return;
        await AccountLifecycle.AtomicAsync(db, async () =>
        {
            var currentMismatches = await PreflightTagsAsync(db, ct);
            if (currentMismatches.Count == 0) return true;
            var ids = currentMismatches.Select(m => m.TagId).ToList();
            var tags = await db.Tags.Where(t => ids.Contains(t.TagId)).ToDictionaryAsync(t => t.TagId, ct);
            if (db.Database.IsRelational())
            {
                // Uppercase placeholders cannot collide with lowercase Tag.NormalizeName keys during swaps.
                foreach (var (tagId, _, _) in currentMismatches)
                    tags[tagId].NormalizedName = $"__RECONCILE_{tagId}";
                await db.SaveChangesAsync(ct);
            }
            foreach (var (tagId, _, normalized) in currentMismatches)
                tags[tagId].NormalizedName = normalized;
            await db.SaveChangesAsync(ct);
            return true;
        });
    }

    private static async Task VerifyAndBackfillAsync(AppDbContext db, AccountInstallation marker,
        CancellationToken cancellationToken)
    {
        var users = await db.Users.AsNoTracking().ToListAsync(cancellationToken);
        if (marker.Mode == AccountMode.Legacy ? !users.Select(x => x.Id).SequenceEqual([LocalMode.OwnerId]) :
            users.Count != 0)
            throw new InvalidOperationException("Installation contains unexpected user rows before activation.");
        foreach (var user in users)
            if (!await db.UserSettings.AnyAsync(x => x.UserId == user.Id, cancellationToken))
                db.UserSettings.Add(ManualStudySettings.Create(user.Id, DateTimeOffset.UtcNow, legacy: true));
    }

    internal static void CheckSchema(AppDbContext db, InstallationObservation observed, string[] knownHistory)
    {
        if (observed.History.Count == 0) return;
        var all = db.Model.GetEntityTypes().Select(x => x.GetTableName()).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        all.Add(HistoryTable);
        var applied = observed.History[^1];
        if (string.CompareOrdinal(applied, LegacyBaseline) <= 0)
        {
            all.RemoveWhere(x => x.StartsWith("Account", StringComparison.Ordinal) || x == "TermsImportReceipts");
        }
        if (string.CompareOrdinal(applied, "20261231165036_SharedDeepLQuotas") < 0)
            all.Remove("AccountDeepLQuotas");
        if (applied != LegacyBaseline && string.CompareOrdinal(applied, AccountModesBaseline) < 0 && applied != knownHistory[^1])
        {
            // Earlier supported releases legitimately have a subset of the
            // current tables. EF still requires their exact history prefix.
            if (observed.Tables.Any(x => !all.Contains(x)) || !observed.Tables.Contains("Users"))
                throw new InvalidOperationException("Installation check failed before migration. Unexpected legacy schema.");
            return;
        }
        if (!all.SetEquals(observed.Tables))
        {
            var extra = observed.Tables.Except(all, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).Take(5).ToArray();
            var missing = all.Except(observed.Tables, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).Take(5).ToArray();
            var details = new List<string>();
            if (extra.Length != 0) details.Add($"Unexpected: {string.Join(", ", extra)}.");
            if (missing.Length != 0) details.Add($"Missing: {string.Join(", ", missing)}.");
            throw new InvalidOperationException(details.Count == 0
                ? "Installation check failed before migration. The database tables differ from its history."
                : $"Installation check failed before migration. The database tables differ from its history. {string.Join(' ', details)}");
        }
    }

    internal static async Task VerifyReadyAsync(AppDbContext db, AccountInstallation marker, CancellationToken ct,
        bool requireCanonicalEmail = true)
    {
        if (marker.Mode == AccountMode.Legacy)
        {
            if (await db.AccountAccess.AsNoTracking().AnyAsync(ct))
                throw new InvalidOperationException("The legacy installation contains unexpected account roles.");
            return;
        }

        var accountRows = await (from user in db.Users.AsNoTracking()
            join access in db.AccountAccess.AsNoTracking() on user.Id equals access.UserId into linkedAccess
            from access in linkedAccess.DefaultIfEmpty()
            select new { user.Id, user.Email, user.NormalizedEmail, user.EmailConfirmed, user.PasswordHash, Access = access })
            .ToListAsync(ct);
        var verified = await db.AccountEmailClaims.AsNoTracking().Where(x => x.Purpose == AccountEmailClaim.Verified)
            .ToDictionaryAsync(x => x.HolderId, ct);
        var settings = (await db.UserSettings.AsNoTracking().Select(x => x.UserId).ToListAsync(ct)).ToHashSet();
        foreach (var account in accountRows)
        {
            var access = account.Access;
            if (!settings.Contains(account.Id) || access == null || access.Mode != marker.Mode)
                throw new InvalidOperationException("A user has missing settings or an incompatible access record.");
            if (marker.Mode == AccountMode.SharedLocal)
            {
                if (account.Email != null || account.NormalizedEmail != null || account.EmailConfirmed ||
                    access.Role != AccountAccess.Profile ||
                    AccountLifecycle.ProfileName(access.DisplayName).Key != access.NormalizedProfileName)
                    throw new InvalidOperationException("A local profile has inconsistent identity fields.");
            }
            else if (verified.Remove(account.Id, out var claim))
            {
                if (!account.EmailConfirmed || account.Email != claim.Address || account.NormalizedEmail != claim.AddressKey ||
                    account.PasswordHash == null ||
                    requireCanonicalEmail && AccountAddress.TryNormalize(claim.Address) != new AccountAddress(claim.AddressKey, claim.Address))
                    throw new InvalidOperationException("An online account has an inconsistent verified address.");
            }
            else if (access.Role != AccountAccess.Operator || access.Enabled || account.Email != null ||
                account.NormalizedEmail != null || account.EmailConfirmed)
            {
                throw new InvalidOperationException("An online account is missing its verified address.");
            }
        }
        if (verified.Count != 0)
            throw new InvalidOperationException("The installation contains a verified address without an eligible account.");
        if (marker.Mode == AccountMode.Online)
        {
            var bootstrapClosed = await db.AccountInstallations.AsNoTracking().Where(x => x.Id == marker.Id)
                .Select(x => x.BootstrapClosed).SingleAsync(ct);
            if (bootstrapClosed && accountRows.Count(x => x.Access?.Role == AccountAccess.Operator) != 1)
                throw new InvalidOperationException("The online installation is missing its operator.");
        }
    }

    internal static async Task WithLockAsync(IServiceProvider services, IConfiguration configuration, string contentRoot,
        Func<AppDbContext, NpgsqlConnection, string, string, Task> action, CancellationToken cancellationToken)
    {
        var configuredPath = AccountMode.Read(configuration, "Auth:InstallationRecordPath");
        var keysPath = configuration["DATA_PROTECTION_KEYS_PATH"] ?? Path.Combine(contentRoot, "keys");
        var recordPath = Path.GetFullPath(configuredPath ?? Path.Combine(keysPath, "installation.json"), contentRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(recordPath)!);
        await using var hostLock = await OpenHostLockAsync(recordPath + ".lock", cancellationToken);
        var db = services.GetRequiredService<AppDbContext>();
        var connectionString = db.Database.GetConnectionString()
            ?? throw new InvalidOperationException("The database connection is missing.");
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(builder.Database) || string.IsNullOrEmpty(builder.Host))
            throw new InvalidOperationException("The PostgreSQL database and host must be explicit.");
        var target = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{builder.Host.ToLowerInvariant()}:{builder.Port}/{builder.Database}")));
        builder.Pooling = false;
        builder.KeepAlive = 30;
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", connection);
        lockCommand.Parameters.AddWithValue("key", StartupLock);
        lockCommand.CommandTimeout = 600;
        await lockCommand.ExecuteNonQueryAsync(cancellationToken);
        await action(db, connection, recordPath, target);
        await using var unlockCommand = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection);
        unlockCommand.Parameters.AddWithValue("key", StartupLock);
        if (await unlockCommand.ExecuteScalarAsync(cancellationToken) is not true)
            throw new InvalidOperationException("Lost the PostgreSQL startup lock before completing.");
    }

    private static async Task<FileStream> OpenHostLockAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (attempt < 1200 && IsLockContention(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }
    }

    private static bool IsLockContention(IOException ex)
    {
        if (ex.GetType() != typeof(IOException)) return false;
        var hr = ex.HResult;
        return OperatingSystem.IsWindows()
            ? hr is unchecked((int)0x80070020) or unchecked((int)0x80070021)
            : hr is 11 or 35 or 13;
    }

    internal static InstallationRecord? ReadRecord(string path)
    {
        if (!File.Exists(path)) return null;
        var record = JsonSerializer.Deserialize<InstallationRecord>(File.ReadAllText(path));
        if (record == null || record.Id == Guid.Empty || record.Target?.Length != 64 ||
            record.Mode is not (AccountMode.Legacy or AccountMode.SharedLocal or AccountMode.Online))
            throw new InvalidOperationException("The host installation record is invalid.");
        return record;
    }

    internal static void WriteRecord(string path, InstallationRecord record)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(file, record);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static byte[]? ResolveSigningKey(IConfiguration configuration, InstallationRecord? host, string mode)
    {
        if (mode == AccountMode.Legacy) return null;
        var persisted = host?.SigningKey;
        var configured = AccountMode.Read(configuration, "Auth:ProfileSigningKey");
        if (host is { Mode: not AccountMode.Legacy } && persisted == null)
            throw new InvalidOperationException("The saved installation signing key is missing.");
        return persisted != null ? Convert.FromBase64String(persisted) :
            configured != null ? Convert.FromBase64String(configured) : RandomNumberGenerator.GetBytes(32);
    }

    internal static async Task<InstallationObservation> ObserveAsync(NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        async Task<List<T>> Read<T>(string sql, Func<NpgsqlDataReader, T> convert)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var values = new List<T>();
            while (await reader.ReadAsync(cancellationToken)) values.Add(convert(reader));
            return values;
        }

        var tables = (await Read("""
            SELECT cls.relname FROM pg_catalog.pg_class cls
            JOIN pg_catalog.pg_namespace ns ON ns.oid = cls.relnamespace
            WHERE ns.nspname = current_schema() AND cls.relkind IN ('r', 'p', 'v', 'm', 'f')
            """, reader => reader.GetString(0))).ToHashSet(StringComparer.Ordinal);
        var history = tables.Contains(HistoryTable) ? NormalizeHistory(await Read("""
            SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId"
            """, reader => reader.GetString(0))) : [];
        var users = tables.Contains("Users") ? await Read("""
            SELECT "Id" FROM "Users" ORDER BY "Id"
            """, reader => reader.GetGuid(0)) : [];
        var includesEmailVersion = history.Contains(AccountEmailUpgrade.SchemaMigration);
        var markerQuery = includesEmailVersion
            ? """SELECT "Id", "Mode", "Generation", "Ready", "EmailNormalizationVersion" FROM "AccountInstallations" """
            : """SELECT "Id", "Mode", "Generation", "Ready", 0 FROM "AccountInstallations" """;
        var markers = tables.Contains(MarkerTable) ? await Read(markerQuery, reader => new AccountInstallation
        {
            Id = reader.GetGuid(0), Mode = reader.GetString(1), Generation = reader.GetGuid(2), Ready = reader.GetBoolean(3),
            EmailNormalizationVersion = reader.GetInt32(4)
        }) : [];
        if (markers.Count > 1)
            throw new InvalidOperationException("Installation check failed before migration. Multiple installation markers exist.");
        return new(history, tables, users, markers.SingleOrDefault());
    }
}
