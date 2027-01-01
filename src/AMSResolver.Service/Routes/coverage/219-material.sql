-- Полнота обмена: списание ТМЦ по нарядам AMOS
WITH SourceRows AS (
    SELECT spl.LogID AS ItemID,
           spl.TransDate AS SourceDate,
           wo.WONo,
           CASE
               WHEN wo.WorkOrderID IS NULL THEN N'Списание не связано с нарядом AMOS'
               WHEN ISNULL(wo.SpareTypeContractor, -1) <> 0 THEN N'Признак подрядчика не соответствует условию выгрузки'
               WHEN wo.IssuedDate IS NULL OR wo.IssuedDate <= '{{MaterialSince}}' THEN N'Дата выдачи наряда не проходит условие выгрузки'
               WHEN ISNULL(wo.WorkflowStatusID, 0) <> {{IntermediateWorkflowStatusId}} THEN
                   CASE
                       WHEN ISNULL(wo.WOStatus, 0) <> 8 THEN N'Наряд ещё не проконтролирован'
                       WHEN ISNULL(wo.Filed, 0) <> 1 THEN N'Наряд проконтролирован, но не перенесён в архив'
                       WHEN ISNULL(wo.WorkflowStatusID, 0) <> {{ClosedWorkflowStatusId}} THEN N'Наряд проконтролирован, но маршрут закрытия не завершён'
                   END
           END AS BlockReason
    FROM amos.SparePartLog AS spl
    LEFT JOIN amos.WorkOrder AS wo ON wo.WorkOrderID = spl.WorkOrderID
    WHERE spl.TransCode = -1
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
    SELECT spl.LogID AS ItemID,
           spl.TransDate AS SourceDate,
           wo.WONo,
           CASE
               WHEN wo.WorkOrderID IS NULL THEN N'Списание не связано с нарядом AMOS'
               WHEN ISNULL(wo.SpareTypeContractor, -1) <> 0 THEN N'Признак подрядчика не соответствует условию выгрузки'
               WHEN wo.IssuedDate IS NULL OR wo.IssuedDate <= '{{MaterialSince}}' THEN N'Дата выдачи наряда не проходит условие выгрузки'
               WHEN ISNULL(wo.WorkflowStatusID, 0) <> {{IntermediateWorkflowStatusId}} THEN
                   CASE
                       WHEN ISNULL(wo.WOStatus, 0) <> 8 THEN N'Наряд ещё не проконтролирован'
                       WHEN ISNULL(wo.Filed, 0) <> 1 THEN N'Наряд проконтролирован, но не перенесён в архив'
                       WHEN ISNULL(wo.WorkflowStatusID, 0) <> {{ClosedWorkflowStatusId}} THEN N'Наряд проконтролирован, но маршрут закрытия не завершён'
                   END
           END AS BlockReason
    FROM amos.SparePartLog AS spl
    LEFT JOIN amos.WorkOrder AS wo ON wo.WorkOrderID = spl.WorkOrderID
    WHERE spl.TransCode = -1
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
        WHEN ic.GUID IS NULL THEN N'У организации установки нет GUID'
        WHEN l.GUID IS NULL THEN N'У склада / локации списания нет GUID'
        WHEN st.GUID IS NULL THEN N'У списываемой номенклатуры нет GUID'
        WHEN ds.GUID IS NULL THEN N'У подразделения-исполнителя нет GUID'
        WHEN cs.GUID IS NULL THEN N'У исполнителя нет GUID'
        WHEN wo.WOStatus = 8 AND wo.Filed = 1 AND wfl.Performed IS NULL
            THEN N'В журнале маршрута (WorkFlowLog) нет даты контроля наряда'
        WHEN wo.WorkflowStatusID = {{IntermediateWorkflowStatusId}} AND wfl_prom.Performed IS NULL
            THEN N'В журнале маршрута (WorkFlowLog) нет даты промежуточного закрытия'
    END AS Reason
    FROM amos.SparePartLog AS spl
    JOIN amos.WorkOrder AS wo ON wo.WorkOrderID = spl.WorkOrderID
    LEFT JOIN amos.Department AS d ON d.DeptID = wo.DeptID
    LEFT JOIN amos.Installation AS i ON i.InstID = d.InstID
    LEFT JOIN amos.InstCompany AS ic ON ic.InstCompanyID = i.InstCompanyID
    LEFT JOIN amos.Location AS l ON l.LocationID = spl.LocationID
    LEFT JOIN amos.SpareUnit AS su ON su.PartID = spl.PartID
    LEFT JOIN amos.SpareType AS st ON st.PartTypeID = su.PartTypeID
    LEFT JOIN amos.DepartmentSection AS ds ON ds.DepartmentSectionID = wo.DeptExecutor
    LEFT JOIN amos.CompanySection AS cs ON cs.CompanySectionID = wo.Executor
    OUTER APPLY (
        SELECT TOP (1) w.Performed
        FROM amos.WorkFlowLog AS w
        WHERE w.ModuleID = 2 AND w.ObjectID = wo.WorkOrderID AND w.TransformID IN (999000000050, 1000000020, 1000000015)
        ORDER BY w.Performed DESC
    ) AS wfl
    OUTER APPLY (
        SELECT TOP (1) w.Performed
        FROM amos.WorkFlowLog AS w
        WHERE w.ModuleID = 2 AND w.ObjectID = wo.WorkOrderID AND w.TransformID = 1000000026
        ORDER BY w.Performed DESC
    ) AS wfl_prom
    WHERE @IncludeDiagnostics = 1 AND spl.LogID = src.ItemID
) AS diagnostic
ORDER BY src.SourceDate DESC, src.ItemID DESC
OPTION (RECOMPILE);
