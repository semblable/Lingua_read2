using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using static LinguaReadApi.Authorization.AccountLifecycle;

namespace LinguaReadApi.Authorization;

public sealed partial class OnlineAccounts
{
    internal async Task<List<LearnerAccount>> LearnersAsync(HttpContext context)
    {
        await RequireOperatorAsync(context);
        return await (
            from access in db.AccountAccess.AsNoTracking()
            join claim in db.AccountEmailClaims.AsNoTracking() on access.UserId equals claim.HolderId
            where access.Role == AccountAccess.Learner && claim.Purpose == AccountEmailClaim.Verified
            orderby access.DisplayName
            select new LearnerAccount(access.UserId, access.DisplayName, claim.Address, access.Enabled)
        ).ToListAsync(context.RequestAborted);
    }

    internal async Task<List<LearnerInvitation>> InvitationsAsync(HttpContext context)
    {
        await RequireOperatorAsync(context);
        var ct = context.RequestAborted;
        var generation = (await accounts.InstallationAsync(ct)).Generation;
        var now = clock.GetUtcNow();
        return await db.AccountEnrollments.AsNoTracking().Where(x => x.Role == AccountAccess.Learner)
            .OrderByDescending(x => x.ExpiresAt).Select(x => new LearnerInvitation(x.Id, x.Address, x.ExpiresAt,
                x.Activated ? "activated"
                : x.ClosedAt != null ? "canceled"
                : x.ExpiresAt <= now ? "expired"
                : db.AccountGrants.Any(g => g.TargetId == x.Id && g.ClosedAt == null && g.Generation == generation)
                    ? "pending" : "revoked"))
            .ToListAsync(ct);
    }

