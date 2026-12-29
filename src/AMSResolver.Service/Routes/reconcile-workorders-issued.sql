-- Stand fixture: compare current work-order states for the issuance window.
SET NOCOUNT ON;

SELECT DISTINCT wo.WorkOrderID AS DocumentKey,
    CONVERT(bigint, wo.WOStatus * 10 + COALESCE(wo.Filed, 0)) * 1000000000000 + wo.WorkOrderID AS EventKey
INTO #Expected
FROM amos.WorkOrder AS wo
WHERE wo.IssuedDate >= @from AND wo.IssuedDate < @toExclusive
    AND wo.DeptExecutor IN (1000000013, 1000000104)
    AND wo.JobConditionID <> 999000000013 AND wo.DueDate IS NOT NULL AND wo.WOStatus IN (6, 7);

SELECT e.DocumentKey, e.EventKey
INTO #Missing
FROM #Expected AS e
WHERE NOT EXISTS (
    SELECT 1
    FROM {{rowsTable}} AS r
    JOIN web.Delivery AS p ON p.DeliveryID = r.{{packageKey}} AND p.ChannelID = @channel
    WHERE r.{{orderKey}} = e.DocumentKey AND r.{{eventKey}} = e.EventKey
);

DECLARE @expected bigint = (SELECT COUNT_BIG(*) FROM #Expected);
SELECT @expected, @expected - COUNT_BIG(*) FROM #Missing;
SELECT TOP (40) DocumentKey, EventKey FROM #Missing ORDER BY DocumentKey, EventKey;
