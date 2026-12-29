-- API yayınından önce AuthDb seçiliyken çalıştırın. EF geçişi zaten uygulanmışsa tekrar ekleme yapılmaz.
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.terminal_installations', N'U') IS NULL OR OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') IS NULL
    THROW 51000, N'Terminal kurulumlarını içeren AuthDb veritabanını seçin.', 1;

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229071732_AddTerminalStorageMeasurement'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [allocatable_storage_bytes] bigint NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229071732_AddTerminalStorageMeasurement'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [available_storage_bytes] bigint NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229071732_AddTerminalStorageMeasurement'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [storage_measured_at_utc] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229071732_AddTerminalStorageMeasurement'
)
BEGIN
    ALTER TABLE [dbo].[terminal_installations] ADD [total_storage_bytes] bigint NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [dbo].[__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261229071732_AddTerminalStorageMeasurement'
)
BEGIN
    INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261229071732_AddTerminalStorageMeasurement', N'9.0.20');
END;

COMMIT;
GO
