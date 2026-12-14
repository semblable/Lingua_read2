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
    public async Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken)
    {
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
            using var client = new SmtpClient(host, configuration.GetValue("Mail:Port", 587))
            {
                EnableSsl = configuration.GetValue("Mail:StartTls", true),
                DeliveryMethod = SmtpDeliveryMethod.Network
            };
            if (AccountMode.Read(configuration, "Mail:Username") is { } username)
                client.Credentials = new NetworkCredential(username, configuration["Mail:Password"]);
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
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private sealed record ResetGrant(string Digest, DateTimeOffset ExpiresAt);
    private sealed record Delivery(AccountMessage Message, ResetGrant? Grant, int Attempts = 0);

    private readonly Channel<Delivery> _firstAttempts = Channel.CreateBounded<Delivery>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public void Enqueue(AccountMessage message) => Enqueue(new Delivery(message, null));

    internal void EnqueueReset(AccountMessage message, string digest, DateTimeOffset expiresAt) =>
        Enqueue(new Delivery(message, new(digest, expiresAt)));

    private void Enqueue(Delivery delivery)
    {
        if (!_firstAttempts.Writer.TryWrite(delivery))
            logger.LogWarning("The account recovery mail queue is full.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (runtime.Mode != AccountMode.Online) return;
        var retries = new PriorityQueue<Delivery, DateTimeOffset>();
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!_firstAttempts.Reader.TryRead(out var delivery))
            {
                if (!retries.TryPeek(out _, out var due))
                {
                    await _firstAttempts.Reader.WaitToReadAsync(stoppingToken);
                    continue;
                }

                var delay = due - clock.GetUtcNow();
                if (delay > TimeSpan.Zero)
                {
                    await WaitForFirstAttemptOrRetryAsync(delay, stoppingToken);
                    continue;
                }
                delivery = retries.Dequeue();
            }

            if (await TryDeliverAsync(delivery, stoppingToken)) continue;
            var attempts = delivery.Attempts + 1;
            var retryAt = clock.GetUtcNow().Add(RetryDelay * attempts);
            if (attempts < MaxAttempts && retries.Count < Capacity &&
                (delivery.Grant == null || retryAt < delivery.Grant.ExpiresAt))
            {
                retries.Enqueue(delivery with { Attempts = attempts }, retryAt);
            }
            else
            {
                logger.LogWarning("Queued recovery mail dropped after {Attempts} attempts.", attempts);
            }
        }
    }

    private async Task WaitForFirstAttemptOrRetryAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var arrival = _firstAttempts.Reader.WaitToReadAsync(wake.Token).AsTask();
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
