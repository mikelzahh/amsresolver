using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record QuietChannelEntry(
    string ChannelId,
    string? Direction,
    long Last24h,
    double DailyBaseline,
    int SilenceMinutes,
    DateTime? LastPackageAt,
    string Status,
    string Reason);

public sealed record ErrorClusterEntry(
    string Signature,
    string Reason,
    string Action,
    int Count,
    int UnresolvedCount,
    IReadOnlyList<string> Channels,
    DateTime FirstSeen,
    DateTime LastSeen,
    string SampleDeliveryId,
    string SampleChannelId,
    string SampleDetail);

public sealed record QueueBlockageEntry(
    string ChannelId,
    string DeliveryId,
    DateTime Created,
    int AgeMinutes,
    bool IsLocalException,
    long UnresolvedErrors,
    long QueuedBehind,
    string Reason,
    string Action,
    string Detail);

public sealed record AnalyticsOverview(
    DateTimeOffset CapturedAt,
    int Days,
    IReadOnlyList<QuietChannelEntry> QuietChannels,
    IReadOnlyList<ErrorClusterEntry> ErrorClusters,
    IReadOnlyList<QueueBlockageEntry> Blockages,
    IReadOnlyDictionary<string, long> UnresolvedByChannel);

public sealed partial class SqlAnalyticsSource(string connectionString)
{
    private const string QuietChannelsSql = """
        SELECT
            COALESCE(ChannelID, N'Без кода') AS ChannelID,
            COUNT_BIG(CASE WHEN Created >= DATEADD(hour, -24, GETDATE()) THEN 1 END) AS Last24h,
            COUNT_BIG(CASE WHEN Created >= DATEADD(day, -7, GETDATE()) AND Created < DATEADD(hour, -24, GETDATE()) THEN 1 END) AS Prev6d,
            MAX(Created) AS LastPackageAt,
            DATEDIFF(minute, MAX(Created), GETDATE()) AS SilenceMinutes
        FROM web.Delivery
        WHERE Created >= DATEADD(day, -14, GETDATE())
        GROUP BY COALESCE(ChannelID, N'Без кода');
        """;

    private const string ErrorSamplesSql = """
        SELECT TOP (500)
            DeliveryID,
            COALESCE(ChannelID, N'Без канала'),
            Created,
            CAST(CASE WHEN Resolved IS NOT NULL OR ConfirmationResolved IS NOT NULL OR Hided IS NOT NULL THEN 1 ELSE 0 END AS bit),
            LEFT(CONVERT(nvarchar(max), LocalException), 2000),
            LEFT(CONVERT(nvarchar(max), ErrText), 2000),
            LEFT(CONVERT(nvarchar(max), ErrConfirm), 2000)
        FROM web.Delivery
        WHERE (@from IS NULL OR Created >= @from) AND (@to IS NULL OR Created < @to)
          AND (@days IS NULL OR Created BETWEEN DATEADD(day, -@days, SYSDATETIME()) AND SYSDATETIME())
          AND COALESCE(NULLIF(LTRIM(RTRIM(LocalException)), N''), NULLIF(LTRIM(RTRIM(ErrText)), N''),
                       NULLIF(LTRIM(RTRIM(ErrConfirm)), N'')) IS NOT NULL
        ORDER BY DeliveryID DESC;
        """;

