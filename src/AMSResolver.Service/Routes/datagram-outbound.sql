DECLARE @latest datetime = (SELECT MAX(Created) FROM web.Delivery WHERE ChannelID=@channel);
DECLARE @lastDay date = COALESCE(
    CASE WHEN @monthEnd IS NOT NULL THEN DATEADD(day, -1, @monthEnd) END,
    CASE WHEN @latestPeriod=1 THEN CAST(@latest AS date) END,
    CAST(GETDATE() AS date));
DECLARE @start date = COALESCE(@monthStart, DATEADD(day, -6, @lastDay));
DECLARE @end date = COALESCE(@monthEnd, DATEADD(day, 1, @lastDay));
SELECT @start, @lastDay, @latest;

WITH PackageFacts AS (
    SELECT p.Launched, p.Completed,
        CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(p.LocalException)), N''),
             NULLIF(LTRIM(RTRIM(p.ErrText)), N'')) IS NOT NULL THEN 1 ELSE 0 END AS HasError,
        CASE WHEN EXISTS (SELECT 1 FROM {{rowsTable}} AS r WHERE r.{{packageKey}}=p.DeliveryID)
             THEN 1 ELSE 0 END AS HasRows
    FROM web.Delivery AS p
    WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end
)
SELECT COUNT_BIG(*), COUNT_BIG(Launched), COUNT_BIG(Completed),
    COUNT_BIG(CASE WHEN HasError=1 THEN 1 END),
    COUNT_BIG(CASE WHEN HasRows=0 THEN 1 END),
    COUNT_BIG(CASE WHEN Launched IS NULL THEN 1 END),
    COUNT_BIG(CASE WHEN Launched IS NOT NULL AND Completed IS NULL THEN 1 END)
FROM PackageFacts;

SELECT COUNT_BIG(*), COUNT_BIG(DISTINCT r.{{orderKey}}),
    COUNT_BIG(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(r.LocalException)), N''),
             NULLIF(LTRIM(RTRIM(r.ErrText)), N'')) IS NOT NULL THEN 1 END)
FROM {{rowsTable}} AS r JOIN web.Delivery AS p ON p.DeliveryID=r.{{packageKey}}
WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end;

SELECT TOP (40) p.DeliveryID, p.Created, p.Launched, p.Completed, r.RowsInPackage,
    CAST(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(p.LocalException)), N''),
             NULLIF(LTRIM(RTRIM(p.ErrText)), N'')) IS NOT NULL THEN 1 ELSE 0 END AS bit)
FROM web.Delivery AS p
CROSS APPLY (SELECT COUNT_BIG(*) AS RowsInPackage FROM {{rowsTable}} AS r
             WHERE r.{{packageKey}}=p.DeliveryID) AS r
WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end
ORDER BY CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(p.LocalException)), N''),
             NULLIF(LTRIM(RTRIM(p.ErrText)), N'')) IS NOT NULL OR r.RowsInPackage=0 OR p.Launched IS NULL
                   OR p.Completed IS NULL THEN 0 ELSE 1 END, p.Created DESC, p.DeliveryID DESC;

SELECT TOP (40) r.{{packageKey}}, r.{{eventKey}}, r.{{itemKey}}, r.{{orderKey}}, p.Created,
    CAST(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(r.LocalException)), N''),
             NULLIF(LTRIM(RTRIM(r.ErrText)), N'')) IS NOT NULL THEN 1 ELSE 0 END AS bit) AS HasError
FROM {{rowsTable}} AS r JOIN web.Delivery AS p ON p.DeliveryID=r.{{packageKey}}
WHERE p.ChannelID=@channel AND p.Created>=@start AND p.Created<@end
ORDER BY HasError DESC, p.Created DESC, r.{{packageKey}} DESC, r.{{itemKey}} DESC;

SELECT COUNT_BIG(*) FROM web.DeliveryWeAreGo
WHERE Num=@code AND RTRIM(Element)=@element AND Created>=@start AND Created<@end
    AND NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL;

SELECT TOP (40) WeAreGoID, Created FROM web.DeliveryWeAreGo
WHERE Num=@code AND RTRIM(Element)=@element AND Created>=@start AND Created<@end
    AND NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL
ORDER BY Created DESC, WeAreGoID DESC;
