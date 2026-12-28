-- Read-only verification against an existing, separate history test database.
-- Run before and after restarting AMSResolver. No database or objects are created.
IF DB_NAME() IN (N'master', N'model', N'msdb', N'tempdb', N'amos', N'amos_ii')
BEGIN
    DECLARE @InvalidHistoryDatabase nvarchar(2048) =
        CONCAT(N'Текущая база ', QUOTENAME(DB_NAME()),
               N' не подходит для истории AMSResolver. Выберите отдельную существующую тестовую базу в SSMS.');
    THROW 51000, @InvalidHistoryDatabase, 1;
END;

IF OBJECT_ID(N'dbo.PollHistory',N'U') IS NULL OR OBJECT_ID(N'dbo.Incident',N'U') IS NULL
    THROW 51001, N'AMSResolver history objects are missing. Review migration 001.', 1;

DECLARE @CheckKey nvarchar(160) = NULL; -- sql-source / journal / pilot/219
DECLARE @SinceUtc datetime2(3) = NULL; -- optionally set the beginning of the test

SELECT DB_NAME() AS HistoryDatabase, SYSUTCDATETIME() AS CheckedAtUtc;

SELECT TOP (100) Id, CheckKey, [Rule], ObservedAt, Succeeded, Detail
FROM dbo.PollHistory
WHERE (@CheckKey IS NULL OR CheckKey=@CheckKey)
  AND (@SinceUtc IS NULL OR ObservedAt>=@SinceUtc)
ORDER BY Id DESC;

SELECT TOP (100) Id, CheckKey, [Rule], OpenedAt, LastFailureAt, ResolvedAt, Detail
FROM dbo.Incident
WHERE (@CheckKey IS NULL OR CheckKey=@CheckKey)
  AND (@SinceUtc IS NULL OR LastFailureAt>=@SinceUtc OR ResolvedAt>=@SinceUtc)
ORDER BY Id DESC;

SELECT CheckKey, [Rule], COUNT_BIG(Id) AS OpenIncidents
FROM dbo.Incident
WHERE ResolvedAt IS NULL AND (@CheckKey IS NULL OR CheckKey=@CheckKey)
GROUP BY CheckKey,[Rule]
ORDER BY CheckKey;
