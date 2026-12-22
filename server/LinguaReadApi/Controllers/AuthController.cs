using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using LinguaReadApi.Services;
using LinguaReadApi.Authorization;

namespace LinguaReadApi.Controllers
{
    public class LoginRequest
    {
        public string Password { get; set; } = string.Empty;
        public string? RecoveryToken { get; set; }
        public string? Email { get; set; }
    }

    public class SetupRequest
    {
        public string Password { get; set; } = string.Empty;
        public string? SetupToken { get; set; }
    }

    public class ChangePasswordRequest
    {
        public string CurrentPassword { get; set; } = string.Empty;
        public string? NewPassword { get; set; }
    }

    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly ILogger<AuthController> _logger;
        private readonly IWebHostEnvironment _env;
        private readonly IPasswordHasher<User> _passwordHasher;
        private static readonly Guid DefaultUserId = new Guid("a1a1a1a1-b2b2-c3c3-d4d4-e5e5e5e5e5e5");

        public AuthController(
            AppDbContext context,
            IConfiguration configuration,
            ILogger<AuthController> logger,
            IWebHostEnvironment env,
            IPasswordHasher<User> passwordHasher)
        {
            _context = context;
            _configuration = configuration;
            _logger = logger;
            _env = env;
            _passwordHasher = passwordHasher;
        }

        [AllowAnonymous]
        [HttpPost("login")]
        [RequestSizeLimit(8192)]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            if (RequestAccounts() is { } accounts)
                return Ok(await accounts.LoginAsync(HttpContext, request.Email, request.Password));
            if (LocalMode.IsEnabled(_configuration)) return LocalModeUnavailable();
            if (string.IsNullOrWhiteSpace(request?.Password))
            {
                return BadRequest(new { message = "Password is required." });
            }

            var (errorResult, user) = await LessonStudyActivity.AtomicAsync<(IActionResult? Error, User? User)>(_context, DefaultUserId, () => LoginCore(request));
            if (errorResult != null) return errorResult;

            var (token, _) = GenerateJwtToken(user!);
            SetAuthCookie(token);

