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

    [Fact]
    public async Task RecoveryMail_IsolatesNotifications_CoalescesResets_InterleavesRetries_BackoffAndDropsExhausted_AndSkipsInvalidated()
    {
        using var fixture = new Fixture(AccountMode.Online);
        const string recipientA = "usera@example.test";
        const string recipientB = "userb@example.test";
        var now = fixture.Clock.GetUtcNow();
        Guid userAId, userBId;
        string resetA1, resetA2, resetB;
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var inst = await db.AccountInstallations.SingleAsync();
            userAId = AddVerifiedAddress(db, recipientA, now);
            userBId = AddVerifiedAddress(db, recipientB, now);
            var deadline = now.AddMinutes(30);
            resetA1 = OnlineAccounts.MakeGrant(db, inst, OnlineAccounts.ResetPassword, userAId, AccountAddress.TryNormalize(recipientA)!.Key, deadline);
            resetA2 = OnlineAccounts.MakeGrant(db, inst, OnlineAccounts.ResetPassword, userAId, AccountAddress.TryNormalize(recipientA)!.Key, deadline);
            resetB = OnlineAccounts.MakeGrant(db, inst, OnlineAccounts.ResetPassword, userBId, AccountAddress.TryNormalize(recipientB)!.Key, deadline);
            await db.SaveChangesAsync();
            resetA1 = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(resetA1)));
            resetA2 = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(resetA2)));
            resetB = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(resetB)));
        }

        var transport = new ControlledTransport();
        using var queue = new RecoveryMailQueue(fixture.Services.GetRequiredService<AccountRuntime>(), transport,
            fixture.Services.GetRequiredService<IServiceScopeFactory>(), fixture.Clock, NullLogger<RecoveryMailQueue>.Instance);

        // Coalesce two resets for the same userA before queue reads them, saturate with 64 total resets,
        // and confirm notifications remain isolated and prioritized.
        var expiry = now.AddMinutes(30);
        queue.EnqueueReset(userAId, new AccountMessage(recipientA, "reset-a-first", ""), resetA1, expiry);
        queue.EnqueueReset(userAId, new AccountMessage(recipientA, "reset-a-coalesced", ""), resetA2, expiry);
        for (var i = 0; i < 63; i++)
        {
            var uid = Guid.NewGuid();
            queue.EnqueueReset(uid, new AccountMessage(recipientB, $"flood-{i}", ""), resetB, expiry);
        }
        queue.Enqueue(new AccountMessage(recipientA, "isolated-notification", ""));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await queue.StartAsync(cts.Token);
        try
        {
            // Isolated notification delivers before flooded resets.
            Assert.Equal("isolated-notification", await transport.ReadAsync(cts.Token));

            // Coalesced reset-a-coalesced replaced reset-a-first in place.
            var next = await transport.ReadAsync(cts.Token);
            Assert.Equal("reset-a-coalesced", next);

            // Drain remaining 63 flood items (only reset-b grants succeed / rest return immediately).
            for (var i = 0; i < 63; i++)
            {
                Assert.StartsWith("flood-", await transport.ReadAsync(cts.Token), StringComparison.Ordinal);
            }

            // Enqueue a failing notification to verify 5s -> 30s backoff, WaitForFirstAttemptOrRetryAsync wake,
            // fair interleaving (FreshBurstLimit = 2), and exhaustion drop after 3 attempts.
            transport.FailSubjects.Add("flaky-notif");
            queue.Enqueue(new AccountMessage(recipientA, "flaky-notif", ""));
            Assert.Equal("flaky-notif", await transport.ReadAsync(cts.Token)); // attempt 1

            // Wake early while waiting for 5s retry when a notification arrives.
            queue.Enqueue(new AccountMessage(recipientA, "early-wake-notif", ""));
            Assert.Equal("early-wake-notif", await transport.ReadAsync(cts.Token));

            // Block the transport on a sync notification so all 4 fresh resets AND the due 5s retry
            // are simultaneously queued before releasing the worker (deterministically tests FreshBurstLimit = 2).
            var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            transport.GateSubject = "hold-before-interleave";
            transport.Gate = releaseGate;
            queue.Enqueue(new AccountMessage(recipientA, "hold-before-interleave", ""));
            Assert.Equal("hold-before-interleave", await transport.ReadAsync(cts.Token));

            fixture.Clock.Advance(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 4; i++)
                queue.EnqueueReset(Guid.NewGuid(), new AccountMessage(recipientB, $"interleave-{i}", ""), resetB, expiry);
            await Task.Delay(25, cts.Token);
            releaseGate.SetResult();

            var observed = new List<string>();
            for (var i = 0; i < 5; i++) observed.Add(await transport.ReadAsync(cts.Token));
            Assert.Contains("flaky-notif", observed); // attempt 2
            Assert.True(observed.IndexOf("flaky-notif") <= 2, $"Retry starved by fresh resets: {string.Join(',', observed)}");
            Assert.True(observed.IndexOf("flaky-notif") > 0, $"Retry should follow fresh burst when queued simultaneously: {string.Join(',', observed)}");

            // Advance 30s only after a sentinel notification confirms attempt 2 finished enqueueing attempt 3.
            queue.Enqueue(new AccountMessage(recipientA, "sync-after-attempt-2", ""));
            Assert.Equal("sync-after-attempt-2", await transport.ReadAsync(cts.Token));
            await Task.Delay(25, cts.Token);
            fixture.Clock.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal("flaky-notif", await transport.ReadAsync(cts.Token)); // attempt 3
            queue.Enqueue(new AccountMessage(recipientA, "sync-after-attempt-3", ""));
            Assert.Equal("sync-after-attempt-3", await transport.ReadAsync(cts.Token));
            fixture.Clock.Advance(TimeSpan.FromSeconds(60));

            // Invalidation checks: wrong recipient / disabled user / rotated generation must skip send.
            queue.EnqueueReset(userBId, new AccountMessage("wrong-recipient@example.test", "wrong-recipient", ""), resetB, expiry);
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var accessB = await db.AccountAccess.FindAsync([userBId]);
                accessB!.Enabled = false;
                await db.SaveChangesAsync();
            }
            queue.EnqueueReset(userBId, new AccountMessage(recipientB, "disabled-user", ""), resetB, expiry);

            // Sentinel notification proves all preceding invalid entries completed without sending.
            queue.Enqueue(new AccountMessage(recipientA, "sentinel", ""));
            var last = await transport.ReadAsync(cts.Token);
            Assert.Equal("sentinel", last);
            Assert.DoesNotContain("wrong-recipient", transport.AllSent);
            Assert.DoesNotContain("disabled-user", transport.AllSent);
            Assert.DoesNotContain("reset-a-first", transport.AllSent);
            Assert.Equal(3, transport.AllSent.Count(s => s == "flaky-notif"));
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    private sealed class ControlledTransport : IAccountMail
    {
        private readonly Channel<string> _started = Channel.CreateUnbounded<string>();
        public HashSet<string> FailSubjects { get; } = new(StringComparer.Ordinal);
        public List<string> AllSent { get; } = [];
        public string? GateSubject { get; set; }
        public TaskCompletionSource? Gate { get; set; }

        public Task<string> ReadAsync(CancellationToken ct) => _started.Reader.ReadAsync(ct).AsTask();

        public async Task<bool> SendAsync(AccountMessage message, CancellationToken cancellationToken)
        {
            lock (AllSent) AllSent.Add(message.Subject);
            _started.Writer.TryWrite(message.Subject);
            if (message.Subject == GateSubject && Gate is { } gate)
            {
                GateSubject = null;
                await gate.Task.WaitAsync(cancellationToken);
            }
            return !FailSubjects.Contains(message.Subject);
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
