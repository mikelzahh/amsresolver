-- Полнота обмена: закрытие нарядов AMOS (этап 8*)
WITH SourceRows AS (
    SELECT wo.WorkOrderID AS ItemID,
           wo.Completed AS SourceDate,
           wo.WONo,
           CASE
               WHEN wo.WOStatus = 7 AND wo.WorkflowStatusID IN (999000000004, 1000000018)
                   THEN N'Наряд не прошёл нормализатора данных'
               WHEN wo.WOStatus = 7 AND wo.WorkflowStatusID IN (1000000008, 1000000014)
                   THEN N'Наряд не проконтролирован'
               WHEN wo.JobConditionID IS NULL THEN N'Не заполнен критерий работы'
               WHEN wo.JobConditionID = {{ExcludedJobConditionId}} THEN N'Критерий работы исключён из выгрузки'
               WHEN wo.IssuedDate IS NULL OR wo.IssuedDate < '{{WorkOrderSince}}' THEN N'Дата выдачи наряда раньше границы выгрузки'
               WHEN wo.DueDate IS NULL THEN N'Не заполнена плановая дата выполнения'
               WHEN wo.WOStatus NOT IN (6, 7, 8) THEN N'Текущий статус не участвует в выгрузке'
               WHEN wo.WOStatus = 8 AND (ISNULL(wo.Filed, 0) <> 1 OR ISNULL(wo.WorkflowStatusID, 0) <> {{ClosedWorkflowStatusId}})
                   THEN N'Наряд не прошёл контроль по маршруту'
               WHEN wo.WOStatus = 8 AND wo.SpareTypeJobTypeID IS NULL THEN N'Не заполнен вид работ'
           END AS BlockReason
    FROM amos.WorkOrder AS wo
    WHERE {{DeptFilter}} (wo.IsAccumHidden IS NULL OR wo.IsAccumHidden <> 1)
      AND wo.WOStatus IN (7, 8)
      {{No1CFilter}}
),
Delivered AS (
    SELECT DISTINCT id_wo_toir AS ItemID
    FROM {{WebTable}}
    WHERE CONVERT(varchar(40), entityID) LIKE '8%'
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
    SELECT wo.WorkOrderID AS ItemID,
           wo.Completed AS SourceDate,
           wo.WONo,
           CASE
               WHEN wo.WOStatus = 7 AND wo.WorkflowStatusID IN (999000000004, 1000000018)
                   THEN N'Наряд не прошёл нормализатора данных'
               WHEN wo.WOStatus = 7 AND wo.WorkflowStatusID IN (1000000008, 1000000014)
                   THEN N'Наряд не проконтролирован'
               WHEN wo.JobConditionID IS NULL THEN N'Не заполнен критерий работы'
               WHEN wo.JobConditionID = {{ExcludedJobConditionId}} THEN N'Критерий работы исключён из выгрузки'
               WHEN wo.IssuedDate IS NULL OR wo.IssuedDate < '{{WorkOrderSince}}' THEN N'Дата выдачи наряда раньше границы выгрузки'
               WHEN wo.DueDate IS NULL THEN N'Не заполнена плановая дата выполнения'
               WHEN wo.WOStatus NOT IN (6, 7, 8) THEN N'Текущий статус не участвует в выгрузке'
               WHEN wo.WOStatus = 8 AND (ISNULL(wo.Filed, 0) <> 1 OR ISNULL(wo.WorkflowStatusID, 0) <> {{ClosedWorkflowStatusId}})
                   THEN N'Наряд не прошёл контроль по маршруту'
               WHEN wo.WOStatus = 8 AND wo.SpareTypeJobTypeID IS NULL THEN N'Не заполнен вид работ'
           END AS BlockReason
    FROM amos.WorkOrder AS wo
    WHERE {{DeptFilter}} (wo.IsAccumHidden IS NULL OR wo.IsAccumHidden <> 1)
      AND wo.WOStatus IN (7, 8)
      {{No1CFilter}}
),
Delivered AS (
    SELECT DISTINCT id_wo_toir AS ItemID
    FROM {{WebTable}}
    WHERE CONVERT(varchar(40), entityID) LIKE '8%'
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
           {{ViewCheckClosed}}
           WHEN src.BlockReason IS NOT NULL THEN src.BlockReason
           WHEN @IncludeDiagnostics = 1 AND diagnostic.Reason IS NOT NULL THEN diagnostic.Reason
           ELSE N'Условия отбора выполнены — ожидает ближайшей выгрузки Datagram'
       END AS Reason,
       src.Total
FROM Sample AS src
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
        {{LaborCheck}}
    END AS Reason
    FROM amos.WorkOrder AS wo
    LEFT JOIN amos.Location AS l ON l.LocationID = wo.LocationID
    LEFT JOIN amos.DepartmentSection AS dsc ON dsc.DepartmentSectionID = wo.DeptCustomer
    LEFT JOIN amos.CompanySection AS csc ON csc.CompanySectionID = wo.Customer
    LEFT JOIN amos.DepartmentSection AS dse ON dse.DepartmentSectionID = wo.DeptExecutor
    LEFT JOIN amos.CompanySection AS cse ON cse.CompanySectionID = wo.Executor
    LEFT JOIN amos.Department AS d ON d.DeptID = wo.DeptID
    LEFT JOIN amos.Installation AS i ON i.InstID = d.InstID
    LEFT JOIN amos.InstCompany AS ic ON ic.InstCompanyID = i.InstCompanyID
    LEFT JOIN amos.ComponentUnit AS cu ON cu.CompID = wo.CompID
    LEFT JOIN amos.ComponentEquipment AS ce ON ce.CompEquipmentID = cu.CompEquipmentID
    LEFT JOIN amos.ComponentConstruction AS cc ON cc.ComponentConstructionID = cu.ComponentConstructionID
    OUTER APPLY (
        SELECT TOP (1) wfl.Performed
        FROM amos.WorkFlowLog AS wfl
        WHERE wfl.ModuleID = 2 AND wfl.ObjectID = wo.WorkOrderID AND wfl.TransformID IN (999000000050, 1000000020)
        ORDER BY wfl.TransformID DESC
    ) AS workflow
    WHERE @IncludeDiagnostics = 1 AND wo.WorkOrderID = src.ItemID AND wo.WOStatus = 8
) AS diagnostic
ORDER BY src.SourceDate DESC, src.ItemID DESC
OPTION (RECOMPILE);
