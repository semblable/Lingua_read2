using System.Security.Cryptography;
using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public sealed class DriveDisasterRecoveryTests
{
    [PostgresStudyFact]
    public async Task MarkedDriveArchiveRequiresExplicitRecoveryAndResumesFromItsCommittedGeneration()
    {
        await using var source = await RecoveryDatabase.CreateAsync();
        await using var destination = await RecoveryDatabase.CreateAsync();
        var fixture = await SeedBackupAsync(source);
        var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            destination.RecoverAsync(fixture.Id, fixture.Archive, database: source.Name));
        Assert.Contains("confirmed destination", mismatch.Message);

        var wrongArchive = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            destination.RecoverAsync(Guid.NewGuid(), fixture.Archive));
        Assert.Contains("different or incomplete installation", wrongArchive.Message);
        Assert.False(File.Exists(destination.RecordPath));
        await using (var context = destination.Context())
            Assert.Empty(await context.Database.GetAppliedMigrationsAsync());

        await Assert.ThrowsAsync<InvalidOperationException>(() => destination.StartAsync("start"));
        await destination.RecoverAsync(fixture.Id, fixture.Archive);
        var restored = await VerifyRecoveredAsync(destination, fixture);
        var withoutOriginalKeys = DataProtectionProvider.Create(new DirectoryInfo(destination.Directory));
        Assert.Null(UserSettingsSecretProtector.Unprotect(
            withoutOriginalKeys.CreateProtector(UserSettingsSecretProtector.Purpose), restored.Ciphertext));

        var ready = InstallationStartup.ReadRecord(destination.RecordPath)!;
        var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(fixture.Archive)));
        InstallationStartup.WriteRecord(destination.RecordPath, ready with
        {
            Ready = false, Recovery = new InstallationRecovery(restored.Generation, digest)
        });
        var startupFailure = await Assert.ThrowsAsync<InvalidOperationException>(() => destination.StartAsync("initialize"));
        Assert.Contains("offline installation recovery is pending", startupFailure.Message);
        var differentFile = Path.Combine(destination.Directory, "unrelated.backup");
        await File.WriteAllTextAsync(differentFile, "synthetic bad archive");
        await Assert.ThrowsAsync<InvalidOperationException>(() => destination.RecoverAsync(fixture.Id, differentFile));
        Assert.NotNull(InstallationStartup.ReadRecord(destination.RecordPath)!.Recovery);

        await destination.RecoverAsync(fixture.Id, fixture.Archive);
        Assert.Equal(ready, InstallationStartup.ReadRecord(destination.RecordPath));
        Assert.Equal(restored.Generation, (await VerifyRecoveredAsync(destination, fixture)).Generation);
        Assert.Equal(fixture.Id, (await destination.StartAsync("start")).InstallationId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => destination.RecoverAsync(fixture.Id, fixture.Archive));
    }

    [PostgresStudyFact]
    public async Task SeparatelyRestoredHostRecordAndKeysRequireTheRecordedTarget()
    {
        await using var source = await RecoveryDatabase.CreateAsync(AccountMode.Online);
        await using var wrong = await RecoveryDatabase.CreateAsync(AccountMode.Online);
        var fixture = await SeedBackupAsync(source);
        var original = InstallationStartup.ReadRecord(source.RecordPath)!;
        File.Copy(source.RecordPath, wrong.RecordPath);
        var wrongTarget = await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.RecoverAsync(fixture.Id, fixture.Archive));
        Assert.Contains("host record does not match", wrongTarget.Message);
        Assert.Equal(original, InstallationStartup.ReadRecord(wrong.RecordPath));

        var savedRecord = await File.ReadAllBytesAsync(source.RecordPath);
        File.Delete(source.RecordPath);
        await source.RecreateDatabaseAsync();
        await File.WriteAllBytesAsync(source.RecordPath, savedRecord);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.StartAsync("initialize"));
        await using (var context = source.Context())
        {
            await context.Database.ExecuteSqlRawAsync("""CREATE TABLE "Unrelated" ("Id" integer)""");
            await Assert.ThrowsAsync<InvalidOperationException>(() => source.RecoverAsync(fixture.Id, fixture.Archive));
            await context.Database.ExecuteSqlRawAsync("""DROP TABLE "Unrelated" """);
        }

        await source.RecoverAsync(fixture.Id, fixture.Archive);
        var restored = await VerifyRecoveredAsync(source, fixture);
        Assert.Equal("fixture-secret", UserSettingsSecretProtector.Unprotect(
            fixture.DataProtection.CreateProtector(UserSettingsSecretProtector.Purpose), restored.Ciphertext));
        var recoveredRecord = InstallationStartup.ReadRecord(source.RecordPath)!;
        Assert.Equal(original.Target, recoveredRecord.Target);
        Assert.NotEqual(original.SigningKey, recoveredRecord.SigningKey);
        Assert.Equal(fixture.Id, (await source.StartAsync("start")).InstallationId);
        await using var verified = source.Context();
        Assert.NotNull((await verified.AccountGrants.SingleAsync()).ClosedAt);
        Assert.NotNull((await verified.AccountEnrollments.SingleAsync()).ClosedAt);
        Assert.Equal(AccountEmailClaim.Verified, (await verified.AccountEmailClaims.SingleAsync()).Purpose);
    }

    [PostgresStudyFact]
    public async Task StagedRestore_PurgesPendingClaimsBeforeEmailUpgrade_RefusesVerifiedCollision_EnforcesExclusiveLiveDb_AndInvalidatesLegacyCache()
    {
        // Part 1: Pre-upgrade online archive with colliding/unsupported PENDING claims/enrollments/grants restores cleanly.
        await using var source = await RecoveryDatabase.CreateAsync(AccountMode.Online);
        await using var destination = await RecoveryDatabase.CreateAsync(AccountMode.Online);
        var runtime = await source.StartAsync("initialize");
        var archive = Path.Combine(source.Directory, "preupgrade-pending.backup");
        Guid installId;
        await using (var srcDb = InstallationStartupTests.IsolatedTarget.PreviousContext(source.ConnectionString))
        {
            await srcDb.GetService<IMigrator>().MigrateAsync("20261212202735_AddAccountModes");
            installId = await srcDb.AccountInstallations.AsNoTracking().Select(x => x.Id).SingleAsync();
            await srcDb.Database.ExecuteSqlRawAsync("""UPDATE "AccountInstallations" SET "BootstrapClosed" = true""");
            var opId = Guid.NewGuid();
            var opEmail = "operator@bücher.example";
            var opKey = opEmail.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            var op = new User
            {
                Id = opId, UserName = opId.ToString("N"), NormalizedUserName = opId.ToString("N").ToUpperInvariant(),
                Email = opEmail, NormalizedEmail = opKey, EmailConfirmed = true, PasswordHash = "hash", SecurityStamp = "stamp"
            };
            srcDb.Users.Add(op);
            srcDb.AccountAccess.Add(new AccountAccess
            {
                UserId = opId, Mode = AccountMode.Online, Role = AccountAccess.Operator, DisplayName = opEmail, Enabled = true
            });
            srcDb.UserSettings.Add(ManualStudySettings.Create(opId, DateTimeOffset.UtcNow));
            srcDb.Tags.AddRange(
                new Tag { UserId = opId, Name = "I", NormalizedName = "i" },
                new Tag { UserId = opId, Name = "\u00A0\u0130\u00A0", NormalizedName = "\u00A0\u0130\u00A0" });

            // Seed verified operator claim PLUS colliding EmailChange AND unsupported-domain Enrollment!
            var collidingPending = new AccountEnrollment
            {
                Id = Guid.NewGuid(), Role = AccountAccess.Learner, Address = "jósé@example.test",
                AddressKey = "JÓSÉ@EXAMPLE.TEST", ExpiresAt = DateTimeOffset.UtcNow.AddHours(24)
            };
            srcDb.AccountEnrollments.Add(collidingPending);
            srcDb.AccountEmailClaims.AddRange(
                new AccountEmailClaim { Address = opEmail, AddressKey = opKey, HolderId = opId, Purpose = AccountEmailClaim.Verified },
                new AccountEmailClaim
                {
                    Address = "operator@xn--bcher-kva.example", AddressKey = "OPERATOR@XN--BCHER-KVA.EXAMPLE",
                    HolderId = opId, Purpose = AccountEmailClaim.EmailChange, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
                },
                new AccountEmailClaim
                {
                    Address = collidingPending.Address, AddressKey = collidingPending.AddressKey,
                    HolderId = collidingPending.Id, Purpose = AccountEmailClaim.Enrollment, ExpiresAt = collidingPending.ExpiresAt
                });
            await srcDb.SaveChangesAsync();
            await HostBackup.CreateAsync(srcDb, source.Configuration("start"), archive, CancellationToken.None);
        }

        await destination.RecoverAsync(installId, archive);
        await using (var destDb = destination.Context())
        {
            var marker = await destDb.AccountInstallations.SingleAsync();
            Assert.Equal(AccountEmailUpgrade.CurrentVersion, marker.EmailNormalizationVersion);
            Assert.Single(await destDb.AccountEmailClaims.Where(c => c.Purpose == AccountEmailClaim.Verified).ToListAsync());
            Assert.Empty(await destDb.AccountEmailClaims.Where(c => c.Purpose != AccountEmailClaim.Verified).ToListAsync());
            var user = await destDb.Users.SingleAsync();
            Assert.Equal("operator@xn--bcher-kva.example", user.Email);
            var keys = await destDb.Tags.Where(x => x.UserId == user.Id).ToDictionaryAsync(x => x.Name, x => x.NormalizedName);
            Assert.Equal("i", keys["I"]);
            Assert.Equal("\u0130", keys["\u00A0\u0130\u00A0"]);
        }

        // Part 2: Colliding VERIFIED claims in pre-upgrade archive fail preflight AND clean up temporary stage DB.
        var badArchive = Path.Combine(source.Directory, "verified-collision.backup");
        await using (var srcDb = InstallationStartupTests.IsolatedTarget.PreviousContext(source.ConnectionString))
        {
            await srcDb.AccountEmailClaims.Where(c => c.Purpose != AccountEmailClaim.Verified).ExecuteDeleteAsync();
            var op2Id = Guid.NewGuid();
            var op2Email = "operator@xn--bcher-kva.example";
            var op2Key = op2Email.ToUpperInvariant();
            srcDb.Users.Add(new User
            {
                Id = op2Id, UserName = op2Id.ToString("N"), NormalizedUserName = op2Id.ToString("N").ToUpperInvariant(),
                Email = op2Email, NormalizedEmail = op2Key, EmailConfirmed = true, PasswordHash = "hash", SecurityStamp = "stamp2"
            });
            srcDb.AccountAccess.Add(new AccountAccess
            {
                UserId = op2Id, Mode = AccountMode.Online, Role = AccountAccess.Learner, DisplayName = op2Email, Enabled = true
            });
            srcDb.UserSettings.Add(ManualStudySettings.Create(op2Id, DateTimeOffset.UtcNow));
            srcDb.AccountEmailClaims.Add(new AccountEmailClaim
            {
                Address = op2Email, AddressKey = op2Key, HolderId = op2Id, Purpose = AccountEmailClaim.Verified
            });
            await srcDb.SaveChangesAsync();
            await HostBackup.CreateAsync(srcDb, source.Configuration("start"), badArchive, CancellationToken.None);
        }

        await using (var destRec = await RecoveryDatabase.CreateAsync(AccountMode.Online))
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => destRec.RecoverAsync(installId, badArchive));
            Assert.Contains("Canonical address collision", ex.Message);

            await using var admin = new NpgsqlConnection(Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!);
            await admin.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname LIKE 'linguaread_restore_%'", admin);
            Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
        }

        // Part 3: Host restore rejects concurrent active connections on the live DB, and succeeds once closed.
        await destination.StartAsync("start");
        var restoreConfig = destination.Configuration("start");
        restoreConfig["Auth:InstallationRecordPath"] = destination.RecordPath;
        await using (var openConn = new NpgsqlConnection(destination.ConnectionString))
        {
            await openConn.OpenAsync();
            await using var services = destination.BuildServices();
            await using var scope = services.CreateAsyncScope();
            var lockedErr = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                HostAccounts.RunAsync(scope.ServiceProvider, restoreConfig, destination.Directory,
                    ["restore", installId.ToString("D"), archive, "REPLACE"]));
            Assert.Contains("Stop the running API and other database connections", lockedErr.Message);
        }
        NpgsqlConnection.ClearAllPools();
        await using (var services = destination.BuildServices())
        await using (var scope = services.CreateAsyncScope())
        {
            await HostAccounts.RunAsync(scope.ServiceProvider, restoreConfig, destination.Directory,
                ["restore", installId.ToString("D"), archive, "REPLACE"]);
        }

        // Part 4: Legacy DatabaseAdminService.RestoreDatabaseAsync invalidates LanguageService cache.
        await using var legacyDb = await RecoveryDatabase.CreateAsync(AccountMode.Legacy);
        await legacyDb.InitializeLegacyAsync();
        var legacyArchive = Path.Combine(legacyDb.Directory, "legacy.backup");
        Language restoredLang;
        await using (var sdb = legacyDb.Context())
        {
            restoredLang = new Language { Name = "RestoredLang", Code = "zz" };
            sdb.Languages.Add(restoredLang);
            await sdb.SaveChangesAsync();
            await HostBackup.CreateAsync(sdb, legacyDb.Configuration("start"), legacyArchive, CancellationToken.None);
            sdb.Languages.Remove(restoredLang);
            await sdb.SaveChangesAsync();
        }

        var legacyRuntime = await legacyDb.StartAsync("start");
        var legacyCfg = legacyDb.Configuration("start");
        legacyCfg["Auth:InstallationRecordPath"] = legacyDb.RecordPath;
        await using (var sp = new ServiceCollection()
            .AddMemoryCache()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(legacyDb.ConnectionString))
            .AddScoped<ILanguageService, LanguageService>()
            .BuildServiceProvider())
        {
            using (var scope = sp.CreateScope())
            {
                var langSvc = scope.ServiceProvider.GetRequiredService<ILanguageService>();
                Assert.DoesNotContain(await langSvc.GetAllLanguagesAsync(), l => l.Code == "zz");
            }
            var env = new RecoveryWebHostEnvironment(legacyDb.Directory);
            var adminSvc = new DatabaseAdminService(sp, legacyCfg, env, legacyRuntime, NullLogger<DatabaseAdminService>.Instance);
            await using var stream = File.OpenRead(legacyArchive);
            Assert.True(await adminSvc.RestoreDatabaseAsync(stream));
            using (var scope2 = sp.CreateScope())
            {
                var langSvc = scope2.ServiceProvider.GetRequiredService<ILanguageService>();
                Assert.Contains(await langSvc.GetAllLanguagesAsync(), l => l.Code == "zz");
            }
        }
        _ = runtime;
    }

    private static async Task<BackupFixture> SeedBackupAsync(RecoveryDatabase source)
    {
        var runtime = await source.StartAsync("initialize");
        var user = new User { Id = Guid.NewGuid(), UserName = "fixture-user", SecurityStamp = "fixture-stamp" };
        var dataProtection = DataProtectionProvider.Create(new DirectoryInfo(source.Directory));
        var archive = Path.Combine(source.Directory, "drive.backup");
        await using var context = source.Context();
        var marker = await context.AccountInstallations.SingleAsync();
        var online = runtime.Mode == AccountMode.Online;
        var access = new AccountAccess
        {
            UserId = user.Id, Mode = runtime.Mode, Role = online ? AccountAccess.Operator : AccountAccess.Profile,
            DisplayName = "Fixture", NormalizedProfileName = online ? null : AccountLifecycle.ProfileName("Fixture").Key,
            Enabled = true
        };
        if (online)
        {
            var address = AccountAddress.TryNormalize("fixture@example.test")!;
            var pendingAddress = AccountAddress.TryNormalize("learner@example.test")!;
            var expires = DateTimeOffset.UtcNow.AddMinutes(30);
            user.Email = address.Value;
            user.NormalizedEmail = address.Key;
            user.EmailConfirmed = true;
            user.PasswordHash = "fixture-hash";
            marker.BootstrapClosed = true;
            marker.IssuanceEnabled = marker.RedemptionEnabled = marker.LearnerAccessEnabled = true;
            var enrollment = new AccountEnrollment
            {
                Id = Guid.NewGuid(), Role = AccountAccess.Learner, Address = pendingAddress.Value,
                AddressKey = pendingAddress.Key, ExpiresAt = expires
            };
            context.AccountEnrollments.Add(enrollment);
            context.AccountEmailClaims.AddRange(
                new AccountEmailClaim
                {
                    Address = address.Value, AddressKey = address.Key, HolderId = user.Id, Purpose = AccountEmailClaim.Verified
                },
                new AccountEmailClaim
                {
                    Address = pendingAddress.Value, AddressKey = pendingAddress.Key, HolderId = enrollment.Id,
                    Purpose = AccountEmailClaim.Enrollment, ExpiresAt = expires
                });
            OnlineAccounts.MakeGrant(context, marker, OnlineAccounts.Invite, enrollment.Id, pendingAddress.Key, expires);
        }
        var settings = ManualStudySettings.Create(user.Id, DateTimeOffset.UtcNow);
        settings.GoogleTranslateApiKey = dataProtection.CreateProtector(UserSettingsSecretProtector.Purpose)
            .Protect("fixture-secret");
        context.Users.Add(user);
        context.AccountAccess.Add(access);
        context.UserSettings.Add(settings);
        var session = new AccountSessions(context, runtime, TimeProvider.System).Create(marker, access, user);
        await context.SaveChangesAsync();
        await HostBackup.CreateAsync(context, source.Configuration("start"), archive, default);
        return new(marker.Id, marker.Generation, user.Id, session.Session.Id, archive, dataProtection);
    }

    private static async Task<(Guid Generation, string? Ciphertext)> VerifyRecoveredAsync(
        RecoveryDatabase destination, BackupFixture fixture)
    {
        await using var context = destination.Context();
        var marker = await context.AccountInstallations.SingleAsync();
        Assert.Equal(fixture.Id, marker.Id);
        Assert.NotEqual(fixture.Generation, marker.Generation);
        Assert.False(marker.LearnerAccessEnabled || marker.IssuanceEnabled || marker.RedemptionEnabled);
        Assert.Equal(fixture.UserId, (await context.AccountAccess.SingleAsync()).UserId);
        Assert.NotEqual("fixture-stamp", (await context.Users.SingleAsync()).SecurityStamp);
        var session = await context.AccountBrowserSessions.SingleAsync();
        Assert.Equal(fixture.SessionId, session.Id);
        Assert.NotNull(session.RevokedAt);
        var settings = await context.UserSettings.SingleAsync();
        return (marker.Generation, settings.GoogleTranslateApiKey);
    }

    private sealed record BackupFixture(Guid Id, Guid Generation, Guid UserId, Guid SessionId, string Archive,
        IDataProtectionProvider DataProtection);

    private sealed class RecoveryDatabase : IAsyncDisposable
    {
        private readonly string _adminConnection;
        public string ConnectionString { get; }
        private readonly string _mode;
        public string Name { get; } = $"lingua_recovery_{Guid.NewGuid():N}";
        public string Directory { get; }
        public string RecordPath => Path.Combine(Directory, "installation.json");

        private RecoveryDatabase(string adminConnection, string mode)
        {
            _adminConnection = adminConnection;
            _mode = mode;
            ConnectionString = new NpgsqlConnectionStringBuilder(adminConnection)
                { Database = Name, Pooling = false, SearchPath = "public" }.ConnectionString;
            Directory = System.IO.Directory.CreateTempSubdirectory("lingua-recovery-").FullName;
        }

        public static async Task<RecoveryDatabase> CreateAsync(string mode = AccountMode.SharedLocal)
        {
            var admin = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
            if (new NpgsqlConnectionStringBuilder(admin).Database != "studycheck")
                throw new InvalidOperationException("Use an isolated studycheck database.");
            var fixture = new RecoveryDatabase(admin, mode);
            await fixture.ExecuteAsync($"""CREATE DATABASE "{fixture.Name}" WITH TEMPLATE template0""");
            return fixture;
        }

        public AppDbContext Context() =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options);

        public IConfiguration Configuration(string intent) =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:AccountMode"] = _mode,
                ["Auth:DeploymentIntent"] = intent,
                ["Auth:LocalMode"] = _mode == AccountMode.Legacy ? "true" : "false",
                ["Auth:PublicOrigin"] = _mode == AccountMode.Online ? "https://fixture.example.test" : "http://localhost:5000",
                ["PGDUMP_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGDUMP"),
                ["PGRESTORE_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGRESTORE")
            }).Build();

        public ServiceProvider BuildServices() => new ServiceCollection()
            .AddSingleton<TimeProvider>(TimeProvider.System)
            .AddSingleton<Microsoft.AspNetCore.Identity.IPasswordHasher<User>, Microsoft.AspNetCore.Identity.PasswordHasher<User>>()
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(ConnectionString))
            .BuildServiceProvider();

        public async Task InitializeLegacyAsync()
        {
            await using var db = Context();
            await db.Database.MigrateAsync("20261212095315_AddSrsCardRemoval");
            db.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "local", NormalizedUserName = "LOCAL" });
            await db.SaveChangesAsync();
            await StartAsync("upgrade");
        }

        public async Task<AccountRuntime> StartAsync(string intent)
        {
            await using var services = BuildServices();
            await using var scope = services.CreateAsyncScope();
            var runtime = new AccountRuntime();
            var config = Configuration(intent);
            config["Auth:InstallationRecordPath"] = RecordPath;
            await InstallationStartup.StartAsync(scope.ServiceProvider, config, runtime, Directory);
            return runtime;
        }

        public async Task RecoverAsync(Guid installation, string archive, string? database = null)
        {
            await using var services = BuildServices();
            await using var scope = services.CreateAsyncScope();
            var config = Configuration("start");
            config["Auth:InstallationRecordPath"] = RecordPath;
            await HostAccounts.RunAsync(scope.ServiceProvider, config, Directory,
                ["recover-installation", installation.ToString("D"), _mode, database ?? Name, archive, "RESTORE"]);
        }

        public async Task RecreateDatabaseAsync()
        {
            await ExecuteAsync($"""DROP DATABASE "{Name}" WITH (FORCE)""");
            await ExecuteAsync($"""CREATE DATABASE "{Name}" WITH TEMPLATE template0""");
        }

        private async Task ExecuteAsync(string sql)
        {
            await using var target = new NpgsqlConnection(_adminConnection);
            await target.OpenAsync();
            await using var command = new NpgsqlCommand(sql, target);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await ExecuteAsync($"""DROP DATABASE IF EXISTS "{Name}" WITH (FORCE)""");
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }

    private sealed class RecoveryWebHostEnvironment(string contentRoot) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "LinguaReadApi";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
        public string ContentRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Testing";
        public string WebRootPath { get; set; } = Path.Combine(contentRoot, "wwwroot");
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
    }
}
