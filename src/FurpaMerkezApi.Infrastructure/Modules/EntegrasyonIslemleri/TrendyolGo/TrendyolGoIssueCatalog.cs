using CatalogPage = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo.TrendyolGoPriceStockWorkbench.CatalogPage;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

// One instance per store. Invalidation detaches the entire instance, including any in-flight work.
internal sealed class TrendyolGoIssueCatalog
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private CatalogPage? page;
    private DateTime started;
    private (long Supplier, string Url, string Environment, int Warehouse) scope;
    private bool complete;
    private TrendyolGoPriceStockSnapshot? retry;
    internal TrendyolGoPriceStockSnapshot? Retry
    {
        get => Volatile.Read(ref retry);
        set => Volatile.Write(ref retry, value);
    }

    internal bool TryConsume(TrendyolGoPriceStockSnapshot snapshot) =>
        ReferenceEquals(Interlocked.CompareExchange(ref retry, null, snapshot), snapshot);

    internal async Task<CatalogPage> ReadAsync(TrendyolGoOptions options, int warehouseNo,
        DateTime notBefore, string[] barcodes,
        Func<string, CancellationToken, Task<CatalogPage>> lookup,
        Func<CancellationToken, Task<CatalogPage>> load, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var key = (options.SupplierId, options.BaseUrl, options.Environment, warehouseNo);
            var now = DateTime.UtcNow;
            var ttl = Math.Clamp(options.PreviewCacheSeconds, 0, 120);
            if (barcodes.Length > 0 && page != null && scope == key && started >= notBefore &&
                started > now.AddSeconds(-ttl) &&
                (complete || barcodes.All(b => page.Products.Any(p => p.Barcode == b))))
                return page;

            page = null;
            CatalogPage? filtered = null;
            if (barcodes.Length is > 0 and <= 3)
            {
                var matches = new List<TrendyolGoPriceStockWorkbench.TrendyolProduct>();
                foreach (var barcode in barcodes)
                {
                    var result = await lookup(barcode, token);
                    if (result.TotalPages != 1 || result.TotalElements != 1 || result.Products.Count != 1 ||
                        result.Products.Single().Barcode != barcode) break;
                    matches.Add(result.Products.Single());
                }
                // An absent barcode still needs a full, unambiguous stock-code search.
                if (matches.Count == barcodes.Length) filtered = new CatalogPage(1, matches.Count, matches);
            }

            var resultPage = filtered ?? await load(token);
            token.ThrowIfCancellationRequested();
            if (resultPage.TotalElements != resultPage.Products.Count)
                throw new InvalidOperationException("Katalog tam doğrulanamadı. Yenileyin.");
            scope = key;
            started = now;
            complete = filtered == null;
            page = resultPage;
            return resultPage;
        }
        finally { gate.Release(); }
    }
}
