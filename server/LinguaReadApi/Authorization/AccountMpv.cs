using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace LinguaReadApi.Authorization;

internal static class AccountMpv
{
    internal static bool IsDevice(ClaimsPrincipal? user) =>
        user?.Identity?.AuthenticationType == AccountSessions.Scheme && user.HasClaim("scope", "mpv");


    // Match the routes used by scripts/mpv/linguaread.lua. No browser cookie,
    // implicit access to future mpv endpoints or general study permissions.
    internal static bool Allows(string method, RouteEndpoint? endpoint) =>
        (method, endpoint?.RoutePattern.RawText?.Trim('/').ToLowerInvariant()) switch
        {
            ("GET", "api/mpv/languages") => true,
            ("POST", "api/mpv/session" or "api/mpv/lookup" or "api/mpv/auto-translate" or
                "api/words" or "api/activity/loglistening") => true,
            ("PUT", "api/activity/audiolessonprogress") => true,
            _ => false
        };
}

public sealed partial class AccountSessions
{
    private string MpvAudience => $"LinguaRead.Mpv:{runtime.Mode}:{runtime.InstallationId:D}";

    internal async Task<ClaimsPrincipal?> ValidateMpvAsync(string token, CancellationToken ct)
    {
        if (token.Length is 0 or > 4096) return null;
        var claims = ValidatePrincipal(token, MpvAudience, clock.GetUtcNow());
        if (claims?.FindFirstValue("scope") != "mpv" ||
            !Guid.TryParse(claims.FindFirstValue("sub"), out var userId) ||
            !Guid.TryParse(claims.FindFirstValue("generation"), out var generation) ||
            claims.FindFirstValue("stamp") is not { Length: > 0 } stamp)
            return null;

        var enabled = await (
            from access in db.AccountAccess.AsNoTracking()
            join user in db.Users.AsNoTracking() on access.UserId equals user.Id
            from install in db.AccountInstallations.AsNoTracking()
            where access.UserId == userId && access.Enabled && access.Mode == runtime.Mode &&
                user.SecurityStamp == stamp && install.Id == runtime.InstallationId && install.Ready &&
                install.Generation == generation && install.Mode == runtime.Mode &&
                (access.Role != AccountAccess.Learner || install.LearnerAccessEnabled)
            select access.UserId).AnyAsync(ct);
        return enabled ? new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")), new Claim("scope", "mpv")
        }, Scheme)) : null;
    }

    internal async Task<object> ManageMpvAsync(HttpContext http, AccountLifecycle accounts,
        VerifiedAccountSession initiating, bool revoke)
    {
        accounts.Throttle(http, "mpv-token", initiating.User.Id.ToString("N"), 60, 20);
        var ct = http.RequestAborted;
        var updated = await AccountLifecycle.AtomicAsync(db, async () =>
        {
            var (user, access) = await accounts.RecheckSessionAsync(http);
            var active = await db.AccountBrowserSessions.SingleAsync(s => s.Id == initiating.Session.Id, ct);
            var now = clock.GetUtcNow();
            if (revoke)
            {
                // Invalidate all devices and all other browser sessions. Preserve
                // the initiating browser's original idle and absolute deadlines.
                await RevokeAllAsync(db, user, now, ct);
                active.RevokedAt = null;
                active.Stamp = user.SecurityStamp!;
            }
            AccountLifecycle.Audit(db, user.Id, user.Id, revoke ? "revoke-mpv" : "issue-mpv", now);
            await db.SaveChangesAsync(ct);
            return new VerifiedAccountSession(initiating.Installation, access, user, active);
        });
        if (revoke)
        {
            WriteCookie(http, updated);
            return new { message = "All mpv tokens and other sessions have been revoked." };
        }
        var issued = clock.GetUtcNow().UtcDateTime;
        var expiresAt = issued.AddDays(30);
        var jwt = new JwtSecurityToken(Issuer, MpvAudience,
        [
            new Claim("scope", "mpv"),
            new Claim("sub", updated.User.Id.ToString("D")),
            new Claim("generation", updated.Session.Generation.ToString("D")),
            new Claim("stamp", updated.Session.Stamp),
            new Claim("jti", Guid.NewGuid().ToString("D"))
        ], issued, expiresAt, new SigningCredentials(runtime.SigningKey!, SecurityAlgorithms.HmacSha256));
        return new { localMode = false, token = Jwt.WriteToken(jwt), expiresAt };
    }
}
