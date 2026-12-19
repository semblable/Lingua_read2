using System.Security.Cryptography;
using System.Text;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using static LinguaReadApi.Authorization.AccountLifecycle;

namespace LinguaReadApi.Authorization;

public sealed record AccountGrantRequest(string Token);
public sealed record AccountGrantPreviewRequest(string Purpose, string Token);
public sealed record AccountGrantPreview(string Email);
public sealed record AccountBootstrapRequest(string Token, string Email);
public sealed record AccountGrantPasswordRequest(string Token, string Password);
public sealed record AccountEmailRequest(string Email);
public sealed record AccountChangeEmailRequest(string Email, string CurrentPassword);
public sealed record AccountControls(bool IssuanceEnabled, bool RedemptionEnabled, bool LearnerAccessEnabled);
public sealed record LearnerAccount(Guid Id, string DisplayName, string Email, bool Enabled);
public sealed record LearnerInvitation(Guid Id, string Email, DateTimeOffset ExpiresAt, string State);

public sealed partial class OnlineAccounts(AppDbContext db, AccountRuntime runtime, AccountLifecycle accounts,
    IPasswordHasher<User> hasher, IAccountMail mail, RecoveryMailQueue recoveryMail, TimeProvider clock)
{
    internal const string Bootstrap = "bootstrap";
    internal const string RecoverOperator = "operator-recovery";
    internal const string Invite = "invite";
    internal const string VerifyEnrollment = "verify-enrollment";
    internal const string ResetPassword = "password-reset";
    internal const string VerifyAddress = "verify-address";

    internal async Task BootstrapAsync(HttpContext context, AccountBootstrapRequest request)
    {
        accounts.Throttle(context, "bootstrap", null, 8, 8);
        var address = AccountAddress.Require(request.Email);
        var (message, enrollmentId, grantDigest, verifyDigest) = await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            var grant = await ReadGrantAsync(request.Token, installation, now, ct);
            if (grant.TargetId != installation.Id ||
                grant.Purpose != (installation.BootstrapClosed ? RecoverOperator : Bootstrap))
                throw InvalidGrant();

            var open = await db.AccountEnrollments.SingleOrDefaultAsync(x =>
                x.Role == AccountAccess.Operator && x.ClosedAt == null, ct);
            if (open != null)
            {
                if (open.ExpiresAt > now) throw Failure(409, "operator_pending", "Operator enrollment is already pending.");
                await CloseEnrollmentAsync(db, open, now, ct);
                await db.SaveChangesAsync(ct);
            }
            var operatorUserId = await db.AccountAccess.Where(x => x.Role == AccountAccess.Operator)
                .Select(x => (Guid?)x.UserId).SingleOrDefaultAsync(ct);
            var enrollment = await AddEnrollmentAsync(AccountAccess.Operator, address, operatorUserId, now, ct);
            Consume(grant, now);
            var token = MakeGrant(db, installation, VerifyEnrollment, enrollment.Id, enrollment.AddressKey,
                VerificationExpiry(enrollment, now));
            Audit(db, null, enrollment.Id, "start-operator-enrollment", now);
            await db.SaveChangesAsync(ct);
            return (Link(address.Value, "Confirm your LinguaRead email address", "verify", token),
                enrollment.Id, grant.Digest, DigestOrNull(token)!);
        });
        await DeliverOrCompensateAsync(message, enrollmentId, grantDigest, verifyDigest,
            closeEnrollment: true, reopenConsumed: true);
    }

    internal async Task BeginInvitationAsync(HttpContext context, string token)
    {
        accounts.Throttle(context, "start-invitation", null, 10, 10);
        var (message, enrollmentId, inviteDigest, verifyDigest) = await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            CheckRedemption(installation);
            var grant = await ReadGrantAsync(token, installation, now, ct, Invite);
            var enrollment = await EnrollmentForGrantAsync(grant, now, ct);
            Consume(grant, now);
            var proof = MakeGrant(db, installation, VerifyEnrollment, enrollment.Id, enrollment.AddressKey,
                VerificationExpiry(enrollment, now));
            Audit(db, null, enrollment.Id, "start-learner-enrollment", now);
            await db.SaveChangesAsync(ct);
            return (Link(enrollment.Address, "Confirm your LinguaRead email address", "verify", proof),
                enrollment.Id, grant.Digest, DigestOrNull(proof)!);
        });
        await DeliverOrCompensateAsync(message, enrollmentId, inviteDigest, verifyDigest,
            closeEnrollment: false, reopenConsumed: true);
    }

    internal async Task ResendAsync(HttpContext context, string token)
    {
        accounts.Throttle(context, "resend-verification", DigestOrNull(token), 8, 3);
        var (message, enrollmentId, previousDigest, replacementDigest) = await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            // The verification link can prove which pending invitation to
            // resend after its short deadline, up to the enrollment deadline.
            var grant = await ReadGrantAsync(token, installation, now, ct, VerifyEnrollment, allowExpired: true);
            var enrollment = await EnrollmentForGrantAsync(grant, now, ct);
            if (enrollment.Role == AccountAccess.Learner) CheckRedemption(installation);
            await RevokeGrantsAsync(db, enrollment.Id, now, ct, VerifyEnrollment);
            var replacement = MakeGrant(db, installation, VerifyEnrollment, enrollment.Id, enrollment.AddressKey,
                VerificationExpiry(enrollment, now));
            Audit(db, null, enrollment.Id, "resend-verification", now);
            await db.SaveChangesAsync(ct);
            return (Link(enrollment.Address, "Confirm your LinguaRead email address", "verify", replacement),
                enrollment.Id, grant.Digest, DigestOrNull(replacement)!);
        });
        await DeliverOrCompensateAsync(message, enrollmentId, previousDigest, replacementDigest,
            closeEnrollment: false, reopenConsumed: false);
    }

    internal async Task ConfirmEnrollmentAsync(HttpContext context, AccountGrantPasswordRequest request)
    {
        accounts.Throttle(context, "confirm-enrollment", DigestOrNull(request.Token), 12, 6);
        var password = ValidatePassword(request.Password);
        var ct = context.RequestAborted;
        var observedInstallation = await accounts.InstallationAsync(ct);
        var (_, pending, _) = await EnrollmentForConfirmationAsync(request.Token, observedInstallation, clock.GetUtcNow(), ct);
        var candidate = pending.ExistingUserId is { } pendingUserId
            ? await db.Users.FindAsync([pendingUserId], ct) ?? throw InvalidGrant()
            : NewUser();
        var passwordHash = hasher.HashPassword(candidate, password);

        await AtomicAsync(db, async () =>
        {
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            var (grant, enrollment, claim) = await EnrollmentForConfirmationAsync(request.Token, installation, now, ct);

            User user;
            AccountAccess access;
            if (enrollment.ExistingUserId is { } existingId)
            {
                user = await db.Users.FindAsync([existingId], ct) ?? throw InvalidGrant();
                access = await db.AccountAccess.FindAsync([existingId], ct) ?? throw InvalidGrant();
                if (access.Role != AccountAccess.Operator || access.Mode != AccountMode.Online || access.Enabled)
                    throw InvalidGrant();
                await AccountSessions.RevokeAllAsync(db, user, now, ct);
                await RevokeGrantsAsync(db, user.Id, now, ct);
                await RemoveUserClaimsAsync(db, user.Id, ct);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                if (enrollment.Role == AccountAccess.Operator && installation.BootstrapClosed)
                    throw InvalidGrant();
                user = candidate;
                access = new AccountAccess
                {
                    UserId = user.Id, Mode = AccountMode.Online, Role = enrollment.Role,
                    DisplayName = enrollment.Address
                };
                db.Users.Add(user);
                db.AccountAccess.Add(access);
                db.UserSettings.Add(ManualStudySettings.Create(user.Id, now));
            }

            user.Email = enrollment.Address;
            user.NormalizedEmail = enrollment.AddressKey;
            user.EmailConfirmed = true;
            access.DisplayName = enrollment.Address;
            access.Enabled = true;
            SetPasswordHash(user, passwordHash);
            enrollment.Activated = true;
            enrollment.ClosedAt = now;
            enrollment.ExistingUserId = user.Id;
            Consume(grant, now);
            await RevokeGrantsAsync(db, enrollment.Id, now, ct);
            claim.Purpose = AccountEmailClaim.Verified;
            claim.HolderId = user.Id;
            claim.ExpiresAt = null;
            if (access.Role == AccountAccess.Operator) installation.BootstrapClosed = true;
            Audit(db, user.Id, user.Id, "activate-account", now);
            await db.SaveChangesAsync(ct);
            return true;
        });
    }

    private async Task<(AccountGrant Grant, AccountEnrollment Enrollment, AccountEmailClaim Claim)>
        EnrollmentForConfirmationAsync(string token, AccountInstallation installation, DateTimeOffset now, CancellationToken ct)
    {
        var grant = await ReadGrantAsync(token, installation, now, ct, VerifyEnrollment);
        var enrollment = await EnrollmentForGrantAsync(grant, now, ct);
        if (enrollment.Role == AccountAccess.Learner) CheckRedemption(installation);
        var claim = await db.AccountEmailClaims.FindAsync([enrollment.AddressKey], ct);
        if (claim?.Purpose != AccountEmailClaim.Enrollment || claim.HolderId != enrollment.Id ||
            claim.ExpiresAt <= now || claim.Address != enrollment.Address ||
            AccountAddress.TryNormalize(enrollment.Address) is not { } address ||
            address.Key != enrollment.AddressKey || address.Value != enrollment.Address)
            throw InvalidGrant();
        return (grant, enrollment, claim);
    }

    internal async Task<AccountGrantPreview> PreviewAsync(HttpContext context, AccountGrantPreviewRequest request)
    {
        accounts.Throttle(context, "preview-grant", DigestOrNull(request.Token), 30, 12);
        var ct = context.RequestAborted;
        var installation = await accounts.InstallationAsync(ct);
        var now = clock.GetUtcNow();
        var purpose = request.Purpose switch
        {
            "enroll" => Invite,
            "verify" => VerifyEnrollment,
            "reset-password" => ResetPassword,
            "verify-email" => VerifyAddress,
            _ => throw InvalidGrant()
        };
        var grant = await ReadGrantAsync(request.Token, installation, now, ct, purpose);
        if (purpose is Invite or VerifyEnrollment)
        {
            var enrollment = await EnrollmentForGrantAsync(grant, now, ct);
            if (enrollment.Role == AccountAccess.Learner) CheckRedemption(installation);
            return new(enrollment.Address);
        }
        var (_, claim) = await UserForGrantAsync(grant, installation, now, ct);
        return new(claim.Address);
    }

    internal async Task RequestPasswordResetAsync(HttpContext context, string? email)
    {
        var address = AccountAddress.TryNormalize(email);
        accounts.Throttle(context, "forgot-password", address?.Key, 10, 4);
        var started = clock.GetTimestamp();
        var output = await AtomicAsync<(AccountMessage Message, Guid HolderId, string Digest, DateTimeOffset ExpiresAt)?>(db, async () =>
        {
            var ct = context.RequestAborted;
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            if (address == null) return null;
            var claim = await db.AccountEmailClaims.FindAsync([address.Key], ct);
            if (claim?.Purpose != AccountEmailClaim.Verified) return null;
            var access = await db.AccountAccess.FindAsync([claim.HolderId], ct);
            if (!Eligible(access, installation)) return null;
            await RevokeGrantsAsync(db, claim.HolderId, now, ct, ResetPassword);
            var expiresAt = now.AddMinutes(30);
            var token = MakeGrant(db, installation, ResetPassword, claim.HolderId, address.Key, expiresAt);
            Audit(db, null, claim.HolderId, "request-password-reset", now);
            await db.SaveChangesAsync(ct);
            return (Link(claim.Address, "Reset your LinguaRead password", "reset-password", token),
                claim.HolderId, DigestOrNull(token)!, expiresAt);
        });

        if (output is { } queued) recoveryMail.EnqueueReset(queued.HolderId, queued.Message, queued.Digest, queued.ExpiresAt);
        var delay = TimeSpan.FromMilliseconds(250) - clock.GetElapsedTime(started);
        if (delay > TimeSpan.Zero) await Task.Delay(delay, context.RequestAborted);
    }

    internal async Task<bool> IsResetDeliveryCurrentAsync(string digest, string recipient, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var state = await (from installation in db.AccountInstallations.AsNoTracking()
            join grant in db.AccountGrants.AsNoTracking() on installation.Generation equals grant.Generation
            join claim in db.AccountEmailClaims.AsNoTracking() on grant.AddressKey equals claim.AddressKey
            join user in db.Users.AsNoTracking() on grant.TargetId equals user.Id
            join access in db.AccountAccess.AsNoTracking() on user.Id equals access.UserId
            where installation.Id == runtime.InstallationId && installation.Mode == AccountMode.Online &&
                installation.Ready && grant.Digest == digest && grant.Purpose == ResetPassword &&
                grant.ClosedAt == null && !grant.Consumed && grant.ExpiresAt > now &&
                claim.Purpose == AccountEmailClaim.Verified && claim.HolderId == user.Id &&
                claim.Address == recipient && user.EmailConfirmed && user.NormalizedEmail == claim.AddressKey
            select new { Installation = installation, Access = access }).SingleOrDefaultAsync(ct);
        return state != null && Eligible(state.Access, state.Installation);
    }

    internal async Task ResetPasswordAsync(HttpContext context, AccountGrantPasswordRequest request)
    {
        accounts.Throttle(context, "reset-password", DigestOrNull(request.Token), 12, 6);
        var password = ValidatePassword(request.Password);
        var ct = context.RequestAborted;
        var observedInstallation = await accounts.InstallationAsync(ct);
        var observedAt = clock.GetUtcNow();
        var observedGrant = await ReadGrantAsync(request.Token, observedInstallation, observedAt, ct, ResetPassword);
        var (candidate, _) = await UserForGrantAsync(observedGrant, observedInstallation, observedAt, ct);
        var passwordHash = hasher.HashPassword(candidate, password);

        var recipient = await AtomicAsync(db, async () =>
        {
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            var grant = await ReadGrantAsync(request.Token, installation, now, ct, ResetPassword);
            var (user, claim) = await UserForGrantAsync(grant, installation, now, ct);
            SetPasswordHash(user, passwordHash);
            Consume(grant, now);
            await AccountSessions.RevokeAllAsync(db, user, now, ct);
            await RevokeCredentialGrantsAsync(db, user.Id, now, ct);
            Audit(db, user.Id, user.Id, "reset-password", now);
            await db.SaveChangesAsync(ct);
            return claim.Address;
        });
        recoveryMail.Enqueue(new(recipient, "LinguaRead password changed", "Your LinguaRead password was reset."));
    }

    internal async Task StartEmailChangeAsync(HttpContext context, AccountChangeEmailRequest request)
    {
        var address = AccountAddress.Require(request.Email);
        var initiatingUser = RequireSession(context).User;
        accounts.Throttle(context, "start-email-change", initiatingUser.Id.ToString("N"), 10, 4);
        accounts.VerifyCurrentPassword(initiatingUser, request.CurrentPassword);
        var started = clock.GetTimestamp();
        var (output, userId, addressKey, createdDigest) = await AtomicAsync<(AccountMessage? Message, Guid UserId, string AddressKey, string CreatedDigest)>(db, async () =>
        {
            var ct = context.RequestAborted;
            var (user, _) = await accounts.RecheckSessionAsync(context);
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            // Always supersede the caller's prior pending email change and VerifyAddress grants
            // before checking target availability, closing the preview-token oracle.
            var previous = await db.AccountEmailClaims.SingleOrDefaultAsync(x =>
                x.HolderId == user.Id && x.Purpose == AccountEmailClaim.EmailChange, ct);
            if (previous != null && previous.AddressKey != address.Key)
            {
                db.AccountEmailClaims.Remove(previous);
                await db.SaveChangesAsync(ct);
            }
            await RevokeGrantsAsync(db, user.Id, now, ct, VerifyAddress);
            var existing = await db.AccountEmailClaims.FindAsync([address.Key], ct);
            if (existing != null && (existing.HolderId != user.Id || existing.Purpose != AccountEmailClaim.EmailChange) &&
                (existing.ExpiresAt == null || existing.ExpiresAt > now))
            {
                // Avoid disclosing whether another account or pending invite holds the target address.
                Audit(db, user.Id, user.Id, "request-email-change", now, "unavailable");
                await db.SaveChangesAsync(ct);
                return (null, user.Id, address.Key, "");
            }
            var expires = now.AddHours(1);
            await ReserveAsync(address, user.Id, AccountEmailClaim.EmailChange, now, expires, ct);
            var token = MakeGrant(db, installation, VerifyAddress, user.Id, address.Key, expires);
            Audit(db, user.Id, user.Id, "request-email-change", now);
            await db.SaveChangesAsync(ct);
            return (Link(address.Value, "Confirm your new LinguaRead email address", "verify-email", token),
                user.Id, address.Key, DigestOrNull(token)!);
        });
        if (output == null)
        {
            var delay = TimeSpan.FromMilliseconds(250) - clock.GetElapsedTime(started);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, context.RequestAborted);
            return;
        }
        if (await mail.SendAsync(output, CancellationToken.None)) return;
        await AtomicAsync(db, async () =>
        {
            var installation = await accounts.InstallationAsync(CancellationToken.None);
            var createdGrant = await db.AccountGrants.FindAsync([createdDigest], CancellationToken.None);
            if (createdGrant is not { Consumed: false, ClosedAt: null } ||
                createdGrant.Generation != installation.Generation)
                return false;

            var now = clock.GetUtcNow();
            createdGrant.ClosedAt = now;
            var claim = await db.AccountEmailClaims.FindAsync([addressKey], CancellationToken.None);
            if (claim is { Purpose: AccountEmailClaim.EmailChange } && claim.HolderId == userId)
                db.AccountEmailClaims.Remove(claim);
            Audit(db, userId, userId, "request-email-change", now, "delivery_failed");
            await db.SaveChangesAsync(CancellationToken.None);
            return true;
        });
        throw Failure(503, "mail_unavailable", "Delivery failed. Request a fresh link.");
    }

    internal async Task ConfirmEmailChangeAsync(HttpContext context, string token)
    {
        accounts.Throttle(context, "confirm-email-change", DigestOrNull(token), 12, 6);
        var oldAddress = await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var installation = await accounts.InstallationAsync(ct);
            var now = clock.GetUtcNow();
            var grant = await ReadGrantAsync(token, installation, now, ct, VerifyAddress);
            var (user, nextClaim) = await UserForGrantAsync(grant, installation, now, ct);
            var oldClaim = await db.AccountEmailClaims.SingleOrDefaultAsync(x =>
                x.HolderId == user.Id && x.Purpose == AccountEmailClaim.Verified && x.AddressKey == user.NormalizedEmail, ct)
                ?? throw InvalidGrant();
            db.AccountEmailClaims.Remove(oldClaim);
            await db.SaveChangesAsync(ct);
            var access = await db.AccountAccess.FindAsync([user.Id], ct) ?? throw InvalidGrant();
            user.Email = nextClaim.Address;
            user.NormalizedEmail = nextClaim.AddressKey;
            access.DisplayName = nextClaim.Address;
            nextClaim.Purpose = AccountEmailClaim.Verified;
            nextClaim.ExpiresAt = null;
            Consume(grant, now);
            await RevokeGrantsAsync(db, user.Id, now, ct);
            await AccountSessions.RevokeAllAsync(db, user, now, ct);
            Audit(db, user.Id, user.Id, "confirm-email-change", now);
            await db.SaveChangesAsync(ct);
            return oldClaim.Address;
        });
        recoveryMail.Enqueue(new(oldAddress, "LinguaRead email address changed", "The address for your LinguaRead account was changed."));
    }

    private async Task<(User User, AccountEmailClaim Claim)> UserForGrantAsync(AccountGrant grant,
        AccountInstallation installation, DateTimeOffset now, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([grant.TargetId], ct);
        var access = await db.AccountAccess.FindAsync([grant.TargetId], ct);
        var claim = grant.AddressKey == null ? null : await db.AccountEmailClaims.FindAsync([grant.AddressKey], ct);
        if (user == null || !user.EmailConfirmed || !Eligible(access, installation) || claim == null ||
            claim.HolderId != user.Id || (grant.Purpose == ResetPassword
                ? claim.Purpose != AccountEmailClaim.Verified || user.NormalizedEmail != claim.AddressKey
                : claim.Purpose != AccountEmailClaim.EmailChange || claim.ExpiresAt <= now))
            throw InvalidGrant();
        return (user, claim);
    }

    private async Task<AccountEnrollment> EnrollmentForGrantAsync(AccountGrant grant, DateTimeOffset now, CancellationToken ct)
    {
        var enrollment = await db.AccountEnrollments.FindAsync([grant.TargetId], ct);
        if (enrollment == null || enrollment.ClosedAt.HasValue || enrollment.ExpiresAt <= now ||
            enrollment.AddressKey != grant.AddressKey)
            throw InvalidGrant();
        return enrollment;
    }

    private async Task<AccountGrant> ReadGrantAsync(string? token, AccountInstallation installation,
        DateTimeOffset now, CancellationToken ct, string? purpose = null, bool allowExpired = false)
    {
        var digest = DigestOrNull(token);
        var grant = digest == null ? null : await db.AccountGrants.FindAsync([digest], ct);
        if (grant == null || grant.ClosedAt.HasValue || grant.Generation != installation.Generation ||
            !allowExpired && grant.ExpiresAt <= now || purpose != null && grant.Purpose != purpose)
            throw InvalidGrant();
        return grant;
    }

    private async Task<AccountEnrollment> AddEnrollmentAsync(string role,
        AccountAddress address, Guid? target, DateTimeOffset now, CancellationToken ct)
    {
        var enrollment = new AccountEnrollment
        {
            Id = Guid.NewGuid(), ExistingUserId = target, Role = role, Address = address.Value,
            AddressKey = address.Key, ExpiresAt = now.AddHours(72)
        };
        await ReserveAsync(address, enrollment.Id, AccountEmailClaim.Enrollment, now, enrollment.ExpiresAt, ct,
            allowPreemptEmailChange: true);
        db.AccountEnrollments.Add(enrollment);
        return enrollment;
    }

    private async Task ReserveAsync(AccountAddress address, Guid holder, string purpose, DateTimeOffset now,
        DateTimeOffset expires, CancellationToken ct, bool allowPreemptEmailChange = false)
    {
        var claim = await db.AccountEmailClaims.FindAsync([address.Key], ct);
        if (claim != null && (claim.HolderId != holder || claim.Purpose != purpose) &&
            (claim.ExpiresAt == null || claim.ExpiresAt > now))
        {
            if (allowPreemptEmailChange && claim.Purpose == AccountEmailClaim.EmailChange)
                await RevokeGrantsAsync(db, claim.HolderId, now, ct, VerifyAddress);
            else
                throw Failure(409, "email_unavailable", "This email address is already reserved.");
        }
        if (claim == null)
        {
            claim = new AccountEmailClaim { AddressKey = address.Key, Address = address.Value, Purpose = purpose };
            db.AccountEmailClaims.Add(claim);
        }
        claim.Address = address.Value;
        claim.HolderId = holder;
        claim.Purpose = purpose;
        claim.ExpiresAt = expires;
    }

    internal static async Task CloseEnrollmentAsync(AppDbContext context, AccountEnrollment enrollment,
        DateTimeOffset now, CancellationToken ct)
    {
        enrollment.ClosedAt = now;
        var claim = await context.AccountEmailClaims.FindAsync([enrollment.AddressKey], ct);
        if (claim?.Purpose == AccountEmailClaim.Enrollment && claim.HolderId == enrollment.Id)
            context.AccountEmailClaims.Remove(claim);
        await RevokeGrantsAsync(context, enrollment.Id, now, ct);
    }

    internal static async Task RemoveUserClaimsAsync(AppDbContext context, Guid id, CancellationToken ct)
    {
        var claims = await context.AccountEmailClaims.Where(x => x.HolderId == id &&
            (x.Purpose == AccountEmailClaim.Verified || x.Purpose == AccountEmailClaim.EmailChange)).ToListAsync(ct);
        context.AccountEmailClaims.RemoveRange(claims);
    }

    internal static string MakeGrant(AppDbContext context, AccountInstallation installation, string purpose,
        Guid targetId, string? addressKey, DateTimeOffset expires)
    {
        var raw = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        context.AccountGrants.Add(new AccountGrant
        {
            Digest = DigestOrNull(raw)!,
            Purpose = purpose, Generation = installation.Generation, TargetId = targetId,
            AddressKey = addressKey, ExpiresAt = expires
        });
        return raw;
    }

    private AccountMessage Link(string recipient, string subject, string purpose, string token)
    {
        var url = new UriBuilder(runtime.PublicOrigin!) { Fragment = $"account={purpose}&token={token}" }.Uri.AbsoluteUri;
        return new(recipient, subject, $"Open this link to continue:\n\n{url}\n\nThe link is private and expires.");
    }

    private async Task DeliverAsync(AccountMessage message, CancellationToken ct)
    {
        if (!await mail.SendAsync(message, ct))
            throw Failure(503, "mail_unavailable", "Delivery failed. Request a fresh link.");
    }

    private async Task DeliverOrCompensateAsync(AccountMessage message, Guid enrollmentId, string previousDigest,
        string createdDigest, bool closeEnrollment, bool reopenConsumed)
    {
        if (await mail.SendAsync(message, CancellationToken.None)) return;
        await AtomicAsync(db, async () =>
        {
            var installation = await accounts.InstallationAsync(CancellationToken.None);
            var enrollment = await db.AccountEnrollments.FindAsync([enrollmentId], CancellationToken.None);
            var createdGrant = await db.AccountGrants.FindAsync([createdDigest], CancellationToken.None);
            if (enrollment is not { Activated: false, ClosedAt: null } || createdGrant == null ||
                createdGrant.Consumed || createdGrant.ClosedAt != null ||
                createdGrant.Generation != installation.Generation)
                return false;

            var now = clock.GetUtcNow();
            if (closeEnrollment)
                await CloseEnrollmentAsync(db, enrollment, now, CancellationToken.None);
            else
                createdGrant.ClosedAt = now;

            var previousGrant = await db.AccountGrants.FindAsync([previousDigest], CancellationToken.None);
            if (previousGrant != null && previousGrant.Generation == installation.Generation)
            {
                previousGrant.ClosedAt = null;
                if (reopenConsumed) previousGrant.Consumed = false;
            }
            Audit(db, null, enrollmentId, "deliver-enrollment-mail", now, "delivery_failed");
            await db.SaveChangesAsync(CancellationToken.None);
            return true;
        });
        throw Failure(503, "mail_unavailable", "Delivery failed. Request a fresh link.");
    }

    private static string? DigestOrNull(string? input) => input is { Length: 43 } &&
        input.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(input))) : null;

    private static AccountOperationException InvalidGrant() =>
        Failure(400, "invalid_grant", "This link has expired, was replaced, or has already been used.");
    private static DateTimeOffset VerificationExpiry(AccountEnrollment enrollment, DateTimeOffset now) =>
        enrollment.ExpiresAt < now.AddHours(1) ? enrollment.ExpiresAt : now.AddHours(1);
    private static bool Eligible(AccountAccess? access, AccountInstallation installation) =>
        access is { Enabled: true, Mode: AccountMode.Online } &&
        (access.Role != AccountAccess.Learner || installation.LearnerAccessEnabled);
    private static void CheckRedemption(AccountInstallation installation)
    {
        if (!installation.RedemptionEnabled || !installation.LearnerAccessEnabled)
            throw Failure(403, "redemption_paused", "Invitation redemption is paused.");
    }
    private static void Consume(AccountGrant grant, DateTimeOffset now)
    {
        grant.ClosedAt = now;
        grant.Consumed = true;
    }
}
