using System.Data;
using System.Globalization;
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
    string Mode = "workOrder");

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
    string? SourceTable = null);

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
            : "1000000013, 1000000104";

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
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static readonly MonthlyCoverageCardSpec[] DefaultSpecs =
    [
        new("217", "217", "217 · Все наряды", "217_WORKORDER-TOIR-GDP", "web", "217_WORKORDER-TOIR-GDP", "web", "v217_WORKORDER-TOIR-GDP", "workOrder"),
        new("217:closed", "217", "217 · Закрытие нарядов", "217_WORKORDER-TOIR-GDP", "web", "217_WORKORDER-TOIR-GDP", "web", "v217_WORKORDER-TOIR-GDP", "workOrderClosed"),
        new("219", "219", "219 · Списание ТМЦ", "219_TMCUSED-TOIR-GDP", "web", "219_TMCUSED-TOIR-GDP", "web", "v219_TMCUSED-TOIR-GDP", "material"),
        new("220", "220", "220 · Трудозатраты", "220_LOGDISCIPLINE-TOIR-GDP", "web", "220_LOGDISCIPLINE-TOIR-GDP", "web", "v220_LOGDISCIPLINE-TOIR-GDP", "labor"),
        new("502:altan", "502", "502 → 503 · Наряды АЛТАН", "502_WORKORDER-TOIR-ALTAN", "web", "503_WORKSHIFTREPORT-ALTAN-TOIR", "web", null, "altanPair"),
    ];

    internal IReadOnlyList<MonthlyCoverageCardSpec> LoadSpecs()
    {
        if (string.IsNullOrWhiteSpace(routesDirectory))
            return DefaultSpecs;

        var configPath = Path.Combine(routesDirectory, "monthly-coverage.json");
        if (!File.Exists(configPath))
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
                if (!IsValidSpec(item))
                    continue;
                valid.Add(item);
            }
            return valid;
        }
        catch
        {
            return DefaultSpecs;
        }
    }

    private static bool IsValidSpec(MonthlyCoverageCardSpec? spec)
    {
        if (spec is null ||
            string.IsNullOrWhiteSpace(spec.Key) ||
            string.IsNullOrWhiteSpace(spec.Code) ||
            string.IsNullOrWhiteSpace(spec.Title) ||
            string.IsNullOrWhiteSpace(spec.ChannelId) ||
            !SafeIdentifier().IsMatch(spec.WebSchema ?? "") ||
            !SafeIdentifier().IsMatch(spec.WebTable ?? ""))
            return false;

        if (!string.IsNullOrEmpty(spec.ViewName) &&
            (!SafeIdentifier().IsMatch(spec.ViewSchema ?? "web") || !SafeIdentifier().IsMatch(spec.ViewName)))
            return false;

        if (!string.IsNullOrEmpty(spec.SourceTable) &&
            (!SafeIdentifier().IsMatch(spec.SourceSchema ?? spec.WebSchema ?? "web") || !SafeIdentifier().IsMatch(spec.SourceTable)))
            return false;

        if (spec.Mode is "altanPair" or "channelPair" && string.IsNullOrEmpty(spec.SourceTable) && !SafeIdentifier().IsMatch(spec.ChannelId))
            return false;

        return spec.Mode is "workOrder" or "workOrderClosed" or "material" or "labor" or "altanPair" or "channelPair";
    }

    private static string QualifyTable(string schema, string name) => $"[{schema}].[{name}]";

    public async Task<MonthlyCoverageResult> ReadMonthlyAsync(
        DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        var specs = LoadSpecs();
        var cards = new List<MonthlyCoverageCard>(specs.Count);
        await using var connection = new SqlConnection(connectionString);
        await SqlSourceConnection.OpenAsync(connection, token);

        foreach (var spec in specs)
        {
            try
            {
                cards.Add(await ExecuteCoverageCardAsync(connection, spec, specs, monthStart, monthEnd, timeoutSeconds, excludeNo1C: true, token));
            }
            catch (SqlException error) when (error.Number is 208 or 229 or 230 && !token.IsCancellationRequested)
            {
                try
                {
                    cards.Add(await ExecuteCoverageCardAsync(connection, spec, specs, monthStart, monthEnd, timeoutSeconds, excludeNo1C: false, token));
                }
                catch (SqlException fallbackError) when (!token.IsCancellationRequested)
                {
                    var msg = fallbackError.Number is 229 or 230
                        ? "Нет прав чтения исходных таблиц AMOS для расчёта."
                        : $"Ошибка расчёта SQL ({fallbackError.Number}).";
                    cards.Add(new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, msg, spec.Mode));
                }
            }
            catch (SqlException error) when (!token.IsCancellationRequested)
            {
                var msg = error.Number is 229 or 230
                    ? "Нет прав чтения исходных таблиц AMOS для расчёта."
                    : $"Ошибка расчёта SQL ({error.Number}).";
                cards.Add(new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, msg, spec.Mode));
            }
        }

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

        var rows = new List<MonthlyMissingRow>();
        long total = 0;

        try
        {
            var sql = BuildMissingSql(spec, allSpecs, includeView: true, includeDiagnostics: true, excludeNo1C: true);
            (total, rows) = await ExecuteMissingQueryAsync(connection, sql, monthStart, monthEnd, timeoutSeconds, token);
        }
        catch (SqlException error) when (error.Number is 208 or 229 or 230 && !token.IsCancellationRequested)
        {
            try
            {
                var diagOnlySql = BuildMissingSql(spec, allSpecs, includeView: false, includeDiagnostics: true, excludeNo1C: true);
                (total, rows) = await ExecuteMissingQueryAsync(connection, diagOnlySql, monthStart, monthEnd, timeoutSeconds, token);
            }
            catch (SqlException inner) when (inner.Number is 208 or 229 or 230 && !token.IsCancellationRequested)
            {
                var fallbackSql = BuildMissingSql(spec, allSpecs, includeView: false, includeDiagnostics: false, excludeNo1C: false);
                (total, rows) = await ExecuteMissingQueryAsync(connection, fallbackSql, monthStart, monthEnd, timeoutSeconds, token);
            }
        }

        var summary = rows
            .GroupBy(r => r.Reason, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MonthlyReasonSummary(g.Key, g.Count()))
            .OrderByDescending(s => s.Count)
            .ToArray();

        return new(spec.Key, spec.Title, monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture), total, rows, summary);
    }

    private static async Task<(long Total, List<MonthlyMissingRow> Rows)> ExecuteMissingQueryAsync(
        SqlConnection connection, string sql, DateTime monthStart, DateTime monthEnd, int timeoutSeconds, CancellationToken token)
    {
        var list = new List<MonthlyMissingRow>();
        long total = 0;
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        cmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
        cmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            var woNo = reader.IsDBNull(0) ? null : reader.GetString(0);
            var itemId = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!;
            var sourceDate = reader.IsDBNull(2) ? (DateTime?)null : reader.GetDateTime(2);
            var reason = reader.IsDBNull(3) ? "Причина не определена" : reader.GetString(3);
            total = reader.GetInt64(4);
            list.Add(new(woNo, itemId, sourceDate, reason));
        }
        return (total, list);
    }

    private async Task<MonthlyCoverageCard> ExecuteCoverageCardAsync(
        SqlConnection connection, MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs,
        DateTime monthStart, DateTime monthEnd, int timeoutSeconds, bool excludeNo1C, CancellationToken token)
    {
        var sql = $"""
            SELECT COUNT_BIG(*) AS Eligible, COUNT_BIG(delivered.ItemID) AS InWeb
            FROM ({MonthlySource(spec, allSpecs, excludeNo1C)}) AS src
            LEFT OUTER HASH JOIN ({MonthlyWeb(spec)}) AS delivered
              ON delivered.ItemID = src.ItemID
            WHERE src.SourceDate >= @From AND src.SourceDate < @To
            OPTION (RECOMPILE);
            """;
        await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = timeoutSeconds };
        cmd.Parameters.Add("@From", SqlDbType.DateTime2).Value = monthStart;
        cmd.Parameters.Add("@To", SqlDbType.DateTime2).Value = monthEnd;
        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (await reader.ReadAsync(token))
        {
            var eligible = reader.GetInt64(0);
            var sent = reader.GetInt64(1);
            return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, eligible, sent, Math.Max(0, eligible - sent), null, spec.Mode);
        }
        return new(spec.Key, spec.Code, spec.Title, spec.ChannelId, 0, 0, 0, null, spec.Mode);
    }

    private string BuildMissingSql(MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs,
        bool includeView, bool includeDiagnostics, bool excludeNo1C)
    {
        var isClosed = spec.Mode == "workOrderClosed";
        var isWorkOrder = spec.Mode is "workOrder" or "workOrderClosed";
        var isMaterial = spec.Mode == "material";
        var isLabor = spec.Mode == "labor";
        var isPair = spec.Mode is "altanPair" or "channelPair";
        var qualifiedView = !string.IsNullOrEmpty(spec.ViewName)
            ? QualifyTable(spec.ViewSchema ?? "web", spec.ViewName)
            : null;
        var viewCheck = includeView && qualifiedView is not null
            ? $"WHEN EXISTS (SELECT 1 FROM {qualifiedView} v WHERE {(isClosed ? "v.id_wo_toir = src.ItemID AND CONVERT(varchar(40), v.entityID) LIKE '8%'" : "v.itemID = src.ItemID")}) THEN N'Есть во вьюхе выгрузки — ожидает ближайшей отправки Datagram'"
            : "";
        var hasDiag = includeDiagnostics && (isWorkOrder || isMaterial || isLabor);
        var diagCheck = hasDiag
            ? "WHEN diagnostic.Reason IS NOT NULL THEN diagnostic.Reason"
            : "";
        var laborSpec = allSpecs.FirstOrDefault(s => s.Mode == "labor");
        var laborTable = laborSpec is not null ? QualifyTable(laborSpec.WebSchema, laborSpec.WebTable) : null;
        var diagJoin = !hasDiag ? ""
            : isWorkOrder ? BuildWorkOrderMonthlyDiagnostics(laborTable)
            : isMaterial ? MaterialMonthlyDiagnostics
            : LaborMonthlyDiagnostics;
        var fallbackReason = isPair
            ? $"N'Ответ во входящей таблице {spec.WebTable.Replace("'", "''", StringComparison.Ordinal)} ещё не поступил'"
            : "N'Условия отбора выполнены — ожидает ближайшей выгрузки Datagram'";

        return $"""
            WITH Missing AS (
                SELECT src.* FROM ({MonthlySource(spec, allSpecs, excludeNo1C)}) AS src
                LEFT OUTER HASH JOIN ({MonthlyWeb(spec)}) AS delivered ON delivered.ItemID = src.ItemID
                WHERE src.SourceDate >= @From AND src.SourceDate < @To AND delivered.ItemID IS NULL
            ), Sample AS (
                SELECT TOP (200) *, COUNT_BIG(*) OVER() AS Total FROM Missing ORDER BY SourceDate DESC, ItemID DESC
            )
            SELECT src.WONo, src.ItemID, src.SourceDate,
                CASE
                    {viewCheck}
                    WHEN src.BlockReason IS NOT NULL THEN src.BlockReason
                    {diagCheck}
                    ELSE {fallbackReason}
                END AS Reason,
                src.Total
            FROM Sample AS src
            {diagJoin}
            ORDER BY src.SourceDate DESC, src.ItemID DESC
            OPTION (RECOMPILE);
            """;
    }

    private static string MonthlyWeb(MonthlyCoverageCardSpec spec)
    {
        var webTable = QualifyTable(spec.WebSchema, spec.WebTable);
        return spec.Mode switch
        {
            "altanPair" or "channelPair" => $"SELECT DISTINCT id_wo_toir AS itemID FROM {webTable} WHERE id_wo_toir IS NOT NULL AND id_wo_toir > 0",
            "workOrderClosed" => $"SELECT DISTINCT id_wo_toir AS itemID FROM {webTable} WHERE CONVERT(varchar(40), entityID) LIKE '8%'",
            _ => $"SELECT DISTINCT itemID FROM {webTable}",
        };
    }

    private string MonthlySource(MonthlyCoverageCardSpec spec, IReadOnlyList<MonthlyCoverageCardSpec> allSpecs, bool excludeNo1C)
    {
        var pattern = (rules.ExcludeWorkflowStatusPattern ?? "").Replace("'", "''", StringComparison.Ordinal);
        var no1CClause = excludeNo1C && !string.IsNullOrWhiteSpace(pattern)
            ? $" AND NOT EXISTS (SELECT 1 FROM amos.WorkFlowStatus wfs WHERE wfs.StatusID = wo.WorkflowStatusID AND wfs.Descr LIKE N'{pattern}')"
            : "";
        var deptClause = rules.DeptExecutors.Length > 0
            ? $"wo.DeptExecutor IN ({rules.DeptExecutorsSql}) AND "
            : "";
        var woSince = CoverageRulesOptions.SqlDateLiteral(rules.WorkOrderIssuedSince, "20260101");
        var matSince = CoverageRulesOptions.SqlDateLiteral(rules.MaterialIssuedSince, "20260901");
        var labSince = CoverageRulesOptions.SqlDateLiteral(rules.LaborDateDoneSince, "20260811");

        if (spec.Mode is "altanPair" or "channelPair")
        {
            var sourceTable = QualifyTable(spec.SourceSchema ?? spec.WebSchema, spec.SourceTable ?? spec.ChannelId);
            return $"""
                SELECT r.id_wo_toir AS ItemID,
                       MIN(d.Created) AS SourceDate,
                       MAX(r.wono) AS WONo,
                       CAST(NULL AS nvarchar(200)) AS BlockReason
                FROM {sourceTable} AS r
                JOIN web.Delivery AS d ON d.DeliveryID = r.DeliveryID
                WHERE r.id_wo_toir IS NOT NULL AND r.id_wo_toir > 0
                GROUP BY r.id_wo_toir
                """;
        }

        if (spec.Mode is "workOrder" or "workOrderClosed")
        {
            var isClosed = spec.Mode == "workOrderClosed";
            return $"""
                SELECT wo.WorkOrderID AS ItemID, {(isClosed ? "wo.Completed" : "wo.IssuedDate")} AS SourceDate, wo.WONo,
                 CASE {(isClosed ? """
                      WHEN wo.WOStatus = 7 AND wo.WorkflowStatusID IN (999000000004, 1000000018)
                       THEN N'Наряд не прошёл нормализатора данных'
                      WHEN wo.WOStatus = 7 AND wo.WorkflowStatusID IN (1000000008, 1000000014)
                       THEN N'Наряд не проконтролирован'
                 """ : "")}
                      WHEN wo.JobConditionID IS NULL THEN N'Не заполнен критерий работы'
                      WHEN wo.JobConditionID = {rules.ExcludedJobConditionId} THEN N'Критерий работы исключён из выгрузки'
                      WHEN wo.IssuedDate IS NULL OR wo.IssuedDate < '{woSince}' THEN N'Дата выдачи наряда раньше границы выгрузки'
                      WHEN wo.DueDate IS NULL THEN N'Не заполнена плановая дата выполнения'
                      WHEN wo.WOStatus NOT IN (6, 7, 8) THEN N'Текущий статус не участвует в выгрузке'
                      WHEN wo.WOStatus = 8 AND (ISNULL(wo.Filed,0) <> 1 OR ISNULL(wo.WorkflowStatusID,0) <> {rules.ClosedWorkflowStatusId})
                       THEN N'Наряд не прошёл контроль по маршруту'
                      WHEN wo.WOStatus = 8 AND wo.SpareTypeJobTypeID IS NULL THEN N'Не заполнен вид работ'
                 END AS BlockReason
                FROM amos.WorkOrder wo
                WHERE {deptClause}(wo.IsAccumHidden IS NULL OR wo.IsAccumHidden <> 1){(isClosed ? " AND wo.WOStatus IN (7, 8)" : "")}{no1CClause}
                """;
        }

        if (spec.Mode == "material")
            return $"""
                SELECT spl.LogID AS ItemID, spl.TransDate AS SourceDate, wo.WONo,
                 CASE WHEN wo.WorkOrderID IS NULL THEN N'Списание не связано с нарядом AMOS'
                      WHEN ISNULL(wo.SpareTypeContractor,-1) <> 0 THEN N'Признак подрядчика не соответствует условию выгрузки'
                      WHEN wo.IssuedDate IS NULL OR wo.IssuedDate <= '{matSince}' THEN N'Дата выдачи наряда не проходит условие выгрузки'
                      WHEN ISNULL(wo.WorkflowStatusID,0) <> {rules.IntermediateWorkflowStatusId} THEN
                        CASE WHEN ISNULL(wo.WOStatus,0) <> 8 THEN N'Наряд ещё не проконтролирован'
                             WHEN ISNULL(wo.Filed,0) <> 1 THEN N'Наряд проконтролирован, но не перенесён в архив'
                             WHEN ISNULL(wo.WorkflowStatusID,0) <> {rules.ClosedWorkflowStatusId} THEN N'Наряд проконтролирован, но маршрут закрытия не завершён'
                        END
                 END AS BlockReason
                FROM amos.SparePartLog spl LEFT JOIN amos.WorkOrder wo ON wo.WorkOrderID = spl.WorkOrderID
                WHERE spl.TransCode = -1{no1CClause}
                """;

        var woSpec = allSpecs.FirstOrDefault(s => s.Mode is "workOrder" or "workOrderClosed");
        var woCheckClause = woSpec is not null
            ? $"WHEN NOT EXISTS (SELECT 1 FROM {QualifyTable(woSpec.WebSchema, woSpec.WebTable)} sent WHERE sent.id_wo_toir = wo.WorkOrderID) THEN N'Нет связанного наряда в таблице обмена {woSpec.Code.Replace("'", "''", StringComparison.Ordinal)}'"
            : "";

        return $"""
            SELECT ld.LogDiscID AS ItemID, ml.DateDone AS SourceDate, wo.WONo,
             CASE WHEN wo.WOStatus = 8 THEN N'Наряд уже закрыт (статус 8), а выгрузка трудозатрат работает только в статусе 7'
                  WHEN wo.WOStatus <> 7 THEN N'Текущий статус наряда не подходит для выгрузки (ожидается 7)'
                  {woCheckClause}
             END AS BlockReason
            FROM amos.LogDiscipline ld
            JOIN amos.MaintenanceLog ml ON ml.MaintLogID = ld.MaintLogID
            JOIN amos.WorkOrder wo ON wo.WorkOrderID = ml.WorkOrderID
            JOIN amos.Rank r ON r.RankID = ld.RankID
            WHERE {deptClause}wo.MaintTypeID = {rules.LaborMaintTypeId}
              AND r.RankTypeID <> {rules.LaborExcludedRankTypeId} AND ml.DateDone > '{labSince}'{no1CClause}
            """;
    }

    private const string MaterialMonthlyDiagnostics = """
        OUTER APPLY (
         SELECT CASE
           WHEN ic.GUID IS NULL THEN N'У организации установки нет GUID'
           WHEN l.GUID IS NULL THEN N'У склада / локации списания нет GUID'
           WHEN st.GUID IS NULL THEN N'У списываемой номенклатуры нет GUID'
           WHEN ds.GUID IS NULL THEN N'У подразделения-исполнителя нет GUID'
           WHEN cs.GUID IS NULL THEN N'У исполнителя нет GUID'
           WHEN wo.WOStatus = 8 AND wo.Filed = 1 AND wfl.Performed IS NULL
             THEN N'В журнале маршрута (WorkFlowLog) нет даты контроля наряда'
           WHEN wo.WorkflowStatusID = 1000000019 AND wfl_prom.Performed IS NULL
             THEN N'В журнале маршрута (WorkFlowLog) нет даты промежуточного закрытия'
         END AS Reason
         FROM amos.SparePartLog spl
         JOIN amos.WorkOrder wo ON wo.WorkOrderID = spl.WorkOrderID
         LEFT JOIN amos.Department d ON d.DeptID = wo.DeptID
         LEFT JOIN amos.Installation i ON i.InstID = d.InstID
         LEFT JOIN amos.InstCompany ic ON ic.InstCompanyID = i.InstCompanyID
         LEFT JOIN amos.Location l ON l.LocationID = spl.LocationID
         LEFT JOIN amos.SpareUnit su ON su.PartID = spl.PartID
         LEFT JOIN amos.SpareType st ON st.PartTypeID = su.PartTypeID
         LEFT JOIN amos.DepartmentSection ds ON ds.DepartmentSectionID = wo.DeptExecutor
         LEFT JOIN amos.CompanySection cs ON cs.CompanySectionID = wo.Executor
         OUTER APPLY (
           SELECT TOP (1) w.Performed FROM amos.WorkFlowLog w
           WHERE w.ModuleID = 2 AND w.ObjectID = wo.WorkOrderID AND w.TransformID IN (999000000050, 1000000020, 1000000015)
           ORDER BY w.Performed DESC
         ) wfl
         OUTER APPLY (
           SELECT TOP (1) w.Performed FROM amos.WorkFlowLog w
           WHERE w.ModuleID = 2 AND w.ObjectID = wo.WorkOrderID AND w.TransformID = 1000000026
           ORDER BY w.Performed DESC
         ) wfl_prom
         WHERE spl.LogID = src.ItemID
        ) diagnostic
        """;

    private const string LaborMonthlyDiagnostics = """
        OUTER APPLY (
         SELECT CASE
           WHEN instc.GUID IS NULL THEN N'У организации установки нет GUID'
           WHEN ds.GUID IS NULL THEN N'У подразделения-исполнителя нет GUID'
           WHEN cs.GUID IS NULL THEN N'У исполнителя нет GUID'
           WHEN ws.GUID IS NULL THEN N'У рабочей смены нет GUID'
           WHEN em.GUID IS NULL THEN N'У сотрудника (исполнителя) нет GUID'
           WHEN ld.startedhour IS NULL OR ld.endedhour IS NULL THEN N'Не заполнено время начала или окончания работ'
           WHEN ld.Rate1Hours IS NULL OR ld.Rate1Hours <= 0 THEN N'Не заполнена длительность трудозатрат'
         END AS Reason
         FROM amos.LogDiscipline ld
         JOIN amos.MaintenanceLog ml ON ml.MaintLogID = ld.MaintLogID
         JOIN amos.WorkOrder wo ON wo.WorkOrderID = ml.WorkOrderID
         LEFT JOIN amos.Department d ON d.DeptID = wo.DeptID
         LEFT JOIN amos.Installation inst ON inst.InstID = d.InstID
         LEFT JOIN amos.InstCompany instc ON instc.InstCompanyID = inst.InstCompanyID
         LEFT JOIN amos.DepartmentSection ds ON ds.DepartmentSectionID = wo.DeptExecutor
         LEFT JOIN amos.CompanySection cs ON cs.CompanySectionID = wo.Executor
         LEFT JOIN amos.WorkShift ws ON ws.WorkShiftID = ld.WorkShiftID
         LEFT JOIN amos.Employee em ON em.EmployeeID = ld.EmployeeID
         WHERE ld.LogDiscID = src.ItemID
        ) diagnostic
        """;

    private static string BuildWorkOrderMonthlyDiagnostics(string? laborTable)
    {
        var laborCheck = laborTable is not null
            ? $"""
               WHEN NOT EXISTS (SELECT 1 FROM {laborTable} labor WHERE labor.id_wo_toir = wo.WorkOrderID)
                 AND (ISNULL(wo.MaintTypeID,0) <> 999000000002 OR workflow.Performed IS NULL OR workflow.Performed < '20260703')
                 THEN N'В обмене нет трудозатрат, и наряд не подпадает под исключение'
               """
            : "";
        return $"""
        OUTER APPLY (
         SELECT CASE
           WHEN l.GUID IS NULL THEN N'У места установки нет GUID'
           WHEN dsc.GUID IS NULL THEN N'У подразделения-заказчика нет GUID'
           WHEN csc.GUID IS NULL THEN N'У заказчика нет GUID'
           WHEN dse.GUID IS NULL THEN N'У подразделения-исполнителя нет GUID'
           WHEN cse.GUID IS NULL THEN N'У исполнителя нет GUID'
           WHEN ic.GUID IS NULL THEN N'У организации установки нет GUID'
           WHEN cu.PartTypeID IS NULL AND (wo.SpareTypeOPZSID IS NULL OR (ce.GUID IS NULL AND cc.GUID IS NULL))
             THEN N'Для объекта не выполнена привязка номенклатуры или отсутствует GUID оборудования / конструкции'
           {laborCheck}
         END AS Reason
         FROM amos.WorkOrder wo
         LEFT JOIN amos.Location l ON l.LocationID = wo.LocationID
         LEFT JOIN amos.DepartmentSection dsc ON dsc.DepartmentSectionID = wo.DeptCustomer
         LEFT JOIN amos.CompanySection csc ON csc.CompanySectionID = wo.Customer
         LEFT JOIN amos.DepartmentSection dse ON dse.DepartmentSectionID = wo.DeptExecutor
         LEFT JOIN amos.CompanySection cse ON cse.CompanySectionID = wo.Executor
         LEFT JOIN amos.Department d ON d.DeptID = wo.DeptID
         LEFT JOIN amos.Installation i ON i.InstID = d.InstID
         LEFT JOIN amos.InstCompany ic ON ic.InstCompanyID = i.InstCompanyID
         LEFT JOIN amos.ComponentUnit cu ON cu.CompID = wo.CompID
         LEFT JOIN amos.ComponentEquipment ce ON ce.CompEquipmentID = cu.CompEquipmentID
         LEFT JOIN amos.ComponentConstruction cc ON cc.ComponentConstructionID = cu.ComponentConstructionID
         OUTER APPLY (
           SELECT TOP (1) wfl.Performed FROM amos.WorkFlowLog wfl
           WHERE wfl.ModuleID = 2 AND w.ObjectID = wo.WorkOrderID AND w.TransformID IN (999000000050, 1000000020)
           ORDER BY wfl.TransformID DESC
         ) workflow
         WHERE wo.WorkOrderID = src.ItemID AND wo.WOStatus = 8
        ) diagnostic
        """;
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,127}\z")]
    private static partial Regex SafeIdentifier();
}
