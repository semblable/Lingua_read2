namespace LinguaReadApi.Models;

public sealed class AccountInstallation
{
    public const int Singleton = 1;
    public int Slot { get; set; } = Singleton;
    public Guid Id { get; set; }
    public required string Mode { get; set; }
    public Guid Generation { get; set; }
    public bool Ready { get; set; }
    public bool BootstrapClosed { get; set; }
    public bool IssuanceEnabled { get; set; }
    public bool RedemptionEnabled { get; set; }
    public bool LearnerAccessEnabled { get; set; }
    public int EmailNormalizationVersion { get; set; }
    public string? ConversionCheckpoint { get; set; }
}

public sealed class AccountAccess
{
    public const string Profile = "profile";
    public const string Operator = "operator";
    public const string Learner = "learner";

    public Guid UserId { get; set; }
    public required string Mode { get; set; }
    public required string Role { get; set; }
    public bool Enabled { get; set; }
    public required string DisplayName { get; set; }
    public string? NormalizedProfileName { get; set; }
}

// One current UTC month per account. The operator owns the policy and aggregate
// counter, so removing or suspending a learner cannot replenish the pool.
public sealed class AccountDeepLQuota
{
    [System.ComponentModel.DataAnnotations.Key]
    public Guid UserId { get; set; }
    public bool Enabled { get; set; }
    public int LearnerLimit { get; set; } = 50_000;
    public int TotalLimit { get; set; } = 250_000;
    public int Month { get; set; }
    public int Used { get; set; }
}

public sealed class AccountEmailClaim
{
    public const string Verified = "verified";
    public const string Enrollment = "enrollment";
    public const string EmailChange = "email-change";

    public required string AddressKey { get; set; }
    public required string Address { get; set; }
    public Guid HolderId { get; set; }
    public required string Purpose { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class AccountEnrollment
{
    public Guid Id { get; set; }
    public Guid? ExistingUserId { get; set; }
    public required string Role { get; set; }
    public required string AddressKey { get; set; }
    public required string Address { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public bool Activated { get; set; }
}

public sealed class AccountGrant
{
    public required string Digest { get; set; }
    public required string Purpose { get; set; }
    public Guid Generation { get; set; }
    public Guid TargetId { get; set; }
    public string? AddressKey { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public bool Consumed { get; set; }
}

public sealed class AccountBrowserSession
{
    public Guid Id { get; set; }
    public Guid Context { get; set; }
    public Guid UserId { get; set; }
    public Guid Generation { get; set; }
    public required string Stamp { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastActivityAt { get; set; }
    public bool PersistentOnline { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class AccountAudit
{
    public long Id { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? TargetId { get; set; }
    public required string Action { get; set; }
    public required string Result { get; set; }
    public DateTimeOffset At { get; set; }
}
