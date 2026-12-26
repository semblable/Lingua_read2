using System.Net;
using System.Net.Http.Json;
using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [PostgresStudyFact]
    public async Task EmailUpgrade_RetriesInterruptedRekeyAndPreservesOutstandingLinksAcrossRestarts()
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await SetUpPreviousAccountSchemaAsync(target);
        const string oldOperatorAddress = "operator@bücher.example";
        const string operatorAddress = "operator@xn--bcher-kva.example";
        const string oldLearnerAddress = "learner@bücher.example";
        const string learnerAddress = "learner@xn--bcher-kva.example";
        const string oldReplacementAddress = "new@bücher.example";
        const string replacementAddress = "new@xn--bcher-kva.example";
        const string canceledAddress = "returning@bücher.example";
        const string pendingVerificationAddress = "pending@bücher.example";
        var now = DateTimeOffset.UtcNow;
        var deadline = now.AddHours(1);
        Guid operatorId, canceledId;
        string reset, invite, change, expiredProof;
        await using (var db = target.PreviousContext())
        {
            var installation = await db.AccountInstallations.AsNoTracking().Select(x => new AccountInstallation
            {
                Id = x.Id, Generation = x.Generation, Mode = x.Mode
            }).SingleAsync();
            operatorId = AddVerifiedAddress(db, oldOperatorAddress, now);
            var enrollment = AddPreviousEnrollment(db, oldLearnerAddress, deadline);
            var verifying = AddPreviousEnrollment(db, pendingVerificationAddress, deadline);
            var canceled = new AccountEnrollment
            {
                Id = Guid.NewGuid(), Role = AccountAccess.Learner,
                Address = canceledAddress, AddressKey = PreviousEmailKey(canceledAddress),
                ExpiresAt = now.AddHours(-1), ClosedAt = now.AddHours(-2)
            };
            canceledId = canceled.Id;
            db.AccountEnrollments.Add(canceled);
            db.AccountEmailClaims.AddRange(
                new AccountEmailClaim
                {
                    AddressKey = PreviousEmailKey(oldReplacementAddress), Address = oldReplacementAddress,
                    HolderId = operatorId, Purpose = AccountEmailClaim.EmailChange, ExpiresAt = deadline
                },
                new AccountEmailClaim
                {
                    AddressKey = PreviousEmailKey(operatorAddress), Address = operatorAddress,
                    HolderId = Guid.NewGuid(), Purpose = AccountEmailClaim.EmailChange, ExpiresAt = now.AddMinutes(-1)
                });
            reset = OnlineAccounts.MakeGrant(db, installation, OnlineAccounts.ResetPassword, operatorId,
                PreviousEmailKey(oldOperatorAddress), deadline);
            change = OnlineAccounts.MakeGrant(db, installation, OnlineAccounts.VerifyAddress, operatorId,
                PreviousEmailKey(oldReplacementAddress), deadline);
            invite = OnlineAccounts.MakeGrant(db, installation, OnlineAccounts.Invite, enrollment.Id,
                enrollment.AddressKey, deadline);
            expiredProof = OnlineAccounts.MakeGrant(db, installation, OnlineAccounts.VerifyEnrollment, verifying.Id,
                verifying.AddressKey, now.AddMinutes(-1));
            await db.SaveChangesAsync();
        }

        var configuration = target.Configuration("start", AccountMode.Online);
        configuration["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority);
        var hostBefore = await File.ReadAllTextAsync(target.RecordFile);
        await using (var db = target.Context())
        {
            // Rekeying deletes old claims before inserting their replacements in the same transaction.
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION interrupt_email_rekey() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Interrupted before replacing old email claims';
                END $$;
                CREATE TRIGGER interrupt_email_rekey BEFORE INSERT ON "AccountEmailClaims"
                    FOR EACH ROW EXECUTE FUNCTION interrupt_email_rekey();
                """);
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => target.StartAsync(configuration, new AccountRuntime()));
            Assert.Equal("Interrupted before replacing old email claims", Assert.IsType<PostgresException>(failure.InnerException).MessageText);
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
            Assert.Contains(AccountEmailUpgrade.SchemaMigration, applied);
            Assert.Equal(db.Database.GetMigrations(), applied);
            Assert.Equal(0, (await db.AccountInstallations.AsNoTracking().SingleAsync()).EmailNormalizationVersion);
            Assert.Equal(oldOperatorAddress, (await db.Users.AsNoTracking().SingleAsync()).Email);
            Assert.Equal(oldOperatorAddress, (await db.AccountAccess.AsNoTracking().SingleAsync()).DisplayName);
            Assert.Equal(5, await db.AccountEmailClaims.CountAsync());
            Assert.Equal(PreviousEmailKey(oldOperatorAddress), await db.AccountEmailClaims.AsNoTracking()
                .Where(x => x.Purpose == AccountEmailClaim.Verified).Select(x => x.AddressKey).SingleAsync());
            Assert.Equal(PreviousEmailKey(oldLearnerAddress), await db.AccountEnrollments.AsNoTracking()
                .Where(x => x.Address == oldLearnerAddress).Select(x => x.AddressKey).SingleAsync());
            Assert.Equal(4, await db.AccountGrants.CountAsync(x => x.ClosedAt == null && !x.Consumed));
            Assert.Equal(hostBefore, await File.ReadAllTextAsync(target.RecordFile));
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER interrupt_email_rekey ON "AccountEmailClaims";
                DROP FUNCTION interrupt_email_rekey();
                """);
        }
        await target.StartAsync(configuration, new AccountRuntime());
        await target.StartAsync(configuration, new AccountRuntime());
        Assert.Equal(hostBefore, await File.ReadAllTextAsync(target.RecordFile));

        using (var fixture = new Fixture(AccountMode.Online, target.ConnectionString,
            existing: InstallationStartup.ReadRecord(target.RecordFile)))
        {
            fixture.Clock.SetUtcNow(now > fixture.Clock.GetUtcNow() ? now : fixture.Clock.GetUtcNow());
            using var browser = fixture.Client();
            var signedIn = await Login(browser, oldOperatorAddress, Password);
            Assert.Equal(operatorId, signedIn.Status.UserId);
            Assert.Equal(operatorId, (await Login(browser, operatorAddress, Password)).Status.UserId);

            var preview = await Send(browser, HttpMethod.Post, "/api/auth/online/preview",
                new { token = change, purpose = "verify-email" });
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            Assert.Equal(replacementAddress, (await preview.Content.ReadFromJsonAsync<AccountGrantPreview>())?.Email);

            var reissued = await Send(browser, HttpMethod.Post, $"/api/accounts/invites/{canceledId:D}/reissue", session: signedIn);
            Assert.Equal(HttpStatusCode.OK, reissued.StatusCode);
            await fixture.Mail.TokenAsync("returning@xn--bcher-kva.example", "enroll");

            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/enroll",
                new { token = invite })).StatusCode);
            var proof = await fixture.Mail.TokenAsync(learnerAddress, "verify");
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
                new { token = proof, password = Password })).StatusCode);
            var learnerSignedIn = await Login(browser, oldLearnerAddress, Password);
            Assert.Equal(HttpStatusCode.Forbidden, (await Send(browser, HttpMethod.Get, "/api/accounts/learners", session: learnerSignedIn)).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/resend",
                new { token = expiredProof })).StatusCode);
            var renewed = await fixture.Mail.TokenAsync("pending@xn--bcher-kva.example", "verify");
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify",
                new { token = renewed, password = Password })).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/reset-password",
                new { token = reset, password = Replacement })).StatusCode);
            var afterReset = await Login(browser, oldOperatorAddress, Replacement);
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/change-email",
                new { email = oldReplacementAddress, currentPassword = Replacement }, session: afterReset)).StatusCode);
            var statusJson = await (await Send(browser, HttpMethod.Get, "/api/auth/status")).Content.ReadAsStringAsync();
            Assert.DoesNotContain(oldReplacementAddress, statusJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(replacementAddress, statusJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(pendingVerificationAddress, statusJson, StringComparison.OrdinalIgnoreCase);
            var verifyChange = await fixture.Mail.TokenAsync(replacementAddress, "verify-email");
            Assert.Equal(HttpStatusCode.NoContent, (await Send(browser, HttpMethod.Post, "/api/auth/online/verify-email",
                new { token = verifyChange })).StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, (await Send(browser, HttpMethod.Post, "/api/auth/online/forgot-password",
                new { email = replacementAddress })).StatusCode);
            await fixture.Mail.TokenAsync(replacementAddress, "reset-password");
        }

        await target.StartAsync(configuration, new AccountRuntime());
        await using var check = target.Context();
        Assert.Equal(AccountEmailUpgrade.CurrentVersion, (await check.AccountInstallations.SingleAsync()).EmailNormalizationVersion);
        Assert.Equal(replacementAddress, (await check.Users.FindAsync(operatorId))?.Email);
        Assert.Equal(3, await check.AccountEmailClaims.CountAsync(x => x.Purpose == AccountEmailClaim.Verified));
    }

    [PostgresStudyFact]
    public Task EmailUpgrade_RejectsCanonicalCollisionBeforeWrites() =>
        AssertEmailUpgradeRejectedAsync("operator@bücher.example", "operator@xn--bcher-kva.example", "Canonical address collision");

    [PostgresStudyFact]
    public Task EmailUpgrade_RejectsUnsupportedAddressBeforeWrites() =>
        AssertEmailUpgradeRejectedAsync("jósé@example.test", null, "Unsupported address");

    private static async Task AssertEmailUpgradeRejectedAsync(string email, string? pending, string expected)
    {
        await using var target = await InstallationStartupTests.IsolatedTarget.CreateAsync();
        await SetUpPreviousAccountSchemaAsync(target);
        await using var db = target.PreviousContext();
        var now = DateTimeOffset.UtcNow;
        var accountId = AddVerifiedAddress(db, email, now);
        var pendingId = pending == null ? (Guid?)null : AddPreviousEnrollment(db, pending, now.AddHours(1)).Id;
        await db.SaveChangesAsync();
        var history = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var host = await File.ReadAllTextAsync(target.RecordFile);
        var config = target.Configuration("start", AccountMode.Online);
        config["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => target.StartAsync(config, new AccountRuntime()));
        Assert.Contains(expected, error.Message);
        Assert.Contains(accountId.ToString("D"), error.Message);
        Assert.DoesNotContain(email, error.Message);
        if (pending != null) Assert.DoesNotContain(pending, error.Message);
        if (pendingId is { } id) Assert.Contains(id.ToString("D"), error.Message);
        Assert.Equal(history, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(host, await File.ReadAllTextAsync(target.RecordFile));
        Assert.Equal(PreviousEmailKey(email), (await db.Users.AsNoTracking().SingleAsync()).NormalizedEmail);
        Assert.Equal(pending == null ? 1 : 2, await db.AccountEmailClaims.CountAsync());
    }

    private static async Task SetUpPreviousAccountSchemaAsync(InstallationStartupTests.IsolatedTarget target)
    {
        await target.InitializePreviousAccountSchemaAsync(AccountMode.Online);
        await using var context = target.Context();
        await context.Database.ExecuteSqlRawAsync("""
            UPDATE "AccountInstallations"
            SET "BootstrapClosed" = true, "LearnerAccessEnabled" = true,
                "RedemptionEnabled" = true, "IssuanceEnabled" = true
            """);
    }

    private static Guid AddVerifiedAddress(AppDbContext db, string email, DateTimeOffset now)
    {
        var user = AccountLifecycle.NewUser();
        user.Email = email;
        user.NormalizedEmail = PreviousEmailKey(email);
        user.EmailConfirmed = true;
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, Password);
        db.Users.Add(user);
        db.AccountAccess.Add(new AccountAccess
        {
            UserId = user.Id, Mode = AccountMode.Online, Role = AccountAccess.Operator,
            Enabled = true, DisplayName = email
        });
        db.AccountEmailClaims.Add(new AccountEmailClaim
        {
            AddressKey = user.NormalizedEmail, Address = email, HolderId = user.Id, Purpose = AccountEmailClaim.Verified
        });
        db.UserSettings.Add(ManualStudySettings.Create(user.Id, now));
        return user.Id;
    }

    private static AccountEnrollment AddPreviousEnrollment(AppDbContext db, string email, DateTimeOffset deadline)
    {
        var enrollment = new AccountEnrollment
        {
            Id = Guid.NewGuid(), Role = AccountAccess.Learner, Address = email,
            AddressKey = PreviousEmailKey(email), ExpiresAt = deadline
        };
        db.AccountEnrollments.Add(enrollment);
        db.AccountEmailClaims.Add(new AccountEmailClaim
        {
            AddressKey = enrollment.AddressKey, Address = email, HolderId = enrollment.Id,
            Purpose = AccountEmailClaim.Enrollment, ExpiresAt = deadline
        });
        return enrollment;
    }

    private static string PreviousEmailKey(string address) => address.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
}
