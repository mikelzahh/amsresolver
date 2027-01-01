using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record DeliveryErrorCause(string Source, string? ItemId, string Reason, string Action, string Detail);
public sealed record DeliveryErrorEntry(string DeliveryId, string ChannelId, DateTime Created, DateTime? Completed,
    bool Resolved, string Reason, string Action, string Detail,
    IReadOnlyList<DeliveryErrorCause> Causes, string? LineNotice,
    string? SupersededByDeliveryId = null, bool ManuallyResolved = false);
public sealed record DeliveryErrorRow(string DeliveryId, string ItemId, string? TargetGuid, string Outcome, string? RetryDeliveryId);
public sealed record DeliveryErrorsPage(IReadOnlyList<DeliveryErrorEntry> Packages, IReadOnlyList<DeliveryErrorRow> Evidence,
    string? NextBefore, string? EvidenceError, int? Total = null, DateTimeOffset? CapturedAt = null, bool Stale = false, bool Changed = false);
public sealed record WeAreGoErrorEntry(string Id, string ChannelId, string? SenderSystem, string? ReceiverSystem,
    DateTime Created, string Reason, string Action, string Detail,
    string? SupersededByDeliveryId = null, bool ManuallyResolved = false);
public sealed record WeAreGoErrorsPage(IReadOnlyList<WeAreGoErrorEntry> Items, string? NextBefore, int? Total = null, DateTimeOffset? CapturedAt = null, bool Stale = false, bool Changed = false);

public sealed partial class SqlPackageSource
{
    private static void BindJournal(SqlCommand command, decimal[]? ids, DateTime? start, DateTime? end, int? days, bool intake = false)
    {
        // Only generated parameter names enter the SQL. Membership and boundaries were fixed in the snapshot.
        var predicate = "";
        if (ids is not null)
        {
            var names = ids.Select((id, i) => { var name = $"@member{i}"; AddErrorId(command, name, id); return name; });
            predicate = ids.Length == 0 ? "AND 1=0" : "AND " + (intake ? "w.WeAreGoID" : "DeliveryID")
                + " IN (" + string.Join(",", names) + ")";
        }
        command.CommandText = command.CommandText.Replace("/*membership*/", predicate, StringComparison.Ordinal);
        command.Parameters.Add("@start", SqlDbType.DateTime2).Value = ids is null && start.HasValue ? start.Value : DBNull.Value;
        command.Parameters.Add("@end", SqlDbType.DateTime2).Value = ids is null && end.HasValue ? end.Value : DBNull.Value;
        command.Parameters.Add("@days", SqlDbType.Int).Value = ids is null && days.HasValue ? days.Value : DBNull.Value;
    }

