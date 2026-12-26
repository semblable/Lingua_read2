using System.Text;
using System.Text.Json;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using static LinguaReadApi.Authorization.AccountLifecycle;

namespace LinguaReadApi.Authorization;

internal static class HostAccounts
{
    internal static async Task RunAsync(IServiceProvider services, IConfiguration configuration, string contentRoot,
        string[] command, CancellationToken ct = default, TextWriter? grantOutput = null)
    {
        await InstallationStartup.WithLockAsync(services, configuration, contentRoot, async (db, sql, recordPath, target) =>
        {
            var host = InstallationStartup.ReadRecord(recordPath);
            if (command.FirstOrDefault() == "recover-installation")
            {
                await DriveDisasterRecovery.RunAsync(db, sql, configuration, recordPath, target, host, command, ct);
                return;
            }
            var observed = await InstallationStartup.ObserveAsync(sql, ct);
            var marker = observed.Marker;
            if (host == null || host.Recovery != null || marker is not { Ready: true } || !host.Ready ||
                host.Id != marker.Id || host.Target != target ||
                host.Mode != marker.Mode && host.PendingMode != marker.Mode)
                throw new InvalidOperationException("The selected database does not match the ready host installation.");
            var migrations = db.Database.GetMigrations().ToArray();
            if (!migrations.SequenceEqual(observed.History))
                throw new InvalidOperationException("Run the guarded version of the API before using this host command.");
            InstallationStartup.CheckSchema(db, observed, migrations);
            var emailUpgradePending = AccountEmailUpgrade.IsRequired(marker);

            if (command is ["status"])
            {
                Console.WriteLine($"Installation {marker.Id:D} ({marker.Mode})");
                if (host.PendingMode != null) Console.WriteLine($"Pending conversion to {host.PendingMode}.");
                if (emailUpgradePending) Console.WriteLine("Pending online email normalization upgrade.");
                var identities = await db.AccountAccess.AsNoTracking().OrderBy(x => x.DisplayName).ToListAsync(ct);
                foreach (var identity in identities)
                    Console.WriteLine($"{identity.UserId:D} {identity.Role} {(identity.Enabled ? "active" : "disabled")} {identity.DisplayName}");
                if (marker.Mode == AccountMode.Legacy) Console.WriteLine($"Owner {LocalMode.OwnerId:D}");
                return;
            }

            if (command.Length < 2 || !Guid.TryParseExact(command[1], "D", out var installationId) || installationId != marker.Id)
                throw new InvalidOperationException("Supply the installation ID reported by the host status command.");
            if (emailUpgradePending && command[0] is not ("restore" or "backup"))
                throw new InvalidOperationException("Run the guarded version of the API to complete the pending email normalization upgrade before using this host command.");
            if (host.PendingMode != null && command[0] != "convert")
                throw new InvalidOperationException("Complete the recorded conversion before making other changes.");

            var clock = services.GetRequiredService<TimeProvider>();
            var hasher = services.GetRequiredService<IPasswordHasher<User>>();
            switch (command)
            {
                case ["convert", _, var owner, var mode, var checkpoint]:
                    if (!Guid.TryParseExact(owner, "D", out var ownerId) || ownerId != LocalMode.OwnerId ||
                        mode is not (AccountMode.SharedLocal or AccountMode.Online) ||
                        string.IsNullOrWhiteSpace(checkpoint) || checkpoint.Length > 200 || checkpoint.Any(char.IsControl))
                        throw new InvalidOperationException("Provide the original owner ID, target mode and verified checkpoint reference.");
                    await ConvertAsync(db, configuration, recordPath, host, marker, ownerId, mode, checkpoint, clock, ct);
                    return;
                case ["bootstrap", _]:
                    await IssueHostGrantAsync(db, configuration, host, marker, null, clock, grantOutput ?? Console.Out, ct);
                    return;
                case ["recover-operator", _, var operatorId] when Guid.TryParseExact(operatorId, "D", out var parsedOperator):
                    await IssueHostGrantAsync(db, configuration, host, marker, parsedOperator, clock, grantOutput ?? Console.Out, ct);
                    return;
                case ["set-profile-password" or "retire-profile" or "reinstate-profile", _, var userId]
                    when Guid.TryParseExact(userId, "D", out var parsedUser):
                    await ManageProfileAsync(db, marker, command[0], parsedUser, hasher, clock, ct);
                    return;
                case ["revoke-all", _]:
                    await RevokeInstallationAsync(db, marker, clock, ct);
                    return;
                case ["backup", _, var backupPath]:
                    await HostBackup.CreateAsync(db, configuration, backupPath, ct);
                    Console.WriteLine($"Saved a PostgreSQL archive for installation {marker.Id:D}.");
                    return;
                case ["restore", _, var restorePath, "REPLACE"]:
                    await StagedDatabaseRestore.RestoreAsync(db, configuration, marker, restorePath, ct, requireExclusiveLiveDb: true);
                    Console.WriteLine($"Restored installation {marker.Id:D} with fresh session credentials.");
                    return;
                case ["presets-list", _] when marker.Mode == AccountMode.SharedLocal:
                    foreach (var preset in await services.GetRequiredService<ILanguageService>().GetAllLanguagesAsync())
                        Console.WriteLine($"{preset.LanguageId} {preset.Code} {preset.Name}");
                    return;
                case ["presets-add", _, var path] when marker.Mode == AccountMode.SharedLocal:
                    if (!Path.IsPathFullyQualified(path))
                        throw new InvalidOperationException("Supply an absolute path to the preset JSON file.");
                    await using (var input = File.OpenRead(path))
                    {
                        var preset = await JsonSerializer.DeserializeAsync<Language>(input,
                            new JsonSerializerOptions(JsonSerializerDefaults.Web), ct)
                            ?? throw new InvalidOperationException("The preset file is empty.");
                        if (preset.LanguageId != 0 || string.IsNullOrWhiteSpace(preset.Name) || string.IsNullOrWhiteSpace(preset.Code))
                            throw new InvalidOperationException("A new preset needs a name, language code and no existing ID.");
                        var created = await AtomicAsync(db, async () =>
                        {
                            var sanitized = LinguaReadApi.Controllers.LanguagesController.ToPreset(preset);
                            sanitized.LanguageId = 0;
                            db.Languages.Add(sanitized);
                            Audit(db, null, null, "presets-add", clock.GetUtcNow());
                            await db.SaveChangesAsync(ct);
                            return sanitized;
                        });
                        Console.WriteLine($"Created preset {created.LanguageId} {created.Code}. Restart the API or wait up to 5 minutes for live language caches to reload.");
                    }
                    return;
                default:
                    throw new InvalidOperationException("Unknown host command or invalid arguments.");
            }
        }, ct);
    }

