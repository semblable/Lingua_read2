using Microsoft.Extensions.Caching.Memory;

namespace LinguaReadApi.Authorization;

public sealed class AccountThrottles : IDisposable
{
    private readonly MemoryCache _buckets = new(new MemoryCacheOptions { SizeLimit = 20000 });
    private readonly object _lock = new();

    internal bool Admit(HttpContext context, string operation, string? target, int perSource, int perTarget,
        TimeSpan? window = null)
    {
        var source = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var interval = window ?? TimeSpan.FromMinutes(10);
        lock (_lock)
        {
            return Take($"source:{operation}:{source}", perSource, interval) &&
                (target == null || Take($"target:{operation}:{target}", perTarget, interval));
        }
    }

    private bool Take(string key, int limit, TimeSpan window)
    {
        if (!_buckets.TryGetValue<Bucket>(key, out var bucket) || bucket == null)
        {
            bucket = new Bucket();
            _buckets.Set(key, bucket, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = window });
        }
        return ++bucket.Count <= limit;
    }

    public void Dispose() => _buckets.Dispose();
    private sealed class Bucket { public int Count; }
}
