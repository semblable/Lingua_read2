using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Encodings.Web;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace LinguaReadApi.Authorization;

public sealed record AccountStatus(
    string AccountMode,
    string SetupState,
    bool NeedsSetup,
    bool IsAuthenticated,
    Guid? UserId = null,
    string? DisplayName = null,
    IReadOnlyList<string>? Capabilities = null,
    Guid? SessionContext = null,
    DateTimeOffset? IdleExpiresAt = null,
    DateTimeOffset? AbsoluteExpiresAt = null,
    Guid? InstallationId = null,
    string? Email = null);

internal sealed record VerifiedAccountSession(AccountInstallation Installation, AccountAccess Access,
    User User, AccountBrowserSession Session)
{
    // The policy is fixed at sign-in, independent of future lifetime changes.
    public bool PersistentOnline => Access.Mode == AccountMode.Online && Session.PersistentOnline;

    public TimeSpan? IdleLimit => Access.Mode == AccountMode.Online
        ? (PersistentOnline ? null : TimeSpan.FromHours(24))
        : User.PasswordHash != null ? TimeSpan.FromMinutes(30) : null;

    public DateTimeOffset? IdleExpiresAt => Session.LastActivityAt + IdleLimit;
    public bool IsOperator => Access.Role == AccountAccess.Operator;

    public AccountStatus Status(bool legacyBackupImportEnabled = false) // LEGACY-BACKUP-IMPORT
    {
        var capabilities = new List<string> { "study", "personal-backup", "offline-study", "integrations", "providers", "mpv", "audio", "decks" };
        if (Access.Mode == AccountMode.SharedLocal) capabilities.Add("manage-profile");
        if (User.PasswordHash != null) capabilities.Add("change-password");
        if (Access.Mode == AccountMode.Online) capabilities.Add("change-email");
        if (IsOperator) capabilities.AddRange(["manage-accounts", "manage-presets"]);
        // LEGACY-BACKUP-IMPORT
        if (legacyBackupImportEnabled) capabilities.Add("legacy-backup-import");

        return new(Access.Mode, "ready", false, true, User.Id, Access.DisplayName, capabilities,
            Session.Context, IdleExpiresAt, Session.ExpiresAt, Installation.Id, User.Email);
    }

    public static VerifiedAccountSession? Get(HttpContext context) => context.Features.Get<VerifiedAccountSession>();
}

public sealed partial class AccountSessions(AppDbContext db, AccountRuntime runtime, TimeProvider clock)
{
    internal static readonly TimeSpan OnlineLifetime = TimeSpan.FromDays(90);
    public const string Scheme = "AccountSession";
    public const string Cookie = "__Host-LinguaRead.Session";
    public const string ContextHeader = "X-LinguaRead-Context";
    public const string ProtocolHeader = "X-LinguaRead-Protocol";
    public const string ActivityHeader = "X-LinguaRead-Activity";
    public const string ProtocolVersion = "1";
    private const string Issuer = "LinguaRead.Account";
    private const string AuthAudience = "LinguaRead.Browser";
    private static readonly JwtSecurityTokenHandler Jwt = new() { MapInboundClaims = false };

    internal async Task<VerifiedAccountSession?> ValidateAsync(string token, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var principal = ValidatePrincipal(token, Audience, now);
        if (principal == null) return null;
        if (!Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId) ||
            !Guid.TryParse(principal.FindFirstValue("sub"), out var userId) ||
            !Guid.TryParse(principal.FindFirstValue("generation"), out var generation) ||
            principal.FindFirstValue("stamp") is not { Length: > 0 } stamp)
            return null;

