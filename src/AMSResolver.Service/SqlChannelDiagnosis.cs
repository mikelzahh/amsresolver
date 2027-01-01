using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record DiagnosisActionItem(
    string Kind,
    string Instruction,
    string? TargetChannelId,
    string? TargetChannelLabel,
    string? MissingGuid,
    string? MissingTable,
    string AmosStatus,
    string Reason,
    int AffectedRows,
    int AffectedPackages,
    string SampleDeliveryId,
    IReadOnlyList<string> DeliveryIds,
    string SampleDetail);

public sealed record ChannelDiagnosisResult(
    string ChannelId,
    int Days,
    int CheckedPackages,
    int CheckedErrors,
    int AlreadyInAmosCount,
    IReadOnlyList<DiagnosisActionItem> Actions,
    IReadOnlyList<string> Notices);

public sealed partial class SqlChannelDiagnosis(string connectionString)
{
    public async Task<ChannelDiagnosisResult> DiagnoseAsync(
        string channelId, bool isOutgoing, int days, int timeoutSeconds, CancellationToken token)
    {
        days = Math.Clamp(days, 1, 30);
        var notices = new List<string>();

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);

        var packages = await ReadFailedPackagesAsync(connection, channelId, days, timeoutSeconds, token);
        if (packages.Count == 0)
            return new(channelId, days, 0, 0, 0, [], notices);

        var alreadyInTarget = 0;
        if (isOutgoing)
        {
            var sentDeliveries = await ReadCleanWebTableDeliveriesAsync(connection, channelId, packages, timeoutSeconds, token);
            if (sentDeliveries.Count > 0)
            {
                var before = packages.Count;
                packages = packages.Where(p => !(p.Launched && sentDeliveries.Contains(p.DeliveryId))).ToList();
                alreadyInTarget = before - packages.Count;
                if (packages.Count == 0)
                    return new(channelId, days, before, 0, alreadyInTarget, [], notices);
            }
        }

        var lineErrors = await ReadLineErrorsAsync(connection, channelId, packages, timeoutSeconds, notices, token);
        var records = BuildRawErrorRecords(packages, lineErrors);

        // Verify referenced GUIDs against amos.* tables where possible
        var amosExistence = isOutgoing
            ? new Dictionary<(string Table, string Guid), bool>()
            : await CheckGuidsInAmosAsync(connection, records, timeoutSeconds, notices, token);

