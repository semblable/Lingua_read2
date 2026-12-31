using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Security.Claims;
using System.Text;
using LinguaReadApi.Data;
using LinguaReadApi.Services;
using LinguaReadApi.Services.Ai;
using LinguaReadApi.Utilities;
using Microsoft.Extensions.FileProviders; // Add this for StaticFileOptions
using System.IO; // Add this for Path.Combine
using Microsoft.AspNetCore.Http.Features; // Needed for FormOptions
using Microsoft.AspNetCore.Server.Kestrel.Core; // Needed for KestrelServerOptions
using DotNetEnv; // <-- Add this using directive
using LinguaReadApi.Authorization;
using LinguaReadApi.PersonalBackup;
using LinguaReadApi.LegacyBackupImport; // LEGACY-BACKUP-IMPORT
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity; // Keep one Identity using
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.ResponseCompression;
using System.Globalization;
using System.IO.Compression;
using System.Net;
// using Microsoft.AspNetCore.Identity.EntityFrameworkCore; // This namespace is not needed directly here

// --- Load .env file ---
if (!string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Testing", StringComparison.OrdinalIgnoreCase))
    Env.Load();

var builder = WebApplication.CreateBuilder(args.FirstOrDefault() == "host" ? [] : args);
// Do not log request URLs with media context or provider query strings.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var accountRuntime = new AccountRuntime();
builder.Services.AddSingleton(accountRuntime);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AccountThrottles>();
builder.Services.AddScoped<AccountSessions>();
builder.Services.AddPersonalBackup();
builder.Services.AddScoped<AccountLifecycle>();
builder.Services.AddScoped<OnlineAccounts>();
builder.Services.AddSingleton<IAccountMail, SmtpAccountMail>();
builder.Services.AddSingleton<RecoveryMailQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RecoveryMailQueue>());
builder.Services.AddLegacyBackupImport(builder.Configuration); // LEGACY-BACKUP-IMPORT

// --- Add Kestrel Configuration ---
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    // Keep a modest process-wide ceiling (30 MB, the framework default) so plain
    // JSON endpoints can't be used as a memory/DoS lever. The large-upload actions
    // (audiobooks, EPUBs, backup restore) opt in to higher limits per-endpoint via
    // [RequestSizeLimit], which overrides this global on a per-request basis.
    serverOptions.Limits.MaxRequestBodySize = 30L * 1024 * 1024; // 30 MB
});

// --- Add Form Options Configuration ---
builder.Services.Configure<FormOptions>(options =>
{
    // Modest global multipart ceiling to match Kestrel above. The upload actions
    // raise this per-endpoint via [RequestFormLimits(MultipartBodyLengthLimit = ...)],
    // which overrides this global, so big uploads keep working. Value/Key/Count limits
    // are left at framework defaults to keep the abuse surface small (the Texts batch
    // endpoints re-raise ValueLengthLimit in their own [RequestFormLimits] where needed).
    options.MultipartBodyLengthLimit = 30L * 1024 * 1024; // 30 MB
});

// --- Persist Data Protection keys ---
// Without this, ASP.NET Core stores keys in ~/.aspnet/DataProtection-Keys inside the
// container, which is lost whenever the container is rebuilt. That invalidates Identity
// token providers (password reset, email confirmation, 2FA) and any cookie/antiforgery
// payloads. Persist them to a mounted volume and pin the application name so keys remain
// valid across deployments.
//
// Default to a path relative to ContentRootPath so tests (which don't have /app writable)
// still work. In Docker, WORKDIR is /app so this resolves to /app/keys — matching the
// volume mount in docker-compose.yml.
if (!builder.Environment.IsEnvironment("Testing"))
{
    var dataProtectionKeysPath = Environment.GetEnvironmentVariable("DATA_PROTECTION_KEYS_PATH")
        ?? Path.Combine(builder.Environment.ContentRootPath, "keys");
    Directory.CreateDirectory(dataProtectionKeysPath);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath))
        .SetApplicationName("LinguaReadApi");
}

// Add services to the container.
builder.Services.AddSingleton<StudyImportSlots>();
builder.Services.AddControllers(options => options.Filters.Add<StudyImportFilter>());

// --- Response compression ---
// The reader payload (GET /api/texts/{id}: full content + every distinct word with
// translations) is the hottest response and is pure JSON. Compressing at the app rather
// than relying on nginx's on-the-fly gzip (a) preserves the strong ETags TextsController
// emits (nginx's gzip filter strips them, breaking PWA revalidation), (b) covers clients
// that talk to Kestrel directly (mobile builds, local dev), and (c) sends Brotli, which
// beats nginx's gzip level 6. nginx won't re-compress responses that already carry
// Content-Encoding. EnableForHttps is safe here: auth material lives in an httpOnly
// cookie, never in response bodies alongside reflected input (no BREACH surface).
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    // The terms CSV export is the largest plain-text download; text/csv isn't a default type.
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Append("text/csv");
});
// .NET 7+ maps Brotli Optimal to quality 4 — near-gzip CPU cost, better ratio.
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