            _logger.LogInformation("[AuthController] User {UserId} logged in successfully.", user!.Id);
            return Ok(new { message = "Login successful." });
        }

        private async Task<(IActionResult? Error, User? User)> LoginCore(LoginRequest request)
        {
            var user = await _context.Users.FindAsync(DefaultUserId);
            if (user == null)
            {
                _logger.LogError("[AuthController] Default user with ID {UserId} not found.", DefaultUserId);
                return (StatusCode(500, new { message = "Default user configuration error." }), null);
            }

            if (string.IsNullOrEmpty(user.PasswordHash))
            {
                return (BadRequest(new { message = "Password not set. Please use the setup endpoint first." }), null);
            }

            var now = DateTimeOffset.UtcNow;
            var locked = user.LockoutEnd > now;
            if (locked)
            {
                var configuredToken = RecoveryToken.ReadConfigured(_configuration);
                var submittedToken = RecoveryToken.TryDecode(request.RecoveryToken);
                if (configuredToken == null || submittedToken == null ||
                    !CryptographicOperations.FixedTimeEquals(configuredToken, submittedToken))
                {
                    return (LockedSignIn(recoveryAvailable: configuredToken != null), null);
                }
            }
            else if (user.LockoutEnd.HasValue)
            {
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
            }

            var result = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
            if (result == PasswordVerificationResult.Failed)
            {
                _logger.LogWarning("[AuthController] Failed login attempt.");
                // The recovery code was valid: report the wrong password, keep the lockout as is,
                // and keep offering the recovery field so the owner can retry.
                if (locked) return (Unauthorized(new { message = "Invalid password.", recoveryAvailable = true }), null);
                user.AccessFailedCount++;
                if (user.AccessFailedCount >= 5) user.LockoutEnd = now.AddMinutes(15);
                await _context.SaveChangesAsync();
                return (Unauthorized(new { message = "Invalid password." }), null);
            }

            // Rehash if needed (e.g. algorithm upgrade)
            if (result == PasswordVerificationResult.SuccessRehashNeeded)
            {
                user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);
                await _context.SaveChangesAsync();
            }

            // Update last login
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
            if (string.IsNullOrEmpty(user.SecurityStamp)) user.SecurityStamp = Guid.NewGuid().ToString("D");
            user.LastLogin = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            return (null, user);
        }

        private UnauthorizedObjectResult LockedSignIn(bool recoveryAvailable) => Unauthorized(new
        {
            message = recoveryAvailable
                ? "Sign-in is temporarily locked. Use your recovery code with your password or try again later."
                : "Too many failed attempts. Try again later.",
            recoveryAvailable
        });

        [AllowAnonymous]
        [HttpPost("logout")]
        public async Task<IActionResult> Logout()
        {
            if (RequestAccounts() is { } accounts)
            {
                await accounts.LogoutAsync(HttpContext);
                return Ok(new { message = "Signed out." });
            }
            if (LocalMode.IsEnabled(_configuration)) return LocalModeUnavailable();
            // This single-account app signs out every device. Rotating the persisted stamp
            // also rejects copied cookies after a restart, rather than merely deleting one.
            if (User.Identity?.IsAuthenticated == true)
            {
                var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (Guid.TryParse(id, out var userId))
                {
                    await LessonStudyActivity.AtomicAsync(_context, userId, async () =>
                    {
                        var user = await _context.Users.FindAsync(userId);
                        if (user != null)
                        {
                            user.SecurityStamp = Guid.NewGuid().ToString("D");
                            await _context.SaveChangesAsync();
                        }
                        return true;
                    });
                }
            }
            Response.Cookies.Delete(".LinguaRead.Auth", new CookieOptions
            {
                Path = "/",
                HttpOnly = true,
                Secure = !_env.IsDevelopment(),
                SameSite = SameSiteMode.Lax
            });
            return Ok(new { message = "Logged out on all devices." });
        }

        [AllowAnonymous]
        [HttpGet("status")]
        [ProducesResponseType<AccountStatus>(StatusCodes.Status200OK)]
        public async Task<IActionResult> Status()
        {
            if (RequestAccounts() is { } accounts) return Ok(await accounts.StatusAsync(HttpContext));
            var user = await _context.Users.FindAsync(DefaultUserId);
            bool localMode = LocalMode.IsEnabled(_configuration);
            bool needsSetup = !localMode && (user == null || string.IsNullOrEmpty(user.PasswordHash));

            // Check if the request has a valid auth cookie by inspecting the current identity
            bool authenticated = User.Identity?.IsAuthenticated == true;
            if (ControllerContext.HttpContext?.Request.Headers[AccountSessions.ProtocolHeader].ToString() == AccountSessions.ProtocolVersion)
                return Ok(new
                {
                    authenticated, needsSetup, localMode, accountMode = AccountMode.Legacy,
                    installationId = authenticated ? HttpContext.RequestServices?.GetService<AccountRuntime>()?.InstallationId : null,
                    user = authenticated && user != null ? new { id = user.Id, email = user.Email } : null
                });

            return Ok(new
            {
                authenticated,
                needsSetup,
                localMode,
                user = authenticated && user != null ? new { id = user.Id, email = user.Email } : null
            });
        }

        private AccountLifecycle? RequestAccounts()
        {
            var services = ControllerContext.HttpContext?.RequestServices;
            return services?.GetService<AccountRuntime>()?.IsNewMode == true
                ? services.GetRequiredService<AccountLifecycle>() : null;
        }

        [AllowAnonymous]
        [HttpPost("setup")]
        public async Task<IActionResult> Setup([FromBody] SetupRequest request)
        {
            if (RequestAccounts() != null) return NotFound();
            if (LocalMode.IsEnabled(_configuration)) return LocalModeUnavailable();
            // A fresh Internet-facing install must not be claimable by its first visitor.
            var setupToken = _configuration["Auth:SetupToken"];
            if (!_env.IsDevelopment() && (string.IsNullOrWhiteSpace(setupToken) ||
                !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(setupToken), Encoding.UTF8.GetBytes(request?.SetupToken ?? ""))))
            {
                return StatusCode(403, new { message = "Setup requires the operator's setup token. Configure Auth__SetupToken or set LINGUAREAD_PASSWORD before starting the server." });
            }
            if (string.IsNullOrWhiteSpace(request?.Password))
            {
                return BadRequest(new { message = "Password is required." });
            }

            if (request.Password.Length < 12)
            {
                return BadRequest(new { message = "Password must be at least 12 characters." });
            }

            var (errorResult, user) = await LessonStudyActivity.AtomicAsync<(IActionResult? Error, User? User)>(_context, DefaultUserId, async () =>
            {
                var current = await _context.Users.FindAsync(DefaultUserId);
                if (current == null)
                {
                    _logger.LogError("[AuthController] Default user with ID {UserId} not found.", DefaultUserId);
                    return (StatusCode(500, new { message = "Default user configuration error." }), null);
                }

                if (!string.IsNullOrEmpty(current.PasswordHash))
                {
                    return (BadRequest(new { message = "Password is already set. Use login instead." }), null);
                }

                current.SecurityStamp = Guid.NewGuid().ToString("D");
                current.PasswordHash = _passwordHasher.HashPassword(current, request.Password);
                current.LastLogin = DateTime.UtcNow;
                if (_context.Database.IsRelational())
                {
                    // Only one simultaneous first visitor may claim setup.
                    var changed = await _context.Users
                        .Where(u => u.Id == DefaultUserId && (u.PasswordHash == null || u.PasswordHash == ""))
                        .ExecuteUpdateAsync(update => update
                            .SetProperty(u => u.PasswordHash, current.PasswordHash)
                            .SetProperty(u => u.SecurityStamp, current.SecurityStamp)
                            .SetProperty(u => u.LastLogin, current.LastLogin));
                    if (changed != 1)
                        return (BadRequest(new { message = "Password is already set. Use login instead." }), null);
                }
                else
                {
                    await _context.SaveChangesAsync();
                }

                return (null, current);
            });

            if (errorResult != null) return errorResult;

            // Auto-login after setup
            var (token, _) = GenerateJwtToken(user!);
            SetAuthCookie(token);

            _logger.LogInformation("[AuthController] Password set and user {UserId} logged in via setup.", user!.Id);
            return Ok(new { message = "Password set successfully." });
        }

        [Authorize]
        [HttpPost("change-password")]
        [RequestSizeLimit(8192)]
        public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
        {
            if (RequestAccounts() is { } accounts)
            {
                await accounts.ChangePasswordAsync(HttpContext, request.CurrentPassword, request.NewPassword);
                return Ok(new { message = "Password changed. Sign in again." });
            }
            if (LocalMode.IsEnabled(_configuration)) return LocalModeUnavailable();
            if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 12)
                return BadRequest(new { message = "Password must be at least 12 characters." });

            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return Unauthorized();
            var (errorResult, user) = await LessonStudyActivity.AtomicAsync<(IActionResult? Error, User? User)>(_context, userId, async () =>
            {
                var current = await _context.Users.FindAsync(userId);
                if (current == null) return (Unauthorized(), null);
                if (string.IsNullOrEmpty(current.PasswordHash) ||
                    _passwordHasher.VerifyHashedPassword(current, current.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
                    return (BadRequest(new { message = "Current password is incorrect." }), null);

                current.PasswordHash = _passwordHasher.HashPassword(current, request.NewPassword);
                current.SecurityStamp = Guid.NewGuid().ToString("D");
                await _context.SaveChangesAsync();
                return (null, current);
            });
            if (errorResult != null) return errorResult;
            SetAuthCookie(GenerateJwtToken(user!).Token);
            return Ok(new { message = "Password changed. Other sessions have been signed out." });
        }

        [Authorize]
        [HttpPost("mpv-token")]
        public async Task<IActionResult> CreateMpvToken()
        {
            if (RequestAccounts() is { } accounts)
            {
                if (VerifiedAccountSession.Get(HttpContext) is not { } verified) return NotFound();
                return Ok(await HttpContext.RequestServices.GetRequiredService<AccountSessions>()
                    .ManageMpvAsync(HttpContext, accounts, verified, revoke: false));
            }
            if (User.HasClaim("scope", "mpv"))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Scoped mpv tokens cannot mint new tokens." });
            }

            if (LocalMode.IsEnabled(_configuration))
            {
                return Ok(new { localMode = true, token = string.Empty, expiresAt = (DateTime?)null });
            }

            var (errorResult, user) = await LessonStudyActivity.AtomicAsync<(IActionResult? Error, User? User)>(_context, DefaultUserId, async () =>
            {
                var current = await _context.Users.FindAsync(DefaultUserId);
                if (current == null)
                {
                    _logger.LogError("[AuthController] Default user with ID {UserId} not found.", DefaultUserId);
                    return (StatusCode(500, new { message = "Default user configuration error." }), null);
                }

                if (string.IsNullOrEmpty(current.SecurityStamp))
                {
                    current.SecurityStamp = Guid.NewGuid().ToString("D");
                    await _context.SaveChangesAsync();
                }

                return (null, current);
            });

            if (errorResult != null) return errorResult;

            var (token, expiresAt) = GenerateJwtToken(user!, "mpv");
            return Ok(new { localMode = false, token, expiresAt });
        }

        [Authorize]
        [HttpPost("mpv-token/revoke")]
        public async Task<IActionResult> RevokeMpvTokens()
        {
            if (RequestAccounts() is { } accounts)
            {
                if (VerifiedAccountSession.Get(HttpContext) is not { } verified) return NotFound();
                return Ok(await HttpContext.RequestServices.GetRequiredService<AccountSessions>()
                    .ManageMpvAsync(HttpContext, accounts, verified, revoke: true));
            }
            if (User.HasClaim("scope", "mpv"))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Scoped mpv tokens cannot revoke tokens." });
            }

            if (LocalMode.IsEnabled(_configuration))
            {
                return LocalModeUnavailable();
            }

            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return Unauthorized();
            }

            var (errorResult, user) = await LessonStudyActivity.AtomicAsync<(IActionResult? Error, User? User)>(_context, userId, async () =>
            {
                var current = await _context.Users.FindAsync(userId);
                if (current == null)
                {
                    return (Unauthorized(), null);
                }

                current.SecurityStamp = Guid.NewGuid().ToString("D");
                await _context.SaveChangesAsync();
                return (null, current);
            });

            if (errorResult != null) return errorResult;

            SetAuthCookie(GenerateJwtToken(user!).Token);
            return Ok(new { message = "All mpv tokens and other sessions have been revoked." });
        }

        private IActionResult LocalModeUnavailable() => Conflict(new {
            message = "Password-free local mode is enabled. Disable it in the server configuration to use passwords and sign out."
        });

        private void SetAuthCookie(string token)
        {
            var expiryHours = _configuration["Jwt:ExpiryInHours"];
            // InvariantCulture: config values use '.' decimals regardless of server locale.
            if (!double.TryParse(expiryHours, NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
            {
                hours = 2160; // 90 days default
            }

            Response.Cookies.Append(".LinguaRead.Auth", token, new CookieOptions
            {
                HttpOnly = true,
                Secure = !_env.IsDevelopment(),
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromHours(hours)
            });
        }

        private (string Token, DateTime ExpiresAt) GenerateJwtToken(User user, string? scope = null)
        {
            var issuer = _configuration["Jwt:Issuer"];
            var audience = _configuration["Jwt:Audience"];
            var expiryHours = _configuration["Jwt:ExpiryInHours"];
            var jwtKey = _configuration["Jwt:Key"];

            if (string.IsNullOrEmpty(jwtKey))
            {
                throw new InvalidOperationException("JWT Key not configured.");
            }

            // InvariantCulture: config values use '.' decimals regardless of server locale.
            if (!double.TryParse(expiryHours, NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
            {
                hours = 2160; // 90 days default
            }

            var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
            var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim("security_stamp", user.SecurityStamp ?? string.Empty),
                new Claim(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim(JwtRegisteredClaimNames.Iat, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
            };

            if (!string.IsNullOrWhiteSpace(scope))
            {
                claims.Add(new Claim("scope", scope));
            }

            var expiresAt = DateTime.UtcNow.AddHours(hours);
            var token = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: expiresAt,
                signingCredentials: credentials
            );

            return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
        }
    }
}
