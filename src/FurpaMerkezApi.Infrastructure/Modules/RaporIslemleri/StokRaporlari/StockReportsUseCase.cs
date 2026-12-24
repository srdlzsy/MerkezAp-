using System.Data;
using System.Data.Common;
using System.Globalization;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.Infrastructure.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.StokRaporlari;

public sealed class StockReportsUseCase(MikroDbContext mikroDbContext) : IStockReportsUseCase
{
    private const int DefaultTake = 100;
    private const int MaxTake = 1000;

    public async Task<StockOnHandReportDto> GetStockOnHandAsync(
        StockOnHandReportRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = Normalize(request);

        const string sql = """
            SET NOCOUNT ON;

            IF OBJECT_ID('tempdb..#StockReportMovementBalance') IS NOT NULL
            BEGIN
                DROP TABLE #StockReportMovementBalance;
            END;

            CREATE TABLE #StockReportMovementBalance (
                StockCode nvarchar(25) NOT NULL PRIMARY KEY
            );

            INSERT INTO #StockReportMovementBalance (StockCode)
            SELECT movement.sth_stok_kod
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            WHERE @onlyWithStock = 1
              AND movement.sth_stok_kod IS NOT NULL
              AND COALESCE(movement.sth_iptal, 0) = 0
              AND movement.sth_tarih <= @reportDate
              AND COALESCE(movement.sth_cins, 0) NOT IN (9, 15)
              AND (
                    (movement.sth_tip = 0 AND movement.sth_giris_depo_no = @warehouseNo)
                    OR (movement.sth_tip = 1 AND movement.sth_cikis_depo_no = @warehouseNo)
                    OR (
                        movement.sth_tip = 2
                        AND movement.sth_giris_depo_no <> movement.sth_cikis_depo_no
                        AND (
                            movement.sth_giris_depo_no = @warehouseNo
                            OR movement.sth_cikis_depo_no = @warehouseNo
                        )
                    )
              )
            GROUP BY movement.sth_stok_kod
            HAVING ABS(ROUND(SUM(CASE
                WHEN movement.sth_tip = 0 THEN COALESCE(movement.sth_miktar, 0)
                WHEN movement.sth_tip = 1 THEN -1 * COALESCE(movement.sth_miktar, 0)
                WHEN movement.sth_tip = 2 AND movement.sth_giris_depo_no = @warehouseNo THEN COALESCE(movement.sth_miktar, 0)
                WHEN movement.sth_tip = 2 AND movement.sth_cikis_depo_no = @warehouseNo THEN -1 * COALESCE(movement.sth_miktar, 0)
                ELSE 0
            END), 8)) > 0.000001
            OPTION (RECOMPILE);

            ;WITH CandidateStocks AS (
                SELECT
                    @warehouseNo AS WarehouseNo,
                    CASE
                        WHEN @warehouseNo IS NULL THEN 'Tum depolar'
                        ELSE COALESCE(warehouse.dep_adi, '')
                    END AS WarehouseName,
                    stock.sto_kod AS StockCode,
                    COALESCE(stock.sto_isim, '') AS StockName,
                    COALESCE(barcode.bar_kodu, '') AS Barcode,
                    COALESCE(stock.sto_birim1_ad, '') AS UnitName,
                    COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''),
                        ''
                    ) AS SupplierCode,
                    COALESCE(supplier.cari_unvan1, '') AS SupplierName,
                    COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''),
                        ''
                    ) AS ProductManagerCode,
                    COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '') AS ProductManagerName,
                    COALESCE(stock.sto_kategori_kodu, '') AS CategoryCode,
                    COALESCE(stock.sto_reyon_kodu, '') AS RayonCode,
                    COALESCE(stock.sto_uretici_kodu, '') AS ProducerCode,
                    COALESCE(stock.sto_model_kodu, '') AS ModelCode,
                    COALESCE(detail.sdp_satisdursun, stock.sto_satis_dursun) AS SalesBlockCode,
                    COALESCE(detail.sdp_sipdursun, stock.sto_siparis_dursun) AS OrderBlockCode,
                    COALESCE(detail.sdp_malkabuldursun, stock.sto_malkabul_dursun) AS GoodsAcceptanceBlockCode,
                    COALESCE(detail.sdp_Pasif_fl, stock.sto_pasif_fl, 0) AS IsPassive
                FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                LEFT JOIN #StockReportMovementBalance AS movementBalance
                    ON movementBalance.StockCode = stock.sto_kod
                LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                    ON detail.sdp_depo_kod = stock.sto_kod
                   AND detail.sdp_depo_no = @warehouseNo
                LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                    ON warehouse.dep_no = @warehouseNo
                OUTER APPLY (
                    SELECT TOP (1) bar.bar_kodu
                    FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                    WHERE bar.bar_stokkodu = stock.sto_kod
                      AND COALESCE(bar.bar_iptal, 0) = 0
                    ORDER BY
                        CASE WHEN COALESCE(bar.bar_master, 0) = 1 THEN 0 ELSE 1 END,
                        CASE WHEN COALESCE(bar.bar_birimpntr, 0) = 1 THEN 0 ELSE 1 END,
                        bar.bar_create_date DESC
                ) AS barcode
                LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                    ON supplier.cari_kod = COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                    )
                LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                    ON personnel.cari_per_kod = COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                    )
                WHERE COALESCE(stock.sto_iptal, 0) = 0
                  AND (
                        @search IS NULL
                        OR stock.sto_kod LIKE @searchLike
                        OR stock.sto_isim LIKE @searchLike
                        OR barcode.bar_kodu LIKE @searchLike
                  )
                  AND (
                        @supplierCode IS NULL
                        OR COALESCE(
                            NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                            NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                        ) = @supplierCode
                        OR EXISTS (
                            SELECT 1
                            FROM dbo.SATINALMA_SARTLARI AS term WITH (NOLOCK)
                            WHERE term.sas_stok_kod = stock.sto_kod
                              AND term.sas_cari_kod = @supplierCode
                              AND COALESCE(term.sas_iptal, 0) = 0
                        )
                  )
                  AND (@categoryCode IS NULL OR stock.sto_kategori_kodu = @categoryCode)
                  AND (@producerCode IS NULL OR stock.sto_uretici_kodu = @producerCode)
                  AND (
                        @productManagerCode IS NULL
                        OR COALESCE(
                            NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                            NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                        ) = @productManagerCode
                  )
                  AND (@modelCode IS NULL OR stock.sto_model_kodu = @modelCode)
                  AND (@onlyWithStock = 0 OR movementBalance.StockCode IS NOT NULL)
            )
            SELECT TOP (@take)
                candidate.WarehouseNo,
                candidate.WarehouseName,
                candidate.StockCode,
                candidate.StockName,
                candidate.Barcode,
                candidate.UnitName,
                quantity.Quantity,
                COALESCE(dbo.fn_StokSatisFiyati(candidate.StockCode, '1', @warehouseNo, '1'), 0) AS SalesPrice,
                candidate.SupplierCode,
                candidate.SupplierName,
                candidate.ProductManagerCode,
                candidate.ProductManagerName,
                candidate.CategoryCode,
                candidate.RayonCode,
                candidate.ProducerCode,
                candidate.ModelCode,
                candidate.SalesBlockCode,
                candidate.OrderBlockCode,
                candidate.GoodsAcceptanceBlockCode,
                candidate.IsPassive
            FROM CandidateStocks AS candidate
            CROSS APPLY (
                SELECT COALESCE(dbo.fn_DepodakiMiktar(candidate.StockCode, @warehouseNo, @reportDate), 0) AS Quantity
            ) AS quantity
            WHERE (@onlyWithStock = 0 OR ABS(quantity.Quantity) > 0.000001)
            ORDER BY
                ABS(quantity.Quantity) DESC,
                candidate.StockName,
                candidate.StockCode
            OPTION (RECOMPILE);

            DROP TABLE #StockReportMovementBalance;
            """;

        var items = await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", normalized.WarehouseNo, DbType.Int32);
                AddParameter(command, "@reportDate", normalized.ReportDate, DbType.DateTime);
                AddParameter(command, "@search", normalized.Search, DbType.String);
                AddParameter(command, "@searchLike", ToLike(normalized.Search), DbType.String);
                AddParameter(command, "@supplierCode", normalized.SupplierCode, DbType.String);
                AddParameter(command, "@categoryCode", normalized.CategoryCode, DbType.String);
                AddParameter(command, "@producerCode", normalized.ProducerCode, DbType.String);
                AddParameter(command, "@productManagerCode", normalized.ProductManagerCode, DbType.String);
                AddParameter(command, "@modelCode", normalized.ModelCode, DbType.String);
                AddParameter(command, "@onlyWithStock", normalized.OnlyWithStock, DbType.Boolean);
                AddParameter(command, "@take", normalized.Take, DbType.Int32);
            },
            ReadStockOnHandItem,
            cancellationToken);

        var warehouseName = items.FirstOrDefault()?.WarehouseName
            ?? await GetWarehouseNameAsync(normalized.WarehouseNo, cancellationToken);

        return new StockOnHandReportDto(
            normalized.WarehouseNo,
            warehouseName,
            normalized.ReportDate,
            items.Count,
            Round(items.Sum(item => item.Quantity)),
            Round(items.Sum(item => item.SalesValue)),
            items);
    }

    public async Task<IReadOnlyCollection<ProductWarehouseStockDto>> GetProductWarehouseStockAsync(
        ProductWarehouseStockRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = Normalize(request);

        const string sql = """
            ;WITH ProductRows AS (
                SELECT TOP (1)
                    stock.sto_kod,
                    stock.sto_isim,
                    stock.sto_birim1_ad,
                    stock.sto_satis_dursun,
                    stock.sto_siparis_dursun,
                    stock.sto_malkabul_dursun,
                    stock.sto_pasif_fl
                FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                WHERE COALESCE(stock.sto_iptal, 0) = 0
                  AND (
                        stock.sto_kod = @stockCodeOrBarcode
                        OR EXISTS (
                            SELECT 1
                            FROM dbo.BARKOD_TANIMLARI AS code WITH (NOLOCK)
                            WHERE code.bar_stokkodu = stock.sto_kod
                              AND code.bar_kodu = @stockCodeOrBarcode
                              AND COALESCE(code.bar_iptal, 0) = 0
                        )
                  )
                ORDER BY
                    CASE WHEN stock.sto_kod = @stockCodeOrBarcode THEN 0 ELSE 1 END,
                    stock.sto_kod
            )
            SELECT TOP (@take)
                warehouse.dep_no AS WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                product.sto_kod AS StockCode,
                COALESCE(product.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                COALESCE(product.sto_birim1_ad, '') AS UnitName,
                quantity.Quantity,
                COALESCE(dbo.fn_StokSatisFiyati(product.sto_kod, '1', warehouse.dep_no, '1'), 0) AS SalesPrice,
                COALESCE(detail.sdp_satisdursun, product.sto_satis_dursun) AS SalesBlockCode,
                COALESCE(detail.sdp_sipdursun, product.sto_siparis_dursun) AS OrderBlockCode,
                COALESCE(detail.sdp_malkabuldursun, product.sto_malkabul_dursun) AS GoodsAcceptanceBlockCode,
                COALESCE(detail.sdp_Pasif_fl, product.sto_pasif_fl, 0) AS IsPassive
            FROM ProductRows AS product
            INNER JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON (@warehouseNo IS NULL OR warehouse.dep_no = @warehouseNo)
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                ON detail.sdp_depo_kod = product.sto_kod
               AND detail.sdp_depo_no = warehouse.dep_no
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = product.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY
                    CASE WHEN COALESCE(bar.bar_master, 0) = 1 THEN 0 ELSE 1 END,
                    CASE WHEN COALESCE(bar.bar_birimpntr, 0) = 1 THEN 0 ELSE 1 END,
                    bar.bar_create_date DESC
            ) AS barcode
            CROSS APPLY (
                SELECT COALESCE(dbo.fn_DepodakiMiktar(product.sto_kod, warehouse.dep_no, @reportDate), 0) AS Quantity
            ) AS quantity
            WHERE COALESCE(warehouse.dep_iptal, 0) = 0
              AND COALESCE(warehouse.dep_envanter_harici_fl, 0) = 0
              AND (@onlyWithStock = 0 OR ABS(quantity.Quantity) > 0.000001)
            ORDER BY
                CASE WHEN ABS(quantity.Quantity) > 0.000001 THEN 0 ELSE 1 END,
                warehouse.dep_no
            OPTION (RECOMPILE);
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", normalized.WarehouseNo, DbType.Int32);
                AddParameter(command, "@reportDate", normalized.ReportDate, DbType.DateTime);
                AddParameter(command, "@stockCodeOrBarcode", normalized.StockCodeOrBarcode, DbType.String);
                AddParameter(command, "@onlyWithStock", normalized.OnlyWithStock, DbType.Boolean);
                AddParameter(command, "@take", normalized.Take, DbType.Int32);
            },
            ReadProductWarehouseStock,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<StockCardDetailDto>> GetStockCardDetailsAsync(
        StockCardDetailRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = Normalize(request);

        const string sql = """
            SELECT TOP (@take)
                @warehouseNo AS WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                COALESCE(stock.sto_birim1_ad, '') AS Unit1Name,
                CASE WHEN COALESCE(stock.sto_birim1_katsayi, 0) = 0 THEN 1 ELSE stock.sto_birim1_katsayi END AS Unit1Multiplier,
                COALESCE(stock.sto_birim2_ad, '') AS Unit2Name,
                CASE WHEN COALESCE(stock.sto_birim2_katsayi, 0) = 0 THEN 1 ELSE stock.sto_birim2_katsayi END AS Unit2Multiplier,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''),
                    ''
                ) AS SupplierCode,
                COALESCE(supplier.cari_unvan1, '') AS SupplierName,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''),
                    ''
                ) AS ProductManagerCode,
                COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '') AS ProductManagerName,
                COALESCE(stock.sto_kategori_kodu, '') AS CategoryCode,
                COALESCE(stock.sto_reyon_kodu, '') AS RayonCode,
                COALESCE(stock.sto_uretici_kodu, '') AS ProducerCode,
                COALESCE(stock.sto_model_kodu, '') AS ModelCode,
                COALESCE(stock.sto_marka_kodu, '') AS BrandCode,
                CASE
                    WHEN @warehouseNo IS NULL THEN 0
                    ELSE COALESCE(dbo.fn_StokSatisFiyati(stock.sto_kod, '1', @warehouseNo, '1'), 0)
                END AS SalesPrice,
                COALESCE(detail.sdp_satisdursun, stock.sto_satis_dursun) AS SalesBlockCode,
                COALESCE(detail.sdp_sipdursun, stock.sto_siparis_dursun) AS OrderBlockCode,
                COALESCE(detail.sdp_malkabuldursun, stock.sto_malkabul_dursun) AS GoodsAcceptanceBlockCode,
                COALESCE(detail.sdp_Pasif_fl, stock.sto_pasif_fl, 0) AS IsPassive,
                COALESCE(stock.sto_iptal, 0) AS IsDeleted
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                ON detail.sdp_depo_kod = stock.sto_kod
               AND detail.sdp_depo_no = @warehouseNo
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON warehouse.dep_no = @warehouseNo
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = stock.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY
                    CASE WHEN COALESCE(bar.bar_master, 0) = 1 THEN 0 ELSE 1 END,
                    CASE WHEN COALESCE(bar.bar_birimpntr, 0) = 1 THEN 0 ELSE 1 END,
                    bar.bar_create_date DESC
            ) AS barcode
            LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                ON supplier.cari_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                )
            LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                ON personnel.cari_per_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                )
            WHERE (@includeDeleted = 1 OR COALESCE(stock.sto_iptal, 0) = 0)
              AND (@barcode IS NULL OR EXISTS (
                    SELECT 1
                    FROM dbo.BARKOD_TANIMLARI AS code WITH (NOLOCK)
                    WHERE code.bar_stokkodu = stock.sto_kod
                      AND code.bar_kodu LIKE @barcodeLike
                      AND COALESCE(code.bar_iptal, 0) = 0
              ))
              AND (@stockCode IS NULL OR stock.sto_kod LIKE @stockCodeLike)
              AND (@stockName IS NULL OR stock.sto_isim LIKE @stockNameLike)
              AND (
                    @supplierCode IS NULL
                    OR COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                    ) = @supplierCode
              )
              AND (
                    @productManagerCode IS NULL
                    OR COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                    ) = @productManagerCode
              )
            ORDER BY stock.sto_isim, stock.sto_kod;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", normalized.WarehouseNo, DbType.Int32);
                AddParameter(command, "@barcode", normalized.Barcode, DbType.String);
                AddParameter(command, "@barcodeLike", ToLike(normalized.Barcode), DbType.String);
                AddParameter(command, "@stockCode", normalized.StockCode, DbType.String);
                AddParameter(command, "@stockCodeLike", ToLike(normalized.StockCode), DbType.String);
                AddParameter(command, "@stockName", normalized.StockName, DbType.String);
                AddParameter(command, "@stockNameLike", ToLike(normalized.StockName), DbType.String);
                AddParameter(command, "@supplierCode", normalized.SupplierCode, DbType.String);
                AddParameter(command, "@productManagerCode", normalized.ProductManagerCode, DbType.String);
                AddParameter(command, "@includeDeleted", false, DbType.Boolean);
                AddParameter(command, "@take", normalized.Take, DbType.Int32);
            },
            ReadStockCardDetail,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<StockCategoryOptionDto>> GetCategoryOptionsAsync(
        StockCategoryOptionRequest request,
        CancellationToken cancellationToken)
    {
        var search = NormalizeOrNull(request.Search);
        var take = NormalizeTake(request.Take);

        const string sql = """
            SELECT TOP (@take)
                LTRIM(RTRIM(COALESCE(stock.sto_kategori_kodu, ''))) AS CategoryCode,
                LTRIM(RTRIM(COALESCE(stock.sto_kategori_kodu, ''))) AS CategoryName,
                COUNT(1) AS ProductCount
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            WHERE NULLIF(LTRIM(RTRIM(COALESCE(stock.sto_kategori_kodu, ''))), '') IS NOT NULL
              AND (
                    @onlyActive = 0
                    OR (
                        COALESCE(stock.sto_iptal, 0) = 0
                        AND COALESCE(stock.sto_pasif_fl, 0) = 0
                    )
              )
              AND (
                    @search IS NULL
                    OR stock.sto_kategori_kodu LIKE @searchLike
              )
            GROUP BY LTRIM(RTRIM(COALESCE(stock.sto_kategori_kodu, '')))
            ORDER BY CategoryCode;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@search", search, DbType.String);
                AddParameter(command, "@searchLike", ToLike(search), DbType.String);
                AddParameter(command, "@onlyActive", request.OnlyActive, DbType.Boolean);
                AddParameter(command, "@take", take, DbType.Int32);
            },
            ReadStockCategoryOption,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<WarehouseMissingStockDto>> GetWarehouseHasBranchMissingAsync(
        WarehouseMissingStockRequest request,
        CancellationToken cancellationToken)
    {
        if (request.SourceWarehouseNo <= 0 || request.TargetWarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.");
        }

        var reportDate = NormalizeReportDate(request.ReportDate);
        var search = NormalizeOrNull(request.Search);
        var modelCode = NormalizeOrNull(request.ModelCode);

        const string sql = """
            SELECT TOP (@take)
                @sourceWarehouseNo AS SourceWarehouseNo,
                COALESCE(sourceWarehouse.dep_adi, '') AS SourceWarehouseName,
                @targetWarehouseNo AS TargetWarehouseNo,
                COALESCE(targetWarehouse.dep_adi, '') AS TargetWarehouseName,
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                COALESCE(stock.sto_birim1_ad, '') AS UnitName,
                sourceQuantity.Quantity AS SourceQuantity,
                targetQuantity.Quantity AS TargetQuantity,
                COALESCE(dbo.fn_StokSatisFiyati(stock.sto_kod, '1', @targetWarehouseNo, '1'), 0) AS SalesPrice,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(targetDetail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''),
                    ''
                ) AS SupplierCode,
                COALESCE(supplier.cari_unvan1, '') AS SupplierName,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(targetDetail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''),
                    ''
                ) AS ProductManagerCode,
                COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '') AS ProductManagerName,
                COALESCE(stock.sto_model_kodu, '') AS ModelCode
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS targetDetail WITH (NOLOCK)
                ON targetDetail.sdp_depo_kod = stock.sto_kod
               AND targetDetail.sdp_depo_no = @targetWarehouseNo
            LEFT JOIN dbo.DEPOLAR AS sourceWarehouse WITH (NOLOCK)
                ON sourceWarehouse.dep_no = @sourceWarehouseNo
            LEFT JOIN dbo.DEPOLAR AS targetWarehouse WITH (NOLOCK)
                ON targetWarehouse.dep_no = @targetWarehouseNo
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = stock.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY COALESCE(bar.bar_master, 0) DESC, bar.bar_create_date DESC
            ) AS barcode
            CROSS APPLY (
                SELECT COALESCE(dbo.fn_DepodakiMiktar(stock.sto_kod, @sourceWarehouseNo, @reportDate), 0) AS Quantity
            ) AS sourceQuantity
            CROSS APPLY (
                SELECT COALESCE(dbo.fn_DepodakiMiktar(stock.sto_kod, @targetWarehouseNo, @reportDate), 0) AS Quantity
            ) AS targetQuantity
            LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                ON supplier.cari_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(targetDetail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                )
            LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                ON personnel.cari_per_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(targetDetail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                )
            WHERE COALESCE(stock.sto_iptal, 0) = 0
              AND sourceQuantity.Quantity > 0
              AND targetQuantity.Quantity <= 0
              AND (@modelCode IS NULL OR stock.sto_model_kodu = @modelCode)
              AND (
                    @search IS NULL
                    OR stock.sto_kod LIKE @searchLike
                    OR stock.sto_isim LIKE @searchLike
                    OR barcode.bar_kodu LIKE @searchLike
              )
            ORDER BY sourceQuantity.Quantity DESC, stock.sto_isim;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@sourceWarehouseNo", request.SourceWarehouseNo, DbType.Int32);
                AddParameter(command, "@targetWarehouseNo", request.TargetWarehouseNo, DbType.Int32);
                AddParameter(command, "@reportDate", reportDate, DbType.DateTime);
                AddParameter(command, "@search", search, DbType.String);
                AddParameter(command, "@searchLike", ToLike(search), DbType.String);
                AddParameter(command, "@modelCode", modelCode, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadWarehouseMissingStock,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<WarehouseZeroStockDto>> GetWarehouseZeroStocksAsync(
        WarehouseZeroStockRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        var reportDate = NormalizeReportDate(request.ReportDate);
        var modelCode = NormalizeOrNull(request.ModelCode);

        const string sql = """
            SELECT TOP (@take)
                @warehouseNo AS WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                COALESCE(stock.sto_birim1_ad, '') AS UnitName,
                quantity.Quantity,
                COALESCE(dbo.fn_StokSatisFiyati(stock.sto_kod, '1', @warehouseNo, '1'), 0) AS SalesPrice,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''),
                    ''
                ) AS SupplierCode,
                COALESCE(supplier.cari_unvan1, '') AS SupplierName,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''),
                    ''
                ) AS ProductManagerCode,
                COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '') AS ProductManagerName,
                COALESCE(stock.sto_model_kodu, '') AS ModelCode
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                ON detail.sdp_depo_kod = stock.sto_kod
               AND detail.sdp_depo_no = @warehouseNo
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON warehouse.dep_no = @warehouseNo
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = stock.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY COALESCE(bar.bar_master, 0) DESC, bar.bar_create_date DESC
            ) AS barcode
            CROSS APPLY (
                SELECT COALESCE(dbo.fn_DepodakiMiktar(stock.sto_kod, @warehouseNo, @reportDate), 0) AS Quantity
            ) AS quantity
            LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                ON supplier.cari_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                )
            LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                ON personnel.cari_per_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                )
            WHERE COALESCE(stock.sto_iptal, 0) = 0
              AND quantity.Quantity <= 0
              AND (@modelCode IS NULL OR stock.sto_model_kodu = @modelCode)
            ORDER BY stock.sto_model_kodu, stock.sto_isim;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@reportDate", reportDate, DbType.DateTime);
                AddParameter(command, "@modelCode", modelCode, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadWarehouseZeroStock,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<StockMovementReportItemDto>> GetStockMovementsAsync(
        StockMovementReportRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var stockCode = NormalizeOrNull(request.StockCode);

        const string sql = """
            SELECT TOP (@take)
                movement.sth_Guid AS MovementGuid,
                movement.sth_tarih AS MovementDate,
                movement.sth_giris_depo_no AS InputWarehouseNo,
                COALESCE(inputWarehouse.dep_adi, '') AS InputWarehouseName,
                movement.sth_cikis_depo_no AS OutputWarehouseNo,
                COALESCE(outputWarehouse.dep_adi, '') AS OutputWarehouseName,
                COALESCE(movement.sth_stok_kod, '') AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(movement.sth_evrakno_seri, '') AS DocumentSerie,
                COALESCE(movement.sth_evrakno_sira, 0) AS DocumentOrderNo,
                COALESCE(movement.sth_belge_no, '') AS DocumentNo,
                COALESCE(movement.sth_tip, 0) AS MovementType,
                COALESCE(movement.sth_cins, 0) AS MovementKind,
                COALESCE(movement.sth_evraktip, 0) AS DocumentType,
                COALESCE(movement.sth_normal_iade, 0) AS NormalReturn,
                COALESCE(movement.sth_miktar, 0) AS Quantity,
                COALESCE(movement.sth_tutar, 0) AS Amount,
                COALESCE(movement.sth_cari_kodu, '') AS CustomerCode,
                COALESCE(movement.sth_aciklama, '') AS Description
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            LEFT JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                ON stock.sto_kod = movement.sth_stok_kod
            LEFT JOIN dbo.DEPOLAR AS inputWarehouse WITH (NOLOCK)
                ON inputWarehouse.dep_no = movement.sth_giris_depo_no
            LEFT JOIN dbo.DEPOLAR AS outputWarehouse WITH (NOLOCK)
                ON outputWarehouse.dep_no = movement.sth_cikis_depo_no
            WHERE COALESCE(movement.sth_iptal, 0) = 0
              AND movement.sth_tarih >= @startDate
              AND movement.sth_tarih < @endDateExclusive
              AND (@warehouseNo IS NULL OR movement.sth_giris_depo_no = @warehouseNo OR movement.sth_cikis_depo_no = @warehouseNo)
              AND (@stockCode IS NULL OR movement.sth_stok_kod = @stockCode)
            ORDER BY movement.sth_tarih DESC, movement.sth_create_date DESC;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@stockCode", stockCode, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadStockMovement,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<MovementInOutComparisonDto>> GetInOutComparisonAsync(
        MovementInOutComparisonRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var filterType = NormalizeFilterType(request.FilterType);
        var filterValue = NormalizeOrNull(request.FilterValue);
        ValidateFilterPair(filterType, filterValue);

        const string sql = """
            ;WITH FilteredStock AS (
                SELECT
                    stock.sto_kod,
                    stock.sto_isim,
                    stock.sto_kategori_kodu,
                    stock.sto_uretici_kodu,
                    COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''),
                        ''
                    ) AS SupplierCode,
                    COALESCE(
                        NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                        NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''),
                        ''
                    ) AS ProductManagerCode
                FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                    ON detail.sdp_depo_kod = stock.sto_kod
                   AND detail.sdp_depo_no = @warehouseNo
                WHERE COALESCE(stock.sto_iptal, 0) = 0
                  AND (
                        @filterType IS NULL
                        OR (@filterType = 'stock' AND stock.sto_kod = @filterValue)
                        OR (@filterType = 'category' AND stock.sto_kategori_kodu = @filterValue)
                        OR (@filterType = 'producer' AND stock.sto_uretici_kodu = @filterValue)
                        OR (@filterType = 'supplier' AND COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')) = @filterValue)
                        OR (@filterType = 'product-manager' AND COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')) = @filterValue)
                        OR (@filterType = 'model' AND stock.sto_model_kodu = @filterValue)
                  )
            ),
            MovementRows AS (
                SELECT
                    movement.sth_stok_kod AS StockCode,
                    CASE
                        WHEN movement.sth_tip = 0 AND movement.sth_cins = 0 AND COALESCE(movement.sth_normal_iade, 0) = 0 THEN 'purchase'
                        WHEN movement.sth_tip = 1 AND movement.sth_cins = 1 AND COALESCE(movement.sth_normal_iade, 0) = 0 THEN 'sale'
                        WHEN COALESCE(movement.sth_normal_iade, 0) = 1 THEN 'return'
                        ELSE 'other'
                    END AS Kind,
                    COALESCE(movement.sth_miktar, 0) AS Quantity,
                    COALESCE(movement.sth_tutar, 0) AS Amount
                FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
                INNER JOIN FilteredStock AS stock ON stock.sto_kod = movement.sth_stok_kod
                WHERE COALESCE(movement.sth_iptal, 0) = 0
                  AND movement.sth_tarih >= @startDate
                  AND movement.sth_tarih < @endDateExclusive
                  AND (@warehouseNo IS NULL OR movement.sth_giris_depo_no = @warehouseNo OR movement.sth_cikis_depo_no = @warehouseNo)
            )
            SELECT TOP (@take)
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                stock.SupplierCode,
                COALESCE(supplier.cari_unvan1, '') AS SupplierName,
                COALESCE(stock.sto_kategori_kodu, '') AS CategoryCode,
                COALESCE(stock.sto_uretici_kodu, '') AS ProducerCode,
                stock.ProductManagerCode,
                COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '') AS ProductManagerName,
                SUM(CASE WHEN rows.Kind = 'purchase' THEN rows.Quantity ELSE 0 END) AS PurchaseQuantity,
                SUM(CASE WHEN rows.Kind = 'purchase' THEN rows.Amount ELSE 0 END) AS PurchaseAmount,
                SUM(CASE WHEN rows.Kind = 'sale' THEN rows.Quantity ELSE 0 END) AS SalesQuantity,
                SUM(CASE WHEN rows.Kind = 'sale' THEN rows.Amount ELSE 0 END) AS SalesAmount,
                SUM(CASE WHEN rows.Kind = 'return' THEN rows.Quantity ELSE 0 END) AS ReturnQuantity,
                SUM(CASE WHEN rows.Kind = 'return' THEN rows.Amount ELSE 0 END) AS ReturnAmount
            FROM FilteredStock AS stock
            LEFT JOIN MovementRows AS rows ON rows.StockCode = stock.sto_kod
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = stock.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY COALESCE(bar.bar_master, 0) DESC, bar.bar_create_date DESC
            ) AS barcode
            LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                ON supplier.cari_kod = stock.SupplierCode
            LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                ON personnel.cari_per_kod = stock.ProductManagerCode
            GROUP BY
                stock.sto_kod,
                stock.sto_isim,
                barcode.bar_kodu,
                stock.SupplierCode,
                supplier.cari_unvan1,
                stock.sto_kategori_kodu,
                stock.sto_uretici_kodu,
                stock.ProductManagerCode,
                personnel.cari_per_adi,
                personnel.cari_per_soyadi
            HAVING
                SUM(CASE WHEN rows.Kind IN ('purchase', 'sale', 'return') THEN ABS(rows.Quantity) ELSE 0 END) > 0
            ORDER BY SalesAmount DESC, PurchaseAmount DESC, stock.sto_isim;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@filterType", filterType, DbType.String);
                AddParameter(command, "@filterValue", filterValue, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadInOutComparison,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<BranchSalesReportItemDto>> GetBranchSalesAsync(
        BranchSalesReportRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var filterType = NormalizeFilterType(request.FilterType);
        var filterValue = NormalizeOrNull(request.FilterValue);
        ValidateFilterPair(filterType, filterValue);

        const string sql = """
            SELECT TOP (@take)
                movement.sth_cikis_depo_no AS WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                COALESCE(movement.sth_stok_kod, '') AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                SUM(COALESCE(movement.sth_miktar, 0)) AS Quantity,
                SUM(COALESCE(movement.sth_tutar, 0)) AS Amount,
                SUM(COALESCE(movement.sth_vergi, 0)) AS TaxAmount,
                COALESCE(dbo.fn_DepodakiMiktar(movement.sth_stok_kod, movement.sth_cikis_depo_no, CONVERT(date, GETDATE())), 0) AS CurrentStock
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                ON stock.sto_kod = movement.sth_stok_kod
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                ON detail.sdp_depo_kod = stock.sto_kod
               AND detail.sdp_depo_no = movement.sth_cikis_depo_no
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON warehouse.dep_no = movement.sth_cikis_depo_no
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = stock.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY COALESCE(bar.bar_master, 0) DESC, bar.bar_create_date DESC
            ) AS barcode
            WHERE COALESCE(movement.sth_iptal, 0) = 0
              AND movement.sth_tarih >= @startDate
              AND movement.sth_tarih < @endDateExclusive
              AND movement.sth_tip = 1
              AND movement.sth_cins = 1
              AND COALESCE(movement.sth_normal_iade, 0) = 0
              AND movement.sth_evraktip IN (1, 4)
              AND (@warehouseNo IS NULL OR movement.sth_cikis_depo_no = @warehouseNo)
              AND (
                    @filterType IS NULL
                    OR (@filterType = 'stock' AND stock.sto_kod = @filterValue)
                    OR (@filterType = 'category' AND stock.sto_kategori_kodu = @filterValue)
                    OR (@filterType = 'producer' AND stock.sto_uretici_kodu = @filterValue)
                    OR (@filterType = 'supplier' AND COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')) = @filterValue)
                    OR (@filterType = 'product-manager' AND COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')) = @filterValue)
                    OR (@filterType = 'model' AND stock.sto_model_kodu = @filterValue)
              )
            GROUP BY
                movement.sth_cikis_depo_no,
                warehouse.dep_adi,
                movement.sth_stok_kod,
                stock.sto_isim,
                barcode.bar_kodu
            ORDER BY Amount DESC, Quantity DESC;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@filterType", filterType, DbType.String);
                AddParameter(command, "@filterValue", filterValue, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadBranchSales,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<YearSalesComparisonItemDto>> GetYearSalesComparisonAsync(
        YearSalesComparisonRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        if (request.PreviousStartDate.HasValue != request.PreviousEndDate.HasValue)
            throw new ArgumentException("Both comparison dates must be provided.");
        var (previousStartDate, previousEndDateExclusive) = NormalizeDateRange(
            request.PreviousStartDate ?? startDate.AddYears(-1),
            request.PreviousEndDate ?? request.EndDate.Date.AddYears(-1));
        var groupBy = NormalizeLookupKey(request.GroupBy) ?? "stock";
        if (groupBy is not ("stock" or "category" or "subcategory" or "segment" or "subsegment"))
            throw new ArgumentException("Unsupported comparison grouping.");
        var filterType = NormalizeFilterType(request.FilterType);
        var filterValue = NormalizeOrNull(request.FilterValue);
        ValidateFilterPair(filterType, filterValue);

        return await ExecuteReaderAsync(
            StockPeriodComparisonQuery.Sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@previousStartDate", previousStartDate, DbType.DateTime);
                AddParameter(command, "@previousEndDateExclusive", previousEndDateExclusive, DbType.DateTime);
                AddParameter(command, "@filterType", filterType, DbType.String);
                AddParameter(command, "@filterValue", filterValue, DbType.String);
                AddParameter(command, "@groupBy", groupBy, DbType.String);
                AddParameter(command, "@filterPrefix", ToLiteralPrefixPattern(filterValue), DbType.String);
                AddParameter(command, "@search", NormalizeOrNull(request.Search), DbType.String);
                AddParameter(command, "@modelCode", NormalizeOrNull(request.ModelCode), DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadYearSalesComparison,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<ReturnBranchReportItemDto>> GetReturnBranchesAsync(
        ReturnBranchReportRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var stockCode = NormalizeOrNull(request.StockCode)
            ?? throw new ArgumentException("Stock code is required.", nameof(request.StockCode));

        const string sql = """
            SELECT TOP (@take)
                COALESCE(movement.sth_giris_depo_no, movement.sth_cikis_depo_no, 0) AS WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                COALESCE(movement.sth_stok_kod, '') AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                movement.sth_tarih AS ReturnDate,
                COALESCE(movement.sth_evrakno_seri, '') AS DocumentSerie,
                COALESCE(movement.sth_evrakno_sira, 0) AS DocumentOrderNo,
                COALESCE(movement.sth_belge_no, '') AS DocumentNo,
                COALESCE(movement.sth_miktar, 0) AS Quantity,
                COALESCE(movement.sth_tutar, 0) AS Amount,
                COALESCE(movement.sth_cari_kodu, '') AS CustomerCode
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            LEFT JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                ON stock.sto_kod = movement.sth_stok_kod
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON warehouse.dep_no = COALESCE(movement.sth_giris_depo_no, movement.sth_cikis_depo_no)
            WHERE COALESCE(movement.sth_iptal, 0) = 0
              AND movement.sth_tarih >= @startDate
              AND movement.sth_tarih < @endDateExclusive
              AND movement.sth_stok_kod = @stockCode
              AND COALESCE(movement.sth_normal_iade, 0) = 1
              AND (@warehouseNo IS NULL OR movement.sth_giris_depo_no = @warehouseNo OR movement.sth_cikis_depo_no = @warehouseNo)
            ORDER BY movement.sth_tarih DESC, movement.sth_create_date DESC;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@stockCode", stockCode, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadReturnBranch,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<NotSoldProductReportItemDto>> GetNotSoldProductsAsync(
        NotSoldProductReportRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var productManagerCode = NormalizeOrNull(request.ProductManagerCode);

        const string sql = """
            SET NOCOUNT ON;

            IF OBJECT_ID('tempdb..#NotSoldCandidates') IS NOT NULL
            BEGIN
                DROP TABLE #NotSoldCandidates;
            END;

            CREATE TABLE #NotSoldCandidates (
                WarehouseNo int NULL,
                WarehouseName nvarchar(255) NOT NULL,
                StockCode nvarchar(25) NOT NULL PRIMARY KEY,
                StockName nvarchar(255) NOT NULL,
                Barcode nvarchar(50) NOT NULL,
                SupplierCode nvarchar(25) NOT NULL,
                SupplierName nvarchar(255) NOT NULL,
                ProductManagerCode nvarchar(25) NOT NULL,
                ProductManagerName nvarchar(255) NOT NULL,
                LastSaleDate datetime NULL
            );

            ;WITH SalesSummary AS (
                SELECT
                    sale.sth_stok_kod AS StockCode,
                    MAX(sale.sth_tarih) AS LastSaleDate,
                    MAX(CASE
                        WHEN sale.sth_tarih >= @startDate
                         AND sale.sth_tarih < @endDateExclusive THEN 1
                        ELSE 0
                    END) AS HasSaleInRange
                FROM dbo.STOK_HAREKETLERI AS sale WITH (NOLOCK)
                WHERE sale.sth_stok_kod IS NOT NULL
                  AND COALESCE(sale.sth_iptal, 0) = 0
                  AND sale.sth_tip = 1
                  AND sale.sth_cins = 1
                  AND COALESCE(sale.sth_normal_iade, 0) = 0
                  AND sale.sth_evraktip IN (1, 4)
                  AND (@warehouseNo IS NULL OR sale.sth_cikis_depo_no = @warehouseNo)
                GROUP BY sale.sth_stok_kod
            )
            INSERT INTO #NotSoldCandidates (
                WarehouseNo,
                WarehouseName,
                StockCode,
                StockName,
                Barcode,
                SupplierCode,
                SupplierName,
                ProductManagerCode,
                ProductManagerName,
                LastSaleDate
            )
            SELECT TOP (@take)
                @warehouseNo AS WarehouseNo,
                CASE
                    WHEN @warehouseNo IS NULL THEN 'Tum depolar'
                    ELSE COALESCE(warehouse.dep_adi, '')
                END AS WarehouseName,
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(barcode.bar_kodu, '') AS Barcode,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''),
                    ''
                ) AS SupplierCode,
                COALESCE(supplier.cari_unvan1, '') AS SupplierName,
                COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''),
                    ''
                ) AS ProductManagerCode,
                COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '') AS ProductManagerName,
                sales.LastSaleDate
            FROM dbo.STOKLAR AS stock WITH (NOLOCK)
            LEFT JOIN SalesSummary AS sales
                ON sales.StockCode = stock.sto_kod
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                ON detail.sdp_depo_kod = stock.sto_kod
               AND detail.sdp_depo_no = @warehouseNo
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON warehouse.dep_no = @warehouseNo
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = stock.sto_kod
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY COALESCE(bar.bar_master, 0) DESC, bar.bar_create_date DESC
            ) AS barcode
            LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                ON supplier.cari_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')
                )
            LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                ON personnel.cari_per_kod = COALESCE(
                    NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''),
                    NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')
                )
            WHERE COALESCE(stock.sto_iptal, 0) = 0
              AND COALESCE(stock.sto_pasif_fl, 0) = 0
              AND (@includeDls = 1 OR (stock.sto_isim NOT LIKE 'DLS%' AND stock.sto_isim NOT LIKE 'SRF%'))
              AND (
                    @productManagerCode IS NULL
                    OR COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')) = @productManagerCode
              )
              AND COALESCE(sales.HasSaleInRange, 0) = 0
            ORDER BY sales.LastSaleDate DESC, stock.sto_isim
            OPTION (RECOMPILE);

            IF @warehouseNo IS NULL
            BEGIN
                ;WITH ActiveWarehouses AS (
                    SELECT warehouse.dep_no AS WarehouseNo
                    FROM dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                    WHERE warehouse.dep_no IS NOT NULL
                      AND COALESCE(warehouse.dep_iptal, 0) = 0
                      AND COALESCE(warehouse.dep_envanter_harici_fl, 0) = 0
                ),
                AllWarehouseMovementStock AS (
                    SELECT
                        movement.sth_stok_kod AS StockCode,
                        ROUND(SUM(CASE
                            WHEN movement.sth_tip = 0 AND inputWarehouse.WarehouseNo IS NOT NULL THEN COALESCE(movement.sth_miktar, 0)
                            WHEN movement.sth_tip = 1 AND outputWarehouse.WarehouseNo IS NOT NULL THEN -1 * COALESCE(movement.sth_miktar, 0)
                            WHEN movement.sth_tip = 2 THEN
                                (CASE WHEN inputWarehouse.WarehouseNo IS NOT NULL THEN COALESCE(movement.sth_miktar, 0) ELSE 0 END)
                                - (CASE WHEN outputWarehouse.WarehouseNo IS NOT NULL THEN COALESCE(movement.sth_miktar, 0) ELSE 0 END)
                            ELSE 0
                        END), 8) AS CurrentStock
                    FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
                    INNER JOIN #NotSoldCandidates AS candidate
                        ON candidate.StockCode = movement.sth_stok_kod
                    LEFT JOIN ActiveWarehouses AS inputWarehouse
                        ON inputWarehouse.WarehouseNo = movement.sth_giris_depo_no
                    LEFT JOIN ActiveWarehouses AS outputWarehouse
                        ON outputWarehouse.WarehouseNo = movement.sth_cikis_depo_no
                    WHERE COALESCE(movement.sth_iptal, 0) = 0
                      AND movement.sth_tarih <= CONVERT(date, GETDATE())
                      AND COALESCE(movement.sth_cins, 0) NOT IN (9, 15)
                      AND (
                            (movement.sth_tip = 0 AND inputWarehouse.WarehouseNo IS NOT NULL)
                            OR (movement.sth_tip = 1 AND outputWarehouse.WarehouseNo IS NOT NULL)
                            OR (
                                movement.sth_tip = 2
                                AND movement.sth_giris_depo_no <> movement.sth_cikis_depo_no
                                AND (
                                    inputWarehouse.WarehouseNo IS NOT NULL
                                    OR outputWarehouse.WarehouseNo IS NOT NULL
                                )
                            )
                      )
                    GROUP BY movement.sth_stok_kod
                )
                SELECT
                    candidate.WarehouseNo,
                    candidate.WarehouseName,
                    candidate.StockCode,
                    candidate.StockName,
                    candidate.Barcode,
                    candidate.SupplierCode,
                    candidate.SupplierName,
                    candidate.ProductManagerCode,
                    candidate.ProductManagerName,
                    COALESCE(allWarehouseStock.CurrentStock, 0) AS CurrentStock,
                    candidate.LastSaleDate
                FROM #NotSoldCandidates AS candidate
                LEFT JOIN AllWarehouseMovementStock AS allWarehouseStock
                    ON allWarehouseStock.StockCode = candidate.StockCode
                ORDER BY candidate.LastSaleDate DESC, candidate.StockName
                OPTION (RECOMPILE);
            END
            ELSE
            BEGIN
                SELECT
                    candidate.WarehouseNo,
                    candidate.WarehouseName,
                    candidate.StockCode,
                    candidate.StockName,
                    candidate.Barcode,
                    candidate.SupplierCode,
                    candidate.SupplierName,
                    candidate.ProductManagerCode,
                    candidate.ProductManagerName,
                    COALESCE(singleWarehouseStock.CurrentStock, 0) AS CurrentStock,
                    candidate.LastSaleDate
                FROM #NotSoldCandidates AS candidate
                CROSS APPLY (
                    SELECT COALESCE(dbo.fn_DepodakiMiktar(candidate.StockCode, @warehouseNo, CONVERT(date, GETDATE())), 0) AS CurrentStock
                ) AS singleWarehouseStock
                ORDER BY candidate.LastSaleDate DESC, candidate.StockName
                OPTION (RECOMPILE);
            END;

            DROP TABLE #NotSoldCandidates;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@productManagerCode", productManagerCode, DbType.String);
                AddParameter(command, "@includeDls", request.IncludeDls, DbType.Boolean);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadNotSoldProduct,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CategorySalesAnalysisItemDto>> GetCategorySalesAnalysisAsync(
        CategorySalesAnalysisRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var categoryCode = NormalizeOrNull(request.CategoryCode);
        if (categoryCode is null)
        {
            throw new ArgumentException("Category code is required.", nameof(request.CategoryCode));
        }

        const string sql = """
            SELECT TOP (@take)
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(stock.sto_kategori_kodu, '') AS CategoryCode,
                COALESCE(category.ktg_isim, '') AS CategoryName,
                COALESCE(stock.sto_marka_kodu, '') AS SupplierCode,
                COALESCE(stock.sto_uretici_kodu, '') AS ManufacturerCode,
                COALESCE(manufacturer.urt_ismi, stock.sto_uretici_kodu, '') AS ManufacturerName,
                SUM(CASE WHEN COALESCE(movement.sth_normal_iade, 0) = 1 THEN -COALESCE(movement.sth_miktar, 0) ELSE COALESCE(movement.sth_miktar, 0) END) AS Quantity,
                SUM((CASE WHEN COALESCE(movement.sth_normal_iade, 0) = 1 THEN -1 ELSE 1 END) *
                    (COALESCE(movement.sth_tutar, 0) + COALESCE(movement.sth_vergi, 0)
                     - COALESCE(movement.sth_iskonto1, 0) - COALESCE(movement.sth_iskonto2, 0)
                     - COALESCE(movement.sth_iskonto3, 0) - COALESCE(movement.sth_iskonto4, 0)
                     - COALESCE(movement.sth_iskonto5, 0) - COALESCE(movement.sth_iskonto6, 0))) AS TotalAmount
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK) ON stock.sto_kod = movement.sth_stok_kod
            LEFT JOIN dbo.STOK_KATEGORILERI AS category WITH (NOLOCK) ON category.ktg_kod = stock.sto_kategori_kodu
            LEFT JOIN dbo.STOK_URETICILERI AS manufacturer WITH (NOLOCK) ON manufacturer.urt_kod = stock.sto_uretici_kodu
            WHERE COALESCE(movement.sth_iptal, 0) = 0
              AND movement.sth_tarih >= @startDate AND movement.sth_tarih < @endDateExclusive
              AND movement.sth_cins = 1
              AND (movement.sth_tip = 1 OR (movement.sth_tip = 0 AND movement.sth_normal_iade = 1))
              AND (@warehouseNo IS NULL OR @warehouseNo = CASE WHEN movement.sth_tip = 0
                    THEN movement.sth_giris_depo_no ELSE movement.sth_cikis_depo_no END)
              AND stock.sto_kategori_kodu LIKE @categoryCode ESCAPE '~'
              AND (@modelCode IS NULL OR stock.sto_model_kodu = @modelCode)
              AND (@search IS NULL OR CHARINDEX(@search,stock.sto_kod)>0 OR CHARINDEX(@search,stock.sto_isim)>0
                   OR EXISTS (SELECT 1 FROM dbo.BARKOD_TANIMLARI b WITH (NOLOCK)
                       WHERE b.bar_stokkodu=stock.sto_kod AND COALESCE(b.bar_iptal,0)=0 AND CHARINDEX(@search,b.bar_kodu)>0))
            GROUP BY stock.sto_kod, stock.sto_isim, stock.sto_kategori_kodu, category.ktg_isim,
                     stock.sto_marka_kodu, stock.sto_uretici_kodu, manufacturer.urt_ismi
            ORDER BY ManufacturerName, StockName
            OPTION (RECOMPILE);
            """;

        return await ExecuteReaderAsync(sql, command =>
        {
            AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
            AddParameter(command, "@startDate", startDate, DbType.DateTime);
            AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
            AddParameter(command, "@categoryCode", ToLiteralPrefixPattern(categoryCode), DbType.String);
            AddParameter(command, "@search", NormalizeOrNull(request.Search), DbType.String);
            AddParameter(command, "@modelCode", NormalizeOrNull(request.ModelCode), DbType.String);
            AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
        }, ReadCategorySalesAnalysis, cancellationToken);
    }

    public async Task<IReadOnlyCollection<BranchPriceDifferenceItemDto>> GetBranchPriceDifferencesAsync(
        BranchPriceDifferenceRequest request,
        CancellationToken cancellationToken)
    {
        var search = ToLike(NormalizeOrNull(request.Search));
        const string sql = """
            ;WITH Prices AS (
                SELECT p.*,ROW_NUMBER() OVER (
                    PARTITION BY p.sfiyat_stokkod,p.sfiyat_deposirano,COALESCE(p.sfiyat_listesirano,0),
                        COALESCE(p.sfiyat_birim_pntr,1),COALESCE(p.sfiyat_odemeplan,0),COALESCE(p.sfiyat_doviz,0)
                    ORDER BY COALESCE(p.sfiyat_lastup_date,p.sfiyat_create_date) DESC,p.sfiyat_Guid DESC) AS RowNo
                FROM dbo.STOK_SATIS_FIYAT_LISTELERI p WITH (NOLOCK)
                WHERE p.sfiyat_deposirano=0 OR (p.sfiyat_deposirano BETWEEN 100 AND 300
                    AND (@warehouseNo IS NULL OR p.sfiyat_deposirano=@warehouseNo))
            )
            SELECT TOP (@take)
                branchPrice.sfiyat_deposirano AS WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                stock.sto_kod AS StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(branchPrice.sfiyat_fiyati, 0) AS BranchPrice,
                COALESCE(mainPrice.sfiyat_fiyati, 0) AS MainWarehousePrice,
                COALESCE(branchPrice.sfiyat_listesirano,0) AS PriceListNo,
                COALESCE(branchPrice.sfiyat_birim_pntr,1) AS UnitPointer,
                COALESCE(branchPrice.sfiyat_odemeplan,0) AS PaymentPlanNo,
                COALESCE(branchPrice.sfiyat_doviz,0) AS CurrencyNo
            FROM Prices AS branchPrice
            INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK) ON stock.sto_kod = branchPrice.sfiyat_stokkod
            INNER JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK) ON warehouse.dep_no = branchPrice.sfiyat_deposirano
            INNER JOIN Prices AS mainPrice
                ON mainPrice.sfiyat_stokkod = branchPrice.sfiyat_stokkod
               AND mainPrice.sfiyat_deposirano = 0
               AND COALESCE(mainPrice.sfiyat_listesirano, 0) = COALESCE(branchPrice.sfiyat_listesirano, 0)
               AND COALESCE(mainPrice.sfiyat_birim_pntr, 1) = COALESCE(branchPrice.sfiyat_birim_pntr, 1)
               AND COALESCE(mainPrice.sfiyat_odemeplan, 0) = COALESCE(branchPrice.sfiyat_odemeplan, 0)
               AND COALESCE(mainPrice.sfiyat_doviz, 0) = COALESCE(branchPrice.sfiyat_doviz, 0)
               AND COALESCE(mainPrice.sfiyat_iptal, 0) = 0 AND mainPrice.RowNo=1
            WHERE COALESCE(branchPrice.sfiyat_iptal, 0) = 0 AND branchPrice.RowNo=1
              AND branchPrice.sfiyat_deposirano BETWEEN 100 AND 300
              AND (@warehouseNo IS NULL OR branchPrice.sfiyat_deposirano = @warehouseNo)
              AND (@search IS NULL OR stock.sto_kod LIKE @search OR stock.sto_isim LIKE @search)
              AND ROUND(COALESCE(branchPrice.sfiyat_fiyati, 0), 2) <> ROUND(COALESCE(mainPrice.sfiyat_fiyati, 0), 2)
            ORDER BY ABS(COALESCE(branchPrice.sfiyat_fiyati, 0) - COALESCE(mainPrice.sfiyat_fiyati, 0)) DESC,
                     stock.sto_kod, branchPrice.sfiyat_deposirano
            OPTION (RECOMPILE);
            """;

        return await ExecuteReaderAsync(sql, command =>
        {
            AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
            AddParameter(command, "@search", search, DbType.String);
            AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
        }, ReadBranchPriceDifference, cancellationToken);
    }

    public async Task<IReadOnlyCollection<ManufacturerSeasonalSalesItemDto>> GetManufacturerSeasonalSalesAsync(
        ManufacturerSeasonalSalesRequest request,
        CancellationToken cancellationToken)
    {
        if (request.PastYear is < 2000 or > 2100 || request.PresentYear is < 2000 or > 2100 || request.PastYear == request.PresentYear)
        {
            throw new ArgumentException("Comparison years must be different and between 2000 and 2100.");
        }

        var manufacturerCode = NormalizeOrNull(request.ManufacturerCode);
        if (manufacturerCode is null)
        {
            throw new ArgumentException("Manufacturer code is required.", nameof(request.ManufacturerCode));
        }
        const string sql = """
            ;WITH ProductRows AS (
                SELECT TOP (@take)
                    stock.sto_kod AS StockCode,
                    COALESCE(stock.sto_isim, '') AS StockName,
                    COALESCE(stock.sto_uretici_kodu, '') AS ManufacturerCode,
                    COALESCE(manufacturer.urt_ismi, stock.sto_uretici_kodu, '') AS ManufacturerName
                FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
                INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK) ON stock.sto_kod = movement.sth_stok_kod
                LEFT JOIN dbo.STOK_URETICILERI AS manufacturer WITH (NOLOCK) ON manufacturer.urt_kod = stock.sto_uretici_kodu
                WHERE COALESCE(movement.sth_iptal, 0) = 0 AND movement.sth_tip = 1 AND movement.sth_cins = 1
                  AND YEAR(movement.sth_tarih) IN (@pastYear, @presentYear)
                  AND (@warehouseNo IS NULL OR movement.sth_cikis_depo_no = @warehouseNo)
                  AND (@manufacturerCode IS NULL OR stock.sto_uretici_kodu = @manufacturerCode)
                GROUP BY stock.sto_kod, stock.sto_isim, stock.sto_uretici_kodu, manufacturer.urt_ismi
                ORDER BY stock.sto_isim
            ), Months AS (
                SELECT month.MonthNo, month.MonthName
                FROM (VALUES (1,N'Ocak'),(2,N'Subat'),(3,N'Mart'),(4,N'Nisan'),(5,N'Mayis'),(6,N'Haziran'),
                             (7,N'Temmuz'),(8,N'Agustos'),(9,N'Eylul'),(10,N'Ekim'),(11,N'Kasim'),(12,N'Aralik')) month(MonthNo, MonthName)
            ), Sales AS (
                SELECT movement.sth_stok_kod AS StockCode, YEAR(movement.sth_tarih) AS SalesYear,
                       MONTH(movement.sth_tarih) AS SalesMonth,
                       SUM((CASE WHEN COALESCE(movement.sth_normal_iade, 0) = 1 THEN -1 ELSE 1 END) *
                           (COALESCE(movement.sth_tutar, 0) - COALESCE(movement.sth_iskonto1, 0) - COALESCE(movement.sth_iskonto2, 0)
                            - COALESCE(movement.sth_iskonto3, 0) - COALESCE(movement.sth_iskonto4, 0)
                            - COALESCE(movement.sth_iskonto5, 0) - COALESCE(movement.sth_iskonto6, 0))) AS Amount
                FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
                INNER JOIN ProductRows AS product ON product.StockCode = movement.sth_stok_kod
                WHERE COALESCE(movement.sth_iptal, 0) = 0 AND movement.sth_tip = 1 AND movement.sth_cins = 1
                  AND YEAR(movement.sth_tarih) IN (@pastYear, @presentYear)
                  AND (@warehouseNo IS NULL OR movement.sth_cikis_depo_no = @warehouseNo)
                GROUP BY movement.sth_stok_kod, YEAR(movement.sth_tarih), MONTH(movement.sth_tarih)
            )
            SELECT product.StockCode, product.StockName, product.ManufacturerCode, product.ManufacturerName,
                   month.MonthNo AS [Month], month.MonthName,
                   COALESCE(past.Amount, 0) AS PastAmount, COALESCE(present.Amount, 0) AS PresentAmount
            FROM ProductRows AS product CROSS JOIN Months AS month
            LEFT JOIN Sales AS past ON past.StockCode = product.StockCode AND past.SalesYear = @pastYear AND past.SalesMonth = month.MonthNo
            LEFT JOIN Sales AS present ON present.StockCode = product.StockCode AND present.SalesYear = @presentYear AND present.SalesMonth = month.MonthNo
            WHERE COALESCE(past.Amount, 0) <> 0 OR COALESCE(present.Amount, 0) <> 0
            ORDER BY product.ManufacturerName, product.StockName, month.MonthNo
            OPTION (RECOMPILE);
            """;

        return await ExecuteReaderAsync(sql, command =>
        {
            AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
            AddParameter(command, "@pastYear", request.PastYear, DbType.Int32);
            AddParameter(command, "@presentYear", request.PresentYear, DbType.Int32);
            AddParameter(command, "@manufacturerCode", manufacturerCode, DbType.String);
            AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
        }, ReadManufacturerSeasonalSales, cancellationToken);
    }

    public async Task<IReadOnlyCollection<ProfitabilityReportItemDto>> GetProfitabilityAsync(
        ProfitabilityReportRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDateExclusive) = NormalizeDateRange(request.StartDate, request.EndDate);
        var scope = NormalizeProfitabilityScope(request.Scope);
        var filterValue = NormalizeOrNull(request.FilterValue);

        const string sql = """
            SELECT TOP (@take)
                CASE
                    WHEN @scope = 'producer' THEN COALESCE(stock.sto_uretici_kodu, '')
                    WHEN @scope = 'supplier' THEN COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''), '')
                    WHEN @scope = 'product-manager' THEN COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''), '')
                    WHEN @scope = 'category' THEN COALESCE(stock.sto_kategori_kodu, '')
                    ELSE COALESCE(stock.sto_kod, '')
                END AS GroupCode,
                CASE
                    WHEN @scope = 'supplier' THEN COALESCE(supplier.cari_unvan1, '')
                    WHEN @scope = 'product-manager' THEN COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '')
                    WHEN @scope = 'stock' THEN COALESCE(stock.sto_isim, '')
                    WHEN @scope = 'category' THEN COALESCE(category.ktg_isim, stock.sto_kategori_kodu, '')
                    ELSE COALESCE(manufacturer.urt_ismi, stock.sto_uretici_kodu, '')
                END AS GroupName,
                SUM(COALESCE(movement.sth_miktar, 0)) AS SalesQuantity,
                SUM(COALESCE(movement.sth_tutar, 0) + COALESCE(movement.sth_vergi, 0)
                    - COALESCE(movement.sth_iskonto1, 0) - COALESCE(movement.sth_iskonto2, 0)
                    - COALESCE(movement.sth_iskonto3, 0) - COALESCE(movement.sth_iskonto4, 0)
                    - COALESCE(movement.sth_iskonto5, 0) - COALESCE(movement.sth_iskonto6, 0)) AS SalesAmount,
                SUM(COALESCE(movement.sth_miktar, 0) * COALESCE(purchaseTerm.UnitCost, lastPurchase.UnitCost,
                    ABS(COALESCE(movement.sth_maliyet_ana, 0)) / NULLIF(ABS(COALESCE(movement.sth_miktar, 0)), 0), 0)) AS CostAmount
            FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
            INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                ON stock.sto_kod = movement.sth_stok_kod
            LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                ON detail.sdp_depo_kod = stock.sto_kod
               AND detail.sdp_depo_no = movement.sth_cikis_depo_no
            LEFT JOIN dbo.CARI_HESAPLAR AS supplier WITH (NOLOCK)
                ON supplier.cari_kod = COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''))
            LEFT JOIN dbo.CARI_PERSONEL_TANIMLARI AS personnel WITH (NOLOCK)
                ON personnel.cari_per_kod = COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''))
            LEFT JOIN dbo.STOK_KATEGORILERI AS category WITH (NOLOCK)
                ON category.ktg_kod = stock.sto_kategori_kodu
            LEFT JOIN dbo.STOK_URETICILERI AS manufacturer WITH (NOLOCK)
                ON manufacturer.urt_kod = stock.sto_uretici_kodu
            OUTER APPLY (
                SELECT TOP (1) term.sas_net_alis_kdvli AS UnitCost
                FROM dbo.SATINALMA_SARTLARI AS term WITH (NOLOCK)
                WHERE term.sas_stok_kod = movement.sth_stok_kod
                  AND COALESCE(term.sas_net_alis_kdvli, 0) > 0
                  AND (term.sas_basla_tarih IS NULL OR term.sas_basla_tarih <= movement.sth_tarih)
                  AND (term.sas_bitis_tarih IS NULL OR term.sas_bitis_tarih <= CONVERT(date, '19000101', 112) OR term.sas_bitis_tarih >= movement.sth_tarih)
                ORDER BY CASE WHEN term.sas_cari_kod = COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')) THEN 0 ELSE 1 END,
                         term.sas_basla_tarih DESC, term.sas_create_date DESC
            ) AS purchaseTerm
            OUTER APPLY (
                SELECT TOP (1)
                    (COALESCE(purchase.sth_tutar, 0) + COALESCE(purchase.sth_vergi, 0)
                     - COALESCE(purchase.sth_iskonto1, 0) - COALESCE(purchase.sth_iskonto2, 0)
                     - COALESCE(purchase.sth_iskonto3, 0) - COALESCE(purchase.sth_iskonto4, 0)
                     - COALESCE(purchase.sth_iskonto5, 0) - COALESCE(purchase.sth_iskonto6, 0))
                     / NULLIF(ABS(COALESCE(purchase.sth_miktar, 0)), 0) AS UnitCost
                FROM dbo.STOK_HAREKETLERI AS purchase WITH (NOLOCK)
                WHERE purchase.sth_stok_kod = movement.sth_stok_kod
                  AND COALESCE(purchase.sth_iptal, 0) = 0
                  AND purchase.sth_tip = 0 AND purchase.sth_evraktip = 3
                  AND COALESCE(purchase.sth_normal_iade, 0) = 0
                  AND COALESCE(purchase.sth_miktar, 0) <> 0
                  AND purchase.sth_tarih <= movement.sth_tarih
                ORDER BY purchase.sth_tarih DESC, purchase.sth_create_date DESC
            ) AS lastPurchase
            WHERE COALESCE(movement.sth_iptal, 0) = 0
              AND movement.sth_tarih >= @startDate
              AND movement.sth_tarih < @endDateExclusive
              AND movement.sth_tip = 1
              AND movement.sth_cins = 1
              AND COALESCE(movement.sth_normal_iade, 0) = 0
              AND movement.sth_evraktip IN (1, 4)
              AND (@warehouseNo IS NULL OR movement.sth_cikis_depo_no = @warehouseNo)
              AND (
                    @filterValue IS NULL
                    OR (@scope = 'producer' AND stock.sto_uretici_kodu = @filterValue)
                    OR (@scope = 'supplier' AND COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), '')) = @filterValue)
                    OR (@scope = 'product-manager' AND COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), '')) = @filterValue)
                    OR (@scope = 'category' AND stock.sto_kategori_kodu LIKE @filterValue + '%')
                    OR (@scope = 'stock' AND stock.sto_kod = @filterValue)
              )
            GROUP BY
                CASE
                    WHEN @scope = 'producer' THEN COALESCE(stock.sto_uretici_kodu, '')
                    WHEN @scope = 'supplier' THEN COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_sat_cari_kod)), ''), NULLIF(LTRIM(RTRIM(stock.sto_sat_cari_kod)), ''), '')
                    WHEN @scope = 'product-manager' THEN COALESCE(NULLIF(LTRIM(RTRIM(detail.sdp_UrunSorumlusuKodu)), ''), NULLIF(LTRIM(RTRIM(stock.sto_urun_sorkod)), ''), '')
                    WHEN @scope = 'category' THEN COALESCE(stock.sto_kategori_kodu, '')
                    ELSE COALESCE(stock.sto_kod, '')
                END,
                CASE
                    WHEN @scope = 'supplier' THEN COALESCE(supplier.cari_unvan1, '')
                    WHEN @scope = 'product-manager' THEN COALESCE(NULLIF(CONCAT(personnel.cari_per_adi, ' ', personnel.cari_per_soyadi), ' '), '')
                    WHEN @scope = 'stock' THEN COALESCE(stock.sto_isim, '')
                    WHEN @scope = 'category' THEN COALESCE(category.ktg_isim, stock.sto_kategori_kodu, '')
                    ELSE COALESCE(manufacturer.urt_ismi, stock.sto_uretici_kodu, '')
                END
            ORDER BY SalesAmount DESC;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@scope", scope, DbType.String);
                AddParameter(command, "@filterValue", filterValue, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadProfitability,
            cancellationToken);
    }

    public async Task<IReadOnlyCollection<CountingComparisonReportItemDto>> GetCountingComparisonAsync(
        CountingComparisonReportRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        var countDate = NormalizeReportDate(request.CountDate);
        var packageCode = NormalizeOrNull(request.PackageCode);

        const string sql = """
            ;WITH CountRows AS (
                SELECT
                    result.sym_depono AS WarehouseNo,
                    result.sym_tarihi AS CountDate,
                    COALESCE(result.sym_evrakno, 0) AS DocumentNo,
                    result.sym_Stokkodu AS StockCode,
                    SUM(COALESCE(result.sym_miktar1, 0)) AS CountQuantity,
                    MAX(COALESCE(result.sym_barkod, '')) AS Barcode
                FROM dbo.SAYIM_SONUCLARI AS result WITH (NOLOCK)
                INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                    ON stock.sto_kod = result.sym_Stokkodu
                WHERE COALESCE(result.sym_iptal, 0) = 0
                  AND result.sym_depono = @warehouseNo
                  AND result.sym_tarihi >= @countDate
                  AND result.sym_tarihi < DATEADD(DAY, 1, @countDate)
                  AND (@documentNo IS NULL OR result.sym_evrakno = @documentNo)
                  AND (@packageCode IS NULL OR stock.sto_ambalaj_kodu = @packageCode)
                GROUP BY
                    result.sym_depono,
                    result.sym_tarihi,
                    COALESCE(result.sym_evrakno, 0),
                    result.sym_Stokkodu
            )
            SELECT TOP (@take)
                rows.WarehouseNo,
                COALESCE(warehouse.dep_adi, '') AS WarehouseName,
                rows.CountDate,
                rows.DocumentNo,
                rows.StockCode,
                COALESCE(stock.sto_isim, '') AS StockName,
                COALESCE(NULLIF(rows.Barcode, ''), barcode.bar_kodu, '') AS Barcode,
                COALESCE(stock.sto_birim1_ad, '') AS UnitName,
                rows.CountQuantity,
                systemQuantity.SystemQuantity,
                COALESCE(dbo.fn_StokSatisFiyati(rows.StockCode, '1', rows.WarehouseNo, '1'), 0) AS SalesPrice
            FROM CountRows AS rows
            LEFT JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                ON stock.sto_kod = rows.StockCode
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (NOLOCK)
                ON warehouse.dep_no = rows.WarehouseNo
            CROSS APPLY (
                SELECT COALESCE(dbo.fn_DepodakiMiktar(rows.StockCode, rows.WarehouseNo, rows.CountDate), 0) AS SystemQuantity
            ) AS systemQuantity
            OUTER APPLY (
                SELECT TOP (1) bar.bar_kodu
                FROM dbo.BARKOD_TANIMLARI AS bar WITH (NOLOCK)
                WHERE bar.bar_stokkodu = rows.StockCode
                  AND COALESCE(bar.bar_iptal, 0) = 0
                ORDER BY COALESCE(bar.bar_master, 0) DESC, bar.bar_create_date DESC
            ) AS barcode
            ORDER BY ABS(rows.CountQuantity - systemQuantity.SystemQuantity) DESC
            OPTION (RECOMPILE);
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@countDate", countDate, DbType.DateTime);
                AddParameter(command, "@documentNo", request.DocumentNo, DbType.Int32);
                AddParameter(command, "@packageCode", packageCode, DbType.String);
                AddParameter(command, "@take", NormalizeTake(request.Take), DbType.Int32);
            },
            ReadCountingComparison,
            cancellationToken);
    }

    private async Task<string> GetWarehouseNameAsync(int warehouseNo, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT TOP (1) COALESCE(dep_adi, '') AS WarehouseName
            FROM dbo.DEPOLAR WITH (NOLOCK)
            WHERE dep_no = @warehouseNo;
            """;

        var rows = await ExecuteReaderAsync(
            sql,
            command => AddParameter(command, "@warehouseNo", warehouseNo, DbType.Int32),
            reader => ReadString(reader, "WarehouseName"),
            cancellationToken);

        return rows.FirstOrDefault() ?? string.Empty;
    }

    public async Task<IReadOnlyCollection<ProductShipmentDistributionDto>> GetProductShipmentDistributionAsync(
        ProductShipmentDistributionRequest request,
        CancellationToken cancellationToken)
    {
        var shipmentDate = NormalizeReportDate(request.ShipmentDate);
        var nextDate = shipmentDate.AddDays(1);
        var stockCodeOrBarcode = NormalizeOrNull(request.StockCodeOrBarcode);
        var take = NormalizeTake(request.Take);

        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        const string sql = """
            ;WITH ShipmentRows AS (
                SELECT
                    movement.sth_cikis_depo_no AS SourceWarehouseNo,
                    COALESCE(sourceWarehouse.dep_adi, '') AS SourceWarehouseName,
                    COALESCE(
                        CASE
                            WHEN COALESCE(movement.sth_nakliyedurumu, 0) = 1 THEN movement.sth_giris_depo_no
                            ELSE movement.sth_nakliyedeposu
                        END,
                        movement.sth_giris_depo_no,
                        0
                    ) AS TargetWarehouseNo,
                    stock.sto_kod AS StockCode,
                    COALESCE(stock.sto_isim, '') AS StockName,
                    COALESCE(stock.sto_birim1_ad, '') AS UnitName,
                    movement.sth_evrakno_seri AS DocumentSerie,
                    movement.sth_evrakno_sira AS DocumentOrderNo,
                    COALESCE(movement.sth_miktar, 0) AS Quantity,
                    COALESCE(movement.sth_tutar, 0) AS Amount
                FROM dbo.STOK_HAREKETLERI AS movement WITH (NOLOCK)
                INNER JOIN dbo.STOKLAR AS stock WITH (NOLOCK)
                    ON stock.sto_kod = movement.sth_stok_kod
                   AND COALESCE(stock.sto_iptal, 0) = 0
                LEFT JOIN dbo.DEPOLAR AS sourceWarehouse WITH (NOLOCK)
                    ON sourceWarehouse.dep_no = movement.sth_cikis_depo_no
                WHERE movement.sth_tarih >= @shipmentDate
                  AND movement.sth_tarih < @nextDate
                  AND movement.sth_cikis_depo_no = @warehouseNo
                  AND movement.sth_tip = 2
                  AND movement.sth_evraktip = 17
                  AND COALESCE(movement.sth_normal_iade, 0) = 0
                  AND COALESCE(movement.sth_iptal, 0) = 0
                  AND (
                        @stockCodeOrBarcode IS NULL
                        OR stock.sto_kod = @stockCodeOrBarcode
                        OR EXISTS (
                            SELECT 1
                            FROM dbo.BARKOD_TANIMLARI AS barcode WITH (NOLOCK)
                            WHERE barcode.bar_stokkodu = stock.sto_kod
                              AND barcode.bar_kodu = @stockCodeOrBarcode
                              AND COALESCE(barcode.bar_iptal, 0) = 0
                        )
                  )
            )
            SELECT TOP (@take)
                rows.SourceWarehouseNo,
                rows.SourceWarehouseName,
                CASE
                    WHEN @stockCodeOrBarcode IS NULL THEN 0
                    ELSE rows.TargetWarehouseNo
                END AS TargetWarehouseNo,
                CASE
                    WHEN @stockCodeOrBarcode IS NULL THEN 'Tum hedef depolar'
                    ELSE COALESCE(targetWarehouse.dep_adi, '')
                END AS TargetWarehouseName,
                rows.StockCode,
                rows.StockName,
                rows.UnitName,
                SUM(rows.Quantity) AS TotalQuantity,
                SUM(rows.Amount) AS TotalAmount,
                COUNT(1) AS LineCount,
                COUNT(DISTINCT CONCAT(COALESCE(rows.DocumentSerie, ''), '|', COALESCE(rows.DocumentOrderNo, 0))) AS DocumentCount
            FROM ShipmentRows AS rows
            LEFT JOIN dbo.DEPOLAR AS targetWarehouse WITH (NOLOCK)
                ON targetWarehouse.dep_no = rows.TargetWarehouseNo
            GROUP BY
                rows.SourceWarehouseNo,
                rows.SourceWarehouseName,
                CASE
                    WHEN @stockCodeOrBarcode IS NULL THEN 0
                    ELSE rows.TargetWarehouseNo
                END,
                CASE
                    WHEN @stockCodeOrBarcode IS NULL THEN 'Tum hedef depolar'
                    ELSE COALESCE(targetWarehouse.dep_adi, '')
                END,
                rows.StockCode,
                rows.StockName,
                rows.UnitName
            ORDER BY
                SUM(rows.Quantity) DESC,
                rows.StockName,
                rows.StockCode
            OPTION (RECOMPILE);
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@shipmentDate", shipmentDate, DbType.DateTime);
                AddParameter(command, "@nextDate", nextDate, DbType.DateTime);
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
                AddParameter(command, "@stockCodeOrBarcode", stockCodeOrBarcode, DbType.String);
                AddParameter(command, "@take", take, DbType.Int32);
            },
            reader => ReadProductShipmentDistribution(reader, shipmentDate),
            cancellationToken);
    }

    private async Task<IReadOnlyCollection<T>> ExecuteReaderAsync<T>(
        string sql,
        Action<DbCommand> configureCommand,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken)
    {
        var items = new List<T>();
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;

        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;
            configureCommand(command);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);

            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(map(reader));
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return items;
    }

    private static NormalizedStockOnHandReportRequest Normalize(StockOnHandReportRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        return new NormalizedStockOnHandReportRequest(
            request.WarehouseNo,
            NormalizeReportDate(request.ReportDate),
            NormalizeOrNull(request.Search),
            NormalizeOrNull(request.SupplierCode),
            NormalizeOrNull(request.CategoryCode),
            NormalizeOrNull(request.ProducerCode),
            NormalizeOrNull(request.ProductManagerCode),
            NormalizeOrNull(request.ModelCode),
            request.OnlyWithStock,
            NormalizeTake(request.Take));
    }

    private static NormalizedProductWarehouseStockRequest Normalize(ProductWarehouseStockRequest request)
    {
        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        var stockCodeOrBarcode = NormalizeOrNull(request.StockCodeOrBarcode);

        if (stockCodeOrBarcode is null)
        {
            throw new ArgumentException("Stock code or barcode is required.", nameof(request.StockCodeOrBarcode));
        }

        return new NormalizedProductWarehouseStockRequest(
            request.WarehouseNo,
            NormalizeReportDate(request.ReportDate),
            stockCodeOrBarcode,
            request.OnlyWithStock,
            NormalizeTake(request.Take));
    }

    private static NormalizedStockCardDetailRequest Normalize(StockCardDetailRequest request)
    {
        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        var barcode = NormalizeOrNull(request.Barcode);
        var stockCode = NormalizeOrNull(request.StockCode);
        var stockName = NormalizeOrNull(request.StockName);
        var supplierCode = NormalizeOrNull(request.SupplierCode);
        var productManagerCode = NormalizeOrNull(request.ProductManagerCode);

        if (stockName is { Length: < 2 })
        {
            throw new ArgumentException("Stock name search text must be at least 2 characters.", nameof(request.StockName));
        }

        return new NormalizedStockCardDetailRequest(
            request.WarehouseNo,
            barcode,
            stockCode,
            stockName,
            supplierCode,
            productManagerCode,
            NormalizeTake(request.Take));
    }

    private static DateTime NormalizeReportDate(DateTime reportDate) =>
        reportDate == default ? DateTime.Today : reportDate.Date;

    private static (DateTime StartDate, DateTime EndDateExclusive) NormalizeDateRange(
        DateTime startDateValue,
        DateTime endDateValue)
    {
        if (startDateValue == default)
        {
            throw new ArgumentException("Start date is required.", nameof(startDateValue));
        }

        if (endDateValue == default)
        {
            throw new ArgumentException("End date is required.", nameof(endDateValue));
        }

        var startDate = startDateValue.Date;
        var endDate = endDateValue.Date;

        if (endDate < startDate)
        {
            throw new ArgumentException("End date can not be earlier than start date.");
        }

        return (startDate, endDate.AddDays(1));
    }

    private static int NormalizeTake(int take) =>
        take <= 0 ? DefaultTake : Math.Min(take, MaxTake);

    private static string? NormalizeOrNull(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static string? ToLike(string? value) =>
        value is null ? null : $"%{value}%";

    private static string? ToLiteralPrefixPattern(string? value) => value is null ? null :
        value.Replace("~","~~").Replace("%","~%").Replace("_","~_").Replace("[","~[") + "%";

    private static string? NormalizeFilterType(string? value)
    {
        var normalized = NormalizeLookupKey(value);

        return normalized switch
        {
            null => null,
            "urun" or "stok" or "stock" => "stock",
            "kategori" or "category" => "category",
            "uretici" or "üretici" or "producer" => "producer",
            "tedarikci" or "tedarikçi" or "supplier" => "supplier",
            "satin-almaci" or "satinalmaci" or "satın-almacı" or "product-manager" => "product-manager",
            "model" => "model",
            _ => throw new ArgumentException("Unsupported filter type.")
        };
    }

    private static string NormalizeProfitabilityScope(string? value)
    {
        var normalized = NormalizeLookupKey(value);

        return normalized switch
        {
            null => "producer",
            "urun" or "stok" or "stock" => "stock",
            "kategori" or "category" => "category",
            "uretici" or "üretici" or "producer" => "producer",
            "tedarikci" or "tedarikçi" or "supplier" => "supplier",
            "satin-almaci" or "satinalmaci" or "satın-almacı" or "product-manager" => "product-manager",
            _ => throw new ArgumentException("Unsupported profitability scope.")
        };
    }

    private static void ValidateFilterPair(string? filterType, string? filterValue)
    {
        if (filterType is not null && filterValue is null)
        {
            throw new ArgumentException("Filter value is required when filter type is provided.");
        }

        if (filterType is null && filterValue is not null)
        {
            throw new ArgumentException("Filter type is required when filter value is provided.");
        }
    }

    private static string? NormalizeLookupKey(string? value)
    {
        var normalized = NormalizeOrNull(value);
        if (normalized is null)
        {
            return null;
        }

        return normalized
            .Replace("\u00C7", "c")
            .Replace("\u011E", "g")
            .Replace("\u0130", "i")
            .Replace("\u00D6", "o")
            .Replace("\u015E", "s")
            .Replace("\u00DC", "u")
            .ToLowerInvariant()
            .Replace("\u00E7", "c")
            .Replace("\u011F", "g")
            .Replace("\u0131", "i")
            .Replace("\u00F6", "o")
            .Replace("\u015F", "s")
            .Replace("\u00FC", "u");
    }

    private static StockOnHandReportItemDto ReadStockOnHandItem(DbDataReader reader)
    {
        var quantity = Round(ReadDouble(reader, "Quantity"));
        var salesPrice = Round(ReadDouble(reader, "SalesPrice"));

        return new StockOnHandReportItemDto(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "UnitName"),
            quantity,
            salesPrice,
            Round(quantity * salesPrice),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "SupplierName"),
            ReadString(reader, "ProductManagerCode"),
            ReadString(reader, "ProductManagerName"),
            ReadString(reader, "CategoryCode"),
            ReadString(reader, "RayonCode"),
            ReadString(reader, "ProducerCode"),
            ReadString(reader, "ModelCode"),
            ReadNullableInt(reader, "SalesBlockCode"),
            ReadNullableInt(reader, "OrderBlockCode"),
            ReadNullableInt(reader, "GoodsAcceptanceBlockCode"),
            ReadBool(reader, "IsPassive"));
    }

    private static ProductWarehouseStockDto ReadProductWarehouseStock(DbDataReader reader)
    {
        var quantity = Round(ReadDouble(reader, "Quantity"));
        var salesPrice = Round(ReadDouble(reader, "SalesPrice"));

        return new ProductWarehouseStockDto(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "UnitName"),
            quantity,
            salesPrice,
            Round(quantity * salesPrice),
            ReadNullableInt(reader, "SalesBlockCode"),
            ReadNullableInt(reader, "OrderBlockCode"),
            ReadNullableInt(reader, "GoodsAcceptanceBlockCode"),
            ReadBool(reader, "IsPassive"));
    }

    private static ProductShipmentDistributionDto ReadProductShipmentDistribution(
        DbDataReader reader,
        DateTime shipmentDate) =>
        new(
            ReadInt(reader, "SourceWarehouseNo"),
            ReadString(reader, "SourceWarehouseName"),
            ReadInt(reader, "TargetWarehouseNo"),
            ReadString(reader, "TargetWarehouseName"),
            shipmentDate,
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "UnitName"),
            Round(ReadDouble(reader, "TotalQuantity")),
            Round(ReadDouble(reader, "TotalAmount")),
            ReadInt(reader, "LineCount"),
            ReadInt(reader, "DocumentCount"));

    private static StockCardDetailDto ReadStockCardDetail(DbDataReader reader) =>
        new(
            ReadNullableInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "Unit1Name"),
            Round(UnitMultiplierNormalizer.Normalize(ReadDouble(reader, "Unit1Multiplier"), 1d)),
            ReadString(reader, "Unit2Name"),
            Round(UnitMultiplierNormalizer.Normalize(ReadDouble(reader, "Unit2Multiplier"), 1d)),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "SupplierName"),
            ReadString(reader, "ProductManagerCode"),
            ReadString(reader, "ProductManagerName"),
            ReadString(reader, "CategoryCode"),
            ReadString(reader, "RayonCode"),
            ReadString(reader, "ProducerCode"),
            ReadString(reader, "ModelCode"),
            ReadString(reader, "BrandCode"),
            Round(ReadDouble(reader, "SalesPrice")),
            ReadNullableInt(reader, "SalesBlockCode"),
            ReadNullableInt(reader, "OrderBlockCode"),
            ReadNullableInt(reader, "GoodsAcceptanceBlockCode"),
            ReadBool(reader, "IsPassive"),
            ReadBool(reader, "IsDeleted"));

    private static StockCategoryOptionDto ReadStockCategoryOption(DbDataReader reader) =>
        new(
            ReadString(reader, "CategoryCode"),
            ReadString(reader, "CategoryName"),
            ReadInt(reader, "ProductCount"));

    private static WarehouseMissingStockDto ReadWarehouseMissingStock(DbDataReader reader) =>
        new(
            ReadInt(reader, "SourceWarehouseNo"),
            ReadString(reader, "SourceWarehouseName"),
            ReadInt(reader, "TargetWarehouseNo"),
            ReadString(reader, "TargetWarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "UnitName"),
            Round(ReadDouble(reader, "SourceQuantity")),
            Round(ReadDouble(reader, "TargetQuantity")),
            Round(ReadDouble(reader, "SalesPrice")),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "SupplierName"),
            ReadString(reader, "ProductManagerCode"),
            ReadString(reader, "ProductManagerName"),
            ReadString(reader, "ModelCode"));

    private static WarehouseZeroStockDto ReadWarehouseZeroStock(DbDataReader reader) =>
        new(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "UnitName"),
            Round(ReadDouble(reader, "Quantity")),
            Round(ReadDouble(reader, "SalesPrice")),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "SupplierName"),
            ReadString(reader, "ProductManagerCode"),
            ReadString(reader, "ProductManagerName"),
            ReadString(reader, "ModelCode"));

    private static StockMovementReportItemDto ReadStockMovement(DbDataReader reader) =>
        new(
            ReadGuid(reader, "MovementGuid"),
            ReadDateTime(reader, "MovementDate"),
            ReadNullableInt(reader, "InputWarehouseNo"),
            ReadString(reader, "InputWarehouseName"),
            ReadNullableInt(reader, "OutputWarehouseNo"),
            ReadString(reader, "OutputWarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "DocumentSerie"),
            ReadInt(reader, "DocumentOrderNo"),
            ReadString(reader, "DocumentNo"),
            ReadInt(reader, "MovementType"),
            ReadInt(reader, "MovementKind"),
            ReadInt(reader, "DocumentType"),
            ReadInt(reader, "NormalReturn"),
            Round(ReadDouble(reader, "Quantity")),
            Round(ReadDouble(reader, "Amount")),
            ReadString(reader, "CustomerCode"),
            ReadString(reader, "Description"));

    private static MovementInOutComparisonDto ReadInOutComparison(DbDataReader reader)
    {
        var purchaseQuantity = Round(ReadDouble(reader, "PurchaseQuantity"));
        var salesQuantity = Round(ReadDouble(reader, "SalesQuantity"));
        var returnQuantity = Round(ReadDouble(reader, "ReturnQuantity"));

        return new MovementInOutComparisonDto(
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "SupplierName"),
            ReadString(reader, "CategoryCode"),
            ReadString(reader, "ProducerCode"),
            ReadString(reader, "ProductManagerCode"),
            ReadString(reader, "ProductManagerName"),
            purchaseQuantity,
            Round(ReadDouble(reader, "PurchaseAmount")),
            salesQuantity,
            Round(ReadDouble(reader, "SalesAmount")),
            returnQuantity,
            Round(ReadDouble(reader, "ReturnAmount")),
            Round(purchaseQuantity - salesQuantity + returnQuantity));
    }

    private static BranchSalesReportItemDto ReadBranchSales(DbDataReader reader) =>
        new(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            Round(ReadDouble(reader, "Quantity")),
            Round(ReadDouble(reader, "Amount")),
            Round(ReadDouble(reader, "TaxAmount")),
            Round(ReadDouble(reader, "CurrentStock")));

    private static YearSalesComparisonItemDto ReadYearSalesComparison(DbDataReader reader)
    {
        var currentQuantity = Round(ReadDouble(reader, "CurrentQuantity"));
        var currentAmount = Round(ReadDouble(reader, "CurrentAmount"));
        var previousQuantity = Round(ReadDouble(reader, "PreviousQuantity"));
        var previousAmount = Round(ReadDouble(reader, "PreviousAmount"));

        return new YearSalesComparisonItemDto(
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            currentQuantity,
            currentAmount,
            previousQuantity,
            previousAmount,
            Round(currentQuantity - previousQuantity),
            Round(currentAmount - previousAmount),
            Percent(currentQuantity - previousQuantity, previousQuantity),
            Percent(currentAmount - previousAmount, previousAmount));
    }

    private static ReturnBranchReportItemDto ReadReturnBranch(DbDataReader reader) =>
        new(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadDateTime(reader, "ReturnDate"),
            ReadString(reader, "DocumentSerie"),
            ReadInt(reader, "DocumentOrderNo"),
            ReadString(reader, "DocumentNo"),
            Round(ReadDouble(reader, "Quantity")),
            Round(ReadDouble(reader, "Amount")),
            ReadString(reader, "CustomerCode"));

    private static NotSoldProductReportItemDto ReadNotSoldProduct(DbDataReader reader) =>
        new(
            ReadNullableInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "SupplierName"),
            ReadString(reader, "ProductManagerCode"),
            ReadString(reader, "ProductManagerName"),
            Round(ReadDouble(reader, "CurrentStock")),
            ReadNullableDateTime(reader, "LastSaleDate"));

    private static ProfitabilityReportItemDto ReadProfitability(DbDataReader reader)
    {
        var salesAmount = Round(ReadDouble(reader, "SalesAmount"));
        var costAmount = Round(ReadDouble(reader, "CostAmount"));
        var profitAmount = Round(salesAmount - costAmount);

        return new ProfitabilityReportItemDto(
            ReadString(reader, "GroupCode"),
            ReadString(reader, "GroupName"),
            Round(ReadDouble(reader, "SalesQuantity")),
            salesAmount,
            costAmount,
            profitAmount,
            Percent(profitAmount, salesAmount));
    }

    private static CategorySalesAnalysisItemDto ReadCategorySalesAnalysis(DbDataReader reader) =>
        new(
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "CategoryCode"),
            ReadString(reader, "CategoryName"),
            ReadString(reader, "SupplierCode"),
            ReadString(reader, "ManufacturerCode"),
            ReadString(reader, "ManufacturerName"),
            Round(ReadDouble(reader, "Quantity")),
            Round(ReadDouble(reader, "TotalAmount")));

    private static BranchPriceDifferenceItemDto ReadBranchPriceDifference(DbDataReader reader)
    {
        var branchPrice = Round(ReadDouble(reader, "BranchPrice"));
        var mainPrice = Round(ReadDouble(reader, "MainWarehousePrice"));
        var difference = Round(branchPrice - mainPrice);

        return new BranchPriceDifferenceItemDto(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            branchPrice,
            mainPrice,
            difference,
            Percent(difference, mainPrice),
            ReadInt(reader,"PriceListNo"),ReadInt(reader,"UnitPointer"),
            ReadInt(reader,"PaymentPlanNo"),ReadInt(reader,"CurrencyNo"));
    }

    private static ManufacturerSeasonalSalesItemDto ReadManufacturerSeasonalSales(DbDataReader reader)
    {
        var pastAmount = Round(ReadDouble(reader, "PastAmount"));
        var presentAmount = Round(ReadDouble(reader, "PresentAmount"));
        var difference = Round(presentAmount - pastAmount);

        return new ManufacturerSeasonalSalesItemDto(
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "ManufacturerCode"),
            ReadString(reader, "ManufacturerName"),
            ReadInt(reader, "Month"),
            ReadString(reader, "MonthName"),
            pastAmount,
            presentAmount,
            difference,
            Percent(difference, pastAmount));
    }

    private static CountingComparisonReportItemDto ReadCountingComparison(DbDataReader reader)
    {
        var countQuantity = Round(ReadDouble(reader, "CountQuantity"));
        var systemQuantity = Round(ReadDouble(reader, "SystemQuantity"));
        var differenceQuantity = Round(countQuantity - systemQuantity);
        var salesPrice = Round(ReadDouble(reader, "SalesPrice"));

        return new CountingComparisonReportItemDto(
            ReadInt(reader, "WarehouseNo"),
            ReadString(reader, "WarehouseName"),
            ReadDateTime(reader, "CountDate"),
            ReadInt(reader, "DocumentNo"),
            ReadString(reader, "StockCode"),
            ReadString(reader, "StockName"),
            ReadString(reader, "Barcode"),
            ReadString(reader, "UnitName"),
            countQuantity,
            systemQuantity,
            differenceQuantity,
            salesPrice,
            Round(differenceQuantity * salesPrice));
    }

    private static void AddParameter(DbCommand command, string name, object? value, DbType dbType)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    public async Task<SupplierBranchStockMatrixDto> GetSupplierBranchStockMatrixAsync(
        SupplierBranchStockMatrixRequest request,
        CancellationToken cancellationToken)
    {
        var customerCode = NormalizeOrNull(request.CustomerCode) ?? string.Empty;

        const string branchSql = """
            SELECT dep_no AS WarehouseNo, COALESCE(dep_adi, '') AS WarehouseName
            FROM dbo.DEPOLAR WITH (NOLOCK)
            WHERE dep_no > 100
              AND (@warehouseNo IS NULL OR dep_no = @warehouseNo)
            ORDER BY dep_adi;
            """;

        var branches = await ExecuteReaderAsync(
            branchSql,
            command => AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32),
            reader => new SupplierStockMatrixBranchColumnDto(
                ReadInt(reader, "WarehouseNo"),
                ReadString(reader, "WarehouseName")),
            cancellationToken);

        const string customerSql = """
            SELECT TOP (1) COALESCE(cari_unvan1, '') + ' ' + COALESCE(cari_unvan2, '') AS CustomerName
            FROM dbo.CARI_HESAPLAR WITH (NOLOCK)
            WHERE cari_kod = @customerCode;
            """;

        var customerName = string.Empty;
        var connection = mikroDbContext.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = customerSql;
            AddParameter(cmd, "@customerCode", customerCode, DbType.String);
            var obj = await cmd.ExecuteScalarAsync(cancellationToken);
            if (obj is not null && obj != DBNull.Value)
            {
                customerName = Convert.ToString(obj, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
            }
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync();
            }
        }

        const string matrixDataSql = """
            WITH SupplierProducts AS (
                SELECT DISTINCT sas.sas_stok_kod AS StockCode
                FROM dbo.SATINALMA_SARTLARI AS sas WITH (NOLOCK)
                WHERE sas.sas_cari_kod = @customerCode
            )
            SELECT
                s.sto_kod AS StockCode,
                COALESCE(s.sto_isim, '') AS StockName,
                COALESCE(bar.Barcode, '') AS Barcode,
                d.dep_no AS WarehouseNo,
                CAST(dbo.fn_depodakiMiktar(s.sto_kod, d.dep_no, GETDATE()) AS decimal(18, 2)) AS Quantity
            FROM SupplierProducts AS supplierProduct
            INNER JOIN dbo.STOKLAR AS s WITH (NOLOCK)
                ON s.sto_kod = supplierProduct.StockCode
            CROSS JOIN dbo.DEPOLAR AS d WITH (NOLOCK)
            OUTER APPLY (
                SELECT TOP (1) b.bar_kodu AS Barcode
                FROM dbo.BARKOD_TANIMLARI AS b WITH (NOLOCK)
                WHERE b.bar_stokkodu = s.sto_kod
                  AND b.bar_birimpntr = 1
                ORDER BY b.bar_barkod_tipi, b.bar_RECno
            ) AS bar
            WHERE s.sto_isim NOT LIKE N'DLS%'
              AND d.dep_no > 100
              AND (@warehouseNo IS NULL OR d.dep_no = @warehouseNo)
            ORDER BY s.sto_isim, d.dep_adi;
            """;

        var rawRows = await ExecuteReaderAsync(
            matrixDataSql,
            command =>
            {
                AddParameter(command, "@customerCode", customerCode, DbType.String);
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
            },
            reader => new
            {
                StockCode = ReadString(reader, "StockCode"),
                StockName = ReadString(reader, "StockName"),
                Barcode = ReadString(reader, "Barcode"),
                WarehouseNo = ReadInt(reader, "WarehouseNo"),
                Quantity = Round(ReadDouble(reader, "Quantity"))
            },
            cancellationToken);

        var productGroups = rawRows
            .GroupBy(r => new { r.StockCode, r.StockName, r.Barcode })
            .Select(g =>
            {
                var branchQuantities = g.ToDictionary(r => r.WarehouseNo, r => r.Quantity);
                var totalQty = Round(branchQuantities.Values.Sum());
                return new SupplierStockMatrixProductItemDto(
                    g.Key.StockCode,
                    g.Key.StockName,
                    g.Key.Barcode,
                    branchQuantities,
                    totalQty);
            })
            .OrderBy(p => p.StockName)
            .ToArray();

        return new SupplierBranchStockMatrixDto(
            customerCode,
            customerName,
            productGroups,
            branches);
    }

    public async Task<IReadOnlyCollection<BranchOutageAnalysisItemDto>> GetBranchOutageAnalysisAsync(
        BranchOutageAnalysisRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate,endDateExclusive) = NormalizeDateRange(
            request.StartDate.ToDateTime(TimeOnly.MinValue),request.EndDate.ToDateTime(TimeOnly.MinValue));

        const string sql = """
            WITH FIRE AS (
                SELECT
                    COALESCE(DEPOLAR.dep_bolge_kodu, '') AS dep_bolge_kodu,
                    DEPOLAR.dep_adi,
                    SUM(COALESCE(STOK_HAREKETLERI.sth_tutar, 0)) AS Fire_Tutar
                FROM dbo.STOK_HAREKETLERI WITH (NOLOCK)
                INNER JOIN dbo.STOKLAR WITH (NOLOCK) ON STOK_HAREKETLERI.sth_stok_kod = STOKLAR.sto_kod
                INNER JOIN dbo.DEPOLAR WITH (NOLOCK) ON STOK_HAREKETLERI.sth_cikis_depo_no = DEPOLAR.dep_no
                WHERE STOK_HAREKETLERI.sth_tip = 1 AND STOK_HAREKETLERI.sth_cins = 4 AND STOK_HAREKETLERI.sth_evraktip = 0 AND DEPOLAR.dep_tipi = 1
                  AND COALESCE(STOK_HAREKETLERI.sth_iptal,0)=0 AND (@warehouseNo IS NULL OR DEPOLAR.dep_no=@warehouseNo)
                  AND STOK_HAREKETLERI.sth_tarih >= @startDate AND STOK_HAREKETLERI.sth_tarih < @endDateExclusive
                  AND STOKLAR.sto_altgrup_kod = '03.02'
                GROUP BY DEPOLAR.dep_adi, DEPOLAR.dep_bolge_kodu
            ),
            MNVSF AS (
                SELECT
                    DEPOLAR.dep_adi,
                    SUM(COALESCE(STOK_HAREKETLERI.sth_tutar, 0) + COALESCE(STOK_HAREKETLERI.sth_vergi, 0)) AS Tutar
                FROM dbo.STOK_HAREKETLERI WITH (NOLOCK)
                INNER JOIN dbo.STOKLAR WITH (NOLOCK) ON STOK_HAREKETLERI.sth_stok_kod = STOKLAR.sto_kod
                INNER JOIN dbo.DEPOLAR WITH (NOLOCK) ON STOK_HAREKETLERI.sth_cikis_depo_no = DEPOLAR.dep_no
                WHERE STOK_HAREKETLERI.sth_tip = 1 AND STOK_HAREKETLERI.sth_normal_iade = 0
                  AND COALESCE(STOK_HAREKETLERI.sth_iptal,0)=0 AND (@warehouseNo IS NULL OR DEPOLAR.dep_no=@warehouseNo)
                  AND STOK_HAREKETLERI.sth_tarih >= @startDate AND STOK_HAREKETLERI.sth_tarih < @endDateExclusive
                  AND STOKLAR.sto_isim LIKE N'%MNVSF%'
                  AND STOK_HAREKETLERI.sth_cins = 1
                  AND (STOK_HAREKETLERI.sth_evraktip = 1 OR STOK_HAREKETLERI.sth_evraktip = 4)
                  AND DEPOLAR.dep_tipi = 1
                GROUP BY DEPOLAR.dep_adi
            ),
            CIRO AS (
                SELECT
                    COALESCE(DEPOLAR.dep_adi, '') AS DepoIsmi,
                    SUM((CASE WHEN STOK_HAREKETLERI.sth_evraktip IN (1, 4) THEN
                        ((COALESCE(STOK_HAREKETLERI.sth_tutar, 0) + COALESCE(STOK_HAREKETLERI.sth_vergi, 0))
                         - (COALESCE(STOK_HAREKETLERI.sth_iskonto1, 0) + COALESCE(STOK_HAREKETLERI.sth_iskonto2, 0)
                          + COALESCE(STOK_HAREKETLERI.sth_iskonto3, 0) + COALESCE(STOK_HAREKETLERI.sth_iskonto4, 0)
                          + COALESCE(STOK_HAREKETLERI.sth_iskonto5, 0) + COALESCE(STOK_HAREKETLERI.sth_iskonto6, 0)))
                        ELSE 0 END)
                        -
                        (CASE WHEN STOK_HAREKETLERI.sth_evraktip = 16 THEN
                        ((COALESCE(STOK_HAREKETLERI.sth_tutar, 0) + COALESCE(STOK_HAREKETLERI.sth_vergi, 0))
                         - (COALESCE(STOK_HAREKETLERI.sth_iskonto1, 0) + COALESCE(STOK_HAREKETLERI.sth_iskonto2, 0)
                          + COALESCE(STOK_HAREKETLERI.sth_iskonto3, 0) + COALESCE(STOK_HAREKETLERI.sth_iskonto4, 0)
                          + COALESCE(STOK_HAREKETLERI.sth_iskonto5, 0) + COALESCE(STOK_HAREKETLERI.sth_iskonto6, 0)))
                        ELSE 0 END)) AS NetTutar
                FROM dbo.STOK_HAREKETLERI WITH (NOLOCK)
                INNER JOIN dbo.STOKLAR WITH (NOLOCK) ON STOK_HAREKETLERI.sth_stok_kod = STOKLAR.sto_kod
                INNER JOIN dbo.DEPOLAR WITH (NOLOCK) ON STOK_HAREKETLERI.sth_cikis_depo_no = DEPOLAR.dep_no
                WHERE STOK_HAREKETLERI.sth_pos_satis = 1
                  AND COALESCE(STOK_HAREKETLERI.sth_iptal,0)=0 AND (@warehouseNo IS NULL OR DEPOLAR.dep_no=@warehouseNo)
                  AND STOK_HAREKETLERI.sth_tarih >= @startDate AND STOK_HAREKETLERI.sth_tarih < @endDateExclusive
                  AND STOKLAR.sto_altgrup_kod = '03.02'
                  AND DEPOLAR.dep_tipi = 1
                GROUP BY DEPOLAR.dep_adi
            )
            SELECT
                FIRE.dep_bolge_kodu AS RegionCode,
                FIRE.dep_adi AS BranchName,
                CAST(COALESCE(FIRE.Fire_Tutar, 0) AS decimal(18,2)) AS OutageTotal,
                CAST(COALESCE(CIRO.NetTutar, 0) AS decimal(18,2)) AS Giro,
                CAST(CASE WHEN COALESCE(CIRO.NetTutar, 0) > 0
                     THEN (FIRE.Fire_Tutar / CIRO.NetTutar) * 100
                     ELSE 0 END AS decimal(18,2)) AS Ratio,
                CAST(COALESCE(MNVSF.Tutar, 0) AS decimal(18,2)) AS GreenGrocerSaleGiroLatestPrice,
                CAST(CASE WHEN COALESCE(CIRO.NetTutar, 0) > 0
                     THEN (MNVSF.Tutar / CIRO.NetTutar) * 100
                     ELSE 0 END AS decimal(18,2)) AS GreenGrocerSaleGiroRatio
            FROM FIRE WITH (NOLOCK)
            LEFT JOIN MNVSF WITH (NOLOCK) ON FIRE.dep_adi = MNVSF.dep_adi
            LEFT JOIN CIRO WITH (NOLOCK) ON CIRO.DepoIsmi = FIRE.dep_adi
            ORDER BY FIRE.dep_bolge_kodu, FIRE.dep_adi;
            """;

        return await ExecuteReaderAsync(
            sql,
            command =>
            {
                AddParameter(command, "@startDate", startDate, DbType.DateTime);
                AddParameter(command, "@endDateExclusive", endDateExclusive, DbType.DateTime);
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
            },
            reader => new BranchOutageAnalysisItemDto(
                ReadString(reader, "RegionCode"),
                ReadString(reader, "BranchName"),
                ReadDecimal(reader, "OutageTotal"),
                ReadDecimal(reader, "Giro"),
                ReadDecimal(reader, "Ratio"),
                ReadDecimal(reader, "GreenGrocerSaleGiroLatestPrice"),
                ReadDecimal(reader, "GreenGrocerSaleGiroRatio")),
            cancellationToken);
    }

    public async Task<LiveStockAndPriceDto> GetLiveStockAndPriceAsync(
        LiveStockAndPriceRequest request,
        CancellationToken cancellationToken)
    {
        var barcode = NormalizeOrNull(request.Barcode) ?? string.Empty;

        const string headerSql = """
            SELECT TOP (1)
                s.sto_kod AS StockCode,
                COALESCE(s.sto_isim, '') AS ProductName
            FROM dbo.STOKLAR AS s WITH (NOLOCK)
            WHERE COALESCE(s.sto_iptal,0)=0 AND (s.sto_kod=@barcode OR EXISTS (
                SELECT 1 FROM dbo.BARKOD_TANIMLARI b WITH (NOLOCK)
                WHERE b.bar_stokkodu=s.sto_kod AND b.bar_kodu=@barcode AND COALESCE(b.bar_iptal,0)=0))
            ORDER BY CASE WHEN s.sto_kod=@barcode THEN 0 ELSE 1 END,s.sto_kod;
            """;

        var stockCode = string.Empty;
        var productName = string.Empty;

        var connection = mikroDbContext.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = headerSql;
            AddParameter(cmd, "@barcode", barcode, DbType.String);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                stockCode = ReadString(reader, "StockCode");
                productName = ReadString(reader, "ProductName");
            }
        }
        finally
        {
            if (shouldClose)
            {
                await connection.CloseAsync();
            }
        }

        if (string.IsNullOrWhiteSpace(stockCode))
        {
            return new LiveStockAndPriceDto(barcode, string.Empty, string.Empty, Array.Empty<LiveStockAndPriceBranchItemDto>());
        }

        const string branchDataSql = """
            SELECT
                d.dep_no AS WarehouseNo,
                COALESCE(d.dep_adi, '') AS BranchName,
                dbo.fn_depodakiMiktar(@stockCode, d.dep_no, GETDATE()) AS CurrentQuantity,
                ROUND(CASE WHEN COALESCE(sf.sfiyat_iptal,0)=1 THEN 0 ELSE COALESCE(sf.sfiyat_fiyati,0) END, 2) AS SalesPrice,
                ROUND(ISNULL((
                    SELECT TOP (1)
                        CASE WHEN COALESCE(h.sth_miktar, 0) > 0
                             THEN ((COALESCE(h.sth_tutar, 0) + COALESCE(h.sth_vergi, 0))
                                  - (COALESCE(h.sth_iskonto1, 0) + COALESCE(h.sth_iskonto2, 0) + COALESCE(h.sth_iskonto3, 0)
                                   + COALESCE(h.sth_iskonto4, 0) + COALESCE(h.sth_iskonto5, 0) + COALESCE(h.sth_iskonto6, 0))) / h.sth_miktar
                             ELSE 0 END
                    FROM dbo.STOK_HAREKETLERI AS h WITH (NOLOCK)
                    WHERE h.sth_stok_kod = @stockCode
                      AND h.sth_tip = 0
                      AND h.sth_evraktip = 13
                      AND h.sth_normal_iade = 0
                      AND COALESCE(h.sth_iptal, 0) = 0
                    ORDER BY h.sth_tarih DESC, h.sth_create_date DESC, h.sth_satirno DESC
                ), 0), 2) AS LatestPurchasePrice
            FROM dbo.DEPOLAR AS d WITH (NOLOCK)
            OUTER APPLY (
                SELECT TOP (1) p.sfiyat_fiyati,p.sfiyat_iptal
                FROM dbo.STOK_SATIS_FIYAT_LISTELERI p WITH (NOLOCK)
                WHERE p.sfiyat_stokkod=@stockCode AND p.sfiyat_deposirano IN (d.dep_no,0)
                  AND p.sfiyat_listesirano=1 AND COALESCE(p.sfiyat_birim_pntr,1)=1
                  AND COALESCE(p.sfiyat_odemeplan,0)=0 AND COALESCE(p.sfiyat_doviz,0)=0
                ORDER BY CASE WHEN p.sfiyat_deposirano=d.dep_no THEN 0 ELSE 1 END,
                    COALESCE(p.sfiyat_lastup_date,p.sfiyat_create_date) DESC,p.sfiyat_Guid DESC
            ) sf
            WHERE d.dep_no > 100
              AND (@warehouseNo IS NULL OR d.dep_no = @warehouseNo)
            ORDER BY d.dep_adi;
            """;

        var branches = await ExecuteReaderAsync(
            branchDataSql,
            command =>
            {
                AddParameter(command, "@stockCode", stockCode, DbType.String);
                AddParameter(command, "@warehouseNo", request.WarehouseNo, DbType.Int32);
            },
            reader => new LiveStockAndPriceBranchItemDto(
                ReadInt(reader, "WarehouseNo"),
                ReadString(reader, "BranchName"),
                Round(ReadDouble(reader, "CurrentQuantity")),
                ReadDecimal(reader, "SalesPrice"),
                ReadDecimal(reader, "LatestPurchasePrice")),
            cancellationToken);

        return new LiveStockAndPriceDto(
            barcode,
            stockCode,
            productName,
            branches);
    }

    private static decimal ReadDecimal(DbDataReader reader, string columnName) =>
        reader.IsDBNull(reader.GetOrdinal(columnName))
            ? 0m
            : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal(columnName)), CultureInfo.InvariantCulture);

    private static int ReadInt(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return reader.IsDBNull(ordinal)
            ? 0
            : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static int? ReadNullableInt(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return reader.IsDBNull(ordinal)
            ? null
            : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static Guid ReadGuid(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        if (reader.IsDBNull(ordinal))
        {
            return Guid.Empty;
        }

        var value = reader.GetValue(ordinal);

        return value switch
        {
            Guid guid => guid,
            _ when Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var parsed) => parsed,
            _ => Guid.Empty
        };
    }

    private static double ReadDouble(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return reader.IsDBNull(ordinal)
            ? 0d
            : Convert.ToDouble(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static DateTime ReadDateTime(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return reader.IsDBNull(ordinal)
            ? default
            : Convert.ToDateTime(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static DateTime? ReadNullableDateTime(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return reader.IsDBNull(ordinal)
            ? null
            : Convert.ToDateTime(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static bool ReadBool(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return !reader.IsDBNull(ordinal) &&
            Convert.ToBoolean(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private static string ReadString(DbDataReader reader, string columnName)
    {
        var ordinal = reader.GetOrdinal(columnName);

        return reader.IsDBNull(ordinal)
            ? string.Empty
            : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
    }

    private static double Round(double value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static double Percent(double numerator, double denominator) =>
        Math.Abs(denominator) <= 0.000001d
            ? 0d
            : Round((numerator / denominator) * 100d);

    private sealed record NormalizedStockOnHandReportRequest(
        int WarehouseNo,
        DateTime ReportDate,
        string? Search,
        string? SupplierCode,
        string? CategoryCode,
        string? ProducerCode,
        string? ProductManagerCode,
        string? ModelCode,
        bool OnlyWithStock,
        int Take);

    private sealed record NormalizedProductWarehouseStockRequest(
        int? WarehouseNo,
        DateTime ReportDate,
        string StockCodeOrBarcode,
        bool OnlyWithStock,
        int Take);

    private sealed record NormalizedStockCardDetailRequest(
        int? WarehouseNo,
        string? Barcode,
        string? StockCode,
        string? StockName,
        string? SupplierCode,
        string? ProductManagerCode,
        int Take);
}
