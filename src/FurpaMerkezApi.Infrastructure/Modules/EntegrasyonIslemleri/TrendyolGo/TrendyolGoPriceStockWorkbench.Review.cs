using System.Diagnostics;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed partial class TrendyolGoPriceStockWorkbench
{
    internal async Task<CatalogPage?> TryLoadSmallerCatalogAsync(
        long storeId, int keyCount, CancellationToken token)
    {
        if (keyCount <= 50) return null;
        var config = options.CurrentValue;
        var pageSize = Math.Clamp(config.PreviewFetchPageSize, 1, 100);
        var first = await LoadCatalogPageAsync(storeId, 0, pageSize, token);
        // Page requests carry more data and run with lower parallelism than single-key reads.
        if (!PreferCompleteCatalog(keyCount, first.TotalPages, config.PreviewPageParallelism)) return null;
        return await LoadCompleteCatalogAsync(storeId, config, token, first);
    }

    internal static bool PreferCompleteCatalog(int keyCount, int pages, int parallelism) =>
        keyCount > 50 && pages > 0 && (long)pages * TrendyolGoProductChecks.Parallelism <=
            (long)keyCount * Math.Clamp(parallelism, 1, 5);

    private async Task<CatalogPage> LoadCompleteCatalogAsync(
        long storeId, TrendyolGoOptions config, CancellationToken cancellationToken, CatalogPage? initial = null)
    {
        var fetchPageSize = Math.Clamp(config.PreviewFetchPageSize, 1, 100);
        var firstPage = initial ?? await LoadCatalogPageAsync(storeId, 0, fetchPageSize, cancellationToken);
        if (firstPage.TotalPages < 0 || firstPage.TotalElements < 0 ||
            firstPage.TotalPages > Math.Max(1, firstPage.TotalElements) ||
            (firstPage.TotalElements > 0 && firstPage.TotalPages == 0))
            throw new InvalidOperationException("Katalog sayfa ve ürün sayıları tutarsız.");
        var pageParallelism = Math.Clamp(config.PreviewPageParallelism, 1, 5);
        using var pageGate = new SemaphoreSlim(pageParallelism, pageParallelism);
        var otherPageTasks = Enumerable.Range(1, Math.Max(firstPage.TotalPages - 1, 0))
            .Select(async page =>
            {
                await pageGate.WaitAsync(cancellationToken);
                try
                {
                    return await LoadCatalogPageAsync(storeId, page, fetchPageSize, cancellationToken);
                }
                finally
                {
                    pageGate.Release();
                }
            })
            .ToArray();

        var pages = new List<CatalogPage> { firstPage };
        if (otherPageTasks.Length > 0)
        {
            pages.AddRange(await Task.WhenAll(otherPageTasks));
        }

        var products = pages.SelectMany(item => item.Products).ToArray();
        if (pages.Any(p => p.TotalElements != firstPage.TotalElements || p.TotalPages != firstPage.TotalPages)
            || products.Length != firstPage.TotalElements)
            throw new InvalidOperationException("Katalog tam doğrulanamadı. Yenileyin.");
        return firstPage with { Products = products };
    }

    internal async Task<TrendyolGoPriceStockSnapshot> ReviewProductsAsync(long storeId, int warehouseNo,
        TrendyolGoIssueRow[] pending, DateTime rejectedAt, TrendyolGoIssueCatalog cache, CancellationToken token)
    {
        var config = options.CurrentValue;
        var runtime = await runtimeSettingsProvider.GetAsync(token);
        var store = runtime.RequireStore(storeId);
        if (store.WarehouseNo != warehouseNo || runtime.PriceListNo < 1 || runtime.PaymentPlanNo < 0)
            throw new InvalidOperationException("Mağazanın depo veya fiyat ayarlarını kontrol edin.");
        var reserve = runtime.ResolveStockReserveQuantity(store);
        var barcodes = pending.Select(r => r.Barcode).Distinct(StringComparer.Ordinal).ToArray();
        var started = Stopwatch.GetTimestamp();
        var catalog = await cache.ReadAsync(config, warehouseNo, rejectedAt, barcodes,
            (barcode, ct) => LoadCatalogPageAsync(storeId, 0, 100, ct, barcode),
            ct => LoadCompleteCatalogAsync(storeId, config, ct), token);
        var catalogMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var products = ReviewCandidates(catalog.Products, pending);
        var mikro = await ReadMikroProductsInBatchesAsync(warehouseNo,
            products.Select(p => p.Barcode).Where(b => !string.IsNullOrWhiteSpace(b)).Distinct(StringComparer.Ordinal).ToArray(),
            runtime.PriceListNo, runtime.PaymentPlanNo, runtime.UseStockSummaryTable, token);
        var rows = products.Select(p => BuildRow(p, mikro.GetValueOrDefault(p.Barcode), reserve)).ToArray();
        var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (elapsedMs >= 3000)
            logger?.LogInformation(
                "Trendyol issue review StoreId={StoreId} BarcodeCount={BarcodeCount} CandidateCount={CandidateCount} CatalogMs={CatalogMs:F0} MatchAndMikroMs={MatchAndMikroMs:F0}",
                storeId, barcodes.Length, products.Length, catalogMs, elapsedMs - catalogMs);
        // This token only identifies a selection, never a full-store workbench preview.
        return new(storeId, warehouseNo, store.StoreName, reserve, 1, rows.Length,
            Guid.NewGuid().ToString("N"), DateTime.UtcNow, products, rows);
    }

    internal static TrendyolProduct[] ReviewCandidates(
        IReadOnlyCollection<TrendyolProduct> products, TrendyolGoIssueRow[] pending)
    {
        var exact = products.Select(p => p.Barcode).ToHashSet(StringComparer.Ordinal);
        var barcodes = pending.Select(r => r.Barcode).ToHashSet(StringComparer.Ordinal);
        var fallback = pending.Where(r => !exact.Contains(r.Barcode))
            .Select(r => r.StockCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Include every occurrence of a fallback barcode, even if it has a different stock code.
        foreach (var product in products)
            if (product.StockCode is { } code && fallback.Contains(code.Trim()))
                barcodes.Add(product.Barcode);
        return products.Where(p => barcodes.Contains(p.Barcode)).ToArray();
    }
}