    private static async Task ConvertAsync(AppDbContext db, IConfiguration configuration, string recordPath,
        InstallationRecord host, AccountInstallation observed, Guid ownerId, string mode, string checkpoint,
        TimeProvider clock, CancellationToken ct)
    {
        if (host.Mode != AccountMode.Legacy || host.PendingMode != null &&
            (host.PendingMode != mode || host.Checkpoint != checkpoint))
            throw new InvalidOperationException("This conversion does not match the selected legacy installation or recorded checkpoint.");
        if (AccountMode.Requested(configuration) is { } requested && requested != mode ||
            AccountMode.Read(configuration, "Auth:Exposure") is { } exposure &&
            exposure != (mode == AccountMode.Online ? "network" : "loopback"))
            throw new InvalidOperationException("Configure the target mode and its matching network exposure before conversion.");

        var key = host.SigningKey != null ? Convert.FromBase64String(host.SigningKey) :
            InstallationStartup.ResolveSigningKey(configuration, host, mode)!;
        var runtime = new AccountRuntime();
        runtime.Configure(mode, configuration, observed.Id, key);
        await StagedDatabaseRestore.EnsureNoOtherConnectionsAsync(
            new Npgsql.NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()!), ct, "host convert");
        if (observed.Mode == mode)
        {
            if (host.PendingMode != mode ||
                !await db.AccountInstallations.AsNoTracking().AnyAsync(x => x.Id == observed.Id && x.ConversionCheckpoint == checkpoint, ct))
                throw new InvalidOperationException("The completed conversion does not match the recorded checkpoint.");
            InstallationStartup.WriteRecord(recordPath, host with { Mode = mode, PendingMode = null, Checkpoint = checkpoint });
            Console.WriteLine($"Completed the host record for installation {host.Id:D}.");
            return;
        }
        if (observed.Mode != AccountMode.Legacy)
            throw new InvalidOperationException("Only a legacy installation can be converted.");

        Console.WriteLine($"Converting installation {host.Id:D}, owner {ownerId:D}, to {mode}.");
        string display = "Pending operator enrollment";
        string? normalized = null;
        var unlock = false;
        if (mode == AccountMode.SharedLocal)
        {
            Console.Write("Profile display name: ");
            (display, normalized) = ProfileName(Console.ReadLine());
            var hasPassword = await db.Users.AsNoTracking().AnyAsync(x => x.Id == ownerId && x.PasswordHash != null && x.PasswordHash != "", ct);
            Console.Write(hasPassword
                ? "Press Enter to keep password protection, or type OPEN to remove it: "
                : "This legacy account has no password. Type OPEN to keep it open: ");
            var choice = Console.ReadLine();
            if (choice == "OPEN") unlock = true;
            else if (!hasPassword || choice?.Length != 0)
                throw new InvalidOperationException("Profile protection choice was not confirmed.");
        }