    internal async Task<LearnerInvitation> InviteAsync(HttpContext context, string? email, Guid? reissue)
    {
        accounts.Throttle(context, "issue-invitation", RequireSession(context).User.Id.ToString("N"), 25, 20);
        var (result, message, enrollmentId, createdDigest, actorId) = await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var actor = await RequireOperatorAsync(context);
            var installation = await accounts.InstallationAsync(ct);
            if (!installation.IssuanceEnabled)
                throw Failure(403, "issuance_paused", "Invitation issuance is paused.");
            var now = clock.GetUtcNow();
            AccountEnrollment enrollment;
            if (reissue.HasValue)
            {
                enrollment = await FindLearnerEnrollmentAsync(reissue.Value, ct);
                if (enrollment.Activated)
                    throw Failure(409, "learner_activated", "The invitation has already been accepted.");
                var address = AccountAddress.Require(enrollment.Address);
                await RevokeGrantsAsync(db, enrollment.Id, now, ct);
                enrollment.Address = address.Value;
                enrollment.AddressKey = address.Key;
                enrollment.ExpiresAt = now.AddHours(72);
                enrollment.ClosedAt = null;
                await ReserveAsync(address, enrollment.Id, AccountEmailClaim.Enrollment, now, enrollment.ExpiresAt, ct,
                    allowPreemptEmailChange: true);
            }
            else
            {
                enrollment = await AddEnrollmentAsync(AccountAccess.Learner, AccountAddress.Require(email), null, now, ct);
            }
            var token = MakeGrant(db, installation, Invite, enrollment.Id, enrollment.AddressKey, enrollment.ExpiresAt);
            Audit(db, actor.Id, enrollment.Id, reissue.HasValue ? "reissue-invitation" : "issue-invitation", now);
            await db.SaveChangesAsync(ct);
            return (new LearnerInvitation(enrollment.Id, enrollment.Address, enrollment.ExpiresAt, "pending"),
                Link(enrollment.Address, "Your LinguaRead invitation", "enroll", token),
                enrollment.Id, DigestOrNull(token)!, actor.Id);
        });
        if (await mail.SendAsync(message, CancellationToken.None)) return result;
        await AtomicAsync(db, async () =>
        {
            var installation = await accounts.InstallationAsync(CancellationToken.None);
            var enrollment = await db.AccountEnrollments.FindAsync([enrollmentId], CancellationToken.None);
            var createdGrant = await db.AccountGrants.FindAsync([createdDigest], CancellationToken.None);
            if (enrollment is not { Activated: false, ClosedAt: null } ||
                createdGrant is not { Consumed: false, ClosedAt: null } ||
                createdGrant.Generation != installation.Generation)
                return false;

            var now = clock.GetUtcNow();
            createdGrant.ClosedAt = now;
            Audit(db, actorId, enrollmentId, reissue.HasValue ? "reissue-invitation" : "issue-invitation", now, "delivery_failed");
            await db.SaveChangesAsync(CancellationToken.None);
            return true;
        });
        throw Failure(503, "mail_unavailable", "Delivery failed. Request a fresh link.");
    }

    internal Task<bool> CancelInvitationAsync(HttpContext context, Guid id) => AtomicAsync(db, async () =>
    {
        var ct = context.RequestAborted;
        var actor = await RequireOperatorAsync(context);
        var enrollment = await FindLearnerEnrollmentAsync(id, ct);
        if (enrollment.Activated)
            throw Failure(409, "learner_activated", "The invitation has already been accepted.");
        var now = clock.GetUtcNow();
        await CloseEnrollmentAsync(db, enrollment, now, ct);
        Audit(db, actor.Id, id, "cancel-invitation", now);
        await db.SaveChangesAsync(ct);
        return true;
    });

    internal Task<bool> SetLearnerEnabledAsync(HttpContext context, Guid id, bool enabled) =>
        AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var actor = await RequireOperatorAsync(context);
            var access = await db.AccountAccess.FindAsync([id], ct);
            var user = await db.Users.FindAsync([id], ct);
            if (access is not { Role: AccountAccess.Learner, Mode: AccountMode.Online } || user == null)
                throw Failure(404, "learner_missing", "The learner was not found.");
            var now = clock.GetUtcNow();
            access.Enabled = enabled;
            await RevokeLearnerAsync(user, now, ct);
            Audit(db, actor.Id, id, enabled ? "reinstate-learner" : "suspend-learner", now);
            await db.SaveChangesAsync(ct);
            return true;
        });

    internal async Task<AccountControls> GetControlsAsync(HttpContext context)
    {
        await RequireOperatorAsync(context);
        return Controls(await accounts.InstallationAsync(context.RequestAborted));
    }

    internal Task<AccountControls> SetControlsAsync(HttpContext context, AccountControls request) =>
        AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var actor = await RequireOperatorAsync(context);
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            if (installation.LearnerAccessEnabled && !request.LearnerAccessEnabled)
            {
                foreach (var user in await (from user in db.Users join access in db.AccountAccess
                    on user.Id equals access.UserId where access.Role == AccountAccess.Learner select user).ToListAsync(ct))
                    await RevokeLearnerAsync(user, now, ct);

                var ids = await db.AccountEnrollments.Where(x => x.Role == AccountAccess.Learner && x.ClosedAt == null)
                    .Select(x => x.Id).ToListAsync(ct);
                foreach (var id in ids) await RevokeGrantsAsync(db, id, now, ct);
            }
            if (installation.IssuanceEnabled != request.IssuanceEnabled)
                Audit(db, actor.Id, null, request.IssuanceEnabled ? "open-invitation-issuance" : "pause-invitation-issuance", now);
            if (installation.RedemptionEnabled != request.RedemptionEnabled)
                Audit(db, actor.Id, null, request.RedemptionEnabled ? "open-invitation-redemption" : "pause-invitation-redemption", now);
            if (installation.LearnerAccessEnabled != request.LearnerAccessEnabled)
                Audit(db, actor.Id, null, request.LearnerAccessEnabled ? "open-learner-access" : "pause-learner-access", now);
            installation.IssuanceEnabled = request.IssuanceEnabled;
            installation.RedemptionEnabled = request.RedemptionEnabled;
            installation.LearnerAccessEnabled = request.LearnerAccessEnabled;
            await db.SaveChangesAsync(ct);
            return Controls(installation);
        });

    private static AccountControls Controls(AccountInstallation installation) =>
        new(installation.IssuanceEnabled, installation.RedemptionEnabled, installation.LearnerAccessEnabled);

    private async Task<User> RequireOperatorAsync(HttpContext context)
    {
        var (user, access) = await accounts.RecheckSessionAsync(context);
        if (access.Role != AccountAccess.Operator)
            throw Failure(403, "capability_unavailable", "This action requires the installation operator.");
        return user;
    }

    private async Task<AccountEnrollment> FindLearnerEnrollmentAsync(Guid id, CancellationToken ct) =>
        await db.AccountEnrollments.SingleOrDefaultAsync(x => x.Id == id && x.Role == AccountAccess.Learner, ct)
        ?? throw Failure(404, "invitation_missing", "The invitation was not found.");

    private async Task RevokeLearnerAsync(User user, DateTimeOffset now, CancellationToken ct)
    {
        await AccountSessions.RevokeAllAsync(db, user, now, ct);
        await RevokeCredentialGrantsAsync(db, user.Id, now, ct);
    }
}
