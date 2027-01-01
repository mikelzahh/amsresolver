using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace AMSResolver.Service;

public sealed record MonthlyCoverageCard(
    string Key,
    string Code,
    string Title,
    string ChannelId,
    long Eligible,
    long Sent,
    long Missing,
    string? Error,
    string Mode = "view");

public sealed record MonthlyCoverageResult(
    string Month,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<MonthlyCoverageCard> Cards);

public sealed record MonthlyMissingRow(
    string? WoNo,
    string ItemId,
    DateTime? SourceDate,
    string Reason);

public sealed record MonthlyMissingResult(
    string Key,
    string Title,
    string Month,
    long Total,
    IReadOnlyList<MonthlyMissingRow> Rows,
    IReadOnlyList<MonthlyReasonSummary> Summary);

public sealed record MonthlyReasonSummary(string Reason, int Count);

public sealed record MonthlyCoverageCardSpec(
    string Key,
    string Code,
    string Title,
    string ChannelId,
    string WebSchema,
    string WebTable,
    string? ViewSchema,
    string? ViewName,
    string Mode,
    string? SourceSchema = null,
    string? SourceTable = null,
    string? SqlFile = null,
    string? KeyColumn = null,
    string? DateColumn = null,
    string? DocColumn = null);

public sealed record CoverageSettingsSnapshot(
    IReadOnlyList<MonthlyCoverageCardSpec> Cards,
    string Revision,
    IReadOnlyList<string> AvailableSqlFiles);

public sealed record DiscoveredWebPair(
    string Code,
    string ChannelId,
    string WebSchema,
    string WebTable,
    string? ViewSchema,
    string? ViewName,
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<string> DateColumns,
    IReadOnlyList<string> DocColumns,
    bool AlreadyConfigured);

public sealed class CoverageRulesOptions
{
    public long[] DeptExecutors { get; set; } = [1000000013, 1000000104];
    public string WorkOrderIssuedSince { get; set; } = "2026-01-01";
    public string MaterialIssuedSince { get; set; } = "2026-09-01";
    public string LaborDateDoneSince { get; set; } = "2026-08-11";
    public long ExcludedJobConditionId { get; set; } = 999000000013;
    public long ClosedWorkflowStatusId { get; set; } = 999000000005;
    public long IntermediateWorkflowStatusId { get; set; } = 1000000019;
    public long LaborMaintTypeId { get; set; } = 999000000001;
    public long LaborExcludedRankTypeId { get; set; } = 1000000002;
    public string ExcludeWorkflowStatusPattern { get; set; } = "%без 1С%";

    internal string DeptExecutorsSql =>
        DeptExecutors.Length > 0
            ? string.Join(", ", DeptExecutors.Select(id => id.ToString(CultureInfo.InvariantCulture)))
            : "";

    internal static string SqlDateLiteral(string value, string fallback) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : fallback;
}

