using System.Collections.Concurrent;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using Product = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo.TrendyolGoPriceStockWorkbench.TrendyolProduct;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

// The follow-up worker creates one scope per package. Alternate-barcode recovery and
// catalog creation can therefore share a completed stock-code check within that package.
internal sealed class TrendyolGoProductChecks(ITrendyolGoIntegrationService trendyol)
{
    internal const int Parallelism = 6;
    private (long Store, IReadOnlyCollection<Product> Products)? verified;

    internal void RememberCatalog(long storeId, IReadOnlyCollection<Product> products) =>
        verified = (storeId, products);

    internal IReadOnlyCollection<Product>? VerifiedCatalog(long storeId) =>
        verified is { } value && value.Store == storeId ? value.Products : null;

    private readonly ConcurrentDictionary<(long Store, string Stock), Product[]> checkedStocks = new();

    internal async Task<Product[]> LookupAsync(long storeId, IReadOnlyCollection<string> keys,
        bool byBarcode, CancellationToken token)
    {
        using var gate = new SemaphoreSlim(Parallelism);
        var tasks = keys.Distinct(StringComparer.Ordinal).Select(async key =>
        {
            await gate.WaitAsync(token);
            try
            {
                if (!byBarcode && checkedStocks.TryGetValue((storeId, key), out var found)) return found;
                var request = new TrendyolGoProductListRequest(storeId, "ALL_PRODUCT",
                    byBarcode ? key : null, byBarcode ? null : key, null, null, [], 0, 100);
                var response = await trendyol.ListProductsAsync(request, token);
                var products = ReadCompleteResult(response);
                if (!byBarcode) checkedStocks[(storeId, key)] = products;
                return products;
            }
            finally { gate.Release(); }
        });
        var pages = await Task.WhenAll(tasks);
        return pages.SelectMany(p => p).ToArray();
    }

    internal static Product[] ReadCompleteResult(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array ||
            (response.TryGetProperty("totalPages", out var pages) && (!int.TryParse(pages.ToString(), out var count) || count is < 0 or > 1)) ||
            (response.TryGetProperty("totalElements", out var total) && (!int.TryParse(total.ToString(), out var size) || size != content.GetArrayLength())))
            throw new InvalidOperationException("Trendyol ürün sorgusunun sonucu eksik. Katalog eşleşmesi doğrulanamadı.");

        var products = content.EnumerateArray().Select(TrendyolGoPriceStockWorkbench.ReadProduct).ToArray();
        if (products.Any(p => string.IsNullOrWhiteSpace(p.Barcode)))
            throw new InvalidOperationException("Trendyol ürün sorgusunda barkodsuz kayıt var.");
        return products;
    }
}
