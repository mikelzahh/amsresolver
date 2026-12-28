-- Run only when the DBA authorizes extra diagnostic reads. Default does not apply grants.
USE [amos_ii];
GO
SET XACT_ABORT ON;
DECLARE @Apply bit = 0;
IF DB_NAME() <> N'amos_ii' OR DATABASE_PRINCIPAL_ID(N'mcp_readonly') IS NULL
    THROW 51001, N'Expected amos_ii and database user mcp_readonly.', 1;
IF @Apply = 0
BEGIN
    SELECT N'No permissions changed.' AS Result;
    RETURN;
END;
BEGIN TRY
    BEGIN TRANSACTION;
    GRANT SELECT ON OBJECT::[web].[Delivery] ([IsResolved]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v217_WORKORDER-TOIR-GDP] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v218_ORDERFORM-TOIR-GDP] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v219_TMCUSED-TOIR-GDP] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v220_LOGDISCIPLINE-TOIR-GDP] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v401_PLAN-TOIR-ASD] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v501_EQUIPMENT-TOIR-ALTAN] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[v502_WORKORDER-TOIR-ALTAN] ([entityID]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[218_ORDERFORM-TOIR-GDP] ([entityID], [DeliveryID], [LocalException], [ErrText], [Resolved]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[401_PLAN-TOIR-ASD] ([entityID], [DeliveryID], [LocalException], [ErrText], [Resolved]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[501_EQUIPMENT-TOIR-ALTAN] ([entityID], [DeliveryID], [LocalException], [ErrText], [Resolved]) TO [mcp_readonly];
    GRANT SELECT ON OBJECT::[web].[502_WORKORDER-TOIR-ALTAN] ([entityID], [DeliveryID], [LocalException], [ErrText], [Resolved]) TO [mcp_readonly];
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
