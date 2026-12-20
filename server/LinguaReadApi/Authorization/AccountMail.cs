using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Threading.Channels;

namespace LinguaReadApi.Authorization;

internal sealed record AccountAddress(string Key, string Value)
{
    private static readonly IdnMapping Idn = new();

    public static AccountAddress? TryNormalize(string? value)
    {
        var trimmed = value?.Trim();
        if (trimmed is not { Length: > 0 and <= 254 } || trimmed.Any(char.IsControl) ||
            !MailAddress.TryCreate(trimmed, out var address) ||
            !string.Equals(trimmed, address.Address, StringComparison.Ordinal) ||
            !address.User.All(char.IsAscii) || string.IsNullOrEmpty(address.Host))
            return null;
        try
        {
            if (address.Host.EndsWith('.')) return null;
            var asciiHost = Idn.GetAscii(address.Host);
            var canonical = $"{address.User}@{asciiHost}";
            if (canonical.Length > 254 || !MailAddress.TryCreate(canonical, out _)) return null;
            var key = canonical.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            return key.Length <= 254 ? new(key, canonical) : null;
        }
        catch (ArgumentException) { return null; }
    }

    public static AccountAddress Require(string? value) => TryNormalize(value) ??
        throw AccountLifecycle.Failure(400, "invalid_email", "Provide a valid email address.");
}

public sealed record AccountMessage(string Recipient, string Subject, string Body);

public interface IAccountMail
{
    Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken);
}

public sealed class SmtpAccountMail(IConfiguration configuration, ILogger<SmtpAccountMail> logger) : IAccountMail
{
    // The pilot may send to one controlled mailbox. An explicitly empty or
    // malformed restriction disables delivery. Never redirect another user's proof.
    internal static bool RecipientAllowed(string? restriction, string recipient) =>
        restriction is null ||
        (AccountAddress.TryNormalize(restriction) is { } allowed &&
         AccountAddress.TryNormalize(recipient) is { } actual &&
         allowed.Value.Equals(actual.Value, StringComparison.Ordinal));

    internal static async Task<string?> PasswordAsync(IConfiguration settings, CancellationToken ct)
    {
        if (settings["Mail:PasswordFile"] is not { } path)
            return settings["Mail:Password"];
        if (!Path.IsPathFullyQualified(path) || AccountMode.Read(settings, "Mail:Password") != null)
            throw new InvalidOperationException("Specify only an absolute SMTP password file.");
        var secret = (await File.ReadAllTextAsync(path, ct)).TrimEnd('\r', '\n');
        if (string.IsNullOrWhiteSpace(secret) || secret.Any(char.IsControl))
            throw new InvalidOperationException("Invalid SMTP password file.");
        return secret;
    }

    public async Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken)
    {
        if (!RecipientAllowed(configuration["Mail:OnlyRecipient"], message.Recipient))
        {
            logger.LogWarning("Account mail blocked by the pilot recipient restriction.");
            return false;
        }
        var host = AccountMode.Read(configuration, "Mail:Host");
        var from = AccountMode.Read(configuration, "Mail:From");
        if (host == null || from == null)
        {
            logger.LogWarning("Account mail is unavailable because Mail:Host or Mail:From is missing.");
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if (!configuration.GetValue("Mail:StartTls", true))
                throw new InvalidOperationException("Account mail requires STARTTLS.");
            using var client = new SmtpClient(host, configuration.GetValue("Mail:Port", 587))
            {
                EnableSsl = true,
                DeliveryMethod = SmtpDeliveryMethod.Network
            };
            if (AccountMode.Read(configuration, "Mail:Username") is { } username)
            {
                var password = await PasswordAsync(configuration, timeout.Token);
                if (string.IsNullOrWhiteSpace(password))
                    throw new InvalidOperationException("Missing SMTP password.");
                client.Credentials = new NetworkCredential(username, password);
            }
            using var email = new MailMessage(new MailAddress(from), new MailAddress(message.Recipient))
            {
                Subject = message.Subject,
                Body = message.Body
            };
            await client.SendMailAsync(email, timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // SMTP exceptions can contain addresses or server transcript text.
            logger.LogWarning("Account mail failed ({FailureType}).", ex.GetType().Name);
            return false;
        }
    }
}

