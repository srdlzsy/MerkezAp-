-- Auth DB üzerinde çalıştırın. Salt okunur, ürünleri veya hata metinlerini döndürmez.
-- Yoğun saatler dışında çalıştırın. Tüm kuyruk satırlarının boyutunu okur.
-- Bu rapor JSON alanının uzunluğunu ölçer. Ayrılmış veri dosyası boyutunu ölçmez.
DECLARE @now datetime2 = SYSUTCDATETIME();

WITH Jobs AS (
    SELECT N'Trendyol' AS QueueName, [status], created_at_utc, completed_at_utc,
           DATALENGTH(payload_json) AS PayloadBytes
    FROM dbo.trendyol_go_batch_follow_up_tasks
    UNION ALL
    SELECT N'Kasa', [status], created_at_utc, completed_at_utc, DATALENGTH(payload_json)
    FROM dbo.trendyol_go_branch_pos_price_sync_tasks
)
SELECT QueueName AS Kuyruk,
       CASE [status]
          WHEN 1 THEN N'Bekleyen'
          WHEN 2 THEN N'İşleniyor'
          WHEN 3 THEN N'Başarılı'
          WHEN 4 THEN N'Başarısız'
          WHEN 5 THEN CASE WHEN QueueName = N'Kasa' THEN N'Yeni pakete devredildi' ELSE N'Kısmi başarı' END
          ELSE N'Diğer'
       END AS Durum,
       COUNT_BIG(*) AS GorevSayisi,
       CAST(SUM(PayloadBytes) / 1048576.0 AS decimal(18, 2)) AS JsonMB,
       MIN(created_at_utc) AS EnEskiKayitUtc,
       MAX(created_at_utc) AS EnYeniKayitUtc,
       COUNT_BIG(CASE WHEN created_at_utc >= DATEADD(day, -1, @now) THEN 1 END) AS Son24SaatteOlusan,
       COUNT_BIG(CASE WHEN completed_at_utc < DATEADD(day, -7, @now) THEN 1 END) AS YediGundenOnceBiten
FROM Jobs
GROUP BY QueueName, [status]
ORDER BY QueueName, [status];
