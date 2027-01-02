using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace LinguaReadApi.Authorization;

public sealed class AccountThrottles : IDisposable
{
    internal const int DefaultMaxOperationBuckets = 4096;
    internal const int DefaultMaxTotalBuckets = 20000;

    private readonly TimeProvider _clock;
    private readonly int _maxOperationBuckets;
    private readonly int _maxTotalBuckets;
    private readonly Dictionary<string, Dictionary<string, Bucket>> _sourcePartitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Bucket>> _targetPartitions = new(StringComparer.Ordinal);
    private int _sourceTotal;
    private int _targetTotal;
    private readonly object _lock = new();

    public AccountThrottles() : this(TimeProvider.System) { }

    [ActivatorUtilitiesConstructor]
    public AccountThrottles(TimeProvider clock)
        : this(clock, DefaultMaxOperationBuckets, DefaultMaxTotalBuckets) { }

    internal AccountThrottles(TimeProvider clock, int maxOperationBuckets, int maxTotalBuckets)
    {
        _clock = clock;
        _maxOperationBuckets = maxOperationBuckets;
        _maxTotalBuckets = maxTotalBuckets;
    }

    internal bool Admit(HttpContext context, string operation, string? target, int perSource, int perTarget,
        TimeSpan? window = null)
    {
        var source = CanonicalSource(context.Connection.RemoteIpAddress);
        var interval = window ?? TimeSpan.FromMinutes(10);
        var now = _clock.GetUtcNow();
        lock (_lock)
        {
            return Take(_sourcePartitions, ref _sourceTotal, operation, source, perSource, interval, now) &&
                (target == null || Take(_targetPartitions, ref _targetTotal, operation, target, perTarget, interval, now));
        }
    }

    internal bool AdmitLookup(HttpContext context, Guid userId) =>
        Admit(context, "word-lookup", userId.ToString("N"), perSource: 300, perTarget: 60, window: TimeSpan.FromMinutes(1));

    internal static string CanonicalSource(IPAddress? address)
    {
        if (address == null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(address))
        {
            Span<byte> bytes = stackalloc byte[16];
            address.TryWriteBytes(bytes, out _);
            return $"{Convert.ToHexString(bytes[..8])}/64";
        }
        return address.ToString();
    }

    private bool Take(Dictionary<string, Dictionary<string, Bucket>> partitions, ref int totalCount,
        string operation, string key, int limit, TimeSpan window, DateTimeOffset now)
    {
        if (!partitions.TryGetValue(operation, out var partition))
        {
            partition = new Dictionary<string, Bucket>(StringComparer.Ordinal);
            partitions[operation] = partition;
        }

        if (partition.TryGetValue(key, out var bucket))
        {
            if (bucket.ExpiresAt > now)
                return ++bucket.Count <= limit;
            partition.Remove(key);
            totalCount--;
        }

        if (partition.Count >= _maxOperationBuckets)
            totalCount -= SweepExpired(partition, now);
        if (totalCount >= _maxTotalBuckets)
            SweepAllExpired(partitions, ref totalCount, now);

        // Fail closed when capacity remains exhausted after synchronous expiration sweep.
        if (partition.Count >= _maxOperationBuckets || totalCount >= _maxTotalBuckets)
            return false;

        partition[key] = new Bucket(1, now + window);
        totalCount++;
        return 1 <= limit;
    }

    private static int SweepExpired(Dictionary<string, Bucket> partition, DateTimeOffset now)
    {
        List<string>? expired = null;
        foreach (var (k, bucket) in partition)
        {
            if (bucket.ExpiresAt <= now)
                (expired ??= []).Add(k);
        }
        if (expired == null) return 0;
        foreach (var k in expired)
            partition.Remove(k);
        return expired.Count;
    }

    private static void SweepAllExpired(Dictionary<string, Dictionary<string, Bucket>> partitions,
        ref int totalCount, DateTimeOffset now)
    {
        foreach (var partition in partitions.Values)
            totalCount -= SweepExpired(partition, now);
    }

    public void Dispose() { }

    private sealed class Bucket(int count, DateTimeOffset expiresAt)
    {
        public int Count = count;
        public readonly DateTimeOffset ExpiresAt = expiresAt;
    }
}
