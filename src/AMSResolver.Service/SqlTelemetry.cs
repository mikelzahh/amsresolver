using System.Collections.Concurrent;
using System.Diagnostics;

namespace AMSResolver.Service;

public sealed record QueryTelemetryEntry(
    string Operation,
    long Count,
    long ErrorCount,
    long LastDurationMs,
    long AvgMs,
    long P50Ms,
    long P95Ms,
    long MaxMs,
    DateTimeOffset LastRunAt,
    string? LastError,
    DateTimeOffset? LastErrorAt);

public sealed record TelemetrySnapshot(
    DateTimeOffset StartedAt,
    IReadOnlyList<QueryTelemetryEntry> Operations);

public sealed class SqlTelemetry
{
    private const int WindowSize = 50;
    private readonly DateTimeOffset startedAt = DateTimeOffset.UtcNow;
    private readonly ConcurrentDictionary<string, OperationStats> stats = new(StringComparer.OrdinalIgnoreCase);

    public void Record(string operation, long durationMs, string? error = null)
    {
        var entry = stats.GetOrAdd(operation, static _ => new OperationStats());
        entry.Record(durationMs, error);
    }

    public async Task<T> MeasureAsync<T>(string operation, Func<Task<T>> action)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await action();
            Record(operation, watch.ElapsedMilliseconds);
            return result;
        }
        catch (Exception error)
        {
            Record(operation, watch.ElapsedMilliseconds, error.Message);
            throw;
        }
    }

    public TelemetrySnapshot Read()
    {
        var items = stats
            .Select(pair => pair.Value.Snapshot(pair.Key))
            .OrderByDescending(item => item.P95Ms)
            .ThenBy(item => item.Operation, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new TelemetrySnapshot(startedAt, items);
    }

    private sealed class OperationStats
    {
        private readonly object gate = new();
        private readonly long[] samples = new long[WindowSize];
        private int sampleCount;
        private int sampleIndex;
        private long totalCount;
        private long errorCount;
        private long lastDurationMs;
        private long maxMs;
        private DateTimeOffset lastRunAt;
        private string? lastError;
        private DateTimeOffset? lastErrorAt;

        public void Record(long durationMs, string? error)
        {
            var now = DateTimeOffset.UtcNow;
            lock (gate)
            {
                totalCount++;
                lastDurationMs = durationMs;
                lastRunAt = now;
                if (durationMs > maxMs) maxMs = durationMs;
                samples[sampleIndex] = durationMs;
                sampleIndex = (sampleIndex + 1) % WindowSize;
                if (sampleCount < WindowSize) sampleCount++;
                if (error is not null)
                {
                    errorCount++;
                    lastError = error.Length <= 200 ? error : error[..200] + "…";
                    lastErrorAt = now;
                }
            }
        }

        public QueryTelemetryEntry Snapshot(string operation)
        {
            lock (gate)
            {
                var ordered = new long[sampleCount];
                Array.Copy(samples, ordered, sampleCount);
                Array.Sort(ordered);
                long avg = sampleCount == 0 ? 0 : (long)Math.Round(ordered.Average());
                long p50 = Percentile(ordered, 0.50);
                long p95 = Percentile(ordered, 0.95);
                return new QueryTelemetryEntry(
                    operation, totalCount, errorCount, lastDurationMs, avg, p50, p95, maxMs,
                    lastRunAt, lastError, lastErrorAt);
            }
        }

        private static long Percentile(long[] sorted, double percentile)
        {
            if (sorted.Length == 0) return 0;
            var index = (int)Math.Ceiling(percentile * sorted.Length) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }
    }
}
