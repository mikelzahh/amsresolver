DECLARE @now datetime2(3) = SYSDATETIME();

WITH Overdue AS (
    SELECT p.DeliveryID, p.Created, COUNT_BIG(*) OVER () AS OverdueCount
    FROM web.Delivery AS p
    WHERE p.ChannelID = @channel
        AND p.Created < DATEADD(minute, -@thresholdMinutes, @now)
        AND p.Completed IS NULL
        AND p.Resolved IS NULL
        AND NULLIF(LTRIM(RTRIM(p.LocalException)), N'') IS NULL
        AND NULLIF(LTRIM(RTRIM(p.ErrText)), N'') IS NULL
)
SELECT TOP (10) p.OverdueCount, DATEDIFF_BIG(second, p.Created, @now),
    p.DeliveryID, r.EntityId, r.ItemId, r.WorkOrderId
FROM Overdue AS p
OUTER APPLY (
    SELECT TOP (1) r.{{eventKey}} AS EntityId, r.{{itemKey}} AS ItemId, r.{{orderKey}} AS WorkOrderId
    FROM {{rowsTable}} AS r
    WHERE r.{{packageKey}} = p.DeliveryID
    ORDER BY r.{{eventKey}}, r.{{itemKey}}, r.{{orderKey}}
) AS r
ORDER BY p.Created, p.DeliveryID;
