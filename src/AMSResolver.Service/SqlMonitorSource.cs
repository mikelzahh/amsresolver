using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed class SqlMonitorSource(string connectionString)
{
    private const string ReadSnapshotSql = """
        SELECT ChannelID FROM web.Channel;
        SELECT ChannelID, LoadUnload, IsDisabled FROM web.ChannelFilter;
        SELECT ChannelID, COUNT_BIG(*), COUNT_BIG(Launched), COUNT_BIG(Completed),
               COUNT_BIG(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(LocalException)), N''),
                                            NULLIF(LTRIM(RTRIM(ErrText)), N''),
                                            NULLIF(LTRIM(RTRIM(ErrConfirm)), N'')) IS NOT NULL THEN 1 END),
               MAX(Created)
        FROM web.Delivery
        GROUP BY ChannelID;
        SELECT RTRIM(CONVERT(nvarchar(30), Num)), RTRIM(Element), COUNT_BIG(*)
        FROM web.DeliveryWeAreGo
        WHERE NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL
        GROUP BY RTRIM(CONVERT(nvarchar(30), Num)), RTRIM(Element);
        """;

    public async Task<ChannelSnapshot> ReadAsync(MonitoringOptions options, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        var channels = new Dictionary<string, Channel>();
        Channel Find(string name)
        {
            var key = Key(name);
            if (!channels.TryGetValue(key, out var channel))
                channels.Add(key, channel = new Channel(name));
            return channel;
        }

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = new SqlCommand(ReadSnapshotSql, connection)
            { CommandTimeout = options.QueryTimeoutSeconds };
        await using var rows = await command.ExecuteReaderAsync(token);

        while (await rows.ReadAsync(token))
            Find(rows.GetString(0)).InCatalog = true;

        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token))
        {
            var channel = Find(rows.GetString(0));
            channel.HasFilter = true;
            if (!rows.IsDBNull(1))
            {
                var mode = rows.GetString(1).Trim().ToLowerInvariant();
                if (mode is "l" or "u")
                    channel.Modes.Add(mode);
            }
            if (!rows.IsDBNull(2))
                channel.DisabledStates.Add(rows.GetInt32(2) == 1);
        }

        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token))
        {
            var name = rows.IsDBNull(0) ? "Без кода" : rows.GetString(0);
            var channel = Find(name);
            channel.Name = name;
            channel.Packages += rows.GetInt64(1);
            channel.Launched += rows.GetInt64(2);
            channel.Completed += rows.GetInt64(3);
            channel.PackageErrors += rows.GetInt64(4);
            if (!rows.IsDBNull(5))
            {
                var latest = rows.GetDateTime(5);
                if (channel.LastPackageAt is null || latest > channel.LastPackageAt)
                    channel.LastPackageAt = latest;
            }
        }

        await rows.NextResultAsync(token);
        long unmappedIntakeErrors = 0;
        while (await rows.ReadAsync(token))
        {
            var count = rows.GetInt64(2);
            var key = Key($"{rows.GetValue(0)}_{rows.GetValue(1)}");
            if (channels.TryGetValue(key, out var channel))
                channel.IntakeErrors += count;
            else
                unmappedIntakeErrors += count;
        }

        var configuredDirections = new Dictionary<string, string>();
        foreach (var (name, direction) in options.Directions)
            configuredDirections[Key(name)] = direction;

        var selected = options.ChannelIds.Select(Key).ToHashSet(StringComparer.Ordinal);
        var result = channels.Where(entry => selected.Count == 0 || selected.Contains(entry.Key))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry =>
        {
            var channel = entry.Value;
            string? direction = channel.Modes.Count switch
            {
                1 => channel.Modes.Contains("l") ? "incoming" : "outgoing",
                0 => configuredDirections.GetValueOrDefault(entry.Key),
                _ => null
            };
            bool? disabled = channel.DisabledStates.Count == 1 ? channel.DisabledStates.Single() : null;
            return new ChannelMetrics(channel.Name, channel.InCatalog, disabled,
                channel.Modes.Count > 1 || channel.DisabledStates.Count > 1, direction,
                direction is null ? null : channel.Modes.Count == 1 ? "catalog" : "profile", channel.HasFilter,
                channel.Packages, channel.Launched, channel.Completed, channel.PackageErrors,
                channel.IntakeErrors, channel.LastPackageAt);
        }).ToArray();

        return new ChannelSnapshot(DateTimeOffset.UtcNow, elapsed.ElapsedMilliseconds, result, unmappedIntakeErrors);
    }

    private static string Key(string value) => value.Trim().Replace('-', '_').ToUpperInvariant();

    private sealed class Channel(string name)
    {
        public string Name = name;
        public bool InCatalog;
        public bool HasFilter;
        public HashSet<string> Modes { get; } = new();
        public HashSet<bool> DisabledStates { get; } = new();
        public long Packages;
        public long Launched;
        public long Completed;
        public long PackageErrors;
        public long IntakeErrors;
        public DateTime? LastPackageAt;
    }
}

internal sealed class SourceConnectionException(int sqlNumber) : Exception
{
    public int SqlNumber { get; } = sqlNumber;
}

internal static class SqlSourceConnection
{
    public static async Task OpenAsync(SqlConnection connection, CancellationToken token)
    {
        try { await connection.OpenAsync(token); }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            throw new SourceConnectionException(error.Number);
        }
    }
}
