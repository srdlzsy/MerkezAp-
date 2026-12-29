-- API yayınından önce AuthDb seçiliyken çalıştırın. EF geçişi zaten uygulanmışsa tekrar ekleme yapılmaz.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.terminal_installations', N'U') IS NULL OR OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') IS NULL
    THROW 51000, N'Terminal kurulumlarını içeren AuthDb veritabanını seçin.', 1;

IF COL_LENGTH(N'dbo.terminal_installations', N'storage_measured_at_utc') IS NULL
    THROW 51001, N'Önce terminal depolama geçişini uygulayın.', 1;

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [app_cache_bytes] bigint NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [battery_percent] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [density_dpi] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [diagnostics_measured_at_utc] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [is_charging] bit NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [last_successful_sync_at_utc] datetimeoffset NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [last_update_error_at_utc] datetimeoffset NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [last_update_error_code] nvarchar(32) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [network_type] nvarchar(32) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [oldest_pending_at_utc] datetimeoffset NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [pending_offline_count] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [screen_height_px] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [screen_width_px] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [security_patch] date NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [text_scale] float NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [total_ram_bytes] bigint NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [usable_height_dp] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [usable_width_dp] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [viewport_height_dp] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [viewport_width_dp] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229081433_AddTerminalDiagnostics'
)
BEGIN
    INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261229081433_AddTerminalDiagnostics', N'9.0.20');
END;

COMMIT;
GO
