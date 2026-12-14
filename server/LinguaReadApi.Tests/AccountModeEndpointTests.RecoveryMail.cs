using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using LinguaReadApi.Authorization;
using LinguaReadApi.Data;
using LinguaReadApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LinguaReadApi.Tests;

public partial class AccountModeEndpointTests
{
    [Fact]
    public async Task RecoveryMail_ProcessesFirstAttemptsDuringBacklogAndSkipsExpiredAndSupersededLinks()
    {
        using var fixture = new Fixture(AccountMode.Online);
        const string recipient = "synthetic@example.test";
        var now = fixture.Clock.GetUtcNow();
        Guid userId;
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            userId = AddVerifiedAddress(db, recipient, now);
            await db.SaveChangesAsync();
        }

        async Task<string> MakeResetAsync(DateTimeOffset expiresAt, string? superseded = null)
        {
            using var scope = fixture.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var installation = await db.AccountInstallations.SingleAsync();
            if (superseded != null)
                (await db.AccountGrants.SingleAsync(x => x.Digest == superseded)).ClosedAt = fixture.Clock.GetUtcNow();
            var raw = OnlineAccounts.MakeGrant(db, installation, OnlineAccounts.ResetPassword,
                userId, PreviousEmailKey(recipient), expiresAt);
            await db.SaveChangesAsync();
            return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw)));
        }

        var expiredAt = now.AddSeconds(5);
        var deadline = now.AddMinutes(30);
        var old = await MakeResetAsync(deadline);
        var expired = await MakeResetAsync(expiredAt);
        var transport = new SlowRecoveryTransport(fixture.Clock);
        using var queue = new RecoveryMailQueue(fixture.Services.GetRequiredService<AccountRuntime>(), transport,
            fixture.Services.GetRequiredService<IServiceScopeFactory>(), fixture.Clock, NullLogger<RecoveryMailQueue>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        queue.EnqueueReset(new AccountMessage(recipient, "superseded", ""), old, deadline);
        await queue.StartAsync(timeout.Token);
        try
        {
            Assert.Equal("superseded", await transport.Started.Reader.ReadAsync(timeout.Token));

            var replacement = await MakeResetAsync(deadline, old);
            queue.EnqueueReset(new AccountMessage(recipient, "expired", ""), expired, expiredAt);
            queue.EnqueueReset(new AccountMessage(recipient, "replacement", ""), replacement, deadline);
            fixture.Clock.Advance(SlowRecoveryTransport.Latency);
            Assert.Equal("replacement", await transport.Started.Reader.ReadAsync(timeout.Token));

            queue.Enqueue(new AccountMessage(recipient, "transient", ""));
            queue.Enqueue(new AccountMessage(recipient, "fresh", ""));
            fixture.Clock.Advance(SlowRecoveryTransport.Latency);
            Assert.Equal("transient", await transport.Started.Reader.ReadAsync(timeout.Token));
            fixture.Clock.Advance(SlowRecoveryTransport.Latency);
            Assert.Equal("fresh", await transport.Started.Reader.ReadAsync(timeout.Token));

            // Both delayed retries are due after this first attempt. Only the
            // transient notification should reach the transport again.
            fixture.Clock.Advance(SlowRecoveryTransport.Latency);
            Assert.Equal("transient", await transport.Started.Reader.ReadAsync(timeout.Token));
            fixture.Clock.Advance(SlowRecoveryTransport.Latency);
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    private sealed class SlowRecoveryTransport(TimeProvider clock) : IAccountMail
    {
        internal static readonly TimeSpan Latency = TimeSpan.FromSeconds(15);
        internal Channel<string> Started { get; } = Channel.CreateUnbounded<string>();
        private int _transientAttempts;

        public async Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken)
        {
            var response = Task.Delay(Latency, clock, cancellationToken);
            Started.Writer.TryWrite(message.Subject);
            await response;
            return message.Subject != "superseded" &&
                (message.Subject != "transient" || ++_transientAttempts == 2);
        }
    }
}