// Process-wide cache, currently used for the language-config list that every
// translation request needs (see LanguageService).
builder.Services.AddMemoryCache();
// Configure DbContext with PostgreSQL
builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        npgsqlOptions =>
        {
            npgsqlOptions.ExecutionStrategy(dependencies => new LinguaReadNpgsqlRetryingExecutionStrategy(
                dependencies,
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(30),
                errorCodesToAdd: null));
            npgsqlOptions.CommandTimeout(60);
        });

    // Sensitive EF Core logging should be Development-only and explicitly opted in.
    if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Database:EnableSensitiveDataLogging"))
    {
        options.EnableSensitiveDataLogging();
    }
});

// --- Add ASP.NET Core Identity ---
// Make sure LinguaReadApi.Models.User exists and is the correct user class
builder.Services.AddIdentity<LinguaReadApi.Models.User, IdentityRole<Guid>>(options => // Specify Guid as the key type for IdentityRole
{
    // Configure identity options if needed (e.g., password requirements)
    options.SignIn.RequireConfirmedAccount = false; // Adjust as needed
    options.Password.RequireDigit = false;
    options.Password.RequiredLength = 12;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;
})
.AddEntityFrameworkStores<AppDbContext>() // Tell Identity to use your DbContext
.AddDefaultTokenProviders(); // Adds providers for password reset tokens, etc.
 
// --- Remove the two duplicate AddIdentity blocks ---
// Register HttpClient
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("AiProvider").RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = LinguaReadApi.Services.News.PublicAddressGuard.CreateHandler();
    handler.AllowAutoRedirect = false;
    return handler;
});
// Only operator-configured exact base URLs may reach local model servers.
// Never follow redirects from these trusted endpoints to another destination.
builder.Services.AddHttpClient("PrivateAiProvider").RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() =>
    new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
builder.Services.AddHttpClient(HardcoverService.ApiClientName, client =>
{
    client.BaseAddress = new Uri("https://api.hardcover.app/");
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(HardcoverService.UserAgent);
})
.RemoveAllLoggers()
.ConfigurePrimaryHttpMessageHandler(() =>
{
    var handler = LinguaReadApi.Services.News.PublicAddressGuard.CreateHandler();
    handler.AllowAutoRedirect = false;
    return handler;
});
builder.Services.AddHttpClient("HardcoverCover", client => client.Timeout = TimeSpan.FromSeconds(20))
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(LinguaReadApi.Services.News.PublicAddressGuard.CreateHandler);
// Reports carry learner data: refuse redirects and private/reserved destination IPs,
// including DNS rebinding. Relay host names also require an operator allowlist.
builder.Services.AddHttpClient("ReportWebhook", client => client.Timeout = TimeSpan.FromSeconds(20))
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() =>
    {
        var handler = LinguaReadApi.Services.News.PublicAddressGuard.CreateHandler();
        handler.AllowAutoRedirect = false;
        return handler;
    });

// Discord weekly report configuration and services
static bool IsDiscordReportsEnabled(IConfiguration configuration)
{
    var raw = configuration["Discord:Enabled"];
    if (string.IsNullOrWhiteSpace(raw))
    {
        raw = configuration["DISCORD_REPORTS_ENABLED"];
    }
    return bool.TryParse(raw, out var enabled) && enabled;
}

