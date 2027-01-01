-- Run in SSMS against the production source amos. Set Results to Text.
SET NOCOUNT ON;
IF DB_NAME() <> N'amos'
    THROW 51000, N'Select the amos database before running this export.', 1;

DECLARE @to datetime2(3) = SYSDATETIME();
DECLARE @from datetime2(3) = DATEADD(day, -7, @to);
DECLARE @json nvarchar(max);

;WITH Channels AS (
    SELECT ChannelID, 1 AS InCatalog, 0 AS HasFilter FROM web.Channel
    UNION ALL
    SELECT ChannelID, 0, 1 FROM web.ChannelFilter
    UNION ALL
    SELECT ChannelID, 0, 0 FROM web.Delivery
    WHERE Created >= @from AND Created < @to
), Catalog AS (
    SELECT UPPER(REPLACE(RTRIM(ChannelID), N'-', N'_')) AS ChannelKey,
        COALESCE(MAX(CASE WHEN InCatalog=1 THEN ChannelID END), MAX(ChannelID)) AS ChannelID,
        MAX(InCatalog) AS InCatalog, MAX(HasFilter) AS HasFilter
    FROM Channels WHERE ChannelID IS NOT NULL
    GROUP BY UPPER(REPLACE(RTRIM(ChannelID), N'-', N'_'))
), PackageCounts AS (
    SELECT UPPER(REPLACE(RTRIM(ChannelID), N'-', N'_')) AS ChannelKey,
        COUNT_BIG(*) AS Packages, COUNT_BIG(Launched) AS Launched, COUNT_BIG(Completed) AS Completed,
        COUNT_BIG(CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(LocalException)), N''),
            NULLIF(LTRIM(RTRIM(ErrText)), N''), NULLIF(LTRIM(RTRIM(ErrConfirm)), N'')) IS NOT NULL THEN 1 END) AS Errors,
        MAX(Created) AS LastPackage
    FROM web.Delivery WHERE Created >= @from AND Created < @to
    GROUP BY UPPER(REPLACE(RTRIM(ChannelID), N'-', N'_'))
), IntakeCounts AS (
    SELECT UPPER(REPLACE(CONCAT(RTRIM(Num), N'_', RTRIM(Element)), N'-', N'_')) AS ChannelKey,
        COUNT_BIG(*) AS Errors
    FROM web.DeliveryWeAreGo
    WHERE Created >= @from AND Created < @to AND NULLIF(LTRIM(RTRIM(ErrText)), N'') IS NOT NULL
    GROUP BY UPPER(REPLACE(CONCAT(RTRIM(Num), N'_', RTRIM(Element)), N'-', N'_'))
), Filters AS (
    SELECT UPPER(REPLACE(RTRIM(ChannelID), N'-', N'_')) AS ChannelKey,
        MIN(IsDisabled) AS MinDisabled, MAX(IsDisabled) AS MaxDisabled,
        COUNT(DISTINCT CASE WHEN LOWER(RTRIM(LoadUnload)) IN ('l','u') THEN LOWER(RTRIM(LoadUnload)) END) AS ModeCount,
        MAX(CASE WHEN LOWER(RTRIM(LoadUnload)) IN ('l','u') THEN LOWER(RTRIM(LoadUnload)) END) AS Mode
    FROM web.ChannelFilter
    GROUP BY UPPER(REPLACE(RTRIM(ChannelID), N'-', N'_'))
)
SELECT @json = (
    SELECT DB_NAME() AS sourceDatabase, @from AS fromSql, @to AS toSql,
        JSON_QUERY((
            SELECT c.ChannelID AS channelId, ISNULL(p.Packages,0) AS packages,
                ISNULL(p.Launched,0) AS launched, ISNULL(p.Completed,0) AS completed,
                ISNULL(p.Errors,0) AS packageErrors, ISNULL(i.Errors,0) AS intakeErrors,
                p.LastPackage AS lastPackageAt, CONVERT(bit,c.InCatalog) AS inCatalog,
                CONVERT(bit,c.HasFilter) AS hasFilter,
                CONVERT(bit, CASE WHEN f.MinDisabled=f.MaxDisabled THEN f.MaxDisabled END) AS isDisabled,
                CONVERT(bit, CASE WHEN f.MinDisabled<>f.MaxDisabled OR f.ModeCount>1 THEN 1 ELSE 0 END) AS conflict,
                CASE WHEN f.ModeCount=1 THEN CASE f.Mode WHEN 'l' THEN N'Входящий' ELSE N'Исходящий' END END AS direction,
                JSON_QUERY((
                    SELECT TOP (40) CONVERT(varchar(32),d.DeliveryID) AS deliveryId, d.Created AS created,
                        d.Launched AS launched, d.Completed AS completed,
                        CONVERT(bit,CASE WHEN COALESCE(NULLIF(LTRIM(RTRIM(d.LocalException)), N''),
                            NULLIF(LTRIM(RTRIM(d.ErrText)), N''), NULLIF(LTRIM(RTRIM(d.ErrConfirm)), N'')) IS NOT NULL THEN 1 ELSE 0 END) AS hasError
                    FROM web.Delivery AS d
                    WHERE UPPER(REPLACE(RTRIM(d.ChannelID), N'-', N'_'))=c.ChannelKey
                        AND d.Created >= @from AND d.Created < @to
                    ORDER BY hasError DESC, d.Created DESC, d.DeliveryID DESC
                    FOR JSON PATH
                )) AS packageRows,
                JSON_QUERY((
                    SELECT TOP (40) CONVERT(varchar(32),e.WeAreGoID) AS observation, e.Created AS created
                    FROM web.DeliveryWeAreGo AS e
                    WHERE UPPER(REPLACE(CONCAT(RTRIM(e.Num), N'_', RTRIM(e.Element)), N'-', N'_'))=c.ChannelKey
                        AND e.Created >= @from AND e.Created < @to
                        AND NULLIF(LTRIM(RTRIM(e.ErrText)), N'') IS NOT NULL
                    ORDER BY e.Created DESC, e.WeAreGoID DESC
                    FOR JSON PATH
                )) AS intakeRows
            FROM Catalog AS c
            LEFT JOIN PackageCounts AS p ON p.ChannelKey=c.ChannelKey
            LEFT JOIN IntakeCounts AS i ON i.ChannelKey=c.ChannelKey
            LEFT JOIN Filters AS f ON f.ChannelKey=c.ChannelKey
            ORDER BY c.ChannelID FOR JSON PATH
        )) AS channels
    FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
);

DECLARE @bytes varbinary(max) = CONVERT(varbinary(max), @json);
DECLARE @encoded varchar(max) = CAST(N'' AS xml).value('xs:base64Binary(sql:variable("@bytes"))', 'varchar(max)');
DECLARE @chunkSize int = 180, @len int = LEN(@encoded);
;WITH Chunks AS (
    SELECT 1 AS Position
    UNION ALL SELECT Position + @chunkSize FROM Chunks WHERE Position + @chunkSize <= @len
)
SELECT CONCAT('AMS1|', RIGHT('00000000' + CONVERT(varchar(8), (Position-1)/@chunkSize+1),8),
    '|', RIGHT('00000000' + CONVERT(varchar(8), (@len+@chunkSize-1)/@chunkSize),8),
    '|', SUBSTRING(@encoded,Position,@chunkSize)) AS SnapshotChunk
FROM Chunks ORDER BY Position OPTION (MAXRECURSION 0);
