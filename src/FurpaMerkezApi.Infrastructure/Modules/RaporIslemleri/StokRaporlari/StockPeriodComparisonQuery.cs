namespace FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.StokRaporlari;

internal static class StockPeriodComparisonQuery
{
    internal const string Sql = """
        ;WITH Periods AS (
            SELECT 1 AS Period, @startDate AS StartDate, @endDateExclusive AS EndDate
            UNION ALL SELECT 2, @previousStartDate, @previousEndDateExclusive
        ), Sales AS (
            SELECT period.Period, stock.sto_kod, stock.sto_isim, stock.sto_kategori_kodu,
                SUM(CASE WHEN movement.sth_normal_iade=1 THEN -movement.sth_miktar ELSE movement.sth_miktar END) AS Quantity,
                SUM((CASE WHEN movement.sth_normal_iade=1 THEN -1 ELSE 1 END) * COALESCE(movement.sth_tutar,0)) AS Amount
            FROM Periods period
            JOIN dbo.STOK_HAREKETLERI movement WITH (NOLOCK)
                ON movement.sth_tarih>=period.StartDate AND movement.sth_tarih<period.EndDate
            JOIN dbo.STOKLAR stock WITH (NOLOCK) ON stock.sto_kod=movement.sth_stok_kod
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI detail WITH (NOLOCK)
                ON detail.sdp_depo_kod=stock.sto_kod
                AND detail.sdp_depo_no=CASE WHEN movement.sth_tip=0 THEN movement.sth_giris_depo_no ELSE movement.sth_cikis_depo_no END
            WHERE COALESCE(movement.sth_iptal,0)=0 AND movement.sth_cins=1
              AND (@modelCode IS NULL OR stock.sto_model_kodu=@modelCode)
              AND (@search IS NULL OR CHARINDEX(@search,stock.sto_kod)>0 OR CHARINDEX(@search,stock.sto_isim)>0
                   OR EXISTS (SELECT 1 FROM dbo.BARKOD_TANIMLARI b WITH (NOLOCK)
                       WHERE b.bar_stokkodu=stock.sto_kod AND COALESCE(b.bar_iptal,0)=0 AND CHARINDEX(@search,b.bar_kodu)>0))
              AND ((movement.sth_tip=1 AND movement.sth_evraktip IN (1,4))
                   OR (movement.sth_tip=0 AND movement.sth_normal_iade=1))
              AND (@warehouseNo IS NULL OR @warehouseNo=CASE WHEN movement.sth_tip=0 THEN movement.sth_giris_depo_no ELSE movement.sth_cikis_depo_no END)
              AND (@filterType IS NULL
                OR (@filterType='stock' AND stock.sto_kod=@filterValue)
                OR (@filterType='category' AND stock.sto_kategori_kodu LIKE @filterPrefix ESCAPE '~')
                OR (@filterType='producer' AND stock.sto_uretici_kodu=@filterValue)
                OR (@filterType='supplier' AND COALESCE(NULLIF(detail.sdp_sat_cari_kod,''),stock.sto_sat_cari_kod)=@filterValue)
                OR (@filterType='product-manager' AND COALESCE(NULLIF(detail.sdp_UrunSorumlusuKodu,''),stock.sto_urun_sorkod)=@filterValue)
                OR (@filterType='model' AND stock.sto_model_kodu=@filterValue))
            GROUP BY period.Period,stock.sto_kod,stock.sto_isim,stock.sto_kategori_kodu
        ), Grouped AS (
            SELECT sales.*, CASE @groupBy WHEN 'category' THEN LEFT(sto_kategori_kodu,2)
                WHEN 'subcategory' THEN LEFT(sto_kategori_kodu,5) WHEN 'segment' THEN LEFT(sto_kategori_kodu,8)
                WHEN 'subsegment' THEN LEFT(sto_kategori_kodu,11) ELSE sto_kod END AS GroupCode
            FROM Sales sales
        )
        SELECT TOP (@take) COALESCE(g.GroupCode,'') AS StockCode,
            COALESCE(CASE WHEN @groupBy='stock' THEN g.sto_isim ELSE category.ktg_isim END,g.GroupCode,'') AS StockName,
            COALESCE(CASE WHEN @groupBy='stock' THEN barcode.bar_kodu END,'') AS Barcode,
            SUM(CASE WHEN g.Period=1 THEN g.Quantity ELSE 0 END) AS CurrentQuantity,
            SUM(CASE WHEN g.Period=1 THEN g.Amount ELSE 0 END) AS CurrentAmount,
            SUM(CASE WHEN g.Period=2 THEN g.Quantity ELSE 0 END) AS PreviousQuantity,
            SUM(CASE WHEN g.Period=2 THEN g.Amount ELSE 0 END) AS PreviousAmount
        FROM Grouped g
        LEFT JOIN dbo.STOK_KATEGORILERI category WITH (NOLOCK) ON @groupBy<>'stock' AND category.ktg_kod=g.GroupCode
        OUTER APPLY (SELECT TOP (1) b.bar_kodu FROM dbo.BARKOD_TANIMLARI b WITH (NOLOCK)
            WHERE @groupBy='stock' AND b.bar_stokkodu=g.sto_kod AND COALESCE(b.bar_iptal,0)=0
            ORDER BY COALESCE(b.bar_master,0) DESC,b.bar_create_date DESC,b.bar_kodu) barcode
        GROUP BY g.GroupCode,CASE WHEN @groupBy='stock' THEN g.sto_isim ELSE category.ktg_isim END,
            CASE WHEN @groupBy='stock' THEN barcode.bar_kodu END
        ORDER BY CurrentAmount DESC,PreviousAmount DESC,StockCode
        OPTION (RECOMPILE);
        """;
}
