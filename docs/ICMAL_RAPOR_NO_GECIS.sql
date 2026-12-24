-- Run on the Mikro business database used by MikroWriteConnection, BEFORE deploying the new API.
-- Existing ZReportNo values and all monetary/accounting columns remain untouched.
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;

IF OBJECT_ID(N'dbo.Summaries', N'U') IS NULL
    THROW 50001, 'dbo.Summaries bulunamadi. Dogru Mikro is veritabanini secin.', 1;

IF COL_LENGTH(N'dbo.Summaries', N'ReportNo') IS NULL
BEGIN
    ALTER TABLE dbo.Summaries ADD ReportNo nvarchar(40) NULL;
END;

IF NOT EXISTS (
    SELECT 1
    FROM sys.columns AS c
    JOIN sys.types AS t ON t.user_type_id = c.user_type_id
    WHERE c.object_id = OBJECT_ID(N'dbo.Summaries')
      AND c.name = N'ReportNo'
      AND t.name = N'nvarchar'
      AND c.max_length = 80
      AND c.is_nullable = 1
)
    THROW 50002, 'ReportNo sutunu beklenen nvarchar(40) NULL yapisinda degil. Otomatik donusum yapilmadi.', 1;

SELECT DB_NAME() AS DatabaseName, c.name AS ColumnName, t.name AS DataType,
       c.max_length AS MaxBytes, c.is_nullable AS IsNullable
FROM sys.columns AS c
JOIN sys.types AS t ON t.user_type_id = c.user_type_id
WHERE c.object_id = OBJECT_ID(N'dbo.Summaries') AND c.name IN (N'ZReportNo', N'ReportNo');

-- Rollback: deploy the previous API/Angular versions; leave this nullable column in place.
-- Do not drop ReportNo: doing so would discard newly entered report references.
