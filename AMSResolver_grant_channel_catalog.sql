-- amos_ii / mcp_readonly. Default execution does not issue grants.
USE [amos_ii];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;

IF DB_NAME() <> N'amos_ii'
    THROW 50001, N'Ожидается база amos_ii.', 1;

IF DATABASE_PRINCIPAL_ID(N'mcp_readonly') IS NULL
    THROW 50002, N'Пользователь базы mcp_readonly отсутствует.', 1;

IF @Apply = 0
BEGIN
    SELECT DB_NAME() AS database_name, N'mcp_readonly' AS database_user,
           N'Права не изменены. Для применения установите @Apply = 1.' AS result;
    RETURN;
END;

BEGIN TRY
    BEGIN TRANSACTION;

    GRANT SELECT ON OBJECT::[web].[Channel] ([ChannelID])
        TO [mcp_readonly];

    GRANT SELECT ON OBJECT::[web].[ChannelFilter]
        ([ChannelID], [LoadUnload], [ProcessingOrder], [IsDisabled])
        TO [mcp_readonly];

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