builder.Services.AddOptions<DiscordReportOptions>().Configure<IConfiguration>((options, configuration) =>
{
    var discordSection = configuration.GetSection("Discord");
    options.Enabled = IsDiscordReportsEnabled(configuration);
    if (bool.TryParse(discordSection["DryRun"], out var dryRun))
    {
        options.DryRun = dryRun;
    }
    if (int.TryParse(discordSection["PollIntervalMinutes"], out var pollMinutes))
    {
        options.PollIntervalMinutes = pollMinutes;
    }

    var relayHosts = new List<string>();
    foreach (var child in discordSection.GetSection("AllowedReportRelayHosts").GetChildren())
    {
        if (!string.IsNullOrWhiteSpace(child.Value))
        {
            relayHosts.Add(child.Value);
        }
    }

    var rawString = discordSection["AllowedReportRelayHosts"] ??
                    Environment.GetEnvironmentVariable("DISCORD_ALLOWED_REPORT_RELAY_HOSTS");
    if (!string.IsNullOrWhiteSpace(rawString))
    {
        relayHosts.AddRange(rawString.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    if (relayHosts.Count > 0)
    {
        options.AllowedReportRelayHosts = relayHosts
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
});
builder.Services.AddScoped<DiscordReportService>();
builder.Services.Configure<ExternalWritesOptions>(builder.Configuration.GetSection(ExternalWritesOptions.SectionName));
if (IsDiscordReportsEnabled(builder.Configuration))
{
    builder.Services.AddHostedService<WeeklyDiscordReportHostedService>();
}

// Register word-level translation providers (DeepL default; Wiktionary, Azure Translator, and
// Google Translate optional) and the per-user factory that selects between them.
// NOTE: the provider services are intentionally Scoped. The factory applies per-user credentials
// by mutating the resolved instance (UseAccessToken/UseCredentials/UseApiKey); a Scoped lifetime
// gives one instance per request, so those secrets can't bleed across users. Do NOT make these
// Singleton without first removing that mutable per-request state.
builder.Services.AddScoped<ITranslationService, DeepLTranslationService>();
builder.Services.AddScoped<DeepLTranslationService>();
builder.Services.AddScoped<WiktionaryTranslationService>();
builder.Services.AddScoped<AzureTranslationService>();
builder.Services.AddScoped<GoogleTranslationService>();
builder.Services.AddScoped<SharedDeepLQuota>();
builder.Services.AddScoped<IWordTranslationServiceFactory, WordTranslationServiceFactory>();

// Register the OpenAI-compatible provider services (OpenRouter, DeepSeek, ... see AiProviderCatalog)
builder.Services.AddScoped<OpenAiCompatibleChatClient>();
builder.Services.AddScoped<OpenAiCompatibleTranslationService>();
builder.Services.AddScoped<OpenAiCompatibleStoryGenerationService>();
builder.Services.AddScoped<OpenAiCompatibleSummarizationService>();

// Bind AI services to the selected provider from the user's settings.
builder.Services.AddScoped<ITranslationServiceFactory, TranslationServiceFactory>();
builder.Services.AddScoped<IStoryGenerationServiceFactory, StoryGenerationServiceFactory>();
builder.Services.AddScoped<ISummarizationServiceFactory, SummarizationServiceFactory>();

// Register Database Admin Service
builder.Services.AddScoped<IDatabaseAdminService, DatabaseAdminService>(); // <-- Add this line

// Word linking background processing
builder.Services.AddSingleton<WordLinkingChannel>();
builder.Services.AddHostedService<WordLinkingBackgroundService>();
// Signals StatsRecomputeService when the migration relink is done.
builder.Services.AddSingleton<MigrationSignal>();
// One-shot migration service: re-links any text below the current
// tokenizer version on startup (idempotent across restarts).
AddLegacyWorker<WordLinkingMigrationService>();
// One-shot move of SM-2-era SRS cards onto FSRS (idempotent across restarts).
AddLegacyWorker<LinguaReadApi.Services.Srs.SrsFsrsBackfillService>();
builder.Services.AddScoped<LinguaReadApi.Services.Srs.SrsAnalyticsService>();
// Nightly recompute of cached word stats (TotalWords/KnownWords/...)
// on Books and Texts. Drives the "% unknown" indicators in the UI.
// Registered as both a singleton (so an admin endpoint can trigger
// it on demand) and a hosted service (so the daily timer ticks).
builder.Services.AddSingleton<StatsRecomputeService>();
builder.Services.AddSingleton<IHostedService>(sp => accountRuntime.IsNewMode
    ? new DisabledHostedService() : sp.GetRequiredService<StatsRecomputeService>());

// News feeds: RSS/Atom articles imported as texts in the background. The fetcher's handler only
// connects to public addresses, since feed and article URLs come from users and feeds.
builder.Services.Configure<LinguaReadApi.Services.News.NewsFeedOptions>(
    builder.Configuration.GetSection(LinguaReadApi.Services.News.NewsFeedOptions.SectionName));
builder.Services.AddHttpClient<LinguaReadApi.Services.News.NewsFetcher>(LinguaReadApi.Services.News.NewsFetcher.ConfigureClient)
    .RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(LinguaReadApi.Services.News.PublicAddressGuard.CreateHandler);
builder.Services.AddSingleton<LinguaReadApi.Services.News.NewsFeedLocks>();
builder.Services.AddScoped<LinguaReadApi.Services.News.NewsFeedImporter>();
builder.Services.AddHostedService<LinguaReadApi.Services.News.NewsFeedBackgroundService>();

// Register Language Service (New)
builder.Services.AddScoped<ILanguageService, LanguageService>();
builder.Services.AddScoped<IUserActivityService, UserActivityService>(); // Register UserActivityService
builder.Services.AddScoped<IGoalProgressService, GoalProgressService>();
builder.Services.AddSingleton<HardcoverRateLimiter>();
builder.Services.AddSingleton<HardcoverSyncChannel>();
builder.Services.AddSingleton<HardcoverOperationLock>();
if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<HardcoverSyncBackgroundService>();
}
builder.Services.AddScoped<IHardcoverService, HardcoverService>();
builder.Services.AddScoped<ChapterDetectionService>();

// Local mode is explicit and retains every controller/ownership policy. It does
// not issue a cookie or a token that could survive switching back to passwords.
// Resolve the selection from the final host configuration, including test-host
// overrides. JWT options stay lazy and are never initialized in local mode.
builder.Services.AddOptions<AuthenticationOptions>().Configure<IConfiguration>((options, configuration) =>
{
    var scheme = accountRuntime.IsNewMode ? AccountSessions.Scheme :
        LocalMode.IsEnabled(configuration) ? LocalMode.Scheme : JwtBearerDefaults.AuthenticationScheme;
    options.DefaultAuthenticateScheme = scheme;
    options.DefaultChallengeScheme = scheme;
});
builder.Services.AddAuthentication()
.AddScheme<AuthenticationSchemeOptions, LocalOwnerAuthenticationHandler>(LocalMode.Scheme, _ => { })
.AddScheme<AuthenticationSchemeOptions, AccountSessionAuthenticationHandler>(AccountSessions.Scheme, _ => { })
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("JWT Key is not configured"))
        )
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var authHeader = context.Request.Headers.Authorization.ToString();
            if (!authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                var cookieToken = context.Request.Cookies[".LinguaRead.Auth"];
                if (!string.IsNullOrEmpty(cookieToken))
                {
                    context.Token = cookieToken;
                }
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            var id = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var stamp = context.Principal?.FindFirst("security_stamp")?.Value;
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
            var user = Guid.TryParse(id, out var userId) ? await db.Users.FindAsync(userId) : null;
            if (user == null || string.IsNullOrEmpty(stamp) || stamp != user.SecurityStamp)
            {
                context.Fail("Session revoked. Please sign in again.");
            }
        }
    };
});

