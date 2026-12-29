-- İsteğe bağlı. Kasa satış karşılaştırmasının tarih aralığı için Furpa veritabanında çalıştırılır.
-- Bu üç büyük tabloda önce benzer indeksleri, boş disk ve işlem günlüğü alanını kontrol edin.
-- Bakım saatinde tek tek uygulayın. İşlem sırasında yazma işlemleri bekleyebilir.
-- Aynı gün ve şube ile önce ve sonra mantıksal okumaları ve süreyi karşılaştırın.
IF DB_NAME() <> N'Furpa'
    THROW 51000, N'Önce Furpa veritabanını seçin.', 1;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PosFaturaSatirs')
    AND name = N'IX_Furpa_PosFaturaSatirs_Tarih_Sube_FaturaGuid')
    CREATE INDEX IX_Furpa_PosFaturaSatirs_Tarih_Sube_FaturaGuid
        ON dbo.PosFaturaSatirs(Tarih, Sube, FaturaGuid)
        INCLUDE (NetTutar, KdvTutari) WITH (MAXDOP = 2);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PosFaturaOdemes')
    AND name = N'IX_Furpa_PosFaturaOdemes_Tarih_Sube')
    CREATE INDEX IX_Furpa_PosFaturaOdemes_Tarih_Sube
        ON dbo.PosFaturaOdemes(Tarih, Sube)
        INCLUDE (OdemeTipi, Tutar) WITH (MAXDOP = 2);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.PosFaturas')
    AND name = N'IX_Furpa_PosFaturas_Tarih_Sube')
    CREATE INDEX IX_Furpa_PosFaturas_Tarih_Sube
        ON dbo.PosFaturas(Tarih, Sube)
        INCLUDE (BelgeTuru, Toplam, ToplamKdv) WITH (MAXDOP = 2);
