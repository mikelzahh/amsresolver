-- SSMS: metadata and aggregate counts only. No procedure execution.
USE [amos_ii];
GO
SELECT o.name, o.type_desc, OBJECT_NAME(NULLIF(o.parent_object_id,0)) AS parent_object,
       t.is_disabled,
       CASE WHEN m.definition IS NULL THEN NULL WHEN m.definition LIKE '%Confirmed%' THEN 1 ELSE 0 END AS mentions_confirmed,
       CASE WHEN m.definition IS NULL THEN NULL WHEN m.definition LIKE '%ErrConfirm%' THEN 1 ELSE 0 END AS mentions_errconfirm
FROM sys.objects o
LEFT JOIN sys.sql_modules m ON m.object_id=o.object_id
LEFT JOIN sys.triggers t ON t.object_id=o.object_id
WHERE o.schema_id=SCHEMA_ID('web') AND o.type IN ('TR','P','V')
ORDER BY o.type_desc,o.name;

SELECT OBJECT_SCHEMA_NAME(d.referencing_id) AS caller_schema,
       OBJECT_NAME(d.referencing_id) AS caller, d.referenced_entity_name AS target
FROM sys.sql_expression_dependencies d
WHERE d.referenced_id IN (OBJECT_ID('web.[219_TMCUSED-TOIR-GDP]'),
 OBJECT_ID('web.[219_TMCUSED-TOIR-GDP_old]'),OBJECT_ID('web.[219_TMCUSED-TOIR-GDP1]'))
ORDER BY target,caller;

-- Cohort by creation date on SQL Server, not a count of successful sends.
SELECT ChannelID, COUNT_BIG(*) AS packages,
 MAX(Created) AS last_created, MAX(Launched) AS last_launched,
 MAX(Completed) AS last_completed, MAX(Confirmed) AS last_confirmed,
 COUNT_BIG(Launched) AS launched, COUNT_BIG(Completed) AS completed,
 COUNT_BIG(Confirmed) AS confirmed,
 COUNT_BIG(CASE WHEN Completed IS NOT NULL AND Confirmed IS NULL THEN 1 END) AS completed_without_confirmation,
 COUNT_BIG(CASE WHEN NULLIF(LTRIM(RTRIM(ErrConfirm)),N'') IS NOT NULL THEN 1 END) AS confirmation_errors,
 COUNT_BIG(CASE WHEN NULLIF(LTRIM(RTRIM(LocalException)),N'') IS NOT NULL
 OR NULLIF(LTRIM(RTRIM(ErrText)),N'') IS NOT NULL THEN 1 END) AS packages_with_error_text
FROM web.Delivery
WHERE Created >= DATEADD(day,-7,GETDATE()) AND Created < GETDATE()
 AND (ChannelID LIKE '217%' OR ChannelID LIKE '219%' OR ChannelID LIKE '220%')
GROUP BY ChannelID;