        host = host with { PendingMode = mode, Checkpoint = checkpoint, SigningKey = Convert.ToBase64String(key) };
        InstallationStartup.WriteRecord(recordPath, host);
        await AtomicAsync(db, async () =>
        {
            var installation = await db.AccountInstallations.SingleAsync(x => x.Id == observed.Id && x.Mode == AccountMode.Legacy, ct);
            var user = await db.Users.SingleAsync(ct);
            if (user.Id != ownerId) throw new InvalidOperationException("Unexpected legacy owner.");
            var now = clock.GetUtcNow();
            await AccountSessions.RevokeAllAsync(db, user, now, ct);
            await RevokeGrantsAsync(db, user.Id, now, ct);
            user.Email = null;
            user.NormalizedEmail = null;
            user.EmailConfirmed = false;
            user.UserName = $"account-{user.Id:N}";
            user.NormalizedUserName = user.UserName.ToUpperInvariant();
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            user.LockoutEnabled = true;
            if (unlock || mode == AccountMode.Online || string.IsNullOrEmpty(user.PasswordHash)) user.PasswordHash = null;
            var local = mode == AccountMode.SharedLocal;
            db.AccountAccess.Add(new AccountAccess
            {
                UserId = ownerId, Mode = mode, Role = local ? AccountAccess.Profile : AccountAccess.Operator,
                DisplayName = display, NormalizedProfileName = normalized, Enabled = local
            });
            var settings = await db.UserSettings.SingleOrDefaultAsync(x => x.UserId == ownerId, ct);
            if (settings == null)
                db.UserSettings.Add(ManualStudySettings.Create(ownerId, now));
            else
            {
                // Preserve credentials and schedules but require fresh consent before
                // the new installation sends reports, syncs books or imports feeds.
                settings.DiscordWeeklyReportEnabled = false;
                settings.HardcoverSyncEnabled = false;
                settings.NewsImportEnabled = false;
            }
            installation.Mode = mode;
            installation.EmailNormalizationVersion = AccountEmailUpgrade.CurrentVersion;
            installation.Generation = Guid.NewGuid();
            installation.ConversionCheckpoint = checkpoint;
            Audit(db, null, ownerId, "convert-legacy", now);
            await db.SaveChangesAsync(ct);
            return true;
        });
        InstallationStartup.WriteRecord(recordPath, host with { Mode = mode, PendingMode = null });
        Console.WriteLine($"Converted installation {host.Id:D}.");
    }

    private static async Task IssueHostGrantAsync(AppDbContext db, IConfiguration configuration, InstallationRecord host,
        AccountInstallation observed, Guid? recoveryId, TimeProvider clock, TextWriter grantOutput, CancellationToken ct)
    {
        if (observed.Mode != AccountMode.Online)
            throw new InvalidOperationException("Operator enrollment is available for online installations.");
        var runtime = new AccountRuntime();
        runtime.Configure(observed.Mode, configuration, observed.Id,
            InstallationStartup.ResolveSigningKey(configuration, host, observed.Mode));
        var raw = await AtomicAsync(db, async () =>
        {
            var installation = await db.AccountInstallations.SingleAsync(x => x.Id == observed.Id, ct);
            if (installation.BootstrapClosed != recoveryId.HasValue)
                throw new InvalidOperationException(installation.BootstrapClosed
                    ? "The operator has already been enrolled. Use recover-operator."
                    : "Use bootstrap to enroll the operator.");
            var now = clock.GetUtcNow();
            var open = await db.AccountEnrollments.SingleOrDefaultAsync(x =>
                x.Role == AccountAccess.Operator && x.ClosedAt == null, ct);
            if (open != null) await OnlineAccounts.CloseEnrollmentAsync(db, open, now, ct);
            await RevokeGrantsAsync(db, installation.Id, now, ct);
            if (recoveryId is { } id)
            {
                var access = await db.AccountAccess.FindAsync([id], ct);
                if (access is not { Role: AccountAccess.Operator })
                    throw new InvalidOperationException("The supplied account is not the online operator.");
                var user = await db.Users.FindAsync([id], ct) ?? throw new InvalidOperationException("Operator row missing.");
                access.Enabled = false;
                await AccountSessions.RevokeAllAsync(db, user, now, ct);
                await RevokeGrantsAsync(db, id, now, ct);
                await OnlineAccounts.RemoveUserClaimsAsync(db, id, ct);
                user.Email = null;
                user.NormalizedEmail = null;
                user.EmailConfirmed = false;
                user.PasswordHash = null;
                user.AccessFailedCount = 0;
                user.LockoutEnd = null;
            }
            var proof = OnlineAccounts.MakeGrant(db, installation, recoveryId == null ? OnlineAccounts.Bootstrap :
                OnlineAccounts.RecoverOperator, installation.Id, null, now.AddMinutes(30));
            Audit(db, null, recoveryId ?? installation.Id, recoveryId == null ? "issue-bootstrap" : "recover-operator", now);
            await db.SaveChangesAsync(ct);
            return proof;
        });
        Console.WriteLine($"Installation {observed.Id:D}");
        if (recoveryId.HasValue) Console.WriteLine($"Operator {recoveryId:D}");
        grantOutput.WriteLine(new UriBuilder(runtime.PublicOrigin!) { Fragment = $"account=bootstrap&token={raw}" }.Uri.AbsoluteUri);
    }

    private static async Task ManageProfileAsync(AppDbContext db, AccountInstallation observed, string command,
        Guid profileId, IPasswordHasher<User> hasher, TimeProvider clock, CancellationToken ct)
    {
        if (observed.Mode != AccountMode.SharedLocal)
            throw new InvalidOperationException("Host profile administration requires a shared-local installation.");
        var profile = await db.AccountAccess.AsNoTracking().SingleOrDefaultAsync(x =>
            x.UserId == profileId && x.Role == AccountAccess.Profile, ct)
            ?? throw new InvalidOperationException("The selected profile does not exist.");
        Console.WriteLine($"Installation {observed.Id:D}, profile {profile.UserId:D} ({profile.DisplayName}).");
        var password = command == "set-profile-password" ? ReadPassword() : null;
        await AtomicAsync(db, async () =>
        {
            var user = await db.Users.FindAsync([profileId], ct) ?? throw new InvalidOperationException("Profile user missing.");
            var access = await db.AccountAccess.FindAsync([profileId], ct) ?? throw new InvalidOperationException("Profile access missing.");
            var now = clock.GetUtcNow();
            if (command == "set-profile-password") SetPassword(user, password, hasher);
            else access.Enabled = command == "reinstate-profile";
            await AccountSessions.RevokeAllAsync(db, user, now, ct);
            Audit(db, null, profileId, command, now);
            await db.SaveChangesAsync(ct);
            return true;
        });
    }

    private static async Task RevokeInstallationAsync(AppDbContext db, AccountInstallation observed, TimeProvider clock,
        CancellationToken ct)
    {
        await AtomicAsync(db, async () =>
        {
            var installation = await db.AccountInstallations.SingleAsync(x => x.Id == observed.Id, ct);
            var now = clock.GetUtcNow();
            installation.Generation = Guid.NewGuid();
            installation.IssuanceEnabled = false;
            installation.RedemptionEnabled = false;
            installation.LearnerAccessEnabled = false;
            foreach (var user in await db.Users.ToListAsync(ct))
                await AccountSessions.RevokeAllAsync(db, user, now, ct);
            foreach (var grant in await db.AccountGrants.Where(x => x.ClosedAt == null).ToListAsync(ct)) grant.ClosedAt = now;
            foreach (var claim in await db.AccountEmailClaims.Where(x => x.Purpose == AccountEmailClaim.EmailChange).ToListAsync(ct))
                db.AccountEmailClaims.Remove(claim);
            Audit(db, null, installation.Id, "revoke-installation", now);
            await db.SaveChangesAsync(ct);
            return true;
        });
        Console.WriteLine($"Revoked existing credentials for installation {observed.Id:D}.");
    }

    private static string? ReadPassword()
    {
        Console.Write("New profile password (empty makes the profile open): ");
        var password = ReadSecret();
        if (password.Length == 0) return null;
        ValidatePassword(password);
        Console.Write("Confirm new profile password: ");
        if (password != ReadSecret()) throw new InvalidOperationException("Passwords differ.");
        return password;
    }

    private static string ReadSecret()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? throw new InvalidOperationException("No secret was received on standard input.");
        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace && secret.Length != 0) secret.Length--;
            else if (!char.IsControl(key.KeyChar)) secret.Append(key.KeyChar);
        }
        Console.WriteLine();
        return secret.ToString();
    }
}
