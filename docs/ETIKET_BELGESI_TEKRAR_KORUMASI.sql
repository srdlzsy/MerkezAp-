-- API güncellemesinden önce Furpa veritabanında bir kez çalıştırın.
-- Önceki etiketler değişmez. Ürün satırlarında benzersizlik şartı yoktur.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_NAME() <> N'Furpa'
    THROW 51000, N'Önce Furpa veritabanını seçin.', 1;
IF OBJECT_ID(N'dbo.LabelDocuments', N'U') IS NULL
    THROW 51001, N'Etiket belge tablosu bulunamadı.', 1;
BEGIN TRANSACTION;
IF COL_LENGTH(N'dbo.LabelDocuments', N'ClientRequestId') IS NULL
    ALTER TABLE dbo.LabelDocuments ADD ClientRequestId uniqueidentifier NULL;
IF COL_LENGTH(N'dbo.LabelDocuments', N'RequestHash') IS NULL
    ALTER TABLE dbo.LabelDocuments ADD RequestHash binary(32) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.LabelDocuments')
               AND name = N'UX_LabelDocuments_ClientRequestId')
    EXEC(N'CREATE UNIQUE INDEX UX_LabelDocuments_ClientRequestId
           ON dbo.LabelDocuments(ClientRequestId) WHERE ClientRequestId IS NOT NULL;');
COMMIT TRANSACTION;