    private const string BlockagesSql = """
        WITH Blockers AS (
            SELECT
                COALESCE(ChannelID, N'Без канала') AS ChannelID,
                DeliveryID,
                Created,
                LEFT(CONVERT(nvarchar(max), COALESCE(
                    NULLIF(LTRIM(RTRIM(LocalException)), N''),
                    NULLIF(LTRIM(RTRIM(ErrText)), N''),
                    NULLIF(LTRIM(RTRIM(ErrConfirm)), N''))), 1000) AS ErrorRaw,
                CAST(CASE WHEN NULLIF(LTRIM(RTRIM(LocalException)), N'') IS NOT NULL THEN 1 ELSE 0 END AS bit) AS IsLocalException,
                ROW_NUMBER() OVER (PARTITION BY COALESCE(ChannelID, N'Без канала') ORDER BY DeliveryID ASC) AS rn,
                COUNT_BIG(*) OVER (PARTITION BY COALESCE(ChannelID, N'Без канала')) AS UnresolvedErrors
            FROM web.Delivery
            WHERE Created >= DATEADD(day, -@days, GETDATE())
              AND Resolved IS NULL
              AND ConfirmationResolved IS NULL
              AND Hided IS NULL
              AND (NULLIF(LTRIM(RTRIM(LocalException)), N'') IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM(ErrConfirm)), N'') IS NOT NULL)
        ),
        WithQueue AS (
            SELECT
                b.ChannelID,
                b.DeliveryID,
                b.Created,
                DATEDIFF(minute, b.Created, GETDATE()) AS AgeMinutes,
                b.IsLocalException,
                b.UnresolvedErrors,
                b.ErrorRaw,
                (SELECT COUNT_BIG(*)
                 FROM web.Delivery d
                 WHERE COALESCE(d.ChannelID, N'Без канала') = b.ChannelID
                   AND d.DeliveryID > b.DeliveryID
                   AND d.Completed IS NULL
                   AND d.Resolved IS NULL
                   AND d.Hided IS NULL
                   AND NULLIF(LTRIM(RTRIM(d.LocalException)), N'') IS NULL
                   AND NULLIF(LTRIM(RTRIM(d.ErrText)), N'') IS NULL
                   AND NULLIF(LTRIM(RTRIM(d.ErrConfirm)), N'') IS NULL) AS QueuedBehind
            FROM Blockers b
            WHERE b.rn = 1
        )
        SELECT ChannelID, DeliveryID, Created, AgeMinutes, IsLocalException, UnresolvedErrors, ErrorRaw, QueuedBehind
        FROM WithQueue
        WHERE QueuedBehind > 0
        ORDER BY QueuedBehind DESC, IsLocalException DESC, AgeMinutes DESC;
        """;

    private const string UnresolvedByChannelSql = """
        SELECT COALESCE(ChannelID, N'Без канала'), COUNT_BIG(*)
        FROM web.Delivery
        WHERE Created >= DATEADD(day, -@days, GETDATE())
          AND Resolved IS NULL
          AND ConfirmationResolved IS NULL
          AND Hided IS NULL
          AND (NULLIF(LTRIM(RTRIM(LocalException)), N'') IS NOT NULL
               OR NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL
               OR NULLIF(LTRIM(RTRIM(ErrConfirm)), N'') IS NOT NULL)
        GROUP BY COALESCE(ChannelID, N'Без канала');
        """;

    public async Task<AnalyticsOverview> ReadOverviewAsync(
        ChannelSnapshot? snapshot,
        int days,
        int timeoutSeconds,
        CancellationToken token,
        DateTime? monthStart = null,
        DateTime? monthEnd = null)
    {
        days = Math.Clamp(days, 1, 30);
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);

        var quiet = await ReadQuietChannelsAsync(connection, snapshot, timeoutSeconds, token);
        var clusters = await ReadErrorClustersAsync(connection, days, timeoutSeconds, token, monthStart, monthEnd);
        var blockages = await ReadBlockagesAsync(connection, days, timeoutSeconds, token);
        var unresolvedByChannel = await ReadUnresolvedByChannelAsync(connection, snapshot, days, timeoutSeconds, token);

