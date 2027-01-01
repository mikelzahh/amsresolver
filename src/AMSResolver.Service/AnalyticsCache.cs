using System.Collections.Concurrent;

namespace AMSResolver.Service;

public sealed class AnalyticsCache(int maxConcurrentQueries = 3)
{
    private readonly ConcurrentDictionary<string, CacheEntry> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim[] locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1,1)).ToArray();
    private readonly SemaphoreSlim concurrencyLimit = new(Math.Max(1, maxConcurrentQueries), Math.Max(1, maxConcurrentQueries));

    public async Task<T> GetOrCreateAsync<T>(
        string key,
        TimeSpan ttl,
        Func<Task<T>> factory,
        bool forceRefresh = false, CancellationToken token = default)
    {
        if (!forceRefresh && TryGet<T>(key, out var cached))
            return cached;

        var gate = locks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(key) % locks.Length];
        await gate.WaitAsync(token);
        try
        {
            if (!forceRefresh && TryGet<T>(key, out cached))
                return cached;

            await concurrencyLimit.WaitAsync(token);
            try
            {
                var value = await factory();
                if (entries.Count >= 256)
                {
                    var oldest = entries.OrderBy(e => e.Value.ExpiresAt).Take(32);
                    foreach (var item in oldest)
                        ((ICollection<KeyValuePair<string,CacheEntry>>)entries).Remove(item);
                }
                if (value is not null) entries[key] = new CacheEntry(value, DateTimeOffset.UtcNow.Add(ttl));
                return value;
            }
            catch
            {
                entries.TryRemove(key, out _);
                throw;
            }
            finally
            {
                concurrencyLimit.Release();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public void InvalidateAll()
    {
        entries.Clear();
    }

    private bool TryGet<T>(string key, out T value)
    {
        if (entries.TryGetValue(key, out var entry) && entry.ExpiresAt > DateTimeOffset.UtcNow && entry.Value is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }

    private sealed record CacheEntry(object Value, DateTimeOffset ExpiresAt);
}
