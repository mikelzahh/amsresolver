using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class AnalyticsCacheTests
{
    [Fact]
    public async Task GetOrCreateAsync_CachesResultUntilForceRefresh()
    {
        var cache = new AnalyticsCache();
        var calls = 0;

        var first = await cache.GetOrCreateAsync("k1", TimeSpan.FromMinutes(5), () =>
        {
            calls++;
            return Task.FromResult(42);
        });
        var second = await cache.GetOrCreateAsync("k1", TimeSpan.FromMinutes(5), () =>
        {
            calls++;
            return Task.FromResult(99);
        });
        var refreshed = await cache.GetOrCreateAsync("k1", TimeSpan.FromMinutes(5), () =>
        {
            calls++;
            return Task.FromResult(123);
        }, forceRefresh: true);

        Assert.Equal(42, first);
        Assert.Equal(42, second);
        Assert.Equal(123, refreshed);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GetOrCreateAsync_ExpiresAfterTtl()
    {
        var cache = new AnalyticsCache();
        var calls = 0;

        var first = await cache.GetOrCreateAsync("ttl", TimeSpan.FromMilliseconds(30), () => Task.FromResult(++calls));
        await Task.Delay(60);
        var second = await cache.GetOrCreateAsync("ttl", TimeSpan.FromMilliseconds(30), () => Task.FromResult(++calls));

        Assert.Equal(1, first);
        Assert.Equal(2, second);
    }

    [Fact]
    public async Task GetOrCreateAsync_DoesNotCacheExceptions()
    {
        var cache = new AnalyticsCache();
        var attempt = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrCreateAsync<int>("err", TimeSpan.FromMinutes(5), () =>
            {
                attempt++;
                throw new InvalidOperationException("SQL boom");
            }));

        var recovered = await cache.GetOrCreateAsync("err", TimeSpan.FromMinutes(5), () =>
        {
            attempt++;
            return Task.FromResult(7);
        });

        Assert.Equal(2, attempt);
        Assert.Equal(7, recovered);
    }

    [Fact]
    public async Task GetOrCreateAsync_LimitsConcurrentQueries()
    {
        var cache = new AnalyticsCache(maxConcurrentQueries: 2);
        var active = 0;
        var maxObserved = 0;

        var tasks = Enumerable.Range(0, 6).Select(index =>
            cache.GetOrCreateAsync($"key-{index}", TimeSpan.FromMinutes(1), async () =>
            {
                var current = Interlocked.Increment(ref active);
                int snapshot;
                do
                {
                    snapshot = maxObserved;
                    if (current <= snapshot) break;
                } while (Interlocked.CompareExchange(ref maxObserved, current, snapshot) != snapshot);

                await Task.Delay(35);
                Interlocked.Decrement(ref active);
                return index;
            }));

        await Task.WhenAll(tasks);
        Assert.True(maxObserved <= 2, $"Expected at most 2 concurrent queries, saw {maxObserved}.");
    }
}
