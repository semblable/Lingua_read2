using System.Security.Cryptography;
using System.Text;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LinguaReadApi.Authorization;

public sealed record ProfileSummary(Guid Id, string DisplayName, bool IsLocked);
public sealed record CreateProfileRequest(string DisplayName, string? Password);
public sealed record SelectProfileRequest(Guid ProfileId, string? Password);
public sealed record RenameProfileRequest(string DisplayName);
internal sealed record AccountFailure(int Status, string Code, string Message);
internal sealed class AccountOperationException(AccountFailure failure) : Exception(failure.Message)
{
    public AccountFailure Failure { get; } = failure;
}

public sealed class AccountLifecycle(
    AppDbContext db, AccountRuntime runtime, AccountSessions sessions, IPasswordHasher<User> hasher,
    AccountThrottles throttles, TimeProvider clock)
{
    internal static readonly Guid AccountLock = new("03e5833f-e810-49a6-ad00-b144b9c9b526");
    private static readonly Lazy<string> DummyPasswordHash = new(() =>
        new PasswordHasher<User>().HashPassword(new User(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));

    internal static Task<T> AtomicAsync<T>(AppDbContext db, Func<Task<T>> action) =>
        LessonStudyActivity.AtomicAsync(db, AccountLock, action);

    internal async Task<AccountInstallation> InstallationAsync(CancellationToken cancellationToken) =>
        await db.AccountInstallations.SingleAsync(x => x.Id == runtime.InstallationId && x.Ready && x.Mode == runtime.Mode,
            cancellationToken);

    internal Task<List<ProfileSummary>> ProfilesAsync(CancellationToken cancellationToken) => (
        from entry in db.AccountAccess.AsNoTracking()
        join user in db.Users.AsNoTracking() on entry.UserId equals user.Id
        where entry.Mode == AccountMode.SharedLocal && entry.Enabled
        orderby entry.NormalizedProfileName
        select new ProfileSummary(user.Id, entry.DisplayName, user.PasswordHash != null)
    ).ToListAsync(cancellationToken);

    internal async Task<AccountStatus> StatusAsync(HttpContext context)
    {
        if (VerifiedAccountSession.Get(context) is { } verified) return verified.Status(runtime.LegacyBackupImportEnabled); // LEGACY-BACKUP-IMPORT
        var installation = await InstallationAsync(context.RequestAborted);
        var awaitingOperator = runtime.Mode == AccountMode.Online && !installation.BootstrapClosed;
        return new(runtime.Mode, awaitingOperator ? "operator-enrollment" : "ready", awaitingOperator, false);
    }

    internal Task<ProfileSummary> CreateProfileAsync(HttpContext context, CreateProfileRequest request)
    {
        var (displayName, key) = ProfileName(request.DisplayName);
        var password = string.IsNullOrEmpty(request.Password) ? null : ValidatePassword(request.Password);
        Throttle(context, "create-profile", key, 20, 6);
        var user = NewUser();
        SetPassword(user, password, hasher);
        return AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            await InstallationAsync(ct);
            await CheckProfileNameAsync(db, key, null, ct);
            var access = new AccountAccess
            {
                UserId = user.Id, Mode = AccountMode.SharedLocal, Role = AccountAccess.Profile,
                DisplayName = displayName, NormalizedProfileName = key, Enabled = true
            };
            db.Users.Add(user);
            db.AccountAccess.Add(access);
            db.UserSettings.Add(ManualStudySettings.Create(user.Id, clock.GetUtcNow()));
            Audit(db, VerifiedAccountSession.Get(context)?.User.Id, user.Id, "create-profile", clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return new ProfileSummary(user.Id, displayName, password != null);
        });
    }

    internal async Task<AccountStatus> SelectAsync(HttpContext context, SelectProfileRequest request)
    {
        var initiating = VerifiedAccountSession.Get(context);
        if (initiating != null && !AccountEndpointGate.Matches(context, initiating) ||
            initiating == null && context.Request.Headers.ContainsKey(AccountSessions.ContextHeader))
            throw Failure(409, "stale_context", "This browser session changed. Refresh and retry.");
        Throttle(context, "select-profile", request.ProfileId.ToString("N"), 25, 12);

        var selected = await SignInAsync(context, request.ProfileId, null, request.Password, initiating);
        sessions.WriteCookie(context, selected);
        return selected.Status(runtime.LegacyBackupImportEnabled); // LEGACY-BACKUP-IMPORT
    }

    internal async Task<AccountStatus> LoginAsync(HttpContext context, string? email, string? password)
    {
        if (VerifiedAccountSession.Get(context) != null)
            throw Failure(409, "active_session", "Sign out of the selected account first.");
        var key = AccountAddress.TryNormalize(email)?.Key;
        Throttle(context, "sign-in", key, 25, 12);
        var selected = await SignInAsync(context, null, key, password, null);
        sessions.WriteCookie(context, selected);
        return selected.Status(runtime.LegacyBackupImportEnabled); // LEGACY-BACKUP-IMPORT
    }

    private async Task<VerifiedAccountSession> SignInAsync(HttpContext context, Guid? profileId,
        string? addressKey, string? password, VerifiedAccountSession? initiating)
    {
        var ct = context.RequestAborted;
        if (password is { Length: > 256 }) throw new AccountOperationException(InvalidCredentials());

        var candidate = await ReadSignInAccountAsync(profileId, addressKey, clock.GetUtcNow(), ct);
        if (candidate == null)
        {
            VerifyDummy(password);
            throw new AccountOperationException(InvalidCredentials());
        }

        var passwordHash = candidate.User.PasswordHash;
        var verification = PasswordVerificationResult.Failed;
        if (passwordHash != null && password != null)
            verification = hasher.VerifyHashedPassword(candidate.User, passwordHash, password);
        else if (passwordHash == null && profileId.HasValue)
            verification = PasswordVerificationResult.Success;
        else
            VerifyDummy(password);
        var rehashed = verification == PasswordVerificationResult.SuccessRehashNeeded
            ? hasher.HashPassword(candidate.User, password!) : null;

        var selected = await AtomicAsync(db, async () =>
        {
            var now = clock.GetUtcNow();
            // Re-read credentials under the same lock as reset, address change, and suspension.
            var current = await ReadSignInAccountAsync(profileId, addressKey, now, ct);
            if (current == null || current.User.Id != candidate.User.Id ||
                current.User.SecurityStamp != candidate.User.SecurityStamp ||
                current.Installation.Generation != candidate.Installation.Generation)
                return (Session: (VerifiedAccountSession?)null, Failure: InvalidCredentials());

            var user = current.User;
            if (user.LockoutEnd.HasValue)
            {
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
            }

            if (verification == PasswordVerificationResult.Failed)
            {
                user.AccessFailedCount++;
                if (user.AccessFailedCount >= 5) user.LockoutEnd = now.AddMinutes(15);
                Audit(db, user.Id, user.Id, "sign-in", now, "denied");
                await db.SaveChangesAsync(ct);
                return (Session: (VerifiedAccountSession?)null, Failure: InvalidCredentials());
            }

            if (initiating != null && !await AccountSessions.RevokeInitiatingAsync(db, initiating, now, ct))
                return (Session: (VerifiedAccountSession?)null, Failure: new AccountFailure(409, "stale_context",
                    "This browser session changed. Refresh and retry."));
            if (rehashed != null && user.PasswordHash == passwordHash) user.PasswordHash = rehashed;
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            var result = sessions.Create(current.Installation, current.Access, user);
            Audit(db, user.Id, user.Id, "sign-in", now);
            await db.SaveChangesAsync(ct);
            return (Session: result, Failure: (AccountFailure?)null);
        });
        if (selected.Failure != null) throw new AccountOperationException(selected.Failure);
        return selected.Session!;
    }

    private async Task<SignInAccount?> ReadSignInAccountAsync(Guid? profileId, string? addressKey,
        DateTimeOffset now, CancellationToken ct)
    {
        var installation = await InstallationAsync(ct);
        var id = profileId;
        if (addressKey != null)
        {
            var claim = await db.AccountEmailClaims.FindAsync([addressKey], ct);
            if (claim?.Purpose == AccountEmailClaim.Verified) id = claim.HolderId;
        }
        if (id == null) return null;
        var access = await db.AccountAccess.FindAsync([id.Value], ct);
        var user = await db.Users.FindAsync([id.Value], ct);
        return user != null && access is { Enabled: true } && access.Mode == runtime.Mode &&
            (access.Role != AccountAccess.Learner || installation.LearnerAccessEnabled) &&
            (profileId.HasValue || user.EmailConfirmed && user.NormalizedEmail == addressKey) &&
            (user.LockoutEnd == null || user.LockoutEnd <= now)
            ? new(installation, access, user) : null;
    }

    private sealed record SignInAccount(AccountInstallation Installation, AccountAccess Access, User User);

    internal async Task LogoutAsync(HttpContext context)
    {
        var initiating = RequireSession(context);
        var revoked = await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var now = clock.GetUtcNow();
            if (!await AccountSessions.RevokeInitiatingAsync(db, initiating, now, ct)) return false;
            Audit(db, initiating.User.Id, initiating.User.Id, "sign-out", now);
            await db.SaveChangesAsync(ct);
            return true;
        });
        if (!revoked) throw StaleSession();
        AccountSessions.ClearCookie(context);
    }

    internal Task<ProfileSummary> RenameProfileAsync(HttpContext context, string name)
    {
        var (displayName, key) = ProfileName(name);
        return AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var (user, access) = await RecheckSessionAsync(context);
            await CheckProfileNameAsync(db, key, user.Id, ct);
            access.DisplayName = displayName;
            access.NormalizedProfileName = key;
            Audit(db, user.Id, user.Id, "rename-profile", clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return new ProfileSummary(user.Id, displayName, user.PasswordHash != null);
        });
    }

    internal async Task ChangePasswordAsync(HttpContext context, string? currentPassword, string? newPassword)
    {
        var password = runtime.Mode == AccountMode.SharedLocal && string.IsNullOrEmpty(newPassword)
            ? null : ValidatePassword(newPassword);
        var initiatingUser = RequireSession(context).User;
        Throttle(context, "change-password", initiatingUser.Id.ToString("N"), 20, 6);
        VerifyCurrentPassword(initiatingUser, currentPassword);
        var passwordHash = password == null ? null : hasher.HashPassword(initiatingUser, password);
        await AtomicAsync(db, async () =>
        {
            var ct = context.RequestAborted;
            var (user, _) = await RecheckSessionAsync(context);
            var now = clock.GetUtcNow();
            SetPasswordHash(user, passwordHash);
            await AccountSessions.RevokeAllAsync(db, user, now, ct);
            await RevokeCredentialGrantsAsync(db, user.Id, now, ct);
            Audit(db, user.Id, user.Id, "change-password", now);
            await db.SaveChangesAsync(ct);
            return true;
        });
        AccountSessions.ClearCookie(context);
    }

    internal async Task<(User User, AccountAccess Access)> RecheckSessionAsync(HttpContext context)
    {
        var verified = RequireSession(context);
        var ct = context.RequestAborted;
        var installation = await InstallationAsync(ct);
        var user = await db.Users.FindAsync([verified.User.Id], ct);
        var access = await db.AccountAccess.FindAsync([verified.User.Id], ct);
        var stored = await db.AccountBrowserSessions.FindAsync([verified.Session.Id], ct);
        var now = clock.GetUtcNow();
        if (user == null || access is not { Enabled: true } || stored == null || stored.RevokedAt.HasValue ||
            access.Mode != runtime.Mode || access.Role == AccountAccess.Learner && !installation.LearnerAccessEnabled ||
            stored.ExpiresAt <= now || stored.Generation != installation.Generation || stored.Stamp != user.SecurityStamp ||
            new VerifiedAccountSession(installation, access, user, stored).IdleExpiresAt <= now)
            throw StaleSession();
        return (user, access);
    }

    internal void VerifyCurrentPassword(User user, string? currentPassword)
    {
        if (user.PasswordHash == null)
            throw Failure(403, "host_required", "A host administrator can set the initial profile password.");
        if (currentPassword is not { Length: > 0 and <= 256 } ||
            hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
            throw new AccountOperationException(InvalidCredentials());
    }

    internal void Throttle(HttpContext context, string operation, string? target, int perSource, int perTarget)
    {
        if (!throttles.Admit(context, operation, target, perSource, perTarget))
            throw Failure(429, "rate_limited", "Too many attempts. Try again later.");
    }

    private void VerifyDummy(string? password) =>
        hasher.VerifyHashedPassword(new User(), DummyPasswordHash.Value, password ?? "");

    internal static (string Display, string Key) ProfileName(string? value)
    {
        var display = value?.Trim();
        if (display is null or { Length: 0 or > 100 } || display.Any(char.IsControl))
            throw Failure(400, "invalid_profile_name", "Provide a profile name with 1 to 100 characters.");
        string key;
        try { key = display.Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant(); }
        catch (ArgumentException) { throw Failure(400, "invalid_profile_name", "The profile name is invalid."); }
        if (key.Length is 0 or > 150)
            throw Failure(400, "invalid_profile_name", "The profile name is invalid.");
        return (display, key);
    }

    internal static string ValidatePassword(string? password)
    {
        if (password is not { Length: >= 12 and <= 256 } || string.IsNullOrWhiteSpace(password))
            throw Failure(400, "invalid_password", "Use a password with 12 to 256 characters.");
        return password;
    }

    internal static User NewUser()
    {
        var id = Guid.NewGuid();
        var username = $"account-{id:N}";
        return new User
        {
            Id = id, UserName = username, NormalizedUserName = username.ToUpperInvariant(),
            SecurityStamp = Guid.NewGuid().ToString("D"), LockoutEnabled = true
        };
    }

    internal static void SetPassword(User user, string? password, IPasswordHasher<User> hasher) =>
        SetPasswordHash(user, password == null ? null : hasher.HashPassword(user, password));

    internal static void SetPasswordHash(User user, string? passwordHash)
    {
        user.PasswordHash = passwordHash;
        user.AccessFailedCount = 0;
        user.LockoutEnd = null;
    }

    internal static async Task CheckProfileNameAsync(AppDbContext db, string key, Guid? ignoring, CancellationToken ct)
    {
        if (await db.AccountAccess.AnyAsync(x => x.NormalizedProfileName == key && x.UserId != ignoring, ct))
            throw Failure(409, "profile_name_taken", "This profile name is already in use.");
    }

    internal static async Task RevokeGrantsAsync(AppDbContext db, Guid targetId, DateTimeOffset now,
        CancellationToken ct, string? purpose = null)
    {
        var grants = await db.AccountGrants.Where(x => x.TargetId == targetId && x.ClosedAt == null &&
            (purpose == null || x.Purpose == purpose)).ToListAsync(ct);
        foreach (var grant in grants) grant.ClosedAt = now;
    }

    internal static async Task RevokeCredentialGrantsAsync(AppDbContext db, Guid userId,
        DateTimeOffset now, CancellationToken ct)
    {
        await RevokeGrantsAsync(db, userId, now, ct);
        var pendingClaims = await db.AccountEmailClaims.Where(x =>
            x.HolderId == userId && x.Purpose == AccountEmailClaim.EmailChange).ToListAsync(ct);
        db.AccountEmailClaims.RemoveRange(pendingClaims);
    }

    internal static VerifiedAccountSession RequireSession(HttpContext context) => VerifiedAccountSession.Get(context)
        ?? throw Failure(401, "session_required", "Sign in to continue.");
    internal static AccountOperationException StaleSession() =>
        Failure(409, "stale_context", "This browser session changed. Refresh and retry.");
    internal static AccountOperationException Failure(int status, string code, string message) =>
        new(new AccountFailure(status, code, message));
    private static AccountFailure InvalidCredentials() => new(401, "invalid_credentials", "The sign-in details are invalid.");

    internal static void Audit(AppDbContext db, Guid? actor, Guid? target, string action, DateTimeOffset now,
        string result = "success") =>
        db.AccountAudits.Add(new AccountAudit { ActorId = actor, TargetId = target, Action = action, At = now, Result = result });
}