// Shared gate for destructive admin endpoints (see AdminOnlyPolicy.cs for the
// single-user default-allow rationale).
builder.Services.AddSingleton<IAuthorizationHandler, AdminOnlyHandler>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AdminOnlyRequirement.PolicyName, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new AdminOnlyRequirement()))
    .AddPolicy(AdminOnlyRequirement.PresetPolicyName, policy => policy
        .RequireAuthenticatedUser()
        .AddRequirements(new AdminOnlyRequirement(allowsOnlineOperator: true)));

// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Configure CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowClientApp", policy =>
    {
        // In production the app should be served behind the same-origin Nginx reverse proxy.
        // If you need cross-origin access (e.g., separate domain), set:
        // - Cors:AllowedOrigins (appsettings / env) or
        // - CORS_ALLOWED_ORIGINS (comma-separated)
        var configuredOrigins =
            builder.Configuration["Cors:AllowedOrigins"] ??
            Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS") ??
            string.Empty;

        var origins = configuredOrigins
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (builder.Environment.IsDevelopment())
        {
            policy.WithOrigins("http://localhost:3000", "http://localhost:19006", "http://localhost", "http://127.0.0.1:3000");
        }
        else if (origins.Length > 0)
        {
            policy.WithOrigins(origins);
        }
        else
        {
            // Default production stance: no cross-origin calls allowed.
            policy.SetIsOriginAllowed(_ => false);
        }

        policy.WithMethods("GET", "POST", "PUT", "DELETE", "OPTIONS")
              .WithHeaders("Content-Type", "Authorization", "Accept", "X-Requested-With", "If-None-Match", "X-LinguaRead-Protocol")
              .WithExposedHeaders("ETag", "Last-Modified")
              .AllowCredentials();
    });
});

var app = builder.Build();

// Static hook (not DI) because the EF value converter lives in the cached model,
// which outlives any single scoped context.
var secretProtectorLogger = app.Services
    .GetRequiredService<ILoggerFactory>()
    .CreateLogger(typeof(UserSettingsSecretProtector).FullName!);
UserSettingsSecretProtector.Logger = secretProtectorLogger;
// The static outlives this host's ILoggerFactory, which is disposed with the host. Unhook it as
// soon as the host begins stopping so nothing logs through disposed providers (the Windows
// EventLog provider throws ObjectDisposedException). Matters when several hosts share a process,
// as the WebApplicationFactory tests do; leave it alone if a newer host has already replaced it.
void ClearSecretProtectorLogger()
{
    if (ReferenceEquals(UserSettingsSecretProtector.Logger, secretProtectorLogger))
    {
        UserSettingsSecretProtector.Logger = null;
    }
}
app.Lifetime.ApplicationStopping.Register(ClearSecretProtectorLogger);
app.Lifetime.ApplicationStopped.Register(ClearSecretProtectorLogger);

// Before anything that writes a response body (API JSON and static files alike).
app.UseResponseCompression();

// --- Add early exception logging middleware ---
app.Use(async (context, next) =>
{
    try
    {
        await next.Invoke();
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // Client disconnected; do not log as an unhandled error or attempt a 500 response.
    }
    catch (AccountOperationException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.Failure.Status;
        await context.Response.WriteAsJsonAsync(new { ex.Failure.Code, ex.Failure.Message });
    }
    catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.StatusCode;
        await context.Response.WriteAsJsonAsync(new
        {
            message = ex.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? "Request payload is too large."
                : "Bad request."
        });
    }
    catch (Exception ex)
    {
        // Log the exception details
        var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Unhandled exception caught early in pipeline for request {Path}", context.Request.Path);

        // Optionally re-throw or handle the response
        // For now, just log and let the default error handling potentially take over
        // (or return a generic 500 if needed)
        if (!context.Response.HasStarted) // Avoid writing if response already started
        {
             context.Response.StatusCode = 500;
             await context.Response.WriteAsync("An unexpected server error occurred.");
        }
        // Do not re-throw if you handle the response here
    }
});
// --- End early exception logging middleware ---

