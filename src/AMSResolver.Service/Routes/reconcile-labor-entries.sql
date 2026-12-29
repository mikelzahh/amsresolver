-- Stand criterion: current labor candidates before the 217 prerequisite.
SET NOCOUNT ON;

SELECT DISTINCT l.LogDiscID AS DocumentKey, m.MaintLogID AS EventKey, w.WorkOrderID
INTO #Expected
FROM amos.MaintenanceLog AS m
JOIN amos.LogDiscipline AS l ON l.MaintLogID = m.MaintLogID
JOIN amos.WorkOrder AS w ON w.WorkOrderID = m.WorkOrderID
JOIN amos.Rank AS k ON k.RankID = l.RankID
WHERE m.DateDone >= @from AND m.DateDone < @toExclusive AND m.DateDone > '20260811'
    AND w.WOStatus = 7 AND w.DeptExecutor IN (1000000013, 1000000104)
    AND w.MaintTypeID = 999000000001 AND k.RankTypeID <> 1000000002
    AND l.LogDiscID IS NOT NULL AND m.MaintLogID IS NOT NULL;

SELECT e.DocumentKey, e.EventKey
INTO #Missing
FROM #Expected AS e
WHERE NOT EXISTS (
    SELECT 1
    FROM {{rowsTable}} AS r
    JOIN web.Delivery AS p ON p.DeliveryID = r.{{packageKey}} AND p.ChannelID = @channel
    WHERE r.{{itemKey}} = e.DocumentKey AND r.{{eventKey}} = e.EventKey
);

DECLARE @expected bigint = (SELECT COUNT_BIG(*) FROM #Expected);
SELECT @expected, @expected - COUNT_BIG(*) FROM #Missing;
SELECT TOP (40) DocumentKey, EventKey FROM #Missing ORDER BY DocumentKey, EventKey;

SELECT DISTINCT WorkOrderID INTO #MissingPrerequisite FROM #Expected WHERE 1 = 0;
DECLARE @dependencyError int = NULL;
BEGIN TRY
    EXEC sys.sp_executesql N'
        INSERT INTO #MissingPrerequisite (WorkOrderID)
        SELECT DISTINCT e.WorkOrderID FROM #Expected AS e
        WHERE NOT EXISTS (
            SELECT 1 FROM web.[217_WORKORDER-TOIR-GDP] AS r
            WHERE r.id_wo_toir = e.WorkOrderID
        );';
END TRY
BEGIN CATCH
    IF ERROR_NUMBER() NOT IN (207, 208, 229, 230, 916) THROW;
    SET @dependencyError = ERROR_NUMBER();
END CATCH;

SELECT N'217', @dependencyError,
    CASE WHEN @dependencyError IS NULL THEN (SELECT COUNT_BIG(*) FROM #MissingPrerequisite) END;
SELECT TOP (40) WorkOrderID FROM #MissingPrerequisite
WHERE @dependencyError IS NULL ORDER BY WorkOrderID;