        return new AnalyticsOverview(DateTimeOffset.UtcNow, days, quiet, clusters, blockages, unresolvedByChannel);
    }

    private static async Task<IReadOnlyDictionary<string, long>> ReadUnresolvedByChannelAsync(
        SqlConnection connection,
        ChannelSnapshot? snapshot,
        int days,
        int timeoutSeconds,
        CancellationToken token)
    {
        var outgoingKeys = snapshot?.Channels
            .Where(c => c.Direction == "outgoing")
            .Select(c => NormalizeKey(c.ChannelId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        await using var command = new SqlCommand(UnresolvedByChannelSql, connection) { CommandTimeout = timeoutSeconds };
        command.Parameters.Add("@days", SqlDbType.Int).Value = days;
        await using (var rows = await command.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                var key = NormalizeKey(rows.GetString(0));
                counts[key] = counts.GetValueOrDefault(key) + rows.GetInt64(1);
            }
        }

        // For outgoing channels, exclude packages that were already launched and have clean rows in their web.* table
        foreach (var key in counts.Keys.Where(k => outgoingKeys.Contains(k) && counts[k] > 0).ToArray())
        {
            var effective = await CountUnstagedOutgoingErrorsAsync(connection, key, days, timeoutSeconds, token);
            if (effective is not null)
                counts[key] = effective.Value;
        }

        return counts;
    }

    internal static async Task<long?> CountUnstagedOutgoingErrorsAsync(
        SqlConnection connection, string channelKey, int days, int timeoutSeconds, CancellationToken token)
    {
        var table = await FindWebChannelTableAsync(connection, channelKey, timeoutSeconds, token);
        if (table is null) return null;

        var ident = "[" + table.Value.Name.Replace("]", "]]", StringComparison.Ordinal) + "]";
        var noRowErr = (table.Value.HasLocal ? "AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.LocalException))), N'') IS NULL " : "") +
                       (table.Value.HasRemote ? "AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.ErrText))), N'') IS NULL " : "");
        var sql = $"""
            SELECT COUNT_BIG(*)
            FROM web.Delivery AS d
            WHERE d.Created >= DATEADD(day, -@days, GETDATE())
              AND d.Resolved IS NULL
              AND d.ConfirmationResolved IS NULL
              AND d.Hided IS NULL
              AND REPLACE(d.ChannelID, N'-', N'_') = REPLACE(@channel, N'-', N'_')
              AND (NULLIF(LTRIM(RTRIM(d.LocalException)), N'') IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM(d.ErrText)), N'') IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM(d.ErrConfirm)), N'') IS NOT NULL)
              AND NOT (
                  d.Launched IS NOT NULL
                  AND EXISTS (
                      SELECT 1 FROM web.{ident} AS r
                      WHERE r.DeliveryID = d.DeliveryID {noRowErr}
                  )
              );
            """;
        try
        {
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
            cmd.Parameters.Add("@days", SqlDbType.Int).Value = days;
            cmd.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = channelKey;
            var scalar = await cmd.ExecuteScalarAsync(token);
            return scalar is null or DBNull ? 0L : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }
        catch (SqlException)
        {
            return null;
        }
    }

    internal static async Task<(string Name, bool HasLocal, bool HasRemote)?> FindWebChannelTableAsync(
        SqlConnection connection, string channelId, int timeoutSeconds, CancellationToken token)
    {
        const string sql = """
            SELECT t.name,
                   MAX(CASE WHEN c.name = N'LocalException' THEN 1 ELSE 0 END),
                   MAX(CASE WHEN c.name = N'ErrText' THEN 1 ELSE 0 END)
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id AND s.name = N'web'
            JOIN sys.columns AS c ON c.object_id = t.object_id
            GROUP BY t.name
            HAVING MAX(CASE WHEN c.name = N'DeliveryID' THEN 1 ELSE 0 END) = 1;
            """;
        try
        {
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
            await using var rows = await cmd.ExecuteReaderAsync(token);
            (string Name, bool HasLocal, bool HasRemote)? match = null;
            while (await rows.ReadAsync(token))
            {
                var name = rows.GetString(0);
                if (MonitoringOptions.SameChannel(name, channelId))
                {
                    match = (name, rows.GetInt32(1) == 1, rows.GetInt32(2) == 1);
                    if (string.Equals(name, channelId, StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
            return match;
        }
        catch (SqlException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<QuietChannelEntry>> ReadQuietChannelsAsync(
        SqlConnection connection,
        ChannelSnapshot? snapshot,
        int timeoutSeconds,
        CancellationToken token)
    {
        var metadata = snapshot?.Channels
            .GroupBy(c => NormalizeKey(c.ChannelId), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var items = new List<QuietChannelEntry>();
        await using var command = new SqlCommand(QuietChannelsSql, connection) { CommandTimeout = timeoutSeconds };
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            var channelId = rows.GetString(0);
            var last24h = rows.GetInt64(1);
            var prev6d = rows.GetInt64(2);
            var lastAt = rows.IsDBNull(3) ? (DateTime?)null : rows.GetDateTime(3);
            var silenceMinutes = rows.IsDBNull(4) ? 0 : Math.Max(0, rows.GetInt32(4));

            ChannelMetrics? info = null;
            metadata?.TryGetValue(NormalizeKey(channelId), out info);
            if (info?.IsDisabled == true)
                continue;

            var baseline = Math.Round(prev6d / 6.0, 1);
            string status;
            string reason;
            if (baseline >= 5 && last24h == 0)
            {
                status = "silent";
                reason = $"За 24 ч нет пакетов при среднем потоке {baseline:0.#}/сут.";
            }
            else if (baseline >= 20 && silenceMinutes >= 360)
            {
                status = "silent";
                reason = $"Пауза {FormatDuration(silenceMinutes)} при среднем потоке {baseline:0.#}/сут.";
            }
            else if (baseline >= 10 && last24h < baseline * 0.25)
            {
                status = "drop";
                reason = $"Снижение потока: {last24h} за 24 ч против обычных {baseline:0.#}/сут.";
            }
            else
            {
                status = "normal";
                reason = "Поток в пределах базовой активности.";
            }

            if (status != "normal")
                items.Add(new QuietChannelEntry(channelId, info?.Direction, last24h, baseline, silenceMinutes, lastAt, status, reason));
        }

        return items
            .OrderBy(item => item.Status == "silent" ? 0 : 1)
            .ThenByDescending(item => item.DailyBaseline)
            .ToArray();
    }

    internal async Task<IReadOnlyList<ErrorClusterEntry>> ReadClustersAsync(JournalPeriod period, int timeout, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        return await ReadErrorClustersAsync(connection, period.Days ?? 0, timeout, token, period.Start, period.End);
    }

    private static async Task<IReadOnlyList<ErrorClusterEntry>> ReadErrorClustersAsync(
        SqlConnection connection,
        int days,
        int timeoutSeconds,
        CancellationToken token,
        DateTime? monthStart = null,
        DateTime? monthEnd = null)
    {
        var groups = new Dictionary<string, ClusterAccumulator>(StringComparer.Ordinal);
        await using var command = new SqlCommand(ErrorSamplesSql, connection) { CommandTimeout = timeoutSeconds };
        command.Parameters.Add("@from", SqlDbType.DateTime2).Value = (object?)monthStart ?? DBNull.Value;
        command.Parameters.Add("@to", SqlDbType.DateTime2).Value = (object?)monthEnd ?? DBNull.Value;
        command.Parameters.Add("@days", SqlDbType.Int).Value = monthStart.HasValue || days == 0 ? DBNull.Value : days;
        await using var rows = await command.ExecuteReaderAsync(token);

        while (await rows.ReadAsync(token))
        {
            var deliveryId = Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!;
            var channelId = rows.GetString(1);
            var created = rows.GetDateTime(2);
            var resolved = rows.GetBoolean(3);
            var raw = FirstNonEmpty(rows, 4, 5, 6);
            if (raw is null) continue;

            var detail = SqlPackageSource.ErrorDetail(raw);
            var (reason, action) = SqlPackageSource.ExplainError(raw);
            var signature = NormalizeFingerprint(detail);
            var key = $"{reason}\n{signature}";

            if (!groups.TryGetValue(key, out var acc))
            {
                acc = new ClusterAccumulator(signature, reason, action, created, deliveryId, channelId, detail);
                groups.Add(key, acc);
            }
            acc.Add(channelId, created, resolved, deliveryId, detail);
        }

        return groups.Values
            .Select(acc => acc.ToEntry())
            .OrderByDescending(entry => entry.UnresolvedCount)
            .ThenByDescending(entry => entry.Count)
            .Take(25)
            .ToArray();
    }

    private static async Task<IReadOnlyList<QueueBlockageEntry>> ReadBlockagesAsync(
        SqlConnection connection,
        int days,
        int timeoutSeconds,
        CancellationToken token)
    {
        var items = new List<QueueBlockageEntry>();
        await using var command = new SqlCommand(BlockagesSql, connection) { CommandTimeout = timeoutSeconds };
        command.Parameters.Add("@days", SqlDbType.Int).Value = days;
        await using var rows = await command.ExecuteReaderAsync(token);

        while (await rows.ReadAsync(token))
        {
            var channelId = rows.GetString(0);
            var deliveryId = Convert.ToString(rows.GetValue(1), CultureInfo.InvariantCulture)!;
            var created = rows.GetDateTime(2);
            var ageMinutes = rows.IsDBNull(3) ? 0 : Math.Max(0, rows.GetInt32(3));
            var isLocal = rows.GetBoolean(4);
            var unresolved = rows.GetInt64(5);
            var raw = rows.IsDBNull(6) ? "" : rows.GetString(6);
            var queuedBehind = rows.GetInt64(7);
            var (reason, action) = SqlPackageSource.ExplainError(raw);
            var detail = SqlPackageSource.ErrorDetail(raw);

            items.Add(new QueueBlockageEntry(
                channelId, deliveryId, created, ageMinutes, isLocal, unresolved, queuedBehind, reason, action, detail));
        }

        return items;
    }

    private static string? FirstNonEmpty(SqlDataReader rows, params int[] ordinals)
    {
        foreach (var ordinal in ordinals)
        {
            if (!rows.IsDBNull(ordinal))
            {
                var text = rows.GetString(ordinal);
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }
        return null;
    }

    internal static string NormalizeFingerprint(string detail)
    {
        var text = GuidRegex().Replace(detail, "<GUID>");
        text = TimestampRegex().Replace(text, "<DATE>");
        text = NumberIdRegex().Replace(text, "<ID>");
        text = WhitespaceRegex().Replace(text, " ").Trim();
        return text.Length <= 160 ? text : text[..160] + "…";
    }

    private static string NormalizeKey(string value) => value.Trim().Replace('-', '_').ToUpperInvariant();

    private static string FormatDuration(int minutes) =>
        minutes >= 1440 ? $"{minutes / 1440} д {(minutes % 1440) / 60} ч"
        : minutes >= 60 ? $"{minutes / 60} ч {minutes % 60} м"
        : $"{minutes} м";

    [GeneratedRegex(@"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"\d{4}[-./]\d{2}[-./]\d{2}(?:[ T]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?)?", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"\b\d{3,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex NumberIdRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    private sealed class ClusterAccumulator(
        string signature, string reason, string action, DateTime initialSeen, string sampleDeliveryId, string sampleChannelId, string sampleDetail)
    {
        private readonly HashSet<string> channels = new(StringComparer.OrdinalIgnoreCase);
        private int count;
        private int unresolvedCount;
        private DateTime firstSeen = initialSeen;
        private DateTime lastSeen = initialSeen;
        private string latestDeliveryId = sampleDeliveryId;
        private string latestChannelId = sampleChannelId;
        private string latestDetail = sampleDetail;

        public void Add(string channelId, DateTime created, bool resolved, string deliveryId, string detail)
        {
            count++;
            if (!resolved) unresolvedCount++;
            channels.Add(channelId);
            if (created < firstSeen) firstSeen = created;
            if (created >= lastSeen)
            {
                lastSeen = created;
                latestDeliveryId = deliveryId;
                latestChannelId = channelId;
                latestDetail = detail;
            }
        }

        public ErrorClusterEntry ToEntry() => new(
            signature, reason, action, count, unresolvedCount,
            channels.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray(),
            firstSeen, lastSeen, latestDeliveryId, latestChannelId, latestDetail);
    }
}