public sealed class RecoveryMailQueue(AccountRuntime runtime, IAccountMail mail, IServiceScopeFactory scopes,
    TimeProvider clock, ILogger<RecoveryMailQueue> logger)
    : BackgroundService
{
    private const int MaxAttempts = 3;
    private const int Capacity = 64;
    private const int FreshBurstLimit = 2;
    private static readonly TimeSpan[] RetryBackoff = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    private sealed record ResetGrant(Guid UserId, string Digest, DateTimeOffset ExpiresAt);
    private sealed record Delivery(AccountMessage Message, ResetGrant? Grant, int Attempts = 0);

    private readonly object _queueLock = new();
    private readonly Queue<Delivery> _notifications = new();
    private readonly Queue<Guid> _resetOrder = new();
    private readonly Dictionary<Guid, Delivery> _freshResets = new();
    private readonly PriorityQueue<Delivery, DateTimeOffset> _retries = new();
    private readonly Channel<byte> _wakeSignal = Channel.CreateBounded<byte>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

    public void Enqueue(AccountMessage message)
    {
        var accepted = false;
        lock (_queueLock)
        {
            if (_notifications.Count < Capacity)
            {
                _notifications.Enqueue(new Delivery(message, null));
                accepted = true;
            }
        }
        if (accepted) _wakeSignal.Writer.TryWrite(0);
        else logger.LogWarning("The account notification mail queue is full.");
    }

    internal void EnqueueReset(AccountMessage message, string digest, DateTimeOffset expiresAt) =>
        EnqueueReset(Guid.NewGuid(), message, digest, expiresAt);

    internal void EnqueueReset(Guid userId, AccountMessage message, string digest, DateTimeOffset expiresAt)
    {
        var delivery = new Delivery(message, new(userId, digest, expiresAt));
        var accepted = false;
        lock (_queueLock)
        {
            if (_freshResets.ContainsKey(userId))
            {
                // Coalesce in place for the same user without consuming another slot.
                _freshResets[userId] = delivery;
                accepted = true;
            }
            else if (_freshResets.Count < Capacity)
            {
                _freshResets[userId] = delivery;
                _resetOrder.Enqueue(userId);
                accepted = true;
            }
        }
        if (accepted) _wakeSignal.Writer.TryWrite(0);
        else logger.LogWarning("The account recovery mail queue is full.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (runtime.Mode != AccountMode.Online) return;
        var freshBurst = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            Delivery? delivery = null;
            TimeSpan? waitDelay = null;
            lock (_queueLock)
            {
                var now = clock.GetUtcNow();
                if (_notifications.Count > 0)
                {
                    delivery = _notifications.Dequeue();
                }
                else
                {
                    var retryDue = _retries.TryPeek(out _, out var dueAt) && dueAt <= now;
                    if (_freshResets.Count > 0 && (!retryDue || freshBurst < FreshBurstLimit))
                    {
                        while (_resetOrder.Count > 0)
                        {
                            var userId = _resetOrder.Dequeue();
                            if (_freshResets.Remove(userId, out var reset))
                            {
                                delivery = reset;
                                freshBurst = retryDue ? freshBurst + 1 : 0;
                                break;
                            }
                        }
                    }
                    else if (retryDue)
                    {
                        delivery = _retries.Dequeue();
                        freshBurst = 0;
                    }
                    else if (_retries.TryPeek(out _, out var nextDue))
                    {
                        waitDelay = nextDue - now;
                    }
                }
            }

            if (delivery == null)
            {
                if (waitDelay is { } delay && delay > TimeSpan.Zero)
                    await WaitForFirstAttemptOrRetryAsync(delay, stoppingToken);
                else
                    await _wakeSignal.Reader.WaitToReadAsync(stoppingToken);
                while (_wakeSignal.Reader.TryRead(out _)) { }
                continue;
            }

            if (await TryDeliverAsync(delivery, stoppingToken)) continue;
            var attempts = delivery.Attempts + 1;
            var retryDelay = attempts <= RetryBackoff.Length ? RetryBackoff[attempts - 1] : RetryBackoff[^1];
            var retryAt = clock.GetUtcNow().Add(retryDelay);
            lock (_queueLock)
            {
                var supersededInFresh = delivery.Grant is { } g && _freshResets.ContainsKey(g.UserId);
                if (!supersededInFresh && attempts < MaxAttempts && _retries.Count < Capacity &&
                    (delivery.Grant == null || retryAt < delivery.Grant.ExpiresAt))
                {
                    _retries.Enqueue(delivery with { Attempts = attempts }, retryAt);
                }
                else
                {
                    logger.LogWarning("Queued recovery mail dropped after {Attempts} attempts.", attempts);
                }
            }
        }
    }

    private async Task WaitForFirstAttemptOrRetryAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var arrival = _wakeSignal.Reader.WaitToReadAsync(wake.Token).AsTask();
        var retry = Task.Delay(delay, clock, wake.Token);
        var ready = await Task.WhenAny(arrival, retry);
        await wake.CancelAsync();
        await ready;
    }

    // A grant that can no longer be used has finished processing even if no mail was sent.
    private async Task<bool> TryDeliverAsync(Delivery delivery, CancellationToken stoppingToken)
    {
        try
        {
            if (delivery.Grant is { } grant)
            {
                if (grant.ExpiresAt <= clock.GetUtcNow()) return true;
                await using var scope = scopes.CreateAsyncScope();
                var accounts = scope.ServiceProvider.GetRequiredService<OnlineAccounts>();
                if (!await accounts.IsResetDeliveryCurrentAsync(grant.Digest, delivery.Message.Recipient, stoppingToken)
                    || grant.ExpiresAt <= clock.GetUtcNow())
                    return true;
            }

            return await mail.SendAsync(delivery.Message, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("Queued recovery mail failed ({FailureType}).", ex.GetType().Name);
            return false;
        }
    }
}
