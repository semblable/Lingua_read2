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

public sealed class RecoveryMailQueue(AccountRuntime runtime, IAccountMail mail, ILogger<RecoveryMailQueue> logger)
    : BackgroundService
{
    private const int MaxAttempts = 3;
    private readonly Channel<AccountMessage> _queue = Channel.CreateBounded<AccountMessage>(
        new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    internal TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    public void Enqueue(AccountMessage message)
    {
        if (!_queue.Writer.TryWrite(message))
            logger.LogWarning("The account recovery mail queue is full.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (runtime.Mode != AccountMode.Online) return;
        await foreach (var message in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            await DeliverWithRetryAsync(message, stoppingToken);
        }
    }

    internal async Task<bool> DeliverWithRetryAsync(AccountMessage message, CancellationToken stoppingToken)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                if (await mail.SendAsync(message, stoppingToken)) return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Queued recovery mail failed ({FailureType}).", ex.GetType().Name);
            }
            if (attempt < MaxAttempts && RetryDelay > TimeSpan.Zero)
                await Task.Delay(TimeSpan.FromTicks(RetryDelay.Ticks * attempt), stoppingToken);
        }
        logger.LogWarning("Queued recovery mail dropped after {Attempts} attempts.", MaxAttempts);
        return false;
    }
}