if (args.FirstOrDefault() == "host")
{
    using var scope = app.Services.CreateScope();
    await HostAccounts.RunAsync(scope.ServiceProvider, app.Configuration, app.Environment.ContentRootPath, args[1..]);
    return;
}

// Synthetic in-memory endpoint fixtures and the Swagger exporter have no
// PostgreSQL installation. A normally launched API always checks its database,
// including when an operator configures a Testing environment.
var serverAssembly = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
    .GetType().Assembly.GetName().Name;
var entryAssembly = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
var toolingHost = app.Environment.IsEnvironment("Testing") &&
    (serverAssembly == "Microsoft.AspNetCore.TestHost" || entryAssembly == "Swashbuckle.AspNetCore.Cli" ||
        entryAssembly == "dotnet-swagger");
if (!toolingHost || app.Configuration.GetValue<bool>("Auth:VerifyStartupInTesting"))
{
    using var scope = app.Services.CreateScope();
    await InstallationStartup.StartAsync(scope.ServiceProvider, app.Configuration, accountRuntime,
        app.Environment.ContentRootPath);

    // Rewrite existing plaintext secrets using the independent Data Protection keys.
    try
    {
        var protector = scope.ServiceProvider.GetService<IDataProtectionProvider>();
        if (protector != null)
        {
            var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
            await UserSettingsSecretsReencryptor.EncryptLegacyPlaintextAsync(dbOptions, protector, app.Logger);
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Failed to encrypt legacy plaintext user-settings secrets; continuing startup.");
    }
}
else if (AccountMode.Requested(app.Configuration) is AccountMode.SharedLocal or AccountMode.Online)
{
    accountRuntime.Configure(AccountMode.Requested(app.Configuration)!, app.Configuration,
        app.Configuration.GetValue<Guid>("Auth:TestInstallationId"),
        InstallationStartup.ResolveSigningKey(app.Configuration, null, AccountMode.SharedLocal));
}

if (!accountRuntime.IsNewMode && !LocalMode.IsEnabled(app.Configuration) && RecoveryToken.IsMisconfigured(app.Configuration))
    app.Logger.LogWarning("Auth:RecoveryToken (LINGUAREAD_RECOVERY_TOKEN) has an invalid format. Owner lockout recovery is disabled.");

app.UseMiddleware<LocalModeBoundaryMiddleware>();
app.UseMiddleware<AccountProxyBoundary>();
if (!accountRuntime.IsNewMode || accountRuntime.UseTrustedProxy)
    app.UseForwardedHeaders(ProxyTrust.CreateOptions(app.Configuration));
app.UseMiddleware<AccountRequestBoundary>();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment() && !accountRuntime.IsNewMode)
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "LinguaRead API V1");
    });
}

// IMPORTANT: Order matters for middleware
// Apply CORS policy *very* early, before routing
if (!accountRuntime.IsNewMode) app.UseCors("AllowClientApp");

app.UseRouting();

// Authentication runs before the static-file middlewares so the gate below can
// see context.User for requests to uploaded content.
app.UseAuthentication();
app.UseMiddleware<AccountEndpointGate>();

