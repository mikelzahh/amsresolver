-- AMSResolver / amos_ii / mcp_readonly.
-- Выполняет администратор с правом выдачи указанных разрешений.
-- При @Apply = 0 скрипт выводит целевую БД и пользователя и завершает работу.
-- Raw error fields are for diagnostics. Sanitize their text before publishing.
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

    GRANT SELECT ON OBJECT::[web].[Delivery]
        ([DeliveryID], [ChannelID], [CorrelationID], [Created],
         [Processed], [Launched], [Completed], [Confirmed],
         [LastUpdated], [LocalException], [ErrText], [ErrConfirm],
         [Resolved], [ConfirmationResolved], [Hided])
        TO [mcp_readonly];

    GRANT SELECT ON OBJECT::[web].[217_WORKORDER-TOIR-GDP]
        ([DeliveryID], [entityID], [itemID], [id_wo_toir],
         [Completed], [LocalException], [ErrText], [Resolved])
        TO [mcp_readonly];

    GRANT SELECT ON OBJECT::[web].[219_TMCUSED-TOIR-GDP]
        ([DeliveryID], [entityID], [itemID], [id_wo_toir],
         [Completed], [LocalException], [ErrText], [Resolved])
        TO [mcp_readonly];

    GRANT SELECT ON OBJECT::[web].[220_LOGDISCIPLINE-TOIR-GDP]
        ([DeliveryID], [entityID], [itemID], [id_wo_toir],
         [id_document], [guid_document], [Completed], [LocalException],
         [ErrText], [Resolved])
        TO [mcp_readonly];

    GRANT SELECT ON OBJECT::[web].[DeliveryWeAreGo]
        ([WeAreGoID], [Num], [Element], [SenderSystem],
         [ReceiverSystem], [Created], [ErrText])
        TO [mcp_readonly];

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
