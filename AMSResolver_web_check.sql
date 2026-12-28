-- Run in SSMS on the target server. Metadata only, no business data.
USE [amos_ii];
GO
SELECT DB_NAME() AS database_name, SCHEMA_ID(N'web') AS web_schema_id,
       HAS_PERMS_BY_NAME(N'web', N'SCHEMA', N'VIEW DEFINITION') AS can_view_schema_definition,
       HAS_PERMS_BY_NAME(N'web.Delivery', N'OBJECT', N'SELECT') AS can_read_delivery;

SELECT o.type_desc, COUNT(*) AS visible_objects
FROM sys.objects AS o
WHERE o.schema_id = SCHEMA_ID(N'web')
GROUP BY o.type_desc ORDER BY o.type_desc;

SELECT o.name, o.type_desc, c.column_id, c.name AS column_name,
       TYPE_NAME(c.user_type_id) AS data_type, c.is_nullable
FROM sys.objects AS o
LEFT JOIN sys.columns AS c ON c.object_id = o.object_id
WHERE o.schema_id = SCHEMA_ID(N'web')
  AND (o.name IN (N'Delivery',N'DeliveryWeAreGo',N'00_GetDelivery',N'00_LastUpdated',N'00_SetConfirmation')
       OR LEFT(o.name,4) IN (N'217_',N'219_',N'220_'))
ORDER BY o.name, c.column_id;

SELECT OBJECT_NAME(t.parent_id) AS parent_object, t.name AS trigger_name,
       t.is_disabled, t.is_instead_of_trigger
FROM sys.triggers AS t
JOIN sys.objects AS p ON p.object_id = t.parent_id
WHERE p.schema_id = SCHEMA_ID(N'web')
ORDER BY parent_object, trigger_name;

-- Text matches indicate candidates for review, not proof of a write.
SELECT SCHEMA_NAME(o.schema_id) AS schema_name, o.name, o.type_desc,
       CASE WHEN m.definition IS NULL THEN 0 ELSE 1 END AS definition_visible,
       CASE WHEN m.definition LIKE N'%Confirmed%' THEN 1 ELSE 0 END AS mentions_confirmed,
       CASE WHEN m.definition LIKE N'%ErrConfirm%' THEN 1 ELSE 0 END AS mentions_errconfirm,
       CASE WHEN m.definition LIKE N'%Completed%' THEN 1 ELSE 0 END AS mentions_completed
FROM sys.objects AS o
LEFT JOIN sys.sql_modules AS m ON m.object_id = o.object_id
WHERE (o.schema_id = SCHEMA_ID(N'web') AND o.type IN ('P','V','FN','IF','TF','TR'))
   OR (m.definition LIKE N'%Delivery%' AND m.definition LIKE N'%web%')
ORDER BY schema_name, o.name;
