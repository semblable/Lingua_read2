using System.Text;
using LinguaReadApi.Authorization;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Data;

internal static class AccountEmailUpgrade
{
    internal const int CurrentVersion = 1;
    internal const string SchemaMigration = "20261213202634_UpgradeAccountKeysAndTags";

    private sealed record ClaimUpdate(AccountEmailClaim Claim, AccountAddress Address);
    private sealed record Plan(List<AccountEmailClaim> ExpiredClaims, Dictionary<string, ClaimUpdate> Claims,
        List<AccountEnrollment> Enrollments, List<AccountGrant> Grants);

    internal static bool IsRequired(AccountInstallation marker) => marker.Mode == AccountMode.Online &&
        (marker.EmailNormalizationVersion switch
        {
            0 => true,
            CurrentVersion => false,
            _ => throw new InvalidOperationException("The saved online email normalization version is unsupported.")
        });

    internal static async Task PreflightAsync(AppDbContext db, AccountInstallation marker,
        DateTimeOffset now, CancellationToken ct)
    {
        if (!IsRequired(marker)) return;
        await InstallationStartup.VerifyReadyAsync(db, marker, ct, requireCanonicalEmail: false);
        await ReadPlanAsync(db, marker.Generation, now, ct);
    }

    internal static Task ApplyAsync(AppDbContext db, Guid installationId, DateTimeOffset now, CancellationToken ct) =>
        AccountLifecycle.AtomicAsync(db, async () =>
        {
            var marker = await db.AccountInstallations.SingleAsync(x => x.Id == installationId, ct);
            if (!IsRequired(marker)) return true;
            await InstallationStartup.VerifyReadyAsync(db, marker, ct, requireCanonicalEmail: false);
            var plan = await ReadPlanAsync(db, marker.Generation, now, ct);

            var rekeyed = plan.Claims.Values.Where(x => x.Claim.AddressKey != x.Address.Key).ToList();
            db.AccountEmailClaims.RemoveRange(plan.ExpiredClaims.Concat(rekeyed.Select(x => x.Claim)));
            // The address is the PK. Delete old keys first to free both the PK and
            // the holder/purpose unique index before replacing the affected rows.
            await db.SaveChangesAsync(ct);

            foreach (var update in plan.Claims.Values)
            {
                var (claim, address) = update;
                if (claim.AddressKey == address.Key && claim.Address == address.Value) continue;
                if (claim.AddressKey != address.Key)
                {
                    db.AccountEmailClaims.Add(new AccountEmailClaim
                    {
                        AddressKey = address.Key, Address = address.Value,
                        HolderId = claim.HolderId, Purpose = claim.Purpose, ExpiresAt = claim.ExpiresAt
                    });
                }
                else
                {
                    db.AccountEmailClaims.Attach(claim);
                    claim.Address = address.Value;
                }

                if (claim.Purpose != AccountEmailClaim.Verified) continue;
                var user = await db.Users.SingleAsync(x => x.Id == claim.HolderId, ct);
                var access = await db.AccountAccess.SingleAsync(x => x.UserId == user.Id, ct);
                user.Email = address.Value;
                user.NormalizedEmail = address.Key;
                access.DisplayName = address.Value;
            }

            foreach (var enrollment in plan.Enrollments)
            {
                var address = plan.Claims[enrollment.AddressKey].Address;
                db.AccountEnrollments.Attach(enrollment);
                enrollment.Address = address.Value;
                enrollment.AddressKey = address.Key;
            }

            foreach (var grant in plan.Grants)
            {
                var enrollmentGrant = grant.Purpose is OnlineAccounts.Invite or OnlineAccounts.VerifyEnrollment;
                var purpose = grant.Purpose switch
                {
                    OnlineAccounts.ResetPassword => AccountEmailClaim.Verified,
                    OnlineAccounts.VerifyAddress => AccountEmailClaim.EmailChange,
                    _ when enrollmentGrant => AccountEmailClaim.Enrollment,
                    _ => null
                };
                db.AccountGrants.Attach(grant);
                if (plan.Claims.TryGetValue(grant.AddressKey!, out var update) &&
                    update.Claim.HolderId == grant.TargetId && update.Claim.Purpose == purpose)
                    grant.AddressKey = update.Address.Key;
                else
                    grant.ClosedAt = now;
            }

            marker.EmailNormalizationVersion = CurrentVersion;
            await db.SaveChangesAsync(ct);
            await InstallationStartup.VerifyReadyAsync(db, marker, ct);
            return true;
        });

    private static async Task<Plan> ReadPlanAsync(AppDbContext db, Guid generation,
        DateTimeOffset now, CancellationToken ct)
    {
        var claims = await db.AccountEmailClaims.AsNoTracking().ToListAsync(ct);
        var expired = claims.Where(x => x.ExpiresAt <= now).ToList();
        var active = new Dictionary<string, ClaimUpdate>(StringComparer.Ordinal);
        var destinations = new Dictionary<string, AccountEmailClaim>(StringComparer.Ordinal);
        foreach (var claim in claims.Except(expired).OrderBy(x => x.HolderId).ThenBy(x => x.Purpose, StringComparer.Ordinal))
        {
            var address = AccountAddress.TryNormalize(claim.Address);
            if (address == null)
                throw UpgradeError($"Unsupported address for {Describe(claim)}.");
            // A previous release can already have written canonical keys for some rows.
            if (claim.AddressKey != address.Key &&
                claim.AddressKey != claim.Address.Normalize(NormalizationForm.FormKC).ToUpperInvariant())
                throw UpgradeError($"Inconsistent stored address key for {Describe(claim)}.");
            if (!destinations.TryAdd(address.Key, claim))
                throw UpgradeError($"Canonical address collision between {Describe(destinations[address.Key])} and {Describe(claim)}.");
            active.Add(claim.AddressKey, new(claim, address));
        }

        var enrollments = await db.AccountEnrollments.AsNoTracking()
            .Where(x => x.ClosedAt == null && x.ExpiresAt > now).ToListAsync(ct);
        foreach (var enrollment in enrollments)
        {
            if (!active.TryGetValue(enrollment.AddressKey, out var update) ||
                update.Claim.Purpose != AccountEmailClaim.Enrollment || update.Claim.HolderId != enrollment.Id ||
                update.Claim.Address != enrollment.Address || update.Claim.ExpiresAt != enrollment.ExpiresAt)
                throw UpgradeError($"Inconsistent reservation for enrollment {enrollment.Id:D}.");
        }

        var grants = await db.AccountGrants.AsNoTracking().Where(x => x.Generation == generation &&
            x.ClosedAt == null && !x.Consumed && x.AddressKey != null &&
            (x.ExpiresAt > now || x.Purpose == OnlineAccounts.VerifyEnrollment)).ToListAsync(ct);
        return new(expired, active, enrollments, grants);
    }

    private static string Describe(AccountEmailClaim claim) => $"{claim.Purpose} holder {claim.HolderId:D}";

    private static InvalidOperationException UpgradeError(string reason) => new(
        $"Online email normalization upgrade stopped. {reason} " +
        "Resolve the affected verified address or pending reservation on the previous compatible release, then retry with a matching checkpoint.");
}