    public async Task<DeliveryErrorsPage> ReadErrorsAsync(string? channel, decimal? before, int timeout, CancellationToken token,
        DateTime? monthStart = null, DateTime? monthEnd = null, int? days = null, bool openOnly = false, decimal[]? ids = null,
        IReadOnlyList<string>? movementEvidenceChannels = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("""
            SELECT TOP (41) DeliveryID, COALESCE(ChannelID, N'Без канала'), Created, Completed,
                CAST(CASE WHEN Resolved IS NOT NULL OR ConfirmationResolved IS NOT NULL OR Hided IS NOT NULL THEN 1 ELSE 0 END AS bit),
                LEFT(CONVERT(nvarchar(max), LocalException), 12000),
                LEFT(CONVERT(nvarchar(max), ErrText), 12000), LEFT(CONVERT(nvarchar(max), ErrConfirm), 12000)
            FROM web.Delivery
            WHERE (@start IS NULL OR Created >= @start)
              AND (@end IS NULL OR Created < @end)
              AND (@openOnly = 0 OR (Resolved IS NULL AND ConfirmationResolved IS NULL AND Hided IS NULL))
              AND COALESCE(NULLIF(LTRIM(RTRIM(LocalException)), N''), NULLIF(LTRIM(RTRIM(ErrText)), N''),
                           NULLIF(LTRIM(RTRIM(ErrConfirm)), N'')) IS NOT NULL
              AND (@channel IS NULL OR ChannelID = @channel
                   OR REPLACE(ChannelID, N'-', N'_') = REPLACE(@channel, N'-', N'_'))
              AND (@days IS NULL OR Created BETWEEN DATEADD(day, -@days, SYSDATETIME()) AND SYSDATETIME())
              /*membership*/
              AND (@before IS NULL OR DeliveryID < @before)
            ORDER BY DeliveryID DESC;
            """, connection) { CommandTimeout = timeout };
        BindJournal(command, ids, monthStart, monthEnd, days);
        command.Parameters.Add("@openOnly", SqlDbType.Bit).Value = openOnly;
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = ids is not null || string.IsNullOrEmpty(channel) ? DBNull.Value : channel;
        AddErrorId(command, "@before", before);
        var packages = new List<DeliveryErrorEntry>();
        await using (var rows = await command.ExecuteReaderAsync(token))
        {
            while (await rows.ReadAsync(token))
            {
                var channelId = rows.GetString(1);
                var causes = new List<DeliveryErrorCause>();
                AddCause(causes, "Обработка пакета", null, rows, 5);
                AddCause(causes, "Ошибка обмена", null, rows, 6);
                AddCause(causes, "Ошибка подтверждения", null, rows, 7);
                var main = causes.FirstOrDefault();
                packages.Add(new(ErrorId(rows, 0), channelId, rows.GetDateTime(2),
                    rows.IsDBNull(3) ? null : rows.GetDateTime(3), rows.GetBoolean(4),
                    main?.Reason ?? "Описание ошибки отсутствует",
                    main?.Action ?? "Проверить строки пакета и журнал обработки.", main?.Detail ?? "", causes, null));
            }
        }

        string? next = null;
        if (packages.Count > 40)
        {
            packages.RemoveAt(40);
            next = packages[^1].DeliveryId;
        }
        await EnrichLineErrorsAsync(connection, packages, movementEvidenceChannels, timeout, token);
        var movementPackages = packages
            .Where(p => PackageRetrySql.RequiresMovementEvidence(p.ChannelId, movementEvidenceChannels))
            .GroupBy(p => p.ChannelId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (movementPackages.Length == 0)
            return new(packages, [], next, null);

        try
        {
            var allEvidence = new List<DeliveryErrorRow>();
            foreach (var grp in movementPackages)
            {
                var grpIds = grp.Select(p => decimal.Parse(p.DeliveryId, CultureInfo.InvariantCulture)).ToArray();
                allEvidence.AddRange(await ReadSparePartEvidenceAsync(connection, grp.Key, grpIds, timeout, token));
            }
            return new(packages, allEvidence, next, null);
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            return new(packages, [], next, $"Проверка загрузки движений ТМЦ в AMOS недоступна (SQL {error.Number}).");
        }
    }

    public async Task<WeAreGoErrorsPage> ReadWeAreGoErrorsAsync(string? channel, decimal? before, int timeout, CancellationToken token,
        DateTime? monthStart = null, DateTime? monthEnd = null, int? days = null, decimal[]? ids = null)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = new SqlCommand("""
            SELECT TOP (41)
                w.WeAreGoID,
                COALESCE(NULLIF(RTRIM(CONVERT(nvarchar(30), w.Num)) + N'_' + RTRIM(w.Element), N'_'), N'Без канала'),
                w.SenderSystem,
                w.ReceiverSystem,
                w.Created,
                LEFT(CONVERT(nvarchar(max), w.ErrText), 8000),
                nextOk.DeliveryID
            FROM web.DeliveryWeAreGo AS w
            OUTER APPLY (
                SELECT TOP (1) d.DeliveryID
                FROM web.Delivery AS d
                WHERE REPLACE(d.ChannelID, N'-', N'_') = REPLACE(RTRIM(CONVERT(nvarchar(30), w.Num)) + N'_' + RTRIM(w.Element), N'-', N'_')
                  AND d.Created > w.Created
                  AND d.Completed IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(d.LocalException)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(d.ErrText)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(d.ErrConfirm)), N'') IS NULL
                ORDER BY d.DeliveryID ASC
            ) AS nextOk
            WHERE NULLIF(LTRIM(RTRIM(w.ErrText)), N'') IS NOT NULL
              AND (@start IS NULL OR w.Created >= @start)
              AND (@end IS NULL OR w.Created < @end)
              AND (@channel IS NULL
                   OR REPLACE(RTRIM(CONVERT(nvarchar(30), w.Num)) + N'_' + RTRIM(w.Element), N'-', N'_') = REPLACE(@channel, N'-', N'_'))
              AND (@days IS NULL OR w.Created BETWEEN DATEADD(day, -@days, SYSDATETIME()) AND SYSDATETIME())
              /*membership*/
              AND (@before IS NULL OR w.WeAreGoID < @before)
            ORDER BY w.WeAreGoID DESC;
            """, connection) { CommandTimeout = timeout };
        BindJournal(command, ids, monthStart, monthEnd, days, intake: true);
        command.Parameters.Add("@channel", SqlDbType.NVarChar, 100).Value = ids is not null || string.IsNullOrEmpty(channel) ? DBNull.Value : channel;
        AddErrorId(command, "@before", before);

        var items = new List<WeAreGoErrorEntry>();
        await using var rows = await command.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            var raw = rows.IsDBNull(5) ? "" : rows.GetString(5);
            var (reason, action) = ExplainError(raw);
            var detail = ErrorDetail(raw);
            var supersededBy = rows.IsDBNull(6) ? null : ErrorId(rows, 6);
            items.Add(new(
                ErrorId(rows, 0),
                rows.GetString(1),
                rows.IsDBNull(2) ? null : rows.GetString(2),
                rows.IsDBNull(3) ? null : rows.GetString(3),
                rows.GetDateTime(4),
                reason,
                action,
                detail,
                supersededBy));
        }