public sealed partial class SqlMonthlyCoverage(
    string connectionString,
    string? routesDirectory = null,
    CoverageRulesOptions? rules = null)
{
    private readonly CoverageRulesOptions rules = rules ?? new();
    private readonly object fileGate = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static readonly MonthlyCoverageCardSpec[] DefaultSpecs =
    [
        new("217", "217", "217 · Все наряды", "217_WORKORDER-TOIR-GDP", "web", "217_WORKORDER-TOIR-GDP", "web", "v217_WORKORDER-TOIR-GDP", "sqlFile", SqlFile: "coverage/217-workorder.sql"),
        new("217:closed", "217", "217 · Закрытие нарядов", "217_WORKORDER-TOIR-GDP", "web", "217_WORKORDER-TOIR-GDP", "web", "v217_WORKORDER-TOIR-GDP", "sqlFile", SqlFile: "coverage/217-workorder-closed.sql"),
        new("219", "219", "219 · Списание ТМЦ", "219_TMCUSED-TOIR-GDP", "web", "219_TMCUSED-TOIR-GDP", "web", "v219_TMCUSED-TOIR-GDP", "sqlFile", SqlFile: "coverage/219-material.sql"),
        new("220", "220", "220 · Трудозатраты", "220_LOGDISCIPLINE-TOIR-GDP", "web", "220_LOGDISCIPLINE-TOIR-GDP", "web", "v220_LOGDISCIPLINE-TOIR-GDP", "sqlFile", SqlFile: "coverage/220-labor.sql"),
        new("502:altan", "502", "502 → 503 · Наряды АЛТАН", "502_WORKORDER-TOIR-ALTAN", "web", "503_WORKSHIFTREPORT-ALTAN-TOIR", "web", null, "channelPair", SourceSchema: "web", SourceTable: "502_WORKORDER-TOIR-ALTAN", KeyColumn: "id_wo_toir", DocColumn: "wono"),
    ];

    private string? ConfigPath => string.IsNullOrWhiteSpace(routesDirectory)
        ? null
        : Path.Combine(routesDirectory, "monthly-coverage.json");

    internal IReadOnlyList<MonthlyCoverageCardSpec> LoadSpecs()
    {
        var configPath = ConfigPath;
        if (configPath is null || !File.Exists(configPath))
            return DefaultSpecs;

        try
        {
            var raw = JsonSerializer.Deserialize<MonthlyCoverageCardSpec[]>(File.ReadAllText(configPath), JsonOptions);
            if (raw is null)
                return DefaultSpecs;
            if (raw.Length == 0)
                return [];

            var valid = new List<MonthlyCoverageCardSpec>(raw.Length);
            foreach (var item in raw)
            {
                if (!TryValidateSpec(item, out var normalized, out _))
                    continue;
                valid.Add(normalized);
            }
            return valid;
        }
        catch
        {
            return DefaultSpecs;
        }
    }

    internal CoverageSettingsSnapshot ReadSettings()
    {
        lock (fileGate)
        {
            var cards = LoadSpecs();
            var revision = ComputeRevision();
            var sqlFiles = ListAvailableSqlFiles();
            return new(cards, revision, sqlFiles);
        }
    }

    internal bool SaveSettings(IReadOnlyList<MonthlyCoverageCardSpec> incoming, string expectedRevision, out string newRevision)
    {
        newRevision = "";
        if (ConfigPath is null || string.IsNullOrWhiteSpace(routesDirectory))
            throw new InvalidOperationException("Каталог Routes не настроен.");

        var normalized = new List<MonthlyCoverageCardSpec>(incoming.Count);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in incoming)
        {
            if (!TryValidateSpec(item, out var clean, out var error))
                throw new InvalidDataException(error);
            if (!seenKeys.Add(clean.Key))
                throw new InvalidDataException($"Дублируется ключ карточки '{clean.Key}'.");
            if (clean.Mode == "sqlFile")
                ResolveSqlPath(clean.SqlFile!); // verify file exists inside Routes/
            normalized.Add(clean);
        }

        lock (fileGate)
        {
            var currentRevision = ComputeRevision();
            if (!string.Equals(currentRevision, expectedRevision, StringComparison.Ordinal))
                return false;

            Directory.CreateDirectory(routesDirectory);
            var historyDir = Path.Combine(routesDirectory, ".history");
            Directory.CreateDirectory(historyDir);
            if (File.Exists(ConfigPath))
            {
                var backupName = $"monthly-coverage-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json";
                File.Copy(ConfigPath, Path.Combine(historyDir, backupName), overwrite: false);
            }

            var json = JsonSerializer.Serialize(normalized, JsonOptions);
            var tmpPath = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmpPath, ConfigPath, overwrite: true);

            var marker = Path.Combine(routesDirectory, "project-routes.marker");
            if (!File.Exists(marker))
                File.WriteAllText(marker, $"Updated via Coverage Editor at {DateTimeOffset.UtcNow:O}", Encoding.UTF8);

            newRevision = ComputeRevision();
            return true;
        }
    }

    internal async Task<MonthlyCoverageCard> PreviewCardAsync(
        MonthlyCoverageCardSpec spec, DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        if (!TryValidateSpec(spec, out var clean, out var error))
            throw new InvalidDataException(error);

        var allSpecs = LoadSpecs().ToList();
        if (!allSpecs.Any(s => string.Equals(s.Key, clean.Key, StringComparison.OrdinalIgnoreCase)))
            allSpecs.Add(clean);

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        return await ExecuteCardSafeAsync(connection, clean, allSpecs, monthStart, monthEnd, timeoutSeconds, token);
    }

    public async Task<IReadOnlyList<DiscoveredWebPair>> DiscoverWebPairsAsync(int timeoutSeconds, CancellationToken token)
    {
        const string sql = """
            SELECT 'V' AS Kind, s.name AS SchemaName, v.name AS ObjectName, c.name AS ColumnName, TYPE_NAME(c.user_type_id) AS TypeName
            FROM sys.views AS v
            JOIN sys.schemas AS s ON s.schema_id = v.schema_id AND s.name = N'web'
            JOIN sys.columns AS c ON c.object_id = v.object_id
            UNION ALL
            SELECT 'T' AS Kind, s.name AS SchemaName, t.name AS ObjectName, c.name AS ColumnName, TYPE_NAME(c.user_type_id) AS TypeName
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id AND s.name = N'web'
            JOIN sys.columns AS c ON c.object_id = t.object_id
            WHERE t.name NOT IN (N'Delivery', N'DeliveryWeAreGo', N'Channel', N'ChannelFilter', N'sysdiagrams')
            ORDER BY Kind, ObjectName, ColumnName;
            """;

        var views = new Dictionary<string, List<(string Col, string Type)>>(StringComparer.OrdinalIgnoreCase);
        var tables = new Dictionary<string, List<(string Col, string Type)>>(StringComparer.OrdinalIgnoreCase);

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var kind = reader.GetString(0);
            var name = reader.GetString(2);
            var col = reader.GetString(3);
            var type = reader.GetString(4);
            var dict = kind == "V" ? views : tables;
            if (!dict.TryGetValue(name, out var cols))
                dict[name] = cols = [];
            cols.Add((col, type));
        }

        var existingTables = LoadSpecs().Select(s => NormalizeChannelKey(s.ChannelId)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var viewLookup = views.Keys.ToDictionary(NormalizeViewKey, k => k, StringComparer.OrdinalIgnoreCase);
        var result = new List<DiscoveredWebPair>();

        foreach (var (tableName, tableCols) in tables.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!tableCols.Any(c => string.Equals(c.Col, "DeliveryID", StringComparison.OrdinalIgnoreCase)))
                continue;

            var normalizedTable = NormalizeChannelKey(tableName);
            viewLookup.TryGetValue(normalizedTable, out var matchedView);
            var inspectCols = matchedView is not null ? views[matchedView] : tableCols;

            var keyCols = inspectCols
                .Select(c => c.Col)
                .Where(c => IsCandidateKey(c) && tableCols.Any(tc => string.Equals(tc.Col, c, StringComparison.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(KeyPriority)
                .ToArray();

            var dateCols = inspectCols
                .Where(c => IsDateType(c.Type))
                .Select(c => c.Col)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var docCols = inspectCols
                .Select(c => c.Col)
                .Where(IsCandidateDoc)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var codeMatch = LeadingDigits().Match(tableName);
            var code = codeMatch.Success ? codeMatch.Value : tableName;

            result.Add(new(
                code,
                tableName,
                "web",
                tableName,
                matchedView is not null ? "web" : null,
                matchedView,
                keyCols,
                dateCols,
                docCols,
                existingTables.Contains(normalizedTable)));
        }

        return result;
    }

    public async Task<MonthlyCoverageResult> ReadMonthlyAsync(
        DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        var specs = LoadSpecs();
        var cards = new List<MonthlyCoverageCard>(specs.Count);
        if (specs.Count == 0)
            return new(monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                DateOnly.FromDateTime(monthStart), DateOnly.FromDateTime(monthEnd.AddDays(-1)), cards);

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);

        foreach (var spec in specs)
            cards.Add(await ExecuteCardSafeAsync(connection, spec, specs, monthStart, monthEnd, timeoutSeconds, token));

        return new(
            monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            DateOnly.FromDateTime(monthStart),
            DateOnly.FromDateTime(monthEnd.AddDays(-1)),
            cards);
    }

    public async Task<MonthlyMissingResult?> ReadMissingAsync(
        string key, DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        var allSpecs = LoadSpecs();
        var spec = allSpecs.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
        if (spec is null) return null;

        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);

        var (total, rows) = await ExecuteMissingSafeAsync(connection, spec, allSpecs, monthStart, monthEnd, timeoutSeconds, token);
        var summary = rows
            .GroupBy(r => r.Reason, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MonthlyReasonSummary(g.Key, g.Count()))
            .OrderByDescending(s => s.Count)
            .ToArray();

        return new(spec.Key, spec.Title, monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture), total, rows, summary);
    }

    internal bool TryValidateSpec(MonthlyCoverageCardSpec? spec, out MonthlyCoverageCardSpec normalized, out string error)
    {
        normalized = default!;
        error = "";
        if (spec is null ||
            string.IsNullOrWhiteSpace(spec.Key) || spec.Key.Length > 80 ||
            string.IsNullOrWhiteSpace(spec.Code) || spec.Code.Length > 40 ||
            string.IsNullOrWhiteSpace(spec.Title) || spec.Title.Length > 160 ||
            string.IsNullOrWhiteSpace(spec.ChannelId) || spec.ChannelId.Length > 120)
        {
            error = "Заполните обязательные поля карточки (key, code, title, channelId).";
            return false;
        }

        if (!SafeIdentifier().IsMatch(spec.WebSchema ?? "") || !SafeIdentifier().IsMatch(spec.WebTable ?? ""))
        {
            error = "Некорректное имя схемы или таблицы выгрузки (webSchema / webTable).";
            return false;
        }

        if (!string.IsNullOrEmpty(spec.ViewName) &&
            (!SafeIdentifier().IsMatch(spec.ViewSchema ?? "web") || !SafeIdentifier().IsMatch(spec.ViewName)))
        {
            error = "Некорректное имя вьюхи (viewSchema / viewName).";
            return false;
        }

        if (!string.IsNullOrEmpty(spec.SourceTable) &&
            (!SafeIdentifier().IsMatch(spec.SourceSchema ?? spec.WebSchema ?? "web") || !SafeIdentifier().IsMatch(spec.SourceTable)))
        {
            error = "Некорректное имя исходной таблицы пары (sourceSchema / sourceTable).";
            return false;
        }

        if (!string.IsNullOrEmpty(spec.KeyColumn) && !SafeIdentifier().IsMatch(spec.KeyColumn))
        {
            error = "Некорректное имя ключевой колонки (keyColumn).";
            return false;
        }
        if (!string.IsNullOrEmpty(spec.DateColumn) && !SafeIdentifier().IsMatch(spec.DateColumn))
        {
            error = "Некорректное имя колонки даты (dateColumn).";
            return false;
        }
        if (!string.IsNullOrEmpty(spec.DocColumn) && !SafeIdentifier().IsMatch(spec.DocColumn))
        {
            error = "Некорректное имя колонки номера документа (docColumn).";
            return false;
        }

        var mode = spec.Mode?.Trim() ?? "";
        var sqlFile = string.IsNullOrWhiteSpace(spec.SqlFile) ? null : spec.SqlFile.Trim().Replace('\\', '/');

        // Backward compatibility with legacy v0.4 modes
        if (mode is "workOrder" or "workOrderClosed" or "material" or "labor")
        {
            sqlFile ??= mode switch
            {
                "workOrder" => "coverage/217-workorder.sql",
                "workOrderClosed" => "coverage/217-workorder-closed.sql",
                "material" => "coverage/219-material.sql",
                "labor" => "coverage/220-labor.sql",
                _ => null
            };
            mode = "sqlFile";
        }
        else if (mode == "altanPair")
        {
            mode = "channelPair";
        }

        if (mode is not ("view" or "channelPair" or "sqlFile"))
        {
            error = "Поддерживаются режимы: view (вьюха БД), channelPair (пара каналов), sqlFile (внешний SQL-файл).";
            return false;
        }

        if (mode == "view" && string.IsNullOrEmpty(spec.ViewName))
        {
            error = "Для режима 'view' необходимо указать имя вьюхи (viewName).";
            return false;
        }

        if (mode == "channelPair" && string.IsNullOrEmpty(spec.SourceTable) && !SafeIdentifier().IsMatch(spec.ChannelId))
        {
            error = "Для режима 'channelPair' укажите корректную исходную таблицу (sourceTable).";
            return false;
        }

        if (mode == "sqlFile")
        {
            if (string.IsNullOrWhiteSpace(sqlFile) || !sqlFile.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) || sqlFile.Contains("..", StringComparison.Ordinal))
            {
                error = "Для режима 'sqlFile' укажите относительный путь к .sql-файлу в каталоге Routes.";
                return false;
            }
        }

        normalized = spec with
        {
            Key = spec.Key.Trim(),
            Code = spec.Code.Trim(),
            Title = spec.Title.Trim(),
            ChannelId = spec.ChannelId.Trim(),
            WebSchema = spec.WebSchema.Trim(),
            WebTable = spec.WebTable.Trim(),
            ViewSchema = string.IsNullOrWhiteSpace(spec.ViewName) ? null : (spec.ViewSchema?.Trim() is { Length: > 0 } vs ? vs : "web"),
            ViewName = string.IsNullOrWhiteSpace(spec.ViewName) ? null : spec.ViewName.Trim(),
            Mode = mode,
            SourceSchema = string.IsNullOrWhiteSpace(spec.SourceTable) ? null : (spec.SourceSchema?.Trim() is { Length: > 0 } ss ? ss : spec.WebSchema.Trim()),
            SourceTable = string.IsNullOrWhiteSpace(spec.SourceTable) ? null : spec.SourceTable.Trim(),
            SqlFile = sqlFile,
            KeyColumn = string.IsNullOrWhiteSpace(spec.KeyColumn) ? null : spec.KeyColumn.Trim(),
            DateColumn = string.IsNullOrWhiteSpace(spec.DateColumn) ? null : spec.DateColumn.Trim(),
            DocColumn = string.IsNullOrWhiteSpace(spec.DocColumn) ? null : spec.DocColumn.Trim(),
        };
        return true;
    }

    private async Task<MonthlyCoverageCard> ExecuteCardSafeAsync(
        SqlConnection connection, MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs,
        DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        try
        {
            return await ExecuteCoverageCardAsync(connection, spec, allSpecs, monthStart, monthEnd, timeoutSeconds, excludeNo1C: true, token);
        }
        catch (SqlException error) when (error.Number is 208 or 229 or 230 && !token.IsCancellationRequested)
        {
            try
            {
                return await ExecuteCoverageCardAsync(connection, spec, allSpecs, monthStart, monthEnd, timeoutSeconds, excludeNo1C: false, token);
            }
            catch (SqlException fallbackError) when (!token.IsCancellationRequested)
            {
                var msg = fallbackError.Number is 229 or 230
                    ? "Нет прав чтения исходных таблиц/вьюх для расчёта."
                    : $"Ошибка расчёта SQL ({fallbackError.Number}).";
                return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, msg, spec.Mode);
            }
        }
        catch (FileNotFoundException)
        {
            return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, $"Не найден SQL-файл '{spec.SqlFile}'.", spec.Mode);
        }
        catch (SqlException error) when (!token.IsCancellationRequested)
        {
            var msg = error.Number is 229 or 230
                ? "Нет прав чтения исходных таблиц/вьюх для расчёта."
                : $"Ошибка расчёта SQL ({error.Number}).";
            return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, msg, spec.Mode);
        }
    }

    private async Task<MonthlyCoverageCard> ExecuteCoverageCardAsync(
        SqlConnection connection, MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs,
        DateTime monthStart, DateTime monthEnd, int timeoutSeconds, bool excludeNo1C, CancellationToken token)
    {
        if (spec.Mode == "sqlFile")
        {
            var sql = RenderSqlFile(spec, allSpecs, excludeNo1C, includeView: true);
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
            cmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
            cmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
            cmd.Parameters.Add("@SummaryOnly", SqlDbType.Bit).Value = true;
            cmd.Parameters.Add("@IncludeDiagnostics", SqlDbType.Bit).Value = false;
            await using var reader = await cmd.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token))
            {
                var eligible = reader.GetInt64(0);
                var sent = reader.GetInt64(1);
                return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, eligible, sent, Math.Max(0, eligible - sent), null, spec.Mode);
            }
            return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, null, spec.Mode);
        }

        if (spec.Mode == "view")
        {
            var sql = BuildViewSummarySql(spec);
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
            cmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
            cmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
            await using var reader = await cmd.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token))
            {
                var sent = reader.GetInt64(0);
                var missing = reader.GetInt64(1);
                return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, sent + missing, sent, missing, null, spec.Mode);
            }
            return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, null, spec.Mode);
        }

        // channelPair
        var pairSql = BuildChannelPairSummarySql(spec);
        await using var pairCmd = new SqlCommand(pairSql, connection) { CommandTimeout = timeoutSeconds };
        pairCmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
        pairCmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
        await using var pairReader = await pairCmd.ExecuteReaderAsync(token);
        if (await pairReader.ReadAsync(token))
        {
            var eligible = pairReader.GetInt64(0);
            var sent = pairReader.GetInt64(1);
            return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, eligible, sent, Math.Max(0, eligible - sent), null, spec.Mode);
        }
        return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, null, spec.Mode);
    }

    private async Task<(long Total, List<MonthlyMissingRow> Rows)> ExecuteMissingSafeAsync(
        SqlConnection connection, MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs,
        DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        if (spec.Mode == "sqlFile")
        {
            try
            {
                var sql = RenderSqlFile(spec, allSpecs, excludeNo1C: true, includeView: true);
                return await ExecuteSqlFileMissingAsync(connection, sql, monthStart, monthEnd, includeDiagnostics: true, timeoutSeconds, token);
            }
            catch (SqlException error) when (error.Number is 208 or 229 or 230 && !token.IsCancellationRequested)
            {
                try
                {
                    var sql = RenderSqlFile(spec, allSpecs, excludeNo1C: true, includeView: false);
                    return await ExecuteSqlFileMissingAsync(connection, sql, monthStart, monthEnd, includeDiagnostics: true, timeoutSeconds, token);
                }
                catch (SqlException inner) when (inner.Number is 208 or 229 or 230 && !token.IsCancellationRequested)
                {
                    var sql = RenderSqlFile(spec, allSpecs, excludeNo1C: false, includeView: false);
                    return await ExecuteSqlFileMissingAsync(connection, sql, monthStart, monthEnd, includeDiagnostics: false, timeoutSeconds, token);
                }
            }
        }

        var query = spec.Mode == "view" ? BuildViewMissingSql(spec) : BuildChannelPairMissingSql(spec);
        return await ExecuteMissingRowsAsync(connection, query, monthStart, monthEnd, timeoutSeconds, token);
    }

    private static async Task<(long Total, List<MonthlyMissingRow> Rows)> ExecuteSqlFileMissingAsync(
        SqlConnection connection, string sql, DateTime monthStart, DateTime monthEnd, bool includeDiagnostics,
        int timeoutSeconds, CancellationToken token)
    {
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        cmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
        cmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
        cmd.Parameters.Add("@SummaryOnly", SqlDbType.Bit).Value = false;
        cmd.Parameters.Add("@IncludeDiagnostics", SqlDbType.Bit).Value = includeDiagnostics;
        await using var reader = await cmd.ExecuteReaderAsync(token);
        await reader.NextResultAsync(token); // skip dummy 0/0 summary result set
        return await ReadMissingRowsAsync(reader, token);
    }

    private static async Task<(long Total, List<MonthlyMissingRow> Rows)> ExecuteMissingRowsAsync(
        SqlConnection connection, string sql, DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        cmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
        cmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
        await using var reader = await cmd.ExecuteReaderAsync(token);
        return await ReadMissingRowsAsync(reader, token);
    }

    private static async Task<(long Total, List<MonthlyMissingRow> Rows)> ReadMissingRowsAsync(
        SqlDataReader reader, CancellationToken token)
    {
        var list = new List<MonthlyMissingRow>();
        long total = 0;
        while (await reader.ReadAsync(token))
        {
            var woNo = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
            var itemId = reader.IsDBNull(1) ? "—" : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!;
            var sourceDate = reader.IsDBNull(2) ? (DateTime?)null : reader.GetDateTime(2);
            var reason = reader.IsDBNull(3) ? "Причина не определена" : reader.GetString(3);
            total = reader.GetInt64(4);
            list.Add(new(woNo, itemId, sourceDate, reason));
        }
        return (total, list);
    }

    private static string BuildViewSummarySql(MonthlyCoverageCardSpec spec)
    {
        var webTable = QualifyTable(spec.WebSchema, spec.WebTable);
        var viewTable = QualifyTable(spec.ViewSchema ?? "web", spec.ViewName!);
        var keyCol = QuoteIdent(spec.KeyColumn ?? "itemID");
        var dateFilter = !string.IsNullOrEmpty(spec.DateColumn)
            ? $"AND v.{QuoteIdent(spec.DateColumn)} >= @From AND v.{QuoteIdent(spec.DateColumn)} < @To"
            : "";

        return $"""
            WITH SentInPeriod AS (
                SELECT DISTINCT CONVERT(nvarchar(128), r.{keyCol}) AS ItemKey
                FROM {webTable} AS r
                JOIN web.Delivery AS d ON d.DeliveryID = r.DeliveryID
                WHERE r.{keyCol} IS NOT NULL
                  AND d.Created >= @From AND d.Created < @To
            ),
            AllSent AS (
                SELECT DISTINCT CONVERT(nvarchar(128), r.{keyCol}) AS ItemKey
                FROM {webTable} AS r
                WHERE r.{keyCol} IS NOT NULL
            ),
            PendingInView AS (
                SELECT DISTINCT CONVERT(nvarchar(128), v.{keyCol}) AS ItemKey
                FROM {viewTable} AS v
                LEFT JOIN AllSent AS s ON s.ItemKey = CONVERT(nvarchar(128), v.{keyCol})
                WHERE v.{keyCol} IS NOT NULL
                  AND s.ItemKey IS NULL
                  {dateFilter}
            )
            SELECT
                (SELECT COUNT_BIG(*) FROM SentInPeriod) AS SentCount,
                (SELECT COUNT_BIG(*) FROM PendingInView) AS MissingCount
            OPTION (RECOMPILE);
            """;
    }

    private static string BuildViewMissingSql(MonthlyCoverageCardSpec spec)
    {
        var webTable = QualifyTable(spec.WebSchema, spec.WebTable);
        var viewTable = QualifyTable(spec.ViewSchema ?? "web", spec.ViewName!);
        var keyCol = QuoteIdent(spec.KeyColumn ?? "itemID");
        var docExpr = !string.IsNullOrEmpty(spec.DocColumn)
            ? $"MAX(CONVERT(nvarchar(128), v.{QuoteIdent(spec.DocColumn)}))"
            : "CAST(NULL AS nvarchar(128))";
        var dateExpr = !string.IsNullOrEmpty(spec.DateColumn)
            ? $"MAX(v.{QuoteIdent(spec.DateColumn)})"
            : "CAST(NULL AS datetime2)";
        var dateFilter = !string.IsNullOrEmpty(spec.DateColumn)
            ? $"AND v.{QuoteIdent(spec.DateColumn)} >= @From AND v.{QuoteIdent(spec.DateColumn)} < @To"
            : "";

        return $"""
            WITH AllSent AS (
                SELECT DISTINCT CONVERT(nvarchar(128), r.{keyCol}) AS ItemKey
                FROM {webTable} AS r
                WHERE r.{keyCol} IS NOT NULL
            ),
            Missing AS (
                SELECT CONVERT(nvarchar(128), v.{keyCol}) AS ItemID,
                       {docExpr} AS DocNo,
                       {dateExpr} AS SourceDate
                FROM {viewTable} AS v
                LEFT JOIN AllSent AS s ON s.ItemKey = CONVERT(nvarchar(128), v.{keyCol})
                WHERE v.{keyCol} IS NOT NULL
                  AND s.ItemKey IS NULL
                  {dateFilter}
                GROUP BY CONVERT(nvarchar(128), v.{keyCol})
            ),
            Sample AS (
                SELECT TOP (200) *, COUNT_BIG(*) OVER () AS Total
                FROM Missing
                ORDER BY SourceDate DESC, ItemID DESC
            )
            SELECT DocNo,
                   ItemID,
                   SourceDate,
                   N'Есть во вьюхе {spec.ViewName!.Replace("'", "''", StringComparison.Ordinal)} — ожидает ближайшей выгрузки Datagram' AS Reason,
                   Total
            FROM Sample
            ORDER BY SourceDate DESC, ItemID DESC
            OPTION (RECOMPILE);
            """;
    }

    private static string BuildChannelPairSummarySql(MonthlyCoverageCardSpec spec)
    {
        var sourceTable = QualifyTable(spec.SourceSchema ?? spec.WebSchema, spec.SourceTable ?? spec.ChannelId);
        var targetTable = QualifyTable(spec.WebSchema, spec.WebTable);
        var keyCol = QuoteIdent(spec.KeyColumn ?? "id_wo_toir");

        return $"""
            WITH Outgoing AS (
                SELECT CONVERT(nvarchar(128), r.{keyCol}) AS ItemID,
                       MIN(d.Created) AS SourceDate
                FROM {sourceTable} AS r
                JOIN web.Delivery AS d ON d.DeliveryID = r.DeliveryID
                WHERE r.{keyCol} IS NOT NULL
                GROUP BY CONVERT(nvarchar(128), r.{keyCol})
            ),
            Incoming AS (
                SELECT DISTINCT CONVERT(nvarchar(128), t.{keyCol}) AS ItemID
                FROM {targetTable} AS t
                WHERE t.{keyCol} IS NOT NULL
            )
            SELECT COUNT_BIG(*) AS Eligible, COUNT_BIG(i.ItemID) AS InWeb
            FROM Outgoing AS o
            LEFT OUTER HASH JOIN Incoming AS i ON i.ItemID = o.ItemID
            WHERE o.SourceDate >= @From AND o.SourceDate < @To
            OPTION (RECOMPILE);
            """;
    }

    private static string BuildChannelPairMissingSql(MonthlyCoverageCardSpec spec)
    {
        var sourceTable = QualifyTable(spec.SourceSchema ?? spec.WebSchema, spec.SourceTable ?? spec.ChannelId);
        var targetTable = QualifyTable(spec.WebSchema, spec.WebTable);
        var keyCol = QuoteIdent(spec.KeyColumn ?? "id_wo_toir");
        var docExpr = !string.IsNullOrEmpty(spec.DocColumn)
            ? $"MAX(CONVERT(nvarchar(128), r.{QuoteIdent(spec.DocColumn)}))"
            : "CAST(NULL AS nvarchar(128))";

        return $"""
            WITH Outgoing AS (
                SELECT CONVERT(nvarchar(128), r.{keyCol}) AS ItemID,
                       MIN(d.Created) AS SourceDate,
                       {docExpr} AS DocNo
                FROM {sourceTable} AS r
                JOIN web.Delivery AS d ON d.DeliveryID = r.DeliveryID
                WHERE r.{keyCol} IS NOT NULL
                GROUP BY CONVERT(nvarchar(128), r.{keyCol})
            ),
            Incoming AS (
                SELECT DISTINCT CONVERT(nvarchar(128), t.{keyCol}) AS ItemID
                FROM {targetTable} AS t
                WHERE t.{keyCol} IS NOT NULL
            ),
            Missing AS (
                SELECT o.*
                FROM Outgoing AS o
                LEFT OUTER HASH JOIN Incoming AS i ON i.ItemID = o.ItemID
                WHERE o.SourceDate >= @From AND o.SourceDate < @To AND i.ItemID IS NULL
            ),
            Sample AS (
                SELECT TOP (200) *, COUNT_BIG(*) OVER () AS Total
                FROM Missing
                ORDER BY SourceDate DESC, ItemID DESC
            )
            SELECT DocNo,
                   ItemID,
                   SourceDate,
                   N'Ответ во входящей таблице {spec.WebTable.Replace("'", "''", StringComparison.Ordinal)} ещё не поступил' AS Reason,
                   Total
            FROM Sample
            ORDER BY SourceDate DESC, ItemID DESC
            OPTION (RECOMPILE);
            """;
    }

    private string RenderSqlFile(
        MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs, bool excludeNo1C, bool includeView)
    {
        var path = ResolveSqlPath(spec.SqlFile!);
        var template = File.ReadAllText(path);

        var pattern = (rules.ExcludeWorkflowStatusPattern ?? "").Replace("'", "''", StringComparison.Ordinal);
        var no1CFilter = excludeNo1C && !string.IsNullOrWhiteSpace(pattern)
            ? $"AND NOT EXISTS (SELECT 1 FROM amos.WorkFlowStatus AS wfs WHERE wfs.StatusID = wo.WorkflowStatusID AND wfs.Descr LIKE N'{pattern}')"
            : "";
        var deptFilter = rules.DeptExecutors.Length > 0
            ? $"wo.DeptExecutor IN ({rules.DeptExecutorsSql}) AND "
            : "";
        var webTable = QualifyTable(spec.WebSchema, spec.WebTable);
        var qualifiedView = includeView && !string.IsNullOrEmpty(spec.ViewName)
            ? QualifyTable(spec.ViewSchema ?? "web", spec.ViewName)
            : null;
        var viewCheckItem = qualifiedView is not null
            ? $"WHEN EXISTS (SELECT 1 FROM {qualifiedView} AS v WHERE v.itemID = src.ItemID) THEN N'Есть во вьюхе выгрузки — ожидает ближайшей отправки Datagram'"
            : "";
        var viewCheckClosed = qualifiedView is not null
            ? $"WHEN EXISTS (SELECT 1 FROM {qualifiedView} AS v WHERE v.id_wo_toir = src.ItemID AND CONVERT(varchar(40), v.entityID) LIKE '8%') THEN N'Есть во вьюхе выгрузки — ожидает ближайшей отправки Datagram'"
            : "";

        var laborSpec = allSpecs.FirstOrDefault(s =>
            (s.SqlFile?.Contains("labor", StringComparison.OrdinalIgnoreCase) == true) ||
            string.Equals(s.Mode, "labor", StringComparison.OrdinalIgnoreCase));
        var laborCheck = laborSpec is not null
            ? $"""
               WHEN NOT EXISTS (SELECT 1 FROM {QualifyTable(laborSpec.WebSchema, laborSpec.WebTable)} AS labor WHERE labor.id_wo_toir = wo.WorkOrderID)
                 AND (ISNULL(wo.MaintTypeID, 0) <> 999000000002 OR workflow.Performed IS NULL OR workflow.Performed < '20260703')
                 THEN N'В обмене нет трудозатрат, и наряд не подпадает под исключение'
               """
            : "";

        var woSpec = allSpecs.FirstOrDefault(s =>
            (s.SqlFile?.Contains("workorder", StringComparison.OrdinalIgnoreCase) == true) ||
            s.Mode is "workOrder" or "workOrderClosed");
        var woSentCheck = woSpec is not null
            ? $"WHEN NOT EXISTS (SELECT 1 FROM {QualifyTable(woSpec.WebSchema, woSpec.WebTable)} AS sent WHERE sent.id_wo_toir = wo.WorkOrderID) THEN N'Нет связанного наряда в таблице обмена {woSpec.Code.Replace("'", "''", StringComparison.Ordinal)}'"
            : "";

        return template
            .Replace("{{WebTable}}", webTable, StringComparison.Ordinal)
            .Replace("{{DeptFilter}}", deptFilter, StringComparison.Ordinal)
            .Replace("{{No1CFilter}}", no1CFilter, StringComparison.Ordinal)
            .Replace("{{ViewCheckItem}}", viewCheckItem, StringComparison.Ordinal)
            .Replace("{{ViewCheckClosed}}", viewCheckClosed, StringComparison.Ordinal)
            .Replace("{{LaborCheck}}", laborCheck, StringComparison.Ordinal)
            .Replace("{{WorkOrderSentCheck}}", woSentCheck, StringComparison.Ordinal)
            .Replace("{{WorkOrderSince}}", CoverageRulesOptions.SqlDateLiteral(rules.WorkOrderIssuedSince, "20260101"), StringComparison.Ordinal)
            .Replace("{{MaterialSince}}", CoverageRulesOptions.SqlDateLiteral(rules.MaterialIssuedSince, "20260901"), StringComparison.Ordinal)
            .Replace("{{LaborSince}}", CoverageRulesOptions.SqlDateLiteral(rules.LaborDateDoneSince, "20260811"), StringComparison.Ordinal)
            .Replace("{{ExcludedJobConditionId}}", rules.ExcludedJobConditionId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{ClosedWorkflowStatusId}}", rules.ClosedWorkflowStatusId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{IntermediateWorkflowStatusId}}", rules.IntermediateWorkflowStatusId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{LaborMaintTypeId}}", rules.LaborMaintTypeId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{LaborExcludedRankTypeId}}", rules.LaborExcludedRankTypeId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private string ResolveSqlPath(string relativeSqlFile)
    {
        var baseDir = Path.GetFullPath(routesDirectory ?? Path.Combine(AppContext.BaseDirectory, "Routes"));
        var normalizedBase = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(baseDir, relativeSqlFile));
        if (!fullPath.StartsWith(normalizedBase, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("SQL-файл должен находиться внутри каталога Routes.");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"SQL-файл не найден: {relativeSqlFile}", fullPath);
        return fullPath;
    }

    private string ComputeRevision()
    {
        var path = ConfigPath;
        var bytes = path is not null && File.Exists(path)
            ? File.ReadAllBytes(path)
            : Encoding.UTF8.GetBytes("default");
        return Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
    }

    private IReadOnlyList<string> ListAvailableSqlFiles()
    {
        if (string.IsNullOrWhiteSpace(routesDirectory))
            return [];
        var coverageDir = Path.Combine(routesDirectory, "coverage");
        if (!Directory.Exists(coverageDir))
            return [];
        return Directory.EnumerateFiles(coverageDir, "*.sql", SearchOption.TopDirectoryOnly)
            .Select(f => "coverage/" + Path.GetFileName(f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string QualifyTable(string schema, string name) => $"[{schema}].[{name}]";
    private static string QuoteIdent(string ident) => $"[{ident.Replace("]", "]]", StringComparison.Ordinal)}]";
    private static string NormalizeChannelKey(string value) => value.Trim().Replace('-', '_').ToUpperInvariant();
    private static string NormalizeViewKey(string viewName)
    {
        var trimmed = viewName.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 1 && char.IsDigit(trimmed[1]))
            trimmed = trimmed[1..];
        else if (trimmed.StartsWith("v_", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 2)
            trimmed = trimmed[2..];
        return NormalizeChannelKey(trimmed);
    }

    private static bool IsCandidateKey(string col) =>
        col.Equals("itemID", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("id_wo_toir", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("entityID", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("GUID", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("recorder_guid", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("id_wsr_toir", StringComparison.OrdinalIgnoreCase);

    private static int KeyPriority(string col) => col.ToLowerInvariant() switch
    {
        "itemid" => 0,
        "id_wo_toir" => 1,
        "entityid" => 2,
        "guid" => 3,
        "recorder_guid" => 4,
        _ => 10
    };

    private static bool IsDateType(string sqlType) =>
        sqlType.Equals("datetime", StringComparison.OrdinalIgnoreCase) ||
        sqlType.Equals("datetime2", StringComparison.OrdinalIgnoreCase) ||
        sqlType.Equals("smalldatetime", StringComparison.OrdinalIgnoreCase) ||
        sqlType.Equals("date", StringComparison.OrdinalIgnoreCase) ||
        sqlType.Equals("datetimeoffset", StringComparison.OrdinalIgnoreCase);

    private static bool IsCandidateDoc(string col) =>
        col.Equals("wono", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("DocNo", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("DocNumber", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("Number", StringComparison.OrdinalIgnoreCase) ||
        col.Equals("Code", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,127}\z")]
    private static partial Regex SafeIdentifier();

    [GeneratedRegex(@"\A\d+")]
    private static partial Regex LeadingDigits();
}