        var alreadyInAmos = alreadyInTarget;
        var groups = new Dictionary<string, ActionAccumulator>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in records)
        {
            var amosStatus = "not_applicable";
            if (rec.MissingGuid is { } guid && rec.Hint is { } hint)
            {
                if (amosExistence.TryGetValue((hint.AmosTable, guid), out var exists))
                {
                    if (exists)
                    {
                        alreadyInAmos++;
                        continue;
                    }
                    amosStatus = "missing";
                }
                else
                {
                    amosStatus = "unverified";
                }
            }

            string groupKey;
            string kind;
            string instruction;
            if (rec.MissingGuid is not null && rec.Hint is not null)
            {
                groupKey = $"missing|{rec.Hint.TargetChannelId}|{rec.MissingGuid}";
                kind = "missing_reference";
                instruction = $"Загрузить в канал «{rec.Hint.TargetChannelLabel}» запись с GUID {rec.MissingGuid}";
            }
            else if (rec.MissingGuid is not null)
            {
                groupKey = $"guid|{rec.Reason}|{rec.MissingGuid}";
                kind = "missing_reference";
                instruction = $"Проверить и дозагрузить связанную запись с GUID {rec.MissingGuid}";
            }
            else if (TransportReasons.Contains(rec.Reason))
            {
                groupKey = $"transport|{rec.Reason}";
                kind = "transport_error";
                instruction = rec.Action;
            }
            else
            {
                groupKey = $"data|{rec.Reason}|{SqlAnalyticsSource.NormalizeFingerprint(rec.Detail)}";
                kind = "data_error";
                instruction = rec.Action;
            }

            if (!groups.TryGetValue(groupKey, out var acc))
            {
                acc = new ActionAccumulator(
                    kind,
                    instruction,
                    rec.Hint?.TargetChannelId,
                    rec.Hint?.TargetChannelLabel,
                    rec.MissingGuid,
                    rec.Hint?.AmosTable,
                    amosStatus,
                    rec.Reason,
                    rec.DeliveryId,
                    rec.Detail);
                groups.Add(groupKey, acc);
            }
            acc.Add(rec.DeliveryId, amosStatus);
        }

        var actions = groups.Values
            .Select(acc => acc.ToItem())
            .OrderBy(item => item.Kind == "missing_reference" ? 0 : 1)
            .ThenByDescending(item => item.AffectedRows)
            .ThenByDescending(item => item.AffectedPackages)
            .Take(50)
            .ToArray();

        return new(channelId, days, packages.Count, records.Count, alreadyInAmos, actions, notices.Distinct().ToArray());
    }

    private sealed record FailedPackage(string DeliveryId, bool Launched, string? LocalException, string? ErrText, string? ErrConfirm);
    private sealed record LineErrorRecord(string DeliveryId, string? ItemId, string ErrorText);
    private sealed record ParsedError(string DeliveryId, string Reason, string Action, string Detail, string? MissingGuid, ReferenceCatalogItem? Hint);

    private static async Task<List<FailedPackage>> ReadFailedPackagesAsync(
        SqlConnection connection, string channelId, int days, int timeoutSeconds, CancellationToken token)
    {
        const string sql = """
            SELECT TOP (200)
                DeliveryID,
                CAST(CASE WHEN Launched IS NOT NULL THEN 1 ELSE 0 END AS bit),
                LEFT(CONVERT(nvarchar(max), LocalException), 4000),
                LEFT(CONVERT(nvarchar(max), ErrText), 4000),
                LEFT(CONVERT(nvarchar(max), ErrConfirm), 4000)
            FROM web.Delivery
            WHERE Created >= DATEADD(day, -@days, GETDATE())
              AND Resolved IS NULL
              AND ConfirmationResolved IS NULL
              AND Hided IS NULL
              AND (ChannelID = @channel OR REPLACE(ChannelID, N'-', N'_') = REPLACE(@channel, N'-', N'_'))
              AND (NULLIF(LTRIM(RTRIM(LocalException)), N'') IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL
                   OR NULLIF(LTRIM(RTRIM(ErrConfirm)), N'') IS NOT NULL)
            ORDER BY DeliveryID DESC;
            """;

        var result = new List<FailedPackage>();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        command.Parameters.Add("@days", SqlDbType.Int).Value = days;
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = channelId;
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            result.Add(new(
                Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!,
                rows.GetBoolean(1),
                rows.IsDBNull(2) ? null : rows.GetString(2),
                rows.IsDBNull(3) ? null : rows.GetString(3),
                rows.IsDBNull(4) ? null : rows.GetString(4)));
        }
        return result;
    }

    private static async Task<HashSet<string>> ReadCleanWebTableDeliveriesAsync(
        SqlConnection connection, string channelId, List<FailedPackage> packages, int timeoutSeconds, CancellationToken token)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var table = await SqlAnalyticsSource.FindWebChannelTableAsync(connection, channelId, timeoutSeconds, token);
        if (table is null) return found;

        var launched = packages.Where(p => p.Launched).Take(100).ToArray();
        if (launched.Length == 0) return found;

        var ident = "[" + table.Value.Name.Replace("]", "]]", StringComparison.Ordinal) + "]";
        var noRowErr = (table.Value.HasLocal ? "AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.LocalException))), N'') IS NULL " : "") +
                       (table.Value.HasRemote ? "AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.ErrText))), N'') IS NULL " : "");
        var values = string.Join(", ", launched.Select((_, i) => $"(@p{i})"));
        var sql = $"""
            SELECT DISTINCT r.DeliveryID
            FROM web.{ident} AS r
            JOIN (VALUES {values}) AS p(DeliveryID) ON p.DeliveryID = r.DeliveryID
            WHERE 1 = 1 {noRowErr};
            """;
        try
        {
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
            for (var i = 0; i < launched.Length; i++)
            {
                var param = cmd.Parameters.Add($"@p{i}", SqlDbType.Decimal);
                param.Precision = 29;
                param.Scale = 0;
                param.Value = decimal.Parse(launched[i].DeliveryId, CultureInfo.InvariantCulture);
            }
            await using var rows = await cmd.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
                found.Add(Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!);
        }
        catch (SqlException)
        {
            // ignore if table cannot be read
        }
        return found;
    }

    private static async Task<Dictionary<string, List<LineErrorRecord>>> ReadLineErrorsAsync(
        SqlConnection connection, string channelId, List<FailedPackage> packages, int timeoutSeconds,
        List<string> notices, CancellationToken token)
    {
        var byDelivery = new Dictionary<string, List<LineErrorRecord>>(StringComparer.Ordinal);
        string? tableName = null;
        bool hasItem = false, hasLocal = false, hasRemote = false;

        try
        {
            const string catalogSql = """
                SELECT t.name,
                       MAX(CASE WHEN c.name = N'itemID' THEN 1 ELSE 0 END),
                       MAX(CASE WHEN c.name = N'LocalException' THEN 1 ELSE 0 END),
                       MAX(CASE WHEN c.name = N'ErrText' THEN 1 ELSE 0 END)
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id AND s.name = N'web'
                JOIN sys.columns AS c ON c.object_id = t.object_id
                GROUP BY t.name
                HAVING MAX(CASE WHEN c.name = N'DeliveryID' THEN 1 ELSE 0 END) = 1;
                """;
            await using var catalog = new SqlCommand(catalogSql, connection) { CommandTimeout = timeoutSeconds };
            await using var rows = await catalog.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
            {
                var candidate = rows.GetString(0);
                if (MonitoringOptions.SameChannel(candidate, channelId))
                {
                    tableName = candidate;
                    hasItem = rows.GetInt32(1) == 1;
                    hasLocal = rows.GetInt32(2) == 1;
                    hasRemote = rows.GetInt32(3) == 1;
                    if (string.Equals(candidate, channelId, StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
        }
        catch (SqlException)
        {
            return byDelivery;
        }

        if (tableName is null || (!hasLocal && !hasRemote))
            return byDelivery;

        var identifier = "[" + tableName.Replace("]", "]]", StringComparison.Ordinal) + "]";
        var itemCol = hasItem ? "CONVERT(nvarchar(128), r.itemID)" : "CAST(NULL AS nvarchar(128))";
        var localCol = hasLocal ? "NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.LocalException))), N'')" : "CAST(NULL AS nvarchar(max))";
        var remoteCol = hasRemote ? "NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.ErrText))), N'')" : "CAST(NULL AS nvarchar(max))";

        var batch = packages.Take(100).ToArray();
        var values = string.Join(", ", batch.Select((_, i) => $"(@d{i})"));
        var sql = $"""
            SELECT TOP (1000)
                r.DeliveryID,
                {itemCol},
                LEFT(COALESCE({localCol}, {remoteCol}), 2000)
            FROM web.{identifier} AS r
            JOIN (VALUES {values}) AS p(DeliveryID) ON p.DeliveryID = r.DeliveryID
            WHERE ({localCol} IS NOT NULL OR {remoteCol} IS NOT NULL)
            ORDER BY r.DeliveryID DESC;
            """;

        try
        {
            await using var query = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
            for (var i = 0; i < batch.Length; i++)
            {
                var param = query.Parameters.Add($"@d{i}", SqlDbType.Decimal);
                param.Precision = 29;
                param.Scale = 0;
                param.Value = decimal.Parse(batch[i].DeliveryId, CultureInfo.InvariantCulture);
            }
            await using var rows = await query.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
            {
                var deliveryId = Convert.ToString(rows.GetValue(0), CultureInfo.InvariantCulture)!;
                var itemId = rows.IsDBNull(1) ? null : rows.GetString(1);
                var text = rows.IsDBNull(2) ? "" : rows.GetString(2);
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (!byDelivery.TryGetValue(deliveryId, out var list))
                {
                    list = [];
                    byDelivery.Add(deliveryId, list);
                }
                list.Add(new(deliveryId, itemId, text));
            }
        }
        catch (SqlException error)
        {
            notices.Add($"Не удалось прочитать подробности строк таблицы канала (SQL {error.Number}). Показаны ошибки на уровне пакетов.");
        }

        return byDelivery;
    }

    private static List<ParsedError> BuildRawErrorRecords(
        List<FailedPackage> packages, Dictionary<string, List<LineErrorRecord>> lineErrors)
    {
        var records = new List<ParsedError>();
        foreach (var pkg in packages)
        {
            if (lineErrors.TryGetValue(pkg.DeliveryId, out var lines) && lines.Count > 0)
            {
                foreach (var line in lines)
                    records.Add(ParseError(pkg.DeliveryId, line.ErrorText));
            }
            else
            {
                var raw = !string.IsNullOrWhiteSpace(pkg.LocalException) ? pkg.LocalException
                    : !string.IsNullOrWhiteSpace(pkg.ErrText) ? pkg.ErrText
                    : pkg.ErrConfirm;
                if (!string.IsNullOrWhiteSpace(raw))
                    records.Add(ParseError(pkg.DeliveryId, raw));
            }
        }
        return records;
    }

    private static readonly HashSet<string> TransportReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        "HTTP-тайм-аут",
        "Тайм-аут SQL",
        "Взаимоблокировка SQL",
        "Сбой отката транзакции",
        "Ошибка доступа",
        "Ошибка TLS"
    };

    private static ParsedError ParseError(string deliveryId, string raw)
    {
        var detail = SqlPackageSource.ErrorDetail(raw);
        var (reason, action) = SqlPackageSource.ExplainError(raw);
        if (TransportReasons.Contains(reason))
            return new(deliveryId, reason, action, detail, null, null);

        var guidMatch = GuidRegex().Match(detail);
        string? guid = guidMatch.Success ? guidMatch.Value.ToLowerInvariant() : null;
        if (guid == "00000000-0000-0000-0000-000000000000")
            guid = null;

        ReferenceCatalogItem? hint = null;
        if (guid is not null)
        {
            foreach (var candidate in ReferenceCatalog.Current)
            {
                if (Regex.IsMatch(detail, $@"\b{Regex.Escape(candidate.Keyword)}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    hint = candidate;
                    break;
                }
            }
        }

        return new(deliveryId, reason, action, detail, guid, hint);
    }

    private static async Task<Dictionary<(string Table, string Guid), bool>> CheckGuidsInAmosAsync(
        SqlConnection connection, List<ParsedError> records, int timeoutSeconds,
        List<string> notices, CancellationToken token)
    {
        var existence = new Dictionary<(string Table, string Guid), bool>();
        var byTable = records
            .Where(r => r.MissingGuid is not null && r.Hint is not null)
            .GroupBy(r => r.Hint!.AmosTable, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (byTable.Length == 0)
            return existence;

        var guidColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const string colSql = """
                SELECT t.name, c.name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id AND s.name = N'amos'
                JOIN sys.columns AS c ON c.object_id = t.object_id
                WHERE c.name IN (N'GUID', N'Guid', N'guid');
                """;
            await using var cmd = new SqlCommand(colSql, connection) { CommandTimeout = timeoutSeconds };
            await using var rows = await cmd.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
                guidColumns.TryAdd(rows.GetString(0), rows.GetString(1));
        }
        catch (SqlException)
        {
            return existence;
        }

        foreach (var group in byTable)
        {
            if (!guidColumns.TryGetValue(group.Key, out var guidColumn))
                continue;

            var guids = group.Select(r => r.MissingGuid!).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
            var tableIdent = "[" + group.Key.Replace("]", "]]", StringComparison.Ordinal) + "]";
            var colIdent = "[" + guidColumn.Replace("]", "]]", StringComparison.Ordinal) + "]";
            var values = string.Join(", ", guids.Select((_, i) => $"(@g{i})"));
            var sql = $"""
                SELECT DISTINCT CONVERT(nvarchar(36), t.{colIdent})
                FROM amos.{tableIdent} AS t
                JOIN (VALUES {values}) AS v(Val) ON t.{colIdent} = v.Val;
                """;
            try
            {
                await using var query = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
                for (var i = 0; i < guids.Length; i++)
                    query.Parameters.Add($"@g{i}", SqlDbType.UniqueIdentifier).Value = Guid.Parse(guids[i]);

                var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                await using var rows = await query.ExecuteReaderAsync(token);
                while (await rows.ReadAsync(token))
                {
                    if (!rows.IsDBNull(0))
                        found.Add(rows.GetString(0));
                }

                foreach (var g in guids)
                    existence[(group.Key, g)] = found.Contains(g);
            }
            catch (SqlException error) when (error.Number is 229 or 230)
            {
                notices.Add($"Нет прав чтения таблицы amos.{group.Key} — наличие записей в AMOS по ней не проверено.");
            }
            catch (SqlException)
            {
                // Keep unverified if query fails
            }
        }

        return existence;
    }

    [GeneratedRegex(@"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex GuidRegex();

    private sealed class ActionAccumulator(
        string kind, string instruction, string? targetChannelId, string? targetChannelLabel,
        string? missingGuid, string? missingTable, string amosStatus, string reason,
        string sampleDeliveryId, string sampleDetail)
    {
        private readonly HashSet<string> deliveries = new(StringComparer.Ordinal);
        private int rows;
        private string currentAmosStatus = amosStatus;

        public void Add(string deliveryId, string status)
        {
            rows++;
            deliveries.Add(deliveryId);
            if (status == "missing") currentAmosStatus = "missing";
        }

        public DiagnosisActionItem ToItem() => new(
            kind, instruction, targetChannelId, targetChannelLabel,
            missingGuid, missingTable, currentAmosStatus, reason,
            rows, deliveries.Count, sampleDeliveryId,
            deliveries.Take(10).ToArray(), sampleDetail);
    }
}
