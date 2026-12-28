DECLARE @now datetime2(3) = SYSDATETIME();

SELECT CONVERT(nvarchar(100), p.DeliveryID) AS RunId,
    CONVERT(bit, CASE WHEN p.Completed IS NULL THEN 0 ELSE 1 END) AS IsCompleted,
    DATEDIFF_BIG(second, p.Launched, COALESCE(p.Completed, @now)) AS DurationSeconds
FROM web.Delivery AS p
WHERE p.ChannelID = @channel AND p.Launched IS NOT NULL
    AND (
        (p.Completed IS NULL AND p.Launched < DATEADD(minute, -@thresholdMinutes, @now))
        OR
        (p.Completed >= p.Launched AND EXISTS (
            SELECT 1 FROM OPENJSON(@openRunIds) AS r
            WHERE r.[value] = CONVERT(nvarchar(100), p.DeliveryID)
        ))
    );