        var verified = await (
            from session in db.AccountBrowserSessions.AsNoTracking()
            join access in db.AccountAccess.AsNoTracking() on session.UserId equals access.UserId
            join user in db.Users.AsNoTracking() on session.UserId equals user.Id
            join installation in db.AccountInstallations.AsNoTracking() on session.Generation equals installation.Generation
            where session.Id == sessionId && session.UserId == userId && session.Generation == generation &&
                session.Stamp == stamp && user.SecurityStamp == stamp &&
                session.RevokedAt == null && session.ExpiresAt > now &&
                installation.Id == runtime.InstallationId && installation.Ready &&
                installation.Mode == runtime.Mode && access.Mode == runtime.Mode &&
                access.Enabled && (access.Role != AccountAccess.Learner || installation.LearnerAccessEnabled)
            select new VerifiedAccountSession(installation, access, user, session)
        ).SingleOrDefaultAsync(cancellationToken);
        return verified != null && verified.IdleExpiresAt <= now ? null : verified;
    }

    private ClaimsPrincipal? ValidatePrincipal(string token, string audience, DateTimeOffset now)
    {
        try
        {
            return Jwt.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = Issuer,
                ValidAudience = audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = runtime.SigningKey,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                LifetimeValidator = (notBefore, expires, _, _) =>
                    (notBefore == null || notBefore <= now.UtcDateTime) && expires > now.UtcDateTime,
                ClockSkew = TimeSpan.Zero
            }, out _);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }

    internal VerifiedAccountSession Create(AccountInstallation installation, AccountAccess access, User user)
    {
        var now = clock.GetUtcNow();
        user.SecurityStamp ??= Guid.NewGuid().ToString("D");
        user.LastLogin = now.UtcDateTime;
        var session = new AccountBrowserSession
        {
            Id = Guid.NewGuid(),
            Context = Guid.NewGuid(),
            UserId = user.Id,
            Generation = installation.Generation,
            Stamp = user.SecurityStamp,
            CreatedAt = now,
            LastActivityAt = now,
            PersistentOnline = runtime.Mode == AccountMode.Online,
            ExpiresAt = now + (runtime.Mode == AccountMode.Online ? OnlineLifetime : TimeSpan.FromHours(12))
        };
        db.AccountBrowserSessions.Add(session);
        return new(installation, access, user, session);
    }

    internal void WriteCookie(HttpContext context, VerifiedAccountSession verified)
    {
        var session = verified.Session;
        var token = new JwtSecurityToken(
            Issuer, Audience,
            [
                new Claim("sid", session.Id.ToString("D")),
                new Claim("sub", session.UserId.ToString("D")),
                new Claim("generation", session.Generation.ToString("D")),
                new Claim("stamp", session.Stamp)
            ],
            session.CreatedAt.UtcDateTime, session.ExpiresAt.UtcDateTime,
            new SigningCredentials(runtime.SigningKey!, SecurityAlgorithms.HmacSha256));
        var options = CookiePolicy();
        if (verified.PersistentOnline)
        {
            options.Expires = session.ExpiresAt;
            options.MaxAge = session.ExpiresAt - clock.GetUtcNow();
        }
        context.Response.Cookies.Append(Cookie, Jwt.WriteToken(token), options);
    }

    internal static void ClearCookie(HttpContext context) => context.Response.Cookies.Delete(Cookie, CookiePolicy());

    internal static async Task<bool> RevokeInitiatingAsync(AppDbContext db, VerifiedAccountSession verified,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lastPermitted = verified.IdleLimit is { } idle ? now - idle : DateTimeOffset.MinValue;
        var query = db.AccountBrowserSessions.Where(s => s.Id == verified.Session.Id && s.RevokedAt == null &&
            s.ExpiresAt > now && s.LastActivityAt > lastPermitted);
        if (db.Database.IsRelational())
            return await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken) == 1;
        var stored = await query.SingleOrDefaultAsync(cancellationToken);
        if (stored == null) return false;
        stored.RevokedAt = now;
        return true;
    }

    internal static async Task RevokeAllAsync(AppDbContext db, User user, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        user.SecurityStamp = Guid.NewGuid().ToString("D");
        var active = await db.AccountBrowserSessions.Where(s => s.UserId == user.Id && s.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var session in active) session.RevokedAt = now;
    }

    internal async Task<bool> TouchAsync(VerifiedAccountSession verified, CancellationToken cancellationToken)
    {
        if (verified.IdleLimit is not { } idle) return true;
        var now = clock.GetUtcNow();
        var oldest = now - idle;
        if (now - verified.Session.LastActivityAt < TimeSpan.FromSeconds(15)) return true;
        var query = db.AccountBrowserSessions.Where(s => s.Id == verified.Session.Id && s.RevokedAt == null &&
            s.ExpiresAt > now && s.LastActivityAt > oldest);
        if (db.Database.IsRelational())
            return await query.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActivityAt,
                x => x.LastActivityAt < now ? now : x.LastActivityAt), cancellationToken) == 1;
        var stored = await query.SingleOrDefaultAsync(cancellationToken);
        if (stored == null) return false;
        stored.LastActivityAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private string Audience => $"{AuthAudience}:{runtime.Mode}:{runtime.InstallationId:D}";
    private static CookieOptions CookiePolicy() => new()
    {
        Path = "/", HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, IsEssential = true
    };
}

public sealed class AccountSessionAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, AccountRuntime runtime, AccountSessions sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!runtime.IsNewMode) return AuthenticateResult.NoResult();
        if (Request.Headers.ContainsKey("Authorization"))
        {
            if (!Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                !AccountMpv.Allows(Request.Method, Context.GetEndpoint() as RouteEndpoint))
                return AuthenticateResult.Fail("Bearer authentication is unavailable.");
            var principal = await sessions.ValidateMpvAsync(Request.Headers.Authorization.ToString()[7..], Context.RequestAborted);
            if (principal == null) return AuthenticateResult.Fail("The mpv token is unavailable.");
            return AuthenticateResult.Success(new AuthenticationTicket(principal, AccountSessions.Scheme));
        }
        if (!Request.Cookies.TryGetValue(AccountSessions.Cookie, out var token))
            return AuthenticateResult.NoResult();

        var verified = await sessions.ValidateAsync(token, Context.RequestAborted);
        if (verified == null) return AuthenticateResult.Fail("The account session is unavailable.");
        Context.Features.Set(verified);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, verified.User.Id.ToString("D")),
            new(ClaimTypes.Name, verified.Access.DisplayName)
        };
        if (verified.User.Email != null) claims.Add(new(ClaimTypes.Email, verified.User.Email));
        return AuthenticateResult.Success(new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(claims, AccountSessions.Scheme)), AccountSessions.Scheme));
    }
}
