-- Stand criterion: current eligible material issues in the transaction-date window.
SET NOCOUNT ON;

SELECT DISTINCT s.LogID AS DocumentKey, s.MaintLogID AS EventKey
INTO #Expected
FROM amos.SparePartLog AS s
JOIN amos.WorkOrder AS w ON w.WorkOrderID = s.WorkOrderID
WHERE s.TransDate >= @from AND s.TransDate < @toExclusive
    AND ((w.WOStatus = 8 AND w.Filed = 1 AND w.WorkflowStatusID = 999000000005)
         OR w.WorkflowStatusID = 1000000019)
    AND w.SpareTypeContractor = 0 AND s.TransCode = -1 AND w.IssuedDate > '20260901'
    AND s.MaintLogID IS NOT NULL AND s.LogID IS NOT NULL;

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
