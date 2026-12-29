-- Stand criterion: current eligible labor entries with a registered work order in 217.
SET NOCOUNT ON;

SELECT DISTINCT l.LogDiscID AS DocumentKey, m.MaintLogID AS EventKey
INTO #Expected
FROM amos.MaintenanceLog AS m
JOIN amos.LogDiscipline AS l ON l.MaintLogID = m.MaintLogID
JOIN amos.WorkOrder AS w ON w.WorkOrderID = m.WorkOrderID
JOIN amos.Rank AS k ON k.RankID = l.RankID
WHERE m.DateDone >= @from AND m.DateDone < @toExclusive AND m.DateDone > '20260811'
    AND w.WOStatus = 7 AND w.DeptExecutor IN (1000000013, 1000000104)
    AND w.MaintTypeID = 999000000001 AND k.RankTypeID <> 1000000002
    AND l.LogDiscID IS NOT NULL AND m.MaintLogID IS NOT NULL
    AND EXISTS (
        SELECT 1 FROM web.[217_WORKORDER-TOIR-GDP] AS r
        WHERE r.id_wo_toir = w.WorkOrderID
    );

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
