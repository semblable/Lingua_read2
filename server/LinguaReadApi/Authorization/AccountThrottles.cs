using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Caching.Memory;

namespace LinguaReadApi.Authorization;

public sealed class AccountThrottles : IDisposable
{
    private readonly MemoryCache _sourceBuckets = new(new MemoryCacheOptions { SizeLimit = 20000 });
    private readonly MemoryCache _targetBuckets = new(new MemoryCacheOptions { SizeLimit = 20000 });
    private readonly object _lock = new();

    internal bool Admit(HttpContext context, string operation, string? target, int perSource, int perTarget,
        TimeSpan? window = null)
    {
        var source = CanonicalSource(context.Connection.RemoteIpAddress);
        var interval = window ?? TimeSpan.FromMinutes(10);
        lock (_lock)
        {
            return Take(_sourceBuckets, $"source:{operation}:{source}", perSource, interval) &&
                (target == null || Take(_targetBuckets, $"target:{operation}:{target}", perTarget, interval));
        }
    }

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

    private static bool Take(MemoryCache cache, string key, int limit, TimeSpan window)
    {
        if (!cache.TryGetValue<Bucket>(key, out var bucket) || bucket == null)
        {
            bucket = new Bucket();
            cache.Set(key, bucket, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = window });
        }
        return ++bucket.Count <= limit;
    }

    public void Dispose()
    {
        _sourceBuckets.Dispose();
        _targetBuckets.Dispose();
    }

    private sealed class Bucket { public int Count; }
}
