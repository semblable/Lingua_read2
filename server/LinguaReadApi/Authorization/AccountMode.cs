using System.Security.Cryptography;
using System.Net;
using Microsoft.IdentityModel.Tokens;

namespace LinguaReadApi.Authorization;

public static class AccountMode
{
    public const string Legacy = "legacy-owner";
    public const string SharedLocal = "shared-local";
    public const string Online = "online";

    public static string? Requested(IConfiguration configuration)
    {
        var standard = Read(configuration, "Auth:AccountMode");
        var installer = Read(configuration, "LINGUAREAD_ACCOUNT_MODE");
        if (standard != null && installer != null && standard != installer)
            throw new InvalidOperationException("Auth:AccountMode and LINGUAREAD_ACCOUNT_MODE disagree.");
        var mode = standard ?? installer;
        if (mode != null && mode != Legacy && mode != SharedLocal && mode != Online)
            throw new InvalidOperationException("Auth:AccountMode must be legacy-owner, shared-local or online.");
        return mode;
    }

    public static string? Read(IConfiguration configuration, string key) =>
        string.IsNullOrWhiteSpace(configuration[key]) ? null : configuration[key]!.Trim();
}

public sealed class AccountRuntime
{
    public string Mode { get; internal set; } = AccountMode.Legacy;
    public Guid InstallationId { get; internal set; }
    public bool IsNewMode => Mode != AccountMode.Legacy;
    public Uri? PublicOrigin { get; private set; }
    public bool UseTrustedProxy { get; private set; }
    internal IPNetwork[] LoopbackProxyClientNetworks { get; private set; } = [];
    public SymmetricSecurityKey? SigningKey { get; private set; }
    // LEGACY-BACKUP-IMPORT
    public bool LegacyBackupImportEnabled { get; internal set; }

    internal void Configure(string mode, IConfiguration configuration, Guid installationId, byte[]? persistedKey)
    {
        Mode = mode;
        InstallationId = installationId;
        if (!IsNewMode)
        {
            LegacyBackupImportEnabled = false; // LEGACY-BACKUP-IMPORT
            return;
        }
        // LEGACY-BACKUP-IMPORT
        LegacyBackupImportEnabled = configuration.GetValue<bool>("LegacyBackupImport:Enabled");

        if (configuration.GetValue<bool>("Auth:LocalMode") || configuration.GetValue<bool>("Auth:LocalProxy") ||
            configuration.GetValue<bool>("LINGUAREAD_LOCAL_MODE") ||
            new[] { "Auth:InitialPassword", "Auth:SetupToken", "Auth:RecoveryToken", "Admin:AllowedUserIds",
                "LINGUAREAD_PASSWORD", "LINGUAREAD_SETUP_TOKEN", "LINGUAREAD_RECOVERY_TOKEN" }
                .Any(key => AccountMode.Read(configuration, key) != null))
            throw new InvalidOperationException("The selected account mode cannot use legacy authentication or administrator settings.");

        if (!Uri.TryCreate(configuration["Auth:PublicOrigin"], UriKind.Absolute, out var origin) ||
            (origin.Scheme != "https" && origin.Scheme != "http") || origin.AbsolutePath != "/" ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0 || origin.UserInfo.Length != 0)
            throw new InvalidOperationException("Auth:PublicOrigin must be a single HTTP or HTTPS origin.");
        if (mode == AccountMode.SharedLocal && !LocalMode.IsLoopbackHost(origin.Host))
            throw new InvalidOperationException("Shared-local mode requires a loopback public origin.");
        if (mode == AccountMode.Online && origin.Scheme != "https")
            throw new InvalidOperationException("Online mode requires an HTTPS public origin.");
        PublicOrigin = origin;
        UseTrustedProxy = configuration.GetValue<bool>("Auth:UseTrustedProxy");
        LoopbackProxyClientNetworks = (configuration.GetSection("Auth:LoopbackProxyClientNetworks").Get<string[]>() ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(IPNetwork.Parse).ToArray();
        if (LoopbackProxyClientNetworks.Length != 0 && (mode != AccountMode.SharedLocal || !UseTrustedProxy))
            throw new InvalidOperationException("Auth:LoopbackProxyClientNetworks requires shared-local mode with trusted proxy enabled.");
        if (AccountMode.Read(configuration, "Auth:ProfileSigningKey") is { } configuredKey)
        {
            var bytes = Convert.FromBase64String(configuredKey);
            if (persistedKey != null && !CryptographicOperations.FixedTimeEquals(persistedKey, bytes))
                throw new InvalidOperationException("The supplied signing key differs from the installation signing key.");
            persistedKey = bytes;
        }
        if (persistedKey is not { Length: >= 32 })
            throw new InvalidOperationException("A profile signing key of at least 32 bytes is required.");
        SigningKey = new SymmetricSecurityKey(persistedKey);
    }
}
