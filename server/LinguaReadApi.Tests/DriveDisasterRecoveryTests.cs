using System.Security.Cryptography;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        private readonly string _connection;
        private readonly string _mode;
        public string Name { get; } = $"lingua_recovery_{Guid.NewGuid():N}";
        public string Directory { get; }
        public string RecordPath => Path.Combine(Directory, "installation.json");

        private RecoveryDatabase(string adminConnection, string mode)
        {
            _adminConnection = adminConnection;
            _mode = mode;
            _connection = new NpgsqlConnectionStringBuilder(adminConnection)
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
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connection).Options);

        public IConfiguration Configuration(string intent) =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:AccountMode"] = _mode,
                ["Auth:DeploymentIntent"] = intent,
                ["Auth:PublicOrigin"] = _mode == AccountMode.Online ? "https://fixture.example.test" : "http://localhost:5000",
                ["PGDUMP_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGDUMP"),
                ["PGRESTORE_PATH"] = Environment.GetEnvironmentVariable("LINGUA_TEST_PGRESTORE")
            }).Build();

        private ServiceProvider Services() => new ServiceCollection()
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(_connection))
            .BuildServiceProvider();

        public async Task<AccountRuntime> StartAsync(string intent)
        {
            await using var services = Services();
            await using var scope = services.CreateAsyncScope();
            var runtime = new AccountRuntime();
            var config = Configuration(intent);
            config["Auth:InstallationRecordPath"] = RecordPath;
            await InstallationStartup.StartAsync(scope.ServiceProvider, config, runtime, Directory);
            return runtime;
        }

        public async Task RecoverAsync(Guid installation, string archive, string? database = null)
        {
            await using var services = Services();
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
}
