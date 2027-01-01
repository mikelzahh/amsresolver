-- Полнота обмена: трудозатраты по нарядам AMOS
WITH SourceRows AS (
    SELECT ld.LogDiscID AS ItemID,
           ml.DateDone AS SourceDate,
           wo.WONo,
           CASE
               WHEN wo.WOStatus = 8 THEN N'Наряд уже закрыт (статус 8), а выгрузка трудозатрат работает только в статусе 7'
               WHEN wo.WOStatus <> 7 THEN N'Текущий статус наряда не подходит для выгрузки (ожидается 7)'
               {{WorkOrderSentCheck}}
           END AS BlockReason
    FROM amos.LogDiscipline AS ld
    JOIN amos.MaintenanceLog AS ml ON ml.MaintLogID = ld.MaintLogID
    JOIN amos.WorkOrder AS wo ON wo.WorkOrderID = ml.WorkOrderID
    JOIN amos.Rank AS r ON r.RankID = ld.RankID
    WHERE {{DeptFilter}} wo.MaintTypeID = {{LaborMaintTypeId}}
      AND r.RankTypeID <> {{LaborExcludedRankTypeId}}
      AND ml.DateDone > '{{LaborSince}}'
      {{No1CFilter}}
),
Delivered AS (
    SELECT DISTINCT itemID AS ItemID
    FROM {{WebTable}}
)
SELECT
    CASE WHEN @SummaryOnly = 1 THEN COUNT_BIG(*) ELSE 0 END AS Eligible,
    CASE WHEN @SummaryOnly = 1 THEN COUNT_BIG(d.ItemID) ELSE 0 END AS InWeb
FROM SourceRows AS src
LEFT OUTER HASH JOIN Delivered AS d ON d.ItemID = src.ItemID
WHERE @SummaryOnly = 1
  AND src.SourceDate >= @From
  AND src.SourceDate < @To
OPTION (RECOMPILE);

IF @SummaryOnly = 1 RETURN;

WITH SourceRows AS (
    SELECT ld.LogDiscID AS ItemID,
           ml.DateDone AS SourceDate,
           wo.WONo,
           CASE
               WHEN wo.WOStatus = 8 THEN N'Наряд уже закрыт (статус 8), а выгрузка трудозатрат работает только в статусе 7'
               WHEN wo.WOStatus <> 7 THEN N'Текущий статус наряда не подходит для выгрузки (ожидается 7)'
               {{WorkOrderSentCheck}}
           END AS BlockReason
    FROM amos.LogDiscipline AS ld
    JOIN amos.MaintenanceLog AS ml ON ml.MaintLogID = ld.MaintLogID
    JOIN amos.WorkOrder AS wo ON wo.WorkOrderID = ml.WorkOrderID
    JOIN amos.Rank AS r ON r.RankID = ld.RankID
    WHERE {{DeptFilter}} wo.MaintTypeID = {{LaborMaintTypeId}}
      AND r.RankTypeID <> {{LaborExcludedRankTypeId}}
      AND ml.DateDone > '{{LaborSince}}'
      {{No1CFilter}}
),
Delivered AS (
    SELECT DISTINCT itemID AS ItemID
    FROM {{WebTable}}
),
Missing AS (
    SELECT src.*
    FROM SourceRows AS src
    LEFT OUTER HASH JOIN Delivered AS d ON d.ItemID = src.ItemID
    WHERE src.SourceDate >= @From AND src.SourceDate < @To AND d.ItemID IS NULL
),
Sample AS (
    SELECT TOP (200) *, COUNT_BIG(*) OVER () AS Total
    FROM Missing
    ORDER BY SourceDate DESC, ItemID DESC
)
SELECT src.WONo,
       src.ItemID,
       src.SourceDate,
       CASE
           {{ViewCheckItem}}
           WHEN src.BlockReason IS NOT NULL THEN src.BlockReason
           WHEN @IncludeDiagnostics = 1 AND diagnostic.Reason IS NOT NULL THEN diagnostic.Reason
           ELSE N'Условия отбора выполнены — ожидает ближайшей выгрузки Datagram'
       END AS Reason,
       src.Total
FROM Sample AS src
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
    FROM amos.LogDiscipline AS ld
    JOIN amos.MaintenanceLog AS ml ON ml.MaintLogID = ld.MaintLogID
    JOIN amos.WorkOrder AS wo ON wo.WorkOrderID = ml.WorkOrderID
    LEFT JOIN amos.Department AS d ON d.DeptID = wo.DeptID
    LEFT JOIN amos.Installation AS inst ON inst.InstID = d.InstID
    LEFT JOIN amos.InstCompany AS instc ON instc.InstCompanyID = inst.InstCompanyID
    LEFT JOIN amos.DepartmentSection AS ds ON ds.DepartmentSectionID = wo.DeptExecutor
    LEFT JOIN amos.CompanySection AS cs ON cs.CompanySectionID = wo.Executor
    LEFT JOIN amos.WorkShift AS ws ON ws.WorkShiftID = ld.WorkShiftID
    LEFT JOIN amos.Employee AS em ON em.EmployeeID = ld.EmployeeID
    WHERE @IncludeDiagnostics = 1 AND ld.LogDiscID = src.ItemID
) AS diagnostic
ORDER BY src.SourceDate DESC, src.ItemID DESC
OPTION (RECOMPILE);