        string? next = null;
        if (items.Count > 40)
        {
            items.RemoveAt(40);
            next = items[^1].Id;
        }
        return new(items, next);
    }

    private static async Task EnrichLineErrorsAsync(SqlConnection connection,
        List<DeliveryErrorEntry> packages, IReadOnlyList<string>? movementEvidenceChannels, int timeout, CancellationToken token)
    {
        if (packages.Count == 0) return;

        var byTable = new Dictionary<string, (bool Item, bool Local, bool Remote, string? KeyColumn)>(StringComparer.OrdinalIgnoreCase);
        await using var catalog = new SqlCommand("""
            SELECT t.name,
                   MAX(CASE WHEN c.name = N'itemID' THEN 1 ELSE 0 END),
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
            """, connection) { CommandTimeout = timeout };
        try
        {
            await using var rows = await catalog.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token))
                byTable.Add(rows.GetString(0), (rows.GetInt32(1) == 1, rows.GetInt32(2) == 1, rows.GetInt32(3) == 1,
                    rows.IsDBNull(4) ? null : rows.GetString(4)));
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            for (var index = 0; index < packages.Count; index++)
                packages[index] = packages[index] with { LineNotice = $"Метаданные строк пакета недоступны (SQL {error.Number})." };
            return;
        }

        foreach (var group in packages.Select((package, index) => (package, index))
                     .GroupBy(entry => entry.package.ChannelId, StringComparer.OrdinalIgnoreCase))
        {
            var entries = group.ToArray();
            var matches = byTable.Keys.Where(name => MonitoringOptions.SameChannel(name, group.Key)).ToArray();
            var table = byTable.ContainsKey(group.Key) ? group.Key : matches.Length == 1 ? matches[0] : null;
            if (table is null || (!byTable[table].Local && !byTable[table].Remote && byTable[table].KeyColumn is null))
            {
                foreach (var (package, index) in entries)
                    packages[index] = package with { LineNotice = "Источник ошибок строк не определён или недоступен." };
                continue;
            }

            var columns = byTable[table];
            var identifier = "[" + table.Replace("]", "]]", StringComparison.Ordinal) + "]";
            var item = columns.Item ? "CONVERT(nvarchar(128), r.itemID)" : "CAST(NULL AS nvarchar(128))";
            var local = columns.Local ? "NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.LocalException))), N'')" : "CAST(NULL AS nvarchar(max))";
            var remote = columns.Remote ? "NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(max), r.ErrText))), N'')" : "CAST(NULL AS nvarchar(max))";
            var ids = string.Join(", ", entries.Select((_, index) => $"(@row{index})"));
            await using var query = new SqlCommand($"""
                SELECT i.DeliveryID, e.ItemId, e.LocalError, e.RemoteError, e.ErrorCount
                FROM (VALUES {ids}) AS i(DeliveryID)
                CROSS APPLY (
                    SELECT TOP (10) {item} AS ItemId, LEFT(errors.LocalError, 4000) AS LocalError,
                        LEFT(errors.RemoteError, 4000) AS RemoteError, COUNT_BIG(*) OVER () AS ErrorCount
                    FROM web.{identifier} AS r
                    CROSS APPLY (SELECT {local} AS LocalError, {remote} AS RemoteError) AS errors
                    WHERE r.DeliveryID = i.DeliveryID
                      AND (errors.LocalError IS NOT NULL OR errors.RemoteError IS NOT NULL)
                    ORDER BY ItemId
                ) AS e;
                """, connection) { CommandTimeout = timeout };
            for (var index = 0; index < entries.Length; index++)
                AddErrorId(query, $"@row{index}", decimal.Parse(entries[index].package.DeliveryId, CultureInfo.InvariantCulture));

            var indexed = entries.ToDictionary(entry => entry.package.DeliveryId, entry => entry.index);
            var found = new Dictionary<int, (List<DeliveryErrorCause> Causes, long Count)>();
            try
            {
                await using var rows = await query.ExecuteReaderAsync(token);
                while (await rows.ReadAsync(token))
                {
                    var index = indexed[ErrorId(rows, 0)];
                    if (!found.TryGetValue(index, out var result))
                    {
                        result = ([], rows.GetInt64(4));
                        found.Add(index, result);
                    }
                    var line = rows.IsDBNull(1) ? null : rows.GetString(1);
                    AddCause(result.Causes, "Обработка строки", line, rows, 2);
                    AddCause(result.Causes, "Ошибка обмена по строке", line, rows, 3);
                }
                foreach (var (index, result) in found)
                {
                    var package = packages[index];
                    if (result.Causes.Count == 0) continue;
                    var main = result.Causes[0];
                    packages[index] = package with
                    {
                        Reason = package.Reason == "Ошибка в строках пакета" ? main.Reason : package.Reason,
                        Action = package.Reason == "Ошибка в строках пакета" ? main.Action : package.Action,
                        Causes = [.. package.Causes, .. result.Causes],
                        LineNotice = result.Count > 10 ? $"Показаны ошибки 10 из {result.Count} строк." : null
                    };
                }
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                foreach (var (package, index) in entries)
                    packages[index] = package with { LineNotice = $"Не удалось прочитать ошибки строк (SQL {error.Number})." };
            }

            if (!PackageRetrySql.RequiresMovementEvidence(group.Key, movementEvidenceChannels) && columns.KeyColumn is { } keyCol)
            {
                await using var retryQuery = new SqlCommand(
                    PackageRetrySql.MatchWholePackage(table, keyCol, columns.Local, columns.Remote, ids),
                    connection) { CommandTimeout = timeout };
                for (var index = 0; index < entries.Length; index++)
                    AddErrorId(retryQuery, $"@row{index}", decimal.Parse(entries[index].package.DeliveryId, CultureInfo.InvariantCulture));
                try
                {
                    await using var retryRows = await retryQuery.ExecuteReaderAsync(token);
                    while (await retryRows.ReadAsync(token))
                    {
                        var deliveryId = ErrorId(retryRows, 0);
                        var newerId = retryRows.IsDBNull(1) ? null : ErrorId(retryRows, 1);
                        if (newerId is not null && indexed.TryGetValue(deliveryId, out var pkgIdx))
                            packages[pkgIdx] = packages[pkgIdx] with { SupersededByDeliveryId = newerId };
                    }
                }
                catch (SqlException error) when (!token.IsCancellationRequested)
                {
                    foreach (var (_, index) in entries)
                    {
                        var entry = packages[index];
                        packages[index] = entry with
                        {
                            LineNotice = (entry.LineNotice + $" Не удалось проверить повторы (SQL {error.Number}).").Trim()
                        };
                    }
                }
            }
        }
    }

    internal static async Task<IReadOnlyList<DeliveryErrorRow>> ReadSparePartEvidenceAsync(
        SqlConnection connection, string channelId, decimal[] ids, int timeout, CancellationToken token)
    {
        string? tableName = null;
        await using (var tableCmd = new SqlCommand("""
            SELECT t.name
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id AND s.name = N'web'
            """, connection) { CommandTimeout = timeout })
        await using (var tr = await tableCmd.ExecuteReaderAsync(token))
        {
            var candidates = new List<string>();
            while (await tr.ReadAsync(token))
            {
                var name = tr.GetString(0);
                if (string.Equals(name, channelId, StringComparison.OrdinalIgnoreCase))
                {
                    tableName = name;
                    break;
                }
                if (MonitoringOptions.SameChannel(name, channelId))
                    candidates.Add(name);
            }
            if (tableName is null && candidates.Count == 1)
                tableName = candidates[0];
        }
        if (tableName is null)
            return [];

        var quotedTable = "web.[" + tableName.Replace("]", "]]", StringComparison.Ordinal) + "]";
        var parameters = string.Join(", ", ids.Select((_, index) => $"@id{index}"));
        await using var query = new SqlCommand($"""
            SELECT o.DeliveryID, o.itemID, g.ExpectedGuid, n.DeliveryID,
                CAST(CASE WHEN s.[GUID] IS NULL THEN 0 ELSE 1 END AS bit)
            FROM {quotedTable} AS o
            CROSS APPLY (SELECT TRY_CONVERT(uniqueidentifier,
                RIGHT(RTRIM(CONVERT(nvarchar(max), o.LocalException)), 36)) AS ExpectedGuid) AS g
            OUTER APPLY (SELECT TOP (1) [GUID] FROM amos.SparePartLog WHERE [GUID] = g.ExpectedGuid) AS s
            OUTER APPLY (
                SELECT TOP (1) p.DeliveryID
                FROM {quotedTable} AS r
                JOIN web.Delivery AS p ON p.DeliveryID = r.DeliveryID
                WHERE s.[GUID] IS NOT NULL AND o.recorder_guid = g.ExpectedGuid
                  AND r.recorder_guid = o.recorder_guid AND r.recorder_type = o.recorder_type
                  AND REPLACE(p.ChannelID, N'-', N'_') = REPLACE(@channelId, N'-', N'_')
                  AND p.DeliveryID > o.DeliveryID AND p.Completed IS NOT NULL AND p.Hided IS NULL
                  AND NULLIF(LTRIM(RTRIM(p.LocalException)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(p.ErrText)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(p.ErrConfirm)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(r.LocalException)), N'') IS NULL
                  AND NULLIF(LTRIM(RTRIM(r.ErrText)), N'') IS NULL
                  AND (o.guid_nomen IS NULL OR r.guid_nomen = o.guid_nomen)
                  AND (o.guid_location IS NULL OR r.guid_location = o.guid_location)
                  AND (o.quantity IS NULL OR r.quantity = o.quantity)
                  AND (o.kind IS NULL OR r.kind = o.kind)
                  AND (o.period IS NULL OR r.period = o.period)
                  AND (o.part_log IS NULL OR r.part_log = o.part_log)
                  AND (o.characteristic IS NULL OR r.characteristic = o.characteristic)
                  AND (o.quality IS NULL OR r.quality = o.quality)
                ORDER BY p.DeliveryID
            ) AS n
            WHERE o.DeliveryID IN ({parameters})
              AND CONVERT(nvarchar(max), o.LocalException) LIKE N'%Пустой массив tor%SparePartLog%'
            ORDER BY o.DeliveryID, o.itemID;
            """, connection) { CommandTimeout = timeout };
        query.Parameters.Add("@channelId", SqlDbType.NVarChar, 100).Value = channelId;
        for (var index = 0; index < ids.Length; index++)
            AddErrorId(query, $"@id{index}", ids[index]);
        var findings = new List<DeliveryErrorRow>();
        await using var rows = await query.ExecuteReaderAsync(token);
        while (await rows.ReadAsync(token))
        {
            var guid = rows.IsDBNull(2) ? null : rows.GetGuid(2).ToString();
            var retry = rows.IsDBNull(3) ? null : ErrorId(rows, 3);
            var outcome = retry is not null ? "Обработано в повторном пакете"
                : guid is null ? "Ключ записи не определён"
                : rows.GetBoolean(4) ? "Запись найдена, успешный повтор не подтверждён"
                : "Запись отсутствует в AMOS";
            findings.Add(new(ErrorId(rows, 0), ErrorId(rows, 1), guid, outcome, retry));
        }
        return findings;
    }

    private static string ErrorId(SqlDataReader reader, int index) =>
        Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture)!;

    private static void AddErrorId(SqlCommand command, string name, decimal? id)
    {
        var parameter = command.Parameters.Add(name, SqlDbType.Decimal);
        parameter.Precision = 29;
        parameter.Scale = 0;
        parameter.Value = (object?)id ?? DBNull.Value;
    }

    private static void AddCause(List<DeliveryErrorCause> causes, string source, string? item,
        SqlDataReader reader, int index)
    {
        if (reader.IsDBNull(index) || string.IsNullOrWhiteSpace(reader.GetString(index)))
            return;
        var raw = reader.GetString(index);
        var (reason, action) = ExplainError(raw);
        var detail = ErrorDetail(raw);
        causes.Add(new(source, item, reason, action, detail));
    }

    internal static string ErrorDetail(string text)
    {
        var messages = System.Text.RegularExpressions.Regex.Matches(text,
            @"(?is)\bMessage:\s*(.*?)(?=\s+StackTrace:|\s+Exception Type:|\z)");
        var detail = messages.Count > 0
            ? string.Join(" · ", messages.Cast<System.Text.RegularExpressions.Match>()
                .Select(match => match.Groups[1].Value.Trim()).Distinct())
            : text.Split("StackTrace:", 2, StringSplitOptions.None)[0].Trim();
        return detail.Length <= 800 ? detail : detail[..800] + "…";
    }

    internal static (string Reason, string Action) ExplainError(string text)
    {
        bool Contains(string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);

        if (Contains("HttpClient.Timeout") || Contains("configured timeout"))
            return ("HTTP-тайм-аут", "Уточнить результат у получателя перед повторной отправкой.");
        if (Contains("out of range for MS SQL datetime"))
            return ("Недопустимая дата", "Проверить дату в исходных данных и правила её преобразования.");
        if (Contains("Unrecognized Guid format") || Contains("Guid should contain"))
            return ("Некорректный GUID", "Найти некорректное поле в строке пакета или исходном сообщении.");
        if (Contains("loggedby_guid") && Contains("is null"))
            return ("Не указан пользователь", "Проверить GUID пользователя в источнике и его сопоставление в AMOS.");
        if (Contains("quality") && Contains("is null"))
            return ("Не указано качество", "Проверить значение качества в источнике и справочник качества AMOS.");
        if (Contains("нет записи в SparePartLog") || Contains("Пустой массив tor") && Contains("SparePartLog"))
            return ("Не найдено движение запчастей", "Проверить наличие движения по GUID и восстановить его штатным обменом (канал 216).");

        // FK_absent / missing parent / missing reference record from Datagram ProcessItem SQL
        if (Contains("FK_absent") || Contains("Нет родителя") || Contains("нет записи в") || Contains("Нет записи в")
            || System.Text.RegularExpressions.Regex.IsMatch(text, @"(?i)Нет\s+[A-Za-z][A-Za-z0-9_]+\s+с\s+guid"))
        {
            var guidMatch = System.Text.RegularExpressions.Regex.Match(text,
                @"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");
            var guid = guidMatch.Success ? guidMatch.Value.ToUpperInvariant() : null;
            var guidSuffix = guid is not null ? $" (GUID {guid})" : "";

            var reference = ReferenceCatalog.Current.FirstOrDefault(entry =>
                System.Text.RegularExpressions.Regex.IsMatch(text,
                    $@"\b{System.Text.RegularExpressions.Regex.Escape(entry.Keyword)}\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase));

            var isParent = Contains("Нет родителя") || Contains("guid_parent");
            if (isParent)
            {
                var where = reference is not null ? $" в справочнике «{reference.EntityName}»" : "";
                var channelAction = reference is not null
                    ? $"Загрузить родительскую запись{guidSuffix} через канал «{reference.TargetChannelLabel}» и повторить обработку пакета."
                    : $"Загрузить родительскую запись{guidSuffix} в AMOS и повторить обработку пакета.";
                return ($"Нет GUID родителя{where}", channelAction);
            }

            if (reference is not null)
            {
                return ($"Нет GUID в справочнике «{reference.EntityName}»",
                    $"Проверить и дозагрузить запись{guidSuffix} через канал «{reference.TargetChannelLabel}», затем повторить обработку.");
            }

            return ("Нет связанного GUID по внешнему ключу",
                $"Проверить наличие связанной записи{guidSuffix} в справочнике AMOS и повторить обработку.");
        }

        if (Contains("Id is wrong for this channel"))
            return ("Неверный идентификатор канала", "Проверить соответствие номера и кода канала в отправленном сообщении.");
        if (Contains("Message header don't have message-id"))
            return ("Отсутствует идентификатор сообщения", "Проверить формирование заголовка message-id на стороне отправителя.");
        if (Contains("No database connection"))
            return ("Нет подключения к базе данных", "Проверить доступность SQL Server и параметры строки подключения службы Datagram.");
        if (Contains("deadlock victim") || Contains("deadlock"))
            return ("Взаимоблокировка SQL", "Проверить результат штатного повтора и блокирующие операции при повторении ошибки.");
        if (Contains("Timeout expired") || Contains("Execution Timeout Expired"))
            return ("Тайм-аут SQL", "Проверить ожидания и длительность SQL-операции.");
        if (Contains("provider failed on Rollback"))
            return ("Сбой отката транзакции", "Найти первичное исключение перед откатом и проверить состояние подключения.");
        if (Contains("IndexOutOfRangeException") || Contains("no rows") || Contains("Пустой массив"))
            return ("Ошибка сборки пакета (пустой набор данных)", "Проверить наличие и количество строк пакета в источнике.");
        if (Contains("FOREIGN KEY") || Contains("REFERENCE constraint"))
            return ("Не найдена или связана зависимая запись", "Проверить указанный ключ и связанную таблицу.");
        if (Contains("duplicate key") || Contains("PRIMARY KEY constraint") || Contains("UNIQUE KEY"))
            return ("Дублирующийся ключ", "Сверить существующую запись по ключу перед повтором.");
        if (Contains("would be truncated") || Contains("too long"))
            return ("Превышена длина значения", "Сверить длину исходного значения с форматом поля получателя.");

        var nullFieldMatch = System.Text.RegularExpressions.Regex.Match(text,
            @"(?i)(?:ERROR MESSAGE:\s*)?(@?[a-zA-Z_][a-zA-Z0-9_]*)\s+is\s+null!");
        if (nullFieldMatch.Success)
        {
            var field = nullFieldMatch.Groups[1].Value;
            return ($"Не заполнено обязательное поле ({field})",
                $"Проверить заполнение поля «{field}» в исходной системе и повторить выгрузку.");
        }
        if (Contains("Cannot insert the value NULL") || Contains("is null!"))
            return ("Не заполнено обязательное поле", "Проверить поле, указанное в сообщении, и его сопоставление.");

        if (Contains("conversion failed") || Contains("Error converting data type") || Contains("Arithmetic overflow"))
            return ("Несовместимый тип или диапазон", "Проверить формат и допустимый диапазон значения.");
        if (Contains("permission") || Contains("Login failed") || Contains("Unauthorized") || Contains("Forbidden"))
            return ("Ошибка доступа", "Проверить учётную запись, права и состояние авторизации на нужном этапе.");
        if (Contains("certificate") || Contains("SSL connection could not be established"))
            return ("Ошибка TLS", "Проверить имя узла и цепочку доверия сертификата на установленном экземпляре.");
        if (Contains("table for error(s)"))
            return ("Ошибка в строках пакета", "Открыть подробности строк пакета.");
        return ("Причина требует разбора", "Сверить исходное сообщение и журнал обработки.");
    }
}
