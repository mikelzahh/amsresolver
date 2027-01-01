using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed class SqlMonitorSource(string connectionString) : IMonitorSource
{
    private readonly object baselineGate = new();
    private BaselineCache? cachedBaseline;

    private sealed record ChannelBaseline(
        string Name,
        long Packages,
        long Launched,
        long Completed,
        long PackageErrors,
        DateTime? LastPackageAt,
        DateTime? LastCompletedAt,
        DateTime? LastOkCreated);

    private sealed record BaselineCache(
        DateTime Cutoff,
        int AttentionDays,
        DateTimeOffset ExpiresAtUtc,
        IReadOnlyDictionary<string, ChannelBaseline> Channels);

    private const string ReadFullWithBaselineSql = """
        DECLARE @clock datetimeoffset = SYSDATETIMEOFFSET();
        DECLARE @now datetime2 = CONVERT(datetime2,@clock);
        DECLARE @dayStart datetime2 = DATEADD(hour, -24, @now);
        DECLARE @attentionStart datetime2 = DATEADD(day, -@attentionDays, @now);
        DECLARE @monthStart datetime2 = DATEFROMPARTS(YEAR(@now), MONTH(@now), 1);
        DECLARE @baselineCutoff datetime2 = DATEADD(day, -(@attentionDays + 5), @monthStart);
        DECLARE @queueCutoff datetime2 = DATEADD(minute, -@pendingMinutes, @now);
        SELECT ChannelID FROM web.Channel;
        SELECT ChannelID, LoadUnload, IsDisabled FROM web.ChannelFilter;
        SELECT @clock, @baselineCutoff;

        SELECT d.ChannelID,
               COUNT_BIG(*), COUNT_BIG(d.Launched), COUNT_BIG(d.Completed),
               COUNT_BIG(e.ErrorText), MAX(d.Created),
               MAX(CASE WHEN e.ErrorText IS NULL THEN d.Completed END),
               COUNT_BIG(CASE WHEN d.Created BETWEEN @dayStart AND @now THEN 1 END),
               COUNT_BIG(CASE WHEN d.Created >= @monthStart AND d.Created < DATEADD(month,1,@monthStart) THEN 1 END),
               MAX(CASE WHEN d.Completed IS NOT NULL AND e.ErrorText IS NULL THEN d.Created END),
               COUNT_BIG(CASE WHEN d.Created < @baselineCutoff THEN 1 END),
               COUNT_BIG(CASE WHEN d.Created < @baselineCutoff THEN d.Launched END),
               COUNT_BIG(CASE WHEN d.Created < @baselineCutoff THEN d.Completed END),
               COUNT_BIG(CASE WHEN d.Created < @baselineCutoff THEN e.ErrorText END),
               MAX(CASE WHEN d.Created < @baselineCutoff THEN d.Created END),
               MAX(CASE WHEN d.Created < @baselineCutoff AND e.ErrorText IS NULL THEN d.Completed END),
               MAX(CASE WHEN d.Created < @baselineCutoff AND d.Completed IS NOT NULL AND e.ErrorText IS NULL THEN d.Created END),
               COUNT_BIG(CASE WHEN d.Created BETWEEN @attentionStart AND @now THEN 1 END)
        FROM web.Delivery AS d
        CROSS APPLY (VALUES (COALESCE(NULLIF(LTRIM(RTRIM(d.LocalException)), N''),
                                     NULLIF(LTRIM(RTRIM(d.ErrText)), N''),
                                     NULLIF(LTRIM(RTRIM(d.ErrConfirm)), N'')))) AS e(ErrorText)
        GROUP BY d.ChannelID;

        SELECT ChannelID, DeliveryID, Created, CASE WHEN e.ErrorText IS NULL THEN 0 ELSE 1 END
        FROM web.Delivery
        CROSS APPLY (VALUES (COALESCE(NULLIF(LTRIM(RTRIM(LocalException)), N''),
                                     NULLIF(LTRIM(RTRIM(ErrText)), N''),
                                     NULLIF(LTRIM(RTRIM(ErrConfirm)), N'')))) AS e(ErrorText)
        WHERE Resolved IS NULL AND ConfirmationResolved IS NULL AND Hided IS NULL
          AND (e.ErrorText IS NOT NULL OR (Completed IS NULL AND Created BETWEEN @dayStart AND @queueCutoff));

        SELECT REPLACE(RTRIM(CONVERT(nvarchar(30), Num)) + N'_' + RTRIM(Element), N'-', N'_'),
               WeAreGoID, Created
        FROM web.DeliveryWeAreGo
        WHERE NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL;
        """;

    private const string ReadIncrementalSql = """
        DECLARE @clock datetimeoffset = SYSDATETIMEOFFSET();
        DECLARE @now datetime2 = CONVERT(datetime2,@clock);
        DECLARE @dayStart datetime2 = DATEADD(hour, -24, @now);
        DECLARE @attentionStart datetime2 = DATEADD(day, -@attentionDays, @now);
        DECLARE @monthStart datetime2 = DATEFROMPARTS(YEAR(@now), MONTH(@now), 1);
        DECLARE @queueCutoff datetime2 = DATEADD(minute, -@pendingMinutes, @now);
        SELECT ChannelID FROM web.Channel;
        SELECT ChannelID, LoadUnload, IsDisabled FROM web.ChannelFilter;
        SELECT @clock, @baselineCutoff;

        SELECT d.ChannelID,
               COUNT_BIG(*), COUNT_BIG(d.Launched), COUNT_BIG(d.Completed),
               COUNT_BIG(e.ErrorText), MAX(d.Created),
               MAX(CASE WHEN e.ErrorText IS NULL THEN d.Completed END),
               COUNT_BIG(CASE WHEN d.Created BETWEEN @dayStart AND @now THEN 1 END),
               COUNT_BIG(CASE WHEN d.Created >= @monthStart AND d.Created < DATEADD(month,1,@monthStart) THEN 1 END),
               MAX(CASE WHEN d.Completed IS NOT NULL AND e.ErrorText IS NULL THEN d.Created END),
               COUNT_BIG(CASE WHEN d.Created BETWEEN @attentionStart AND @now THEN 1 END)
        FROM web.Delivery AS d
        CROSS APPLY (VALUES (COALESCE(NULLIF(LTRIM(RTRIM(d.LocalException)), N''),
                                     NULLIF(LTRIM(RTRIM(d.ErrText)), N''),
                                     NULLIF(LTRIM(RTRIM(d.ErrConfirm)), N'')))) AS e(ErrorText)
        WHERE d.Created >= @baselineCutoff
        GROUP BY d.ChannelID;

        SELECT ChannelID, DeliveryID, Created, CASE WHEN e.ErrorText IS NULL THEN 0 ELSE 1 END
        FROM web.Delivery
        CROSS APPLY (VALUES (COALESCE(NULLIF(RTRIM(RTRIM(LocalException)), N''),
                                     NULLIF(LTRIM(RTRIM(ErrText)), N''),
                                     NULLIF(LTRIM(RTRIM(ErrConfirm)), N'')))) AS e(ErrorText)
        WHERE Resolved IS NULL AND ConfirmationResolved IS NULL AND Hided IS NULL
          AND (e.ErrorText IS NOT NULL OR (Completed IS NULL AND Created BETWEEN @dayStart AND @queueCutoff));

        SELECT REPLACE(RTRIM(CONVERT(nvarchar(30), Num)) + N'_' + RTRIM(Element), N'-', N'_'),
               WeAreGoID, Created
        FROM web.DeliveryWeAreGo
        WHERE NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL;
        """;

    public void InvalidateBaseline()
    {
        lock (baselineGate) cachedBaseline = null;
    }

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

        BaselineCache? activeBaseline = null;
        if (options.UseIncrementalBaseline)
        {
            lock (baselineGate)
            {
                if (cachedBaseline is { } b && b.ExpiresAtUtc > DateTimeOffset.UtcNow)
                    activeBaseline = b;
            }
        }

        var attentionDays = Math.Clamp(options.AttentionDays, 1, 365);
        if (activeBaseline is not null && activeBaseline.AttentionDays != attentionDays)
            activeBaseline = null;

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var command = new SqlCommand(
            activeBaseline is not null ? ReadIncrementalSql : ReadFullWithBaselineSql, connection)
            { CommandTimeout = options.QueryTimeoutSeconds };
        command.Parameters.Add("@pendingMinutes", System.Data.SqlDbType.Int).Value = options.PendingMinutes;
        command.Parameters.Add("@attentionDays", System.Data.SqlDbType.Int).Value = attentionDays;
        if (activeBaseline is not null)
            command.Parameters.Add("@baselineCutoff", System.Data.SqlDbType.DateTime2).Value = activeBaseline.Cutoff;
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
        await rows.ReadAsync(token);
        var clock = rows.GetDateTimeOffset(0);
        var baselineCutoff = rows.GetDateTime(1);
        var now = clock.DateTime;
        var lastOk = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        if (activeBaseline is not null)
        {
            foreach (var (bKey, b) in activeBaseline.Channels)
            {
                var ch = Find(b.Name);
                ch.Packages += b.Packages;
                ch.Launched += b.Launched;
                ch.Completed += b.Completed;
                ch.PackageErrors += b.PackageErrors;
                if (b.LastPackageAt is { } lp && (ch.LastPackageAt is null || lp > ch.LastPackageAt))
                    ch.LastPackageAt = lp;
                if (b.LastCompletedAt is { } lc && (ch.LastCompletedAt is null || lc > ch.LastCompletedAt))
                    ch.LastCompletedAt = lc;
                if (b.LastOkCreated is { } lok && lok > lastOk.GetValueOrDefault(bKey))
                    lastOk[bKey] = lok;
            }
        }

        var nextBaseline = activeBaseline is null && options.UseIncrementalBaseline
            ? new Dictionary<string, ChannelBaseline>(StringComparer.OrdinalIgnoreCase)
            : null;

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
            if (!rows.IsDBNull(6))
            {
                var latest = rows.GetDateTime(6);
                if (channel.LastCompletedAt is null || latest > channel.LastCompletedAt)
                    channel.LastCompletedAt = latest;
            }
            channel.DayPackages += rows.GetInt64(7);
            channel.MonthPackages += rows.GetInt64(8);
            if (!rows.IsDBNull(9))
            {
                var ok = rows.GetDateTime(9);
                if (ok > lastOk.GetValueOrDefault(Key(name))) lastOk[Key(name)] = ok;
            }
            channel.RecentPackages += rows.GetInt64(activeBaseline is null ? 17 : 10);

            if (nextBaseline is not null)
            {
                var bKey = Key(name);
                var bPkgs = rows.GetInt64(10);
                var bLaunched = rows.GetInt64(11);
                var bCompleted = rows.GetInt64(12);
                var bErrors = rows.GetInt64(13);
                var bLastPkg = rows.IsDBNull(14) ? (DateTime?)null : rows.GetDateTime(14);
                var bLastComp = rows.IsDBNull(15) ? (DateTime?)null : rows.GetDateTime(15);
                var bLastOk = rows.IsDBNull(16) ? (DateTime?)null : rows.GetDateTime(16);
                if (nextBaseline.TryGetValue(bKey, out var prev))
                {
                    nextBaseline[bKey] = new(
                        name,
                        prev.Packages + bPkgs,
                        prev.Launched + bLaunched,
                        prev.Completed + bCompleted,
                        prev.PackageErrors + bErrors,
                        MaxDate(prev.LastPackageAt, bLastPkg),
                        MaxDate(prev.LastCompletedAt, bLastComp),
                        MaxDate(prev.LastOkCreated, bLastOk));
                }
                else
                {
                    nextBaseline[bKey] = new(name, bPkgs, bLaunched, bCompleted, bErrors, bLastPkg, bLastComp, bLastOk);
                }
            }
        }

        if (nextBaseline is not null)
        {
            var ttlMinutes = Math.Clamp(options.BaselineRefreshMinutes, 5, 1440);
            lock (baselineGate)
                cachedBaseline = new BaselineCache(baselineCutoff, attentionDays, DateTimeOffset.UtcNow.AddMinutes(ttlMinutes), nextBaseline);
        }

        var attentionStart = now.AddDays(-attentionDays);
        ActiveErrorRef Reference(DateTime created) => new(
            Convert.ToString(rows.GetValue(1), System.Globalization.CultureInfo.InvariantCulture)!,
            created >= now.AddDays(-1) && created <= now,
            created.Year == now.Year && created.Month == now.Month,
            created,
            created >= attentionStart && created <= now);

        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token))
        {
            var name = rows.IsDBNull(0) ? "Без кода" : rows.GetString(0);
            var channel = Find(name);
            var created = rows.GetDateTime(2);
            if (rows.GetInt32(3) != 0)
                channel.ActivePackageErrorRefs.Add(Reference(created));
            else if (created > lastOk.GetValueOrDefault(Key(name)))
                channel.PendingIds.Add(Reference(created).Id);
        }

        await rows.NextResultAsync(token);
        long unmappedIntakeErrors = 0;
        while (await rows.ReadAsync(token))
        {
            if (rows.IsDBNull(0) || !channels.TryGetValue(Key(rows.GetString(0)), out var channel))
            {
                unmappedIntakeErrors++;
                continue;
            }
            channel.IntakeErrors++;
            channel.ActiveIntakeErrorRefs.Add(Reference(rows.GetDateTime(2)));
        }
        await rows.CloseAsync();

        await RefineSupersededErrorsAsync(connection, channels, options.MovementEvidenceChannels, options.QueryTimeoutSeconds, token);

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
            var configConflict = channel.Modes.Count > 1 || channel.DisabledStates.Count > 1;
            return Journal.Project(new ChannelMetrics(
                channel.Name, channel.InCatalog, disabled,
                configConflict, direction,
                direction is null ? null : channel.Modes.Count == 1 ? "catalog" : "profile",
                channel.HasFilter,
                channel.Packages, channel.Launched, channel.Completed,
                channel.PackageErrors, channel.IntakeErrors, channel.LastPackageAt,
                PendingPackages: channel.PendingIds.Count, LastCompletedAt: channel.LastCompletedAt,
                DayPackages: channel.DayPackages, MonthPackages: channel.MonthPackages,
                RecentPackages: channel.RecentPackages)
            {
                RetryCheckIncomplete = channel.RetryCheckIncomplete,
                PendingIds = channel.PendingIds,
                ActivePackageErrorRefs = channel.ActivePackageErrorRefs,
                ActiveIntakeErrorRefs = channel.ActiveIntakeErrorRefs
            }, NoResolutions);
        }).ToArray();

        return new ChannelSnapshot(DateTimeOffset.UtcNow, elapsed.ElapsedMilliseconds, result, unmappedIntakeErrors, clock, options.PendingMinutes);
    }

    private static async Task RefineSupersededErrorsAsync(
        SqlConnection connection, Dictionary<string, Channel> channels, IReadOnlyList<string> movementChannels, int timeoutSeconds, CancellationToken token)
    {
        var channelsWithErrors = channels.Values.Where(c => c.ActivePackageErrorRefs.Count > 0).ToArray();
        if (channelsWithErrors.Length == 0) return;

        // Discover web.<ChannelTable> business key columns in one metadata query
        var tableInfo = new Dictionary<string, (bool Local, bool Remote, string? KeyCol)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const string metaSql = """
                SELECT t.name,
                       MAX(CASE WHEN c.name = N'LocalException' THEN 1 ELSE 0 END),
                       MAX(CASE WHEN c.name = N'ErrText' THEN 1 ELSE 0 END),
                       COALESCE(
                           MAX(CASE WHEN LOWER(c.name) = N'entityid' THEN c.name END),
                           MAX(CASE WHEN LOWER(c.name) = N'guid' THEN c.name END),
                           MAX(CASE WHEN LOWER(c.name) = N'recorder_guid' THEN c.name END),
                           MAX(CASE WHEN LOWER(c.name) = N'wono' THEN c.name END),
                           MAX(CASE WHEN LOWER(c.name) = N'id_wsr_toir' THEN c.name END))
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id AND s.name = N'web'
                JOIN sys.columns AS c ON c.object_id = t.object_id
                GROUP BY t.name
                HAVING MAX(CASE WHEN c.name = N'DeliveryID' THEN 1 ELSE 0 END) = 1;
                """;
            await using var metaCmd = new SqlCommand(metaSql, connection) { CommandTimeout = timeoutSeconds };
            await using var metaRows = await metaCmd.ExecuteReaderAsync(token);
            while (await metaRows.ReadAsync(token))
            {
                var name = metaRows.GetString(0);
                tableInfo[name] = ( metaRows.GetInt32(1) == 1, metaRows.GetInt32(2) == 1,
                    metaRows.IsDBNull(3) ? null : metaRows.GetString(3));
            }
        }
        catch (SqlException) when (!token.IsCancellationRequested)
        {
            foreach (var channel in channelsWithErrors) channel.RetryCheckIncomplete = true;
            return;
        }

        var tableNames = tableInfo.Keys.ToLookup(Key);
        foreach (var ch in channelsWithErrors)
        foreach (var batch in ch.ActivePackageErrorRefs.ToArray().Chunk(500))
        {
            var aliases = tableNames[Key(ch.Name)].Take(2).ToArray();
            var table = tableInfo.ContainsKey(ch.Name) ? ch.Name : aliases.Length == 1 ? aliases[0] : null;
            var list = batch.Select(r => (Id: decimal.Parse(r.Id, System.Globalization.CultureInfo.InvariantCulture), Row: r)).ToList();
            var superseded = new HashSet<decimal>();
            if (!PackageRetrySql.RequiresMovementEvidence(ch.Name, movementChannels) && table is not null && tableInfo.TryGetValue(table, out var info) && info.KeyCol is { } keyCol)
            {
                var values = string.Join(", ", list.Select((_, i) => $"(@d{i})"));
                var retrySql = PackageRetrySql.MatchWholePackage(table, keyCol, info.Local, info.Remote, values);
                try
                {
                    await using var retryCmd = new SqlCommand(retrySql, connection) { CommandTimeout = timeoutSeconds };
                    for (var i = 0; i < list.Count; i++)
                    {
                        var p = retryCmd.Parameters.Add($"@d{i}", System.Data.SqlDbType.Decimal);
                        p.Precision = 29;
                        p.Scale = 0;
                        p.Value = list[i].Id;
                    }
                    await using var rr = await retryCmd.ExecuteReaderAsync(token);
                    while (await rr.ReadAsync(token))
                        superseded.Add(Convert.ToDecimal(rr.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (SqlException) when (!token.IsCancellationRequested) { ch.RetryCheckIncomplete = true; }
            }
            foreach (var p in list)
                if (superseded.Contains(p.Id)) ch.Superseded.Add(p.Row.Id);
        }
        foreach (var ch in channelsWithErrors)
            ch.ActivePackageErrorRefs.RemoveAll(r => ch.Superseded.Contains(r.Id));
    }

    private static readonly Dictionary<string, ResolvedErrorRecord> NoResolutions = new();
    private static string Key(string value) => value.Trim().Replace('-', '_').ToUpperInvariant();
    private static DateTime? MaxDate(DateTime? a, DateTime? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);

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
        public bool RetryCheckIncomplete;
        public HashSet<string> Superseded { get; } = [];
        public List<string> PendingIds { get; } = [];
        public DateTime? LastCompletedAt;
        public long DayPackages;
        public long MonthPackages;
        public long RecentPackages;
        public List<ActiveErrorRef> ActivePackageErrorRefs { get; } = [];
        public List<ActiveErrorRef> ActiveIntakeErrorRefs { get; } = [];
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
