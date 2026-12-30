using System.Globalization;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Common;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class LabelProductQueryExecutor(
    MikroDbContext mikroDbContext,
    ILabelPromotionLookup promotionLookup,
    ILogger<LabelProductQueryExecutor>? logger = null,
    MikroWaitDiagnostics? diagnostics = null)
{
    private const int RetailSalesPriceListNo = 1;

    internal async Task<IReadOnlyCollection<LabelPriceChangedProductDto>> ListPriceChangedProductsAsync(
        int warehouseNo,
        DateTime dateTimeFilter,
        CancellationToken cancellationToken)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        var rows = await (
            from stock in mikroDbContext.STOKLARs.AsNoTracking()
            let latestPriceChange = mikroDbContext.STOK_FIYAT_DEGISIKLIKLERIs
                .AsNoTracking()
                .Where(item =>
                    item.fid_stok_kod == stock.sto_kod &&
                    item.fid_depo_no == warehouseNo &&
                    item.fid_fiyat_no == RetailSalesPriceListNo &&
                    item.fid_yapildi_fl == 1 &&
                    item.fid_lastup_date > dateTimeFilter)
                .OrderByDescending(item => item.fid_lastup_date)
                .ThenByDescending(item => item.fid_lastup_date ?? item.fid_create_date)
                .Select(item => new
                {
                    item.fid_eskifiy_tutar,
                    item.fid_yenifiy_tutar,
                    item.fid_lastup_date,
                    item.fid_tarih,
                    item.fid_belge_tarih,
                    item.fid_create_date
                })
                .FirstOrDefault()
            where latestPriceChange != null &&
                  (stock.sto_satis_dursun ?? 0) == 0
            let currentPrice = mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs
                .AsNoTracking()
                .Where(item =>
                    item.sfiyat_stokkod == stock.sto_kod &&
                    item.sfiyat_deposirano == warehouseNo &&
                    item.sfiyat_listesirano == RetailSalesPriceListNo &&
                    item.sfiyat_birim_pntr == 1 &&
                    item.sfiyat_iptal != true)
                .OrderByDescending(item => item.sfiyat_lastup_date ?? item.sfiyat_create_date)
                .Select(item => item.sfiyat_fiyati)
                .FirstOrDefault()
            let barcode = mikroDbContext.BARKOD_TANIMLARIs
                .AsNoTracking()
                .Where(item =>
                    item.bar_stokkodu == stock.sto_kod &&
                    item.bar_iptal != true)
                .OrderByDescending(item => item.bar_master ?? false)
                .ThenByDescending(item => item.bar_create_date)
                .ThenBy(item => item.bar_birimpntr ?? 0)
                .Select(item => item.bar_kodu)
                .FirstOrDefault()
            select new
            {
                stock.sto_kod,
                stock.sto_isim,
                stock.sto_plu_no,
                stock.sto_birim4_ad,
                stock.sto_mensei,
                stock.sto_birim4_katsayi,
                stock.sto_birim1_ad,
                Barcode = barcode,
                CurrentPrice = currentPrice,
                LatestPriceChange = latestPriceChange
            }).ToListAsync(cancellationToken);

        var stockCodes = rows
            .Select(row => row.sto_kod)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var barcodesByStockCode = await GetActiveBarcodesByStockCodeAsync(stockCodes, cancellationToken);
        var promotionsByStockCode = await promotionLookup.GetActiveProductPromotionsAsync(
            warehouseNo,
            rows
                .Where(row => !string.IsNullOrWhiteSpace(row.sto_kod))
                .GroupBy(row => row.sto_kod, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .Select(row => row.CurrentPrice ?? row.LatestPriceChange?.fid_yenifiy_tutar ?? 0d)
                        .First(),
                    StringComparer.OrdinalIgnoreCase),
            cancellationToken);

        return rows
            .Select(row =>
            {
                var price = row.CurrentPrice ?? row.LatestPriceChange?.fid_yenifiy_tutar ?? 0d;
                var oldPrice = row.LatestPriceChange?.fid_eskifiy_tutar ?? price;
                var priceChangeDate = row.LatestPriceChange?.fid_lastup_date
                    ?? row.LatestPriceChange?.fid_tarih
                    ?? row.LatestPriceChange?.fid_belge_tarih
                    ?? row.LatestPriceChange?.fid_create_date;

                return new
                {
                    SortDate = priceChangeDate ?? DateTime.MinValue,
                    Product = new LabelPriceChangedProductDto
                    {
                        ProductCode = row.sto_kod,
                        ProductName = row.sto_isim ?? string.Empty,
                        PluNo = row.sto_plu_no,
                        AlternativeUnitName = row.sto_birim4_ad ?? string.Empty,
                        Barcode = row.Barcode ?? string.Empty,
                        Barcodes = barcodesByStockCode.GetValueOrDefault(row.sto_kod) ?? Array.Empty<string>(),
                        IsDomestic = Convert.ToByte(string.Equals(row.sto_mensei, "TR", StringComparison.OrdinalIgnoreCase)),
                        OldPrice = oldPrice,
                        Origin = row.sto_mensei ?? string.Empty,
                        Price = price,
                        PriceChangeDate = priceChangeDate?.ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR")) ?? string.Empty,
                        UnitPriceFactor = CalculateUnitPriceFactor(price, row.sto_birim4_katsayi),
                        UnitName = row.sto_birim1_ad ?? string.Empty,
                        Promotion = promotionsByStockCode.GetValueOrDefault(row.sto_kod)
                    }
                };
            })
            .OrderBy(item => item.SortDate)
            .Select(item => item.Product)
            .ToArray();
    }

    internal async Task<IReadOnlyCollection<LabelActivePromotionProductDto>> ListActivePromotionProductsAsync(
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        var activePromotionStockCodes = await promotionLookup.GetActiveProductCodesAsync(
            warehouseNo,
            cancellationToken);
        if (activePromotionStockCodes.Count == 0)
        {
            return Array.Empty<LabelActivePromotionProductDto>();
        }

        var stockCodes = activePromotionStockCodes.ToArray();
        var rows = await (
            from stock in mikroDbContext.STOKLARs.AsNoTracking()
            where stockCodes.Contains(stock.sto_kod) &&
                  (stock.sto_satis_dursun ?? 0) == 0
            let currentPrice = mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs
                .AsNoTracking()
                .Where(item =>
                    item.sfiyat_stokkod == stock.sto_kod &&
                    item.sfiyat_deposirano == warehouseNo &&
                    item.sfiyat_listesirano == RetailSalesPriceListNo &&
                    item.sfiyat_birim_pntr == 1 &&
                    item.sfiyat_iptal != true)
                .OrderByDescending(item => item.sfiyat_lastup_date ?? item.sfiyat_create_date)
                .Select(item => item.sfiyat_fiyati)
                .FirstOrDefault()
            let barcode = mikroDbContext.BARKOD_TANIMLARIs
                .AsNoTracking()
                .Where(item =>
                    item.bar_stokkodu == stock.sto_kod &&
                    item.bar_iptal != true)
                .OrderByDescending(item => item.bar_master ?? false)
                .ThenByDescending(item => item.bar_create_date)
                .ThenBy(item => item.bar_birimpntr ?? 0)
                .Select(item => item.bar_kodu)
                .FirstOrDefault()
            select new
            {
                stock.sto_kod,
                stock.sto_isim,
                stock.sto_plu_no,
                stock.sto_birim1_ad,
                stock.sto_birim4_ad,
                stock.sto_birim4_katsayi,
                Barcode = barcode,
                CurrentPrice = currentPrice
            }).ToListAsync(cancellationToken);

        var barcodesByStockCode = await GetActiveBarcodesByStockCodeAsync(stockCodes, cancellationToken);
        var pricedRows = rows
            .Where(row => (row.CurrentPrice ?? 0d) > 0d)
            .ToArray();
        var activePromotions = await promotionLookup.GetActiveProductPromotionsAsync(
            warehouseNo,
            pricedRows
                .GroupBy(row => row.sto_kod, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().CurrentPrice ?? 0d,
                    StringComparer.OrdinalIgnoreCase),
            cancellationToken);

        return pricedRows
            .Where(row => activePromotions.ContainsKey(row.sto_kod))
            .Select(row =>
            {
                var price = row.CurrentPrice ?? 0d;
                var promotion = activePromotions[row.sto_kod];

                return new LabelActivePromotionProductDto
                {
                    ProductCode = row.sto_kod,
                    ProductName = row.sto_isim ?? string.Empty,
                    PluNo = row.sto_plu_no,
                    Barcode = row.Barcode ?? string.Empty,
                    Barcodes = barcodesByStockCode.GetValueOrDefault(row.sto_kod) ?? Array.Empty<string>(),
                    Price = price,
                    UnitName = row.sto_birim1_ad ?? string.Empty,
                    AlternativeUnitName = row.sto_birim4_ad ?? string.Empty,
                    UnitPriceFactor = CalculateUnitPriceFactor(price, row.sto_birim4_katsayi),
                    Promotion = promotion
                };
            })
            .OrderBy(item => item.Promotion.ExpirationDate ?? DateTime.MaxValue)
            .ThenBy(item => item.ProductName, StringComparer.Create(
                CultureInfo.GetCultureInfo("tr-TR"),
                ignoreCase: true))
            .ThenBy(item => item.ProductCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyCollection<string>>> GetActiveBarcodesByStockCodeAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.OrdinalIgnoreCase);
        }

        var barcodeRows = await mikroDbContext.BARKOD_TANIMLARIs
            .AsNoTracking()
            .Where(item =>
                stockCodes.Contains(item.bar_stokkodu) &&
                item.bar_iptal != true)
            .Select(item => new
            {
                item.bar_stokkodu,
                item.bar_kodu,
                item.bar_master,
                item.bar_create_date,
                item.bar_birimpntr
            })
            .ToListAsync(cancellationToken);

        var normalizedBarcodeRows = barcodeRows
            .Where(row => !string.IsNullOrWhiteSpace(row.bar_stokkodu) &&
                          !string.IsNullOrWhiteSpace(row.bar_kodu))
            .Select(row => new
            {
                StockCode = row.bar_stokkodu!.Trim(),
                Barcode = row.bar_kodu!.Trim(),
                row.bar_master,
                row.bar_create_date,
                row.bar_birimpntr
            });

        return normalizedBarcodeRows
            .GroupBy(row => row.StockCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyCollection<string>)group
                    .OrderByDescending(row => row.bar_master ?? false)
                    .ThenByDescending(row => row.bar_create_date)
                    .ThenBy(row => row.bar_birimpntr ?? 0)
                    .Select(row => row.Barcode)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }

    internal async Task<IReadOnlyDictionary<string, LabelDocumentProductDto>> ExecuteAsync(
        int warehouseNo,
        IReadOnlyCollection<string> productCodes,
        int documentId,
        CancellationToken cancellationToken)
    {
        if (warehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(warehouseNo));
        }

        if (productCodes.Count == 0)
        {
            return new Dictionary<string, LabelDocumentProductDto>(StringComparer.OrdinalIgnoreCase);
        }

        var normalizedCodes = productCodes
            .Select(NormalizeCode)
            .Where(code => code.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedCodes.Length == 0)
            return new Dictionary<string, LabelDocumentProductDto>(StringComparer.OrdinalIgnoreCase);

        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var observation = diagnostics?.WatchRead(mikroDbContext, "Etiket ürün detayı", warehouseNo);
        var stocks = mikroDbContext.STOKLARs.AsNoTracking();
        var prices = mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs.AsNoTracking();
        var changes = mikroDbContext.STOK_FIYAT_DEGISIKLIKLERIs.AsNoTracking();
        if (normalizedCodes.Length == 1)
        {
            // Bind a single key directly, without a JSON list.
            var code = normalizedCodes[0];
            stocks = stocks.Where(stock => stock.sto_kod == code);
            prices = prices.Where(price => price.sfiyat_stokkod == code);
            changes = changes.Where(change => change.fid_stok_kod == code);
        }
        else
        {
            stocks = stocks.Where(stock => normalizedCodes.Contains(stock.sto_kod));
            prices = prices.Where(price => normalizedCodes.Contains(price.sfiyat_stokkod));
            changes = changes.Where(change => normalizedCodes.Contains(change.fid_stok_kod));
        }

        var rows = await (
            from stock in stocks
            join warehouseDetail in mikroDbContext.STOK_DEPO_DETAYLARIs.AsNoTracking().Where(detail => detail.sdp_depo_no == warehouseNo)
                on stock.sto_kod equals warehouseDetail.sdp_depo_kod into warehouseDetailGroup
            from warehouseDetail in warehouseDetailGroup.DefaultIfEmpty()
            let barcode = mikroDbContext.BARKOD_TANIMLARIs
                .AsNoTracking()
                .Where(item =>
                    item.bar_stokkodu == stock.sto_kod &&
                    item.bar_iptal != true)
                .OrderByDescending(item => item.bar_master ?? false)
                .ThenByDescending(item => item.bar_create_date)
                .ThenBy(item => item.bar_birimpntr ?? 0)
                .Select(item => item.bar_kodu)
                .FirstOrDefault()
            // Select one key per stock so SQL Server can stop after TOP (1).
            let priceId = prices
                .Where(item =>
                    item.sfiyat_stokkod == stock.sto_kod &&
                    item.sfiyat_deposirano == warehouseNo &&
                    item.sfiyat_listesirano == RetailSalesPriceListNo &&
                    item.sfiyat_birim_pntr == 1 &&
                    item.sfiyat_iptal != true)
                .OrderByDescending(item => item.sfiyat_lastup_date ?? item.sfiyat_create_date)
                .Select(item => (Guid?)item.sfiyat_Guid)
                .FirstOrDefault()
            join currentPriceRow in mikroDbContext.STOK_SATIS_FIYAT_LISTELERIs.AsNoTracking()
                on priceId equals (Guid?)currentPriceRow.sfiyat_Guid into currentPriceGroup
            from currentPrice in currentPriceGroup.DefaultIfEmpty()
            let changeId = changes
                .Where(item =>
                    item.fid_stok_kod == stock.sto_kod &&
                    item.fid_depo_no == warehouseNo &&
                    item.fid_fiyat_no == RetailSalesPriceListNo)
                .OrderByDescending(item => item.fid_lastup_date)
                .ThenByDescending(item => item.fid_lastup_date ?? item.fid_create_date)
                .Select(item => (Guid?)item.fid_Guid)
                .FirstOrDefault()
            join latestPriceChangeRow in mikroDbContext.STOK_FIYAT_DEGISIKLIKLERIs.AsNoTracking()
                on changeId equals (Guid?)latestPriceChangeRow.fid_Guid into latestPriceChangeGroup
            from latestPriceChange in latestPriceChangeGroup.DefaultIfEmpty()
            select new
            {
                stock.sto_kod,
                stock.sto_isim,
                stock.sto_paket_kodu,
                stock.sto_birim1_katsayi,
                stock.sto_birim1_ad,
                stock.sto_birim2_katsayi,
                stock.sto_birim2_ad,
                stock.sto_birim4_katsayi,
                stock.sto_birim4_ad,
                stock.sto_perakende_vergi,
                stock.sto_toptan_vergi,
                stock.sto_satis_dursun,
                stock.sto_siparis_dursun,
                stock.sto_malkabul_dursun,
                stock.sto_pasif_fl,
                stock.sto_cins,
                stock.sto_mensei,
                stock.sto_plu_no,
                stock.sto_sektor_kodu,
                stock.sto_toplam_rafomru,
                stock.sto_anagrup_kod,
                stock.sto_kategori_kodu,
                stock.sto_lastup_date,
                stock.sto_create_date,
                stock.sto_sat_cari_kod,
                Barcode = barcode,
                warehouseDetail.sdp_sat_cari_kod,
                warehouseDetail.sdp_satisdursun,
                warehouseDetail.sdp_sipdursun,
                warehouseDetail.sdp_malkabuldursun,
                warehouseDetail.sdp_Pasif_fl,
                CurrentPrice = currentPrice == null ? null : new
                {
                    currentPrice.sfiyat_fiyati,
                    currentPrice.sfiyat_lastup_date,
                    currentPrice.sfiyat_create_date
                },
                LatestPriceChange = latestPriceChange == null ? null : new
                {
                    latestPriceChange.fid_eskifiy_tutar,
                    latestPriceChange.fid_yenifiy_tutar,
                    latestPriceChange.fid_lastup_date,
                    latestPriceChange.fid_tarih,
                    latestPriceChange.fid_belge_tarih,
                    latestPriceChange.fid_create_date
                }
            }).ToListAsync(cancellationToken);

        var mikroMs = timer.ElapsedMilliseconds;
        var promotionsByStockCode = await promotionLookup.GetActiveProductPromotionsAsync(
            warehouseNo,
            rows
                .Where(row => !string.IsNullOrWhiteSpace(row.sto_kod))
                .GroupBy(row => row.sto_kod, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .Select(row => row.CurrentPrice?.sfiyat_fiyati ?? row.LatestPriceChange?.fid_yenifiy_tutar ?? 0d)
                        .First(),
                    StringComparer.OrdinalIgnoreCase),
            cancellationToken);

        if (timer.ElapsedMilliseconds >= 2000)
            logger?.LogInformation(
                "Label detail slow read. WarehouseNo={WarehouseNo}, Products={Count}, MikroMs={MikroMs}, PromotionsMs={PromotionsMs}, DocumentId={DocumentId}, MatchedRows={MatchedRows}, TotalMs={TotalMs}",
                warehouseNo, normalizedCodes.Length, mikroMs, timer.ElapsedMilliseconds - mikroMs,
                documentId, rows.Count, timer.ElapsedMilliseconds);

        var products = new Dictionary<string, LabelDocumentProductDto>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var oldPrice = row.LatestPriceChange?.fid_eskifiy_tutar ?? row.CurrentPrice?.sfiyat_fiyati ?? 0d;
            var price = row.CurrentPrice?.sfiyat_fiyati ?? row.LatestPriceChange?.fid_yenifiy_tutar ?? 0d;
            var lastUpdateDate = row.sto_lastup_date ?? row.CurrentPrice?.sfiyat_lastup_date ?? row.sto_create_date;
            var priceChangeDate = row.LatestPriceChange?.fid_lastup_date
                ?? row.LatestPriceChange?.fid_create_date
                ?? row.LatestPriceChange?.fid_tarih
                ?? row.LatestPriceChange?.fid_belge_tarih;
            var isPassive = row.sdp_Pasif_fl ?? row.sto_pasif_fl ?? false;

            products[row.sto_kod] = new LabelDocumentProductDto
            {
                Package = row.sto_paket_kodu ?? string.Empty,
                PackageFactor = FormatNumber(UnitMultiplierNormalizer.ResolvePackageMultiplier(
                    row.sto_birim1_katsayi,
                    row.sto_birim2_ad,
                    row.sto_birim2_katsayi)),
                LastUpdateDate = lastUpdateDate,
                BarcodeContent = row.Barcode ?? string.Empty,
                BulkSaleTaxRate = Convert.ToByte(row.sto_toptan_vergi ?? 0),
                RetailSaleTaxRate = Convert.ToByte(row.sto_perakende_vergi ?? 0),
                ProductCode = row.sto_kod,
                ProductName = row.sto_isim ?? string.Empty,
                Barcode = row.Barcode ?? string.Empty,
                OldPrice = oldPrice,
                Price = price,
                PriceChangeDate = priceChangeDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty,
                SupplierCode = row.sdp_sat_cari_kod ?? row.sto_sat_cari_kod ?? string.Empty,
                IsClosedToSale = Convert.ToByte(row.sdp_satisdursun ?? row.sto_satis_dursun ?? 0),
                IsClosedToOrder = Convert.ToByte(row.sdp_sipdursun ?? row.sto_siparis_dursun ?? 0),
                IsClosedToReceiving = Convert.ToByte(row.sdp_malkabuldursun ?? row.sto_malkabul_dursun ?? 0),
                IsPassive = isPassive,
                UnitName = row.sto_birim1_ad ?? string.Empty,
                UnitName2 = row.sto_birim2_ad ?? string.Empty,
                TypeCode = row.sto_cins?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                IsDomestic = Convert.ToByte(string.Equals(row.sto_mensei, "TR", StringComparison.OrdinalIgnoreCase)),
                Origin = row.sto_mensei ?? string.Empty,
                UnitPriceFactor = CalculateUnitPriceFactor(price, row.sto_birim4_katsayi),
                AlternativeUnitName = row.sto_birim4_ad ?? string.Empty,
                PluNo = row.sto_plu_no,
                SectorCode = row.sto_sektor_kodu ?? string.Empty,
                ShelfLife = row.sto_toplam_rafomru ?? 0,
                Type = row.sto_anagrup_kod ?? string.Empty,
                OrderGuid = null,
                CanBeCalled = !isPassive,
                Quantity = 0d,
                DeliveredQuantity = 0d,
                DocumentOrderNo = documentId,
                CategoryCode = row.sto_kategori_kodu ?? string.Empty,
                Promotion = promotionsByStockCode.GetValueOrDefault(row.sto_kod)
            };
        }

        foreach (var code in normalizedCodes)
        {
            products.TryAdd(code, CreateFallbackProduct(code, documentId));
        }

        return products;
    }

    private static LabelDocumentProductDto CreateFallbackProduct(string productCode, int documentId) =>
        new()
        {
            ProductCode = productCode,
            BarcodeContent = string.Empty,
            Barcode = string.Empty,
            ProductName = string.Empty,
            LastUpdateDate = DateTime.MinValue,
            DocumentOrderNo = documentId,
            CanBeCalled = false
        };

    private static string NormalizeCode(string value) =>
        value.Trim();

    private static string FormatNumber(double? value) =>
        value.HasValue
            ? value.Value.ToString("0.####", CultureInfo.InvariantCulture)
            : string.Empty;

    private static double CalculateUnitPriceFactor(double price, double? factor)
    {
        if (!factor.HasValue || factor.Value == 0d)
        {
            return 0d;
        }

        return factor.Value > 0d
            ? price / factor.Value
            : price * (-1 * factor.Value);
    }
}
