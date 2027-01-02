using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

[Collection("Postgres study database")]
public sealed class InstallationStartupTests
{
    private const string Baseline = "20261212095315_AddSrsCardRemoval";
    private const string PreviousAccountSchema = "20261212202735_AddAccountModes";
    private const string Target = "synthetic-database-target";
    private static readonly string[] History = [Baseline, PreviousAccountSchema];
    private static readonly Guid Installation = Guid.NewGuid();

    [Fact]
    public void PreviousDeepLRelease_RequiresAllTablesExceptQuotasBeforeUpgrade()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only").Options);
        var known = db.Database.GetMigrations().ToArray();
        const string previous = "20261222090000_AddAccountDeepLKey";
        var tables = db.Model.GetEntityTypes().Select(x => x.GetTableName()).OfType<string>()
            .Where(x => x != "AccountDeepLQuotas").Append("__EFMigrationsHistory").ToArray();
        InstallationStartup.CheckSchema(db, State([previous], tables), known);
        var incomplete = State([previous], tables.Where(x => x != "WordTranslations").ToArray());
        var error = Assert.Throws<InvalidOperationException>(() => InstallationStartup.CheckSchema(db, incomplete, known));
        Assert.Contains("WordTranslations", error.Message);
    }

    [Fact]
    public void Classifier_OnlyInitializesAnExplicitEmptyTarget()
    {
        var empty = State();
        Assert.Equal(AccountMode.SharedLocal, Classify(empty, intent: "initialize").Mode);
        Assert.Equal(AccountMode.Online, Classify(empty, mode: AccountMode.Online, network: true, intent: "initialize").Mode);
        Assert.Throws<InvalidOperationException>(() => Classify(empty));
        Assert.Throws<InvalidOperationException>(() => Classify(empty, intent: "upgrade"));
        Assert.Throws<InvalidOperationException>(() => Classify(empty, intent: "initialize", network: true));
        Assert.Throws<InvalidOperationException>(() => Classify(empty, mode: AccountMode.SharedLocal, network: true, intent: "initialize"));
        Assert.Throws<InvalidOperationException>(() => Classify(State(tables: ["UnrelatedTable"]), intent: "initialize"));
    }

    [Fact]
    public void Classifier_AdoptsOnlyKnownUnmarkedSingleOwnerAndRejectsConfigurationConversion()
    {
        var existing = State([Baseline], ["Users"], [LocalMode.OwnerId]);
        Assert.Equal(AccountMode.Legacy, Classify(existing).Mode);
        Assert.Throws<InvalidOperationException>(() => Classify(existing, mode: AccountMode.SharedLocal));
        Assert.Throws<InvalidOperationException>(() => Classify(existing, intent: "initialize"));
        Assert.Throws<InvalidOperationException>(() => Classify(existing with { Users = [Guid.NewGuid()] }));
        Assert.Throws<InvalidOperationException>(() => Classify(existing with { Users = [LocalMode.OwnerId, Guid.NewGuid()] }));
        Assert.Throws<InvalidOperationException>(() => Classify(existing with { History = ["OtherVersion"] }));
    }

    [Fact]
    public void NormalizeHistory_IgnoresRetiredIndicatorOnlyWithPredecessor_AndClassifyReportsUnexpectedMigration()
    {
        const string predecessor = "20260425075632_AddUserGoals";
        const string retired = "20260428103043_AddLibraryUnknownIndicatorSetting";
        const string unexpected = "20260428103044_Unrecognized";

        var normalized = InstallationStartup.NormalizeHistory([predecessor, retired, unexpected, Baseline]);
        Assert.Equal([predecessor, unexpected, Baseline], normalized);

        var withoutPredecessor = InstallationStartup.NormalizeHistory([retired]);
        Assert.Equal([retired], withoutPredecessor);

        var error = Assert.Throws<InvalidOperationException>(() =>
            Classify(State([Baseline, unexpected], ["Users"], [LocalMode.OwnerId])));
        Assert.Contains("migration history", error.Message);
        Assert.Contains(unexpected, error.Message);
    }

    [Fact]
    public void Classifier_ResumesPendingTarget_RejectsLostVolumeAndRequiresHostConversion()
    {
        var pending = new InstallationRecord(Installation, Target, AccountMode.SharedLocal, false, "synthetic");
        var marker = new AccountInstallation { Id = Installation, Mode = AccountMode.SharedLocal, Generation = Guid.NewGuid() };
        var marked = State(History, ["AccountInstallations"], marker: marker);
        Assert.Equal(Installation, Classify(State(), pending).Id);
        Assert.True(Classify(marked, pending).IsPending);
        Assert.Throws<InvalidOperationException>(() => Classify(marked));
        marker.Ready = true;
        var ready = pending with { Ready = true };
        Assert.False(Classify(marked, ready).IsPending);
        Assert.Throws<InvalidOperationException>(() => Classify(State(), ready, intent: "initialize"));
        Assert.Throws<InvalidOperationException>(() => Classify(marked, ready with { Id = Guid.NewGuid() }));
        Assert.Throws<InvalidOperationException>(() => Classify(marked, ready with { Target = "different" }));
        Assert.Throws<InvalidOperationException>(() => Classify(marked, ready, mode: AccountMode.Online));
        Assert.Throws<InvalidOperationException>(() => Classify(marked, ready with { PendingMode = AccountMode.Online }));
    }

    [PostgresStudyFact]
    public async Task Startup_SerializesTwoInitializersAndRefusesMissingVolume()
    {
        await using var target = await IsolatedTarget.CreateAsync();
        var config = target.Configuration("initialize", AccountMode.SharedLocal);
        var first = new AccountRuntime();
        var second = new AccountRuntime();
        await Task.WhenAll(target.StartAsync(config, first), target.StartAsync(config, second));
        Assert.Equal(first.InstallationId, second.InstallationId);
        Assert.NotEqual(Guid.Empty, first.InstallationId);
        await using (var context = target.Context())
        {
            Assert.Empty(await context.Users.ToListAsync());
            Assert.NotEmpty(await context.Languages.ToListAsync());
            Assert.True((await context.AccountInstallations.SingleAsync()).Ready);
        }

        await using var replacement = await IsolatedTarget.CreateAsync();
        var wrong = replacement.Configuration("initialize", AccountMode.SharedLocal, target.RecordFile);
        await Assert.ThrowsAsync<InvalidOperationException>(() => replacement.StartAsync(wrong, new AccountRuntime()));
        await using var blank = replacement.Context();
        Assert.Empty(await blank.Database.GetAppliedMigrationsAsync());
    }

    [PostgresStudyFact]
    public async Task LegacyHistory_PreservesRevertedIndicatorMigration_StillRejectsUnrecognizedRows()
    {
        await using var target = await IsolatedTarget.CreateAsync();
        await using var setup = target.Context();
        await setup.GetService<IMigrator>().MigrateAsync(Baseline);
        setup.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "fixture-owner" });
        await setup.SaveChangesAsync();
        // The April feature was reverted in source after some databases had applied it.
        const string retired = "20260428103043_AddLibraryUnknownIndicatorSetting";
        const string unexpected = "20260428103044_Unrecognized";
        await setup.Database.ExecuteSqlAsync($"""
            ALTER TABLE "UserSettings" ADD COLUMN "LibraryUnknownIndicator" varchar(16) NOT NULL DEFAULT 'both';
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ({retired}, '10.0.4'), ({unexpected}, '10.0.4')
            """);

        var config = target.Configuration("start", null);
        var before = (await setup.Database.GetAppliedMigrationsAsync()).ToArray();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => target.StartAsync(config, new AccountRuntime()));
        Assert.Contains("migration history", error.Message);
        Assert.False(File.Exists(target.RecordFile));
        Assert.Equal(before, await setup.Database.GetAppliedMigrationsAsync());

        await setup.Database.ExecuteSqlAsync($"""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = {unexpected}""");
        var runtime = new AccountRuntime();
        await target.StartAsync(config, runtime);
        Assert.Equal(AccountMode.Legacy, runtime.Mode);
        Assert.Contains(retired, await setup.Database.GetAppliedMigrationsAsync());
        Assert.Equal(LocalMode.OwnerId, (await setup.Users.SingleAsync()).Id);
        var restart = new AccountRuntime();
        await target.StartAsync(config, restart);
        Assert.Equal(runtime.InstallationId, restart.InstallationId);
        await using var sql = new NpgsqlConnection(target.ConnectionString);
        await sql.OpenAsync();
        var observed = await InstallationStartup.ObserveAsync(sql, default);
        Assert.Equal(setup.Database.GetMigrations(), observed.History);
    }

    [PostgresStudyFact]
    public async Task LegacyTagCollision_StopsBeforeHostRecordOrSchemaChangesAndAllowsCorrectedRetry()
    {
        await using var target = await IsolatedTarget.CreateAsync();
        await using var setup = target.Context();
        await setup.GetService<IMigrator>().MigrateAsync(Baseline);
        setup.Users.Add(new User { Id = LocalMode.OwnerId, UserName = "fixture-owner" });
        await setup.SaveChangesAsync();
        await setup.Database.ExecuteSqlRawAsync("""INSERT INTO "Tags" ("Name") VALUES ('Science'), (' science ')""");
        var config = target.Configuration("upgrade", null);
        var history = (await setup.Database.GetAppliedMigrationsAsync()).ToArray();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => target.StartAsync(config, new AccountRuntime()));
        Assert.Contains("colliding legacy book tags", failure.Message);
        Assert.False(File.Exists(target.RecordFile));
        Assert.Equal(history, await setup.Database.GetAppliedMigrationsAsync());
        await setup.Database.ExecuteSqlRawAsync("""UPDATE "Tags" SET "Name" = 'Biology' WHERE "Name" = ' science '""");
        await target.StartAsync(config, new AccountRuntime());
        Assert.Equal(["biology", "science"], await setup.Tags.AsNoTracking().OrderBy(t => t.NormalizedName)
            .Select(t => t.NormalizedName).ToArrayAsync());
    }

    [PostgresStudyFact]
    public async Task Startup_AdoptsAndTagsOwner_RejectsAmbiguousLegacyBeforeMutating()
    {
        await using var target = await IsolatedTarget.CreateAsync();
        await using var setup = target.Context();
        await setup.GetService<IMigrator>().MigrateAsync(Baseline);
        setup.Users.AddRange(
            new User { Id = LocalMode.OwnerId, UserName = "fixture-owner" },
            new User { Id = Guid.NewGuid(), UserName = "unexpected-user" });
        await setup.SaveChangesAsync();
        var before = (await setup.Database.GetAppliedMigrationsAsync()).ToArray();
        var config = target.Configuration("upgrade", null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => target.StartAsync(config, new AccountRuntime()));
        Assert.Equal(before, await setup.Database.GetAppliedMigrationsAsync());
        Assert.Equal(2, await setup.Users.CountAsync());

        setup.Users.Remove(await setup.Users.SingleAsync(x => x.Id != LocalMode.OwnerId));
        await setup.SaveChangesAsync();
        await setup.Database.ExecuteSqlAsync($"""INSERT INTO "Tags" ("Name") VALUES ('synthetic-tag')""");
        var runtime = new AccountRuntime();
        await target.StartAsync(config, runtime);
        Assert.Equal(AccountMode.Legacy, runtime.Mode);
        var tag = await setup.Tags.AsNoTracking().SingleAsync();
        Assert.Equal(LocalMode.OwnerId, tag.UserId);
        Assert.Equal("synthetic-tag", tag.NormalizedName);
        Assert.NotNull(await setup.UserSettings.AsNoTracking().SingleAsync(x => x.UserId == LocalMode.OwnerId));
    }

    private static InstallationDecision Classify(InstallationObservation observed, InstallationRecord? host = null,
        string? mode = null, string intent = "start", bool network = false) =>
        InstallationStartup.Classify(observed, History, host, Target, mode, intent, network);

    private static InstallationObservation State(string[]? history = null, string[]? tables = null, Guid[]? users = null,
        AccountInstallation? marker = null) =>
        new(history ?? [], (tables ?? []).ToHashSet(StringComparer.Ordinal), users ?? [], marker);

    internal sealed class IsolatedTarget : IAsyncDisposable
    {
        private readonly string _connection;
        private readonly string _containerConnection;
        private readonly string _schema;
        private readonly string _hostDirectory;
        internal string ConnectionString => _connection;
        public string RecordFile => Path.Combine(_hostDirectory, "installation.json");

        private IsolatedTarget(string connection, string containerConnection, string schema, string hostDirectory) =>
            (_connection, _containerConnection, _schema, _hostDirectory) = (connection, containerConnection, schema, hostDirectory);

        public static async Task<IsolatedTarget> CreateAsync()
        {
            var suite = Environment.GetEnvironmentVariable("LINGUA_STUDY_TEST_POSTGRES")!;
            if (new NpgsqlConnectionStringBuilder(suite).Database != "studycheck")
                throw new InvalidOperationException("Use an isolated studycheck database.");
            var schema = "accounttest_" + Guid.NewGuid().ToString("N");
            await using var connection = new NpgsqlConnection(suite);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
            await command.ExecuteNonQueryAsync();
            var own = new NpgsqlConnectionStringBuilder(suite) { SearchPath = $"{schema},public", Pooling = false };
            return new(own.ConnectionString, suite, schema, Directory.CreateTempSubdirectory("lingua-accounttest-").FullName);
        }

        public AppDbContext Context() =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connection).Options);

        // Seed an actual pre-upgrade database without referencing columns that
        // are introduced after PreviousAccountSchema. Production still uses
        // the complete model for the startup and retry under test.
        public AppDbContext PreviousContext() => PreviousContext(_connection);

        internal static AppDbContext PreviousContext(string connection)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection);
            using var seed = new PreviousAccountContext(options.Options);
            return new AppDbContext(options.UseModel(seed.Model).Options);
        }

        private sealed class PreviousAccountContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
        {
            protected override void OnModelCreating(ModelBuilder builder)
            {
                base.OnModelCreating(builder);
                builder.Entity<LinguaReadApi.Models.UserSettings>().Ignore(x => x.DeepLApiKey);
                builder.Entity<LinguaReadApi.Models.AccountBrowserSession>().Ignore(x => x.PersistentOnline);
            }
        }

        public IConfiguration Configuration(string intent, string? mode, string? recordFile = null) =>
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:AccountMode"] = mode,
                ["Auth:LocalMode"] = (mode == null).ToString(),
                ["Auth:DeploymentIntent"] = intent,
                ["Auth:PublicOrigin"] = "http://localhost:5000",
                ["Auth:InstallationRecordPath"] = recordFile ?? RecordFile
            }).Build();

        public async Task StartAsync(IConfiguration configuration, AccountRuntime runtime)
        {
            await using var provider = CreateProvider(configuration);
            await using var scope = provider.CreateAsyncScope();
            await InstallationStartup.StartAsync(scope.ServiceProvider, configuration, runtime, _hostDirectory);
        }

        public async Task InitializePreviousAccountSchemaAsync(string mode)
        {
            var configuration = Configuration("initialize", mode);
            await using var provider = CreateProvider(configuration);
            await using var scope = provider.CreateAsyncScope();
            await InstallationStartup.WithLockAsync(scope.ServiceProvider, configuration, _hostDirectory,
                async (db, _, path, target) =>
                {
                    await db.Database.MigrateAsync(PreviousAccountSchema);
                    DbInitializer.Initialize(scope.ServiceProvider, seedOwner: false);
                    var installationId = Guid.NewGuid();
                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO "AccountInstallations" ("Slot", "Id", "Mode", "Generation", "Ready",
                            "BootstrapClosed", "LearnerAccessEnabled", "RedemptionEnabled", "IssuanceEnabled")
                        VALUES (1, {installationId}, {mode}, {Guid.NewGuid()}, true, false, false, false, false)
                        """);
                    var key = InstallationStartup.ResolveSigningKey(configuration, null, mode)!;
                    InstallationStartup.WriteRecord(path, new InstallationRecord(installationId, target, mode, true,
                        Convert.ToBase64String(key)));
                }, CancellationToken.None);
        }

        private ServiceProvider CreateProvider(IConfiguration configuration) => new ServiceCollection()
            .AddSingleton(configuration)
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(_connection, npgsql => npgsql.EnableRetryOnFailure()))
            .BuildServiceProvider();

        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(_containerConnection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP SCHEMA {_schema} CASCADE", connection);
            await command.ExecuteNonQueryAsync();
            Directory.Delete(_hostDirectory, recursive: true);
        }
    }
}