static bool TryMatchSinglePositiveIntSuffix(string normalizedPath, string prefix)
{
    if (!normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var suffix = normalizedPath.Substring(prefix.Length);
    if (suffix.Length == 0 || suffix.Contains('/'))
    {
        return false;
    }

    foreach (var ch in suffix)
    {
        if (ch is < '0' or > '9')
        {
            return false;
        }
    }

    return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0;
}

static bool IsAllowedMpvScopedRequest(HttpContext context)
{
    var rawPath = context.Request.Path.Value ?? string.Empty;
    if (rawPath.Contains('\\') ||
        rawPath.Contains('\0') ||
        rawPath.Contains("//", StringComparison.Ordinal) ||
        rawPath.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
        rawPath.Contains("%5c", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    foreach (var segment in rawPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
    {
        if (segment is "." or "..")
        {
            return false;
        }
    }

    var normalized = rawPath.Length > 1 ? rawPath.TrimEnd('/') : rawPath;
    if (string.IsNullOrEmpty(normalized))
    {
        normalized = "/";
    }

    var method = context.Request.Method;
    var path = new PathString(normalized);

    if ((HttpMethods.IsGet(method) || HttpMethods.IsPost(method)) &&
        path.StartsWithSegments("/api/mpv", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (HttpMethods.IsGet(method) &&
        string.Equals(normalized, "/api/languages", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (HttpMethods.IsPost(method) &&
        string.Equals(normalized, "/api/words", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (HttpMethods.IsPut(method) &&
        TryMatchSinglePositiveIntSuffix(normalized, "/api/words/"))
    {
        return true;
    }

    if (HttpMethods.IsPost(method) &&
        string.Equals(normalized, "/api/activity/logListening", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (HttpMethods.IsPut(method) &&
        string.Equals(normalized, "/api/activity/audiolessonprogress", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    if (HttpMethods.IsGet(method) &&
        TryMatchSinglePositiveIntSuffix(normalized, "/api/activity/audiolessonprogress/"))
    {
        return true;
    }

    if (HttpMethods.IsPost(method) &&
        (string.Equals(normalized, "/api/translation", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(normalized, "/api/sentencetranslation", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(normalized, "/api/sentencetranslation/selection", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(normalized, "/api/sentencetranslation/explain", StringComparison.OrdinalIgnoreCase)))
    {
        return true;
    }

    return false;
}

// Default-deny gate for scoped mpv tokens before protected static mounts and authorization.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true &&
        context.User.HasClaim("scope", "mpv") &&
        !IsAllowedMpvScopedRequest(context))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            message = "This endpoint is not accessible with a scoped mpv token."
        });
        return;
    }

    await next();
});

// User-uploaded content (audio lessons, audiobook tracks, EPUB images, Hardcover covers) lives
// under wwwroot with guessable paths (e.g. /audiobooks/{bookId}/track_1.mp3). Static-file
// middleware never consults authorization, so gate these prefixes explicitly: require
// authentication AND that the content belongs to the caller — otherwise any logged-in
// user could read another user's media by guessing the path. The web client requests
// them same-origin, so the httpOnly auth cookie is sent automatically.
// These prefixes are also the ONLY static mounts (see below).
string[] protectedStaticPrefixes = ["/audio_lessons", "/audiobooks", "/epub_assets", "/hardcover-covers"];

// audio_lessons/{userId}/file, epub_assets/{userId}/{bookId}/... and hardcover-covers/{userId:N}/...
// embed the owner's user id in the path (free check); audiobooks/{bookId}/... key on an int book
// id and need a DB lookup.
static async Task<bool> CallerOwnsProtectedContentAsync(HttpContext context)
{
    if (!Guid.TryParse(context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
    {
        return false;
    }

    var path = context.Request.Path;
    if (string.IsNullOrEmpty(path.Value) || HasUnsafePathCharactersOrDotSegments(path.Value))
    {
        return false;
    }

    string matchedPrefix;
    PathString rest;
    var isAudiobook = false;

    if (path.StartsWithSegments("/audio_lessons", out rest))
    {
        matchedPrefix = "audio_lessons";
    }
    else if (path.StartsWithSegments("/epub_assets", out rest))
    {
        matchedPrefix = "epub_assets";
    }
    else if (path.StartsWithSegments("/hardcover-covers", out rest))
    {
        matchedPrefix = "hardcover-covers";
    }
    else if (path.StartsWithSegments("/audiobooks", out rest))
    {
        matchedPrefix = "audiobooks";
        isAudiobook = true;
    }
    else
    {
        return false;
    }

    if (string.IsNullOrEmpty(rest.Value) || HasUnsafePathCharactersOrDotSegments(rest.Value))
    {
        return false;
    }

    var segments = rest.Value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
    if (segments.Length == 0 || segments.Any(static s => s is "." or ".."))
    {
        return false;
    }

    var ownerSegment = segments[0];
    int bookId = 0;
    if (isAudiobook)
    {
        if (!int.TryParse(ownerSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out bookId))
        {
            return false;
        }
    }
    else
    {
        if (!Guid.TryParse(ownerSegment, out var ownerId) || ownerId != userId)
        {
            return false;
        }
    }

    // Defense-in-depth: verify the resolved candidate path stays strictly inside wwwroot/{prefix}/{ownerSegment}/.
    try
    {
        var hostEnv = context.RequestServices.GetRequiredService<IWebHostEnvironment>();
        var webRoot = BookAssetStorage.ResolveWebRoot(environment: hostEnv);
        var prefixRoot = Path.GetFullPath(Path.Combine(webRoot, matchedPrefix));
        var prefixRootWithSep = EnsureTrailingSeparator(prefixRoot);
        var ownerRoot = Path.GetFullPath(Path.Combine(prefixRoot, ownerSegment));
        var ownerRootWithSep = EnsureTrailingSeparator(ownerRoot);
        var candidatePath = Path.GetFullPath(Path.Combine([prefixRoot, .. segments]));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!ownerRoot.StartsWith(prefixRootWithSep, comparison) ||
            !candidatePath.StartsWith(ownerRootWithSep, comparison))
        {
            return false;
        }
    }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
    {
        return false;
    }

    if (isAudiobook)
    {
        var db = context.RequestServices.GetRequiredService<AppDbContext>();
        return await db.Books.AnyAsync(b => b.BookId == bookId && b.UserId == userId);
    }

    if (context.RequestServices.GetRequiredService<AccountRuntime>().IsNewMode &&
        matchedPrefix is "epub_assets" or "hardcover-covers")
    {
        if (segments[^1].EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return false;
        var db = context.RequestServices.GetRequiredService<AppDbContext>();
        if (matchedPrefix == "hardcover-covers")
        {
            if (segments.Length != 2) return false;
            var cover = $"hardcover-covers/{segments[0]}/{segments[1]}";
            return await db.Books.AsNoTracking().AnyAsync(b => b.UserId == userId &&
                (b.CoverImagePath == cover || b.CoverImagePath == "/" + cover), context.RequestAborted);
        }
        if (segments.Length != 3) return false;
        if (segments[1] == "news")
        {
            var photo = $"epub_assets/{segments[0]}/news/{segments[2]}";
            return await db.Texts.AsNoTracking().AnyAsync(t => t.UserId == userId &&
                (t.ImagePath == photo || t.ImagePath == "/" + photo), context.RequestAborted);
        }
        if (!int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out bookId)) return false;
        var book = await db.Books.AsNoTracking()
            .Where(b => b.BookId == bookId && b.UserId == userId)
            .Select(b => new { b.CoverImagePath })
            .SingleOrDefaultAsync();
        if (book == null) return false;
        var expectedRelative = $"epub_assets/{segments[0]}/{bookId}/{segments[2]}";
        if (string.Equals(book.CoverImagePath?.TrimStart('/'), expectedRelative, StringComparison.Ordinal))
            return true;
        return await db.Texts.AsNoTracking()
            .Where(t => t.BookId == bookId && t.UserId == userId && t.StructuredContent != null)
            .AnyAsync(t => t.StructuredContent!.Contains(expectedRelative));
    }

    return true;

    static bool HasUnsafePathCharactersOrDotSegments(string value)
    {
        if (value.Contains('\\') || value.Contains('\0'))
        {
            return true;
        }

        foreach (var segment in value.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
            {
                return true;
            }
        }

        return false;
    }

    static string EnsureTrailingSeparator(string directoryPath) =>
        directoryPath.EndsWith(Path.DirectorySeparatorChar)
            ? directoryPath
            : directoryPath + Path.DirectorySeparatorChar;
}

app.Use(async (context, next) =>
{
    if (protectedStaticPrefixes.Any(prefix => context.Request.Path.StartsWithSegments(prefix)))
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (!await CallerOwnsProtectedContentAsync(context))
        {
            context.Response.StatusCode = accountRuntime.IsNewMode ? StatusCodes.Status404NotFound : StatusCodes.Status403Forbidden;
            return;
        }
    }
    await next();
});

// Serve uploaded content through one mount per gated prefix, and nothing else from wwwroot.
// A mount matches its RequestPath with the same StartsWithSegments test the gate uses, so only
// requests the gate has checked can reach a file. Do NOT add a catch-all app.UseStaticFiles():
// "//audiobooks/1/track_1.mp3" fails the gate's prefix test, and a wwwroot-wide file provider
// trims the leading slashes and would serve it without authentication.
var configuredWebRoot = BookAssetStorage.ResolveWebRoot(environment: app.Environment);
foreach (var prefix in protectedStaticPrefixes)
{
    var directory = Path.Combine(configuredWebRoot, prefix.TrimStart('/'));
    Directory.CreateDirectory(directory); // PhysicalFileProvider requires the root to exist
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(directory),
        RequestPath = prefix,
        // Only this prefix's media types: any other extension (x.html, x.js) is a 404, even for the owner.
        ContentTypeProvider = UploadedContentTypes.For(prefix),
        OnPrepareResponse = UploadedContentTypes.SandboxScriptableFiles
    });
}

// Previous news importers wrote to the working directory's wwwroot even when the host
// configured another root. Add a fallback for those raster photos after the usual media gate.
if (!accountRuntime.IsNewMode && BookAssetStorage.PreviousNewsWebRoot(configuredWebRoot) is { } previousNewsWebRoot)
{
    var previousNewsAssets = Path.Combine(previousNewsWebRoot, "epub_assets");
    if (Directory.Exists(previousNewsAssets))
    {
        app.UseWhen(context => TryGetPreviousNewsImageTextId(context.Request.Path, out _), branch =>
        {
            branch.Use(async (context, next) =>
            {
                // The media gate already verified the owner. Require the article to still reference
                // this fallback file, including after a deletion whose file cleanup failed.
                TryGetPreviousNewsImageTextId(context.Request.Path, out var textId);
                var ownerId = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
                var relativePath = context.Request.Path.Value!.TrimStart('/');
                var db = context.RequestServices.GetRequiredService<AppDbContext>();
                if (!await db.Texts.AsNoTracking().AnyAsync(t => t.TextId == textId && t.UserId == ownerId &&
                    (t.ImagePath == relativePath ||
                     (t.StructuredContent != null && t.StructuredContent.Contains(relativePath))), context.RequestAborted))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                await next();
            });
            branch.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(previousNewsAssets),
                RequestPath = "/epub_assets",
                ContentTypeProvider = UploadedContentTypes.For("/epub_assets"),
                OnPrepareResponse = UploadedContentTypes.SandboxScriptableFiles
            });
        });
    }
}

static bool TryGetPreviousNewsImageTextId(PathString path, out int textId)
{
    textId = 0;
    if (!path.StartsWithSegments("/epub_assets", out var rest) || rest.Value is not { } value)
        return false;

    var parts = value.Split('/');
    if (parts.Length != 4 || !Guid.TryParseExact(parts[1], "D", out _) || parts[2] != BookAssetStorage.NewsImageFolder)
        return false;

    return Path.GetExtension(parts[3]) is ".jpg" or ".png" or ".gif" or ".webp" or ".avif" &&
        int.TryParse(Path.GetFileNameWithoutExtension(parts[3]), NumberStyles.None, CultureInfo.InvariantCulture, out textId) &&
        textId > 0;
}

// Apply CORS before authentication - Redundant comment, UseCors moved up
// app.UseCors("AllowClientApp"); // Moved up

// UseAuthentication moved above the static-file middlewares (uploaded-content gate).
app.UseAuthorization();

// Lightweight CSRF protection for cookie-based auth.
// Cross-origin forms cannot set custom headers, so requiring X-Requested-With
// on mutating requests prevents CSRF when using SameSite=Lax cookies.
app.Use(async (context, next) =>
{
    if (!accountRuntime.IsNewMode && context.Request.Cookies.ContainsKey(".LinguaRead.Auth") &&
        !HttpMethods.IsGet(context.Request.Method) &&
        !HttpMethods.IsHead(context.Request.Method) &&
        !HttpMethods.IsOptions(context.Request.Method))
    {
        if (!context.Request.Headers.ContainsKey("X-Requested-With"))
        {
            context.Response.StatusCode = 403;
            await context.Response.WriteAsync("Missing CSRF header");
            return;
        }
    }
    await next();
});

app.MapControllers();

// Nginx forwards a bodyless POST through the usual authorization and CSRF gates
// before buffering large uploads. The upload endpoints validate the full request.
var uploadAuthorization = app.MapGroup("/api/internal/upload")
    .ExcludeFromDescription()
    .RequireAuthorization();
uploadAuthorization.MapPost("/session", async (HttpContext context, AccountRuntime runtime) =>
{
    if (runtime.IsNewMode &&
        context.Request.Headers.TryGetValue("X-Upload-Content-Length", out var rawLength) &&
        !string.IsNullOrWhiteSpace(rawLength) &&
        (!long.TryParse(rawLength.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
         length > 33L * 1024 * 1024))
    {
        await AccountEndpointGate.Reject(context, StatusCodes.Status403Forbidden, "upload_limit_exceeded");
        return Results.Empty;
    }
    return Results.NoContent();
});
uploadAuthorization.MapPost("/audio", async (HttpContext context, AccountRuntime runtime) =>
{
    if (runtime.IsNewMode &&
        context.Request.Headers.TryGetValue("X-Upload-Content-Length", out var rawLength) &&
        !string.IsNullOrWhiteSpace(rawLength) &&
        (!long.TryParse(rawLength.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
         length > AudioImportLimits.RequestBytes))
    {
        await AccountEndpointGate.Reject(context, StatusCodes.Status403Forbidden, "upload_limit_exceeded");
        return Results.Empty;
    }
    return Results.NoContent();
});
uploadAuthorization.MapPost("/personal-backup", (HttpContext context, AccountRuntime runtime,
    Microsoft.Extensions.Options.IOptions<PersonalBackupOptions> options) =>
{
    if (!runtime.IsNewMode) return Results.StatusCode(StatusCodes.Status403Forbidden);
    var raw = context.Request.Headers["X-Upload-Content-Length"];
    if (!string.IsNullOrEmpty(raw) && (!long.TryParse(raw.ToString(), NumberStyles.None,
        CultureInfo.InvariantCulture, out var length) || length > options.Value.MaxBytes))
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    return Results.NoContent();
});
uploadAuthorization.MapPost("/admin", () => Results.NoContent())
    .RequireAuthorization(AdminOnlyRequirement.PolicyName);

// Configure Kestrel to use port 5000.
// Wrapped in try/catch so design-time tooling that runs the assembly without
// a live server (e.g. Swashbuckle.AspNetCore.Cli's `dotnet swagger tofile`,
// used to generate TypeScript types for the frontend) doesn't crash on the
// missing IServerAddressesFeature. Production behavior is unchanged.
try
{
    app.Urls.Clear();
    app.Urls.Add(accountRuntime.IsNewMode ? AccountListenUrl(accountRuntime) : LocalMode.ListenUrl(app.Configuration));
}
catch (InvalidOperationException)
{
    // No IServerAddressesFeature available — running under design-time tooling.
}

app.Run();

void AddLegacyWorker<T>() where T : class, IHostedService
{
    builder.Services.AddSingleton<IHostedService>(sp => accountRuntime.IsNewMode
        ? new DisabledHostedService() : ActivatorUtilities.CreateInstance<T>(sp));
}

static string AccountListenUrl(AccountRuntime runtime)
{
    if (runtime.UseTrustedProxy) return "http://0.0.0.0:5000";
    var host = runtime.Mode == AccountMode.SharedLocal
        ? runtime.PublicOrigin!.HostNameType == UriHostNameType.IPv6 ? "[::1]"
          : string.Equals(runtime.PublicOrigin.Host, "localhost", StringComparison.OrdinalIgnoreCase) ? "localhost"
          : "127.0.0.1"
        : "0.0.0.0";
    return $"{runtime.PublicOrigin!.Scheme}://{host}:{runtime.PublicOrigin.Port}";
}

internal sealed class DisabledHostedService : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public partial class Program { }
