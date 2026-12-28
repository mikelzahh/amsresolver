-- Run in a dedicated history database provisioned by the administrator.
IF DB_NAME() IN (N'master', N'model', N'msdb', N'tempdb', N'amos', N'amos_ii')
BEGIN
    DECLARE @InvalidHistoryDatabase nvarchar(2048) =
        CONCAT(N'Текущая база ', QUOTENAME(DB_NAME()),
               N' не подходит для истории AMSResolver. Выберите отдельную существующую тестовую базу в SSMS.');
    THROW 51000, @InvalidHistoryDatabase, 1;
END;

IF OBJECT_ID(N'dbo.PollHistory',N'U') IS NULL
CREATE TABLE dbo.PollHistory (
    Id bigint IDENTITY PRIMARY KEY,
    CheckKey nvarchar(160) NOT NULL,
    [Rule] char(3) NOT NULL,
    ObservedAt datetime2(3) NOT NULL,
    Succeeded bit NOT NULL,
    Detail nvarchar(400) NULL
);
IF OBJECT_ID(N'dbo.CheckState',N'U') IS NULL
CREATE TABLE dbo.CheckState (
    CheckKey nvarchar(160) PRIMARY KEY,
    Failures int NOT NULL,
    Successes int NOT NULL
);
IF OBJECT_ID(N'dbo.Incident',N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Incident (
        Id bigint IDENTITY PRIMARY KEY,
        CheckKey nvarchar(160) NOT NULL,
        [Rule] char(3) NOT NULL,
        OpenedAt datetime2(3) NOT NULL,
        LastFailureAt datetime2(3) NOT NULL,
        ResolvedAt datetime2(3) NULL,
        Detail nvarchar(400) NULL
    );
    CREATE UNIQUE INDEX IX_Incident_Open ON dbo.Incident(CheckKey) WHERE ResolvedAt IS NULL;
END;
EXEC(N'CREATE OR ALTER PROCEDURE dbo.RecordMonitorCheck
    @CheckKey nvarchar(160),
    @Rule char(3),
    @Succeeded bit,
    @Detail nvarchar(400) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @Rule NOT IN (''M01'',''M02'',''M03'',''M04'',''M05'',''M06'',''M07'',''M09'') OR NULLIF(@CheckKey,N'''') IS NULL
        THROW 51001, N''Invalid monitor check.'', 1;

    DECLARE @now datetime2(3) = SYSUTCDATETIME();
    DECLARE @threshold int = CASE WHEN @Rule=''M01'' THEN 2 ELSE 1 END;
    DECLARE @failures int, @successes int;

    BEGIN TRANSACTION;
    SELECT @failures=Failures, @successes=Successes
    FROM dbo.CheckState WITH (UPDLOCK,HOLDLOCK) WHERE CheckKey=@CheckKey;

    IF @failures IS NULL
    BEGIN
        SET @failures=0;
        SET @successes=0;
        INSERT dbo.CheckState(CheckKey,Failures,Successes) VALUES(@CheckKey,0,0);
    END;

    SET @failures=CASE WHEN @Succeeded=1 THEN 0
                      WHEN @failures<@threshold THEN @failures+1 ELSE @threshold END;
    SET @successes=CASE WHEN @Succeeded=0 THEN 0
                       WHEN @successes<@threshold THEN @successes+1 ELSE @threshold END;

    UPDATE dbo.CheckState SET Failures=@failures, Successes=@successes WHERE CheckKey=@CheckKey;
    INSERT dbo.PollHistory(CheckKey,[Rule],ObservedAt,Succeeded,Detail)
        VALUES(@CheckKey,@Rule,@now,@Succeeded,@Detail);

    IF @Succeeded=0
    BEGIN
        UPDATE dbo.Incident SET LastFailureAt=@now, Detail=@Detail
        WHERE CheckKey=@CheckKey AND ResolvedAt IS NULL;
        IF @@ROWCOUNT=0 AND @failures>=@threshold
            INSERT dbo.Incident(CheckKey,[Rule],OpenedAt,LastFailureAt,Detail)
                VALUES(@CheckKey,@Rule,@now,@now,@Detail);
    END
    ELSE IF @successes>=@threshold
        UPDATE dbo.Incident SET ResolvedAt=@now WHERE CheckKey=@CheckKey AND ResolvedAt IS NULL;

    COMMIT TRANSACTION;
END;');
-- For a pre-created history user, after substituting its database principal:
-- GRANT EXECUTE ON OBJECT::dbo.RecordMonitorCheck TO [AMSResolverHistoryUser];
-- GRANT SELECT ON OBJECT::dbo.PollHistory TO [AMSResolverHistoryUser];
-- GRANT SELECT ON OBJECT::dbo.Incident TO [AMSResolverHistoryUser];
