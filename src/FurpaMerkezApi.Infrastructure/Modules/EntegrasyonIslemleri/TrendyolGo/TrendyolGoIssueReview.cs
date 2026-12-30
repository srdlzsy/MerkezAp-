using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Product = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo.TrendyolGoPriceStockWorkbench.TrendyolProduct;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoIssueReview(
    AuthDbContext db, TrendyolGoPriceStockWorkbench prices,
    TrendyolGoPriceStockSnapshotCoordinator snapshots, TrendyolGoBatchFollowUpQueue queue,
    ITrendyolGoBulkDispatchStores stores) : ITrendyolGoIssueReview
{
    private sealed record Line(string Barcode, string StockCode, int UnitPointer);
    private sealed record History(Line[]? Products, Line[]? Items,
        bool FailedOnly, Dictionary<string, string>? IssueCodes)
    {
        [System.Text.Json.Serialization.JsonPropertyName("History")]
        public string? Format { get; init; }
    }

    internal static TrendyolGoIssueRow[] ReadRows(TrendyolGoBatchFollowUpTask task)
    {
        History? saved;
        try { saved = JsonSerializer.Deserialize<History>(task.PayloadJson); }
        catch (JsonException) { return []; }
        if (saved is null) return [];
        var lines = saved.Products ?? saved.Items ?? [];
        if (saved.Format != "Rejected" && !saved.FailedOnly)
        {
            var counts = TrendyolGoBatchFollowUpQueue.ReadReporting(task.Status, task.ResultSummary, task.LastError);
            if (counts.FailedItemCount != lines.Length || counts.SucceededItemCount != 0) return [];
        }
        return lines.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Barcode) && !string.IsNullOrWhiteSpace(x.StockCode))
            .Select(x => new TrendyolGoIssueRow(task.StoreId, task.WarehouseNo, x.Barcode, x.StockCode,
                task.Kind.ToString(), saved.IssueCodes?.GetValueOrDefault(x.Barcode) ?? "UNKNOWN",
                x.UnitPointer == 1 ? "Unchecked" : "Inspect",
                x.UnitPointer == 1 ? null : "Ana birim dışındaki barkodu kontrol edin.")).ToArray();
    }

    public async Task<TrendyolGoIssueReviewResult> ReviewAsync(TrendyolGoIssueReviewRequest request, CancellationToken token)
    {
        if (queue.Direct != null) throw new InvalidOperationException("Doğrudan modda kalıcı paket geçmişi yok.");
        if (request.Verify && request.StoreId is not > 0 || request.BatchIds is { Length: 0 or > 1000 })
            throw new ArgumentException("Mağaza veya paket seçimi geçersiz.");
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(3));
        if (request.Date < today.AddDays(-7) || request.Date > today)
            throw new ArgumentException("Son yedi gün içinde bir tarih seçin.");
        var start = request.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-3);
        var end = start.AddDays(1);
        var query = db.TrendyolGoBatchFollowUpTasks.AsNoTracking()
            .Where(x => x.CreatedAtUtc >= start && x.CreatedAtUtc < end &&
                (x.Status == TrendyolGoBatchFollowUpStatus.Failed || x.Status == TrendyolGoBatchFollowUpStatus.PartiallySucceeded));
        if (request.StoreId is long store) query = query.Where(x => x.StoreId == store);
        var requested = request.BatchIds?.ToHashSet(StringComparer.Ordinal);
        if (request.BatchIds is { } ids)
            query = query.Where(x => ids.Contains(x.BatchRequestId) || x.BatchRequestId.StartsWith("catalog/"));
        var rows = new Dictionary<(long, string, string, string), TrendyolGoIssueRow>();
        var unknown = 0;
        var rejectedAt = DateTime.MinValue;
        await foreach (var task in query.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).AsAsyncEnumerable().WithCancellation(token))
        {
            if (requested != null && !requested.Contains(TrendyolGoBatchFollowUpQueue.ProviderId(task.BatchRequestId)))
                continue;
            var rejected = ReadRows(task);
            if (rejected.Length == 0) unknown++;
            var completed = task.CompletedAtUtc ?? task.CreatedAtUtc;
            if (completed > rejectedAt) rejectedAt = completed;
            foreach (var item in rejected)
            {
                var row = item.Cause == "DAILY_STOCK_LOCK" && task.CompletedAtUtc?.AddHours(3).Date == today.ToDateTime(TimeOnly.MinValue)
                    ? item with { State = "Locked" } : item;
                rows[(row.StoreId, row.StockCode, row.Barcode, row.Kind)] = row;
            }
        }
        if (!request.Verify || rows.Count == 0) return new(rows.Values.ToArray(), unknown, null, null);

        var storeId = request.StoreId!.Value;
        var eligible = (await stores.ListAsync(token)).SingleOrDefault(x => x.StoreId == storeId);
        if (eligible is null || rows.Values.Any(x => x.WarehouseNo != eligible.WarehouseNo))
            throw new InvalidOperationException("Mağaza aktarım kapsamında değil veya deposu değişti.");
        var pending = rows.Values.Where(r => r.State == "Unchecked").ToArray();
        if (pending.Length == 0) return new(rows.Values.ToArray(), unknown, null, null);
        var cache = snapshots.Catalog(storeId);
        cache.Retry = null;
        var snapshot = await prices.ReviewProductsAsync(storeId, eligible.WarehouseNo, pending, rejectedAt, cache, token);
        var byBarcode = snapshot.Products.ToLookup(x => x.Barcode, StringComparer.Ordinal);
        var byStock = snapshot.Products.Where(x => !string.IsNullOrWhiteSpace(x.StockCode))
            .ToLookup(x => x.StockCode!.Trim(), StringComparer.OrdinalIgnoreCase);
        var preview = snapshot.Rows.ToLookup(x => x.Barcode, StringComparer.Ordinal);
        var verified = rows.Values.Select(row =>
        {
            var exact = byBarcode[row.Barcode].ToArray();
            var candidates = exact.Length > 0 ? exact : byStock[row.StockCode].ToArray();
            var value = candidates.Length == 1 && byBarcode[candidates[0].Barcode].Count() == 1
                ? preview[candidates[0].Barcode].SingleOrDefault() : null;
            return Evaluate(row, candidates, value);
        }).ToArray();
        token.ThrowIfCancellationRequested();
        if (snapshots.Catalog(storeId) != cache)
            throw new InvalidOperationException("Aktarım sırasında katalog değişti. Kontrolü tekrarlayın.");
        var ready = verified.Where(r => r.State == "Ready").Select(r => r.TargetBarcode).ToHashSet(StringComparer.Ordinal);
        if (ready.Count == 0) return new(verified, unknown, null, snapshot.GeneratedAtUtc);
        cache.Retry = snapshot with
        {
            Products = snapshot.Products.Where(p => ready.Contains(p.Barcode)).ToArray(),
            Rows = snapshot.Rows.Where(r => ready.Contains(r.Barcode)).ToArray(),
            TotalElements = ready.Count
        };
        return new(verified, unknown, snapshot.PreviewHash, snapshot.GeneratedAtUtc);
    }

    internal static TrendyolGoIssueRow Evaluate(TrendyolGoIssueRow row, Product[] candidates, TrendyolGoPriceStockRow? value)
    {
        if (row.State != "Unchecked") return row;
        var sale = row.Kind == "SaleStatus";
        if (candidates.Length == 0) return row with { State = sale ? "NotFound" : "Missing" };
        if (candidates.Length != 1 || value == null)
            return row with { State = "Inspect", Detail = "Birden fazla ürün eşleşti." };
        var product = candidates[0];
        row = row with { ProductName = value.ProductName, TargetBarcode = product.Barcode };
        if (!string.Equals(value.StockCode?.Trim(), row.StockCode, StringComparison.OrdinalIgnoreCase))
            return row with { State = "Inspect", Detail = "Mikro stok kodu uyuşmuyor." };
        if (sale) return row with { State = product.OnSale == false ? "Closed" : "Inspect",
            Detail = product.OnSale == true ? "Ürün hâlâ satışta." : product.OnSale == null ? "Satış durumu bilinmiyor." : null };
        if (!string.Equals(product.StockCode?.Trim(), row.StockCode, StringComparison.OrdinalIgnoreCase))
            return row with { State = "Inspect", Detail = "Katalog stok kodu uyuşmuyor." };
        if (!string.IsNullOrWhiteSpace(product.Rejection))
            return row with { State = "Rejected", Detail = product.Rejection };
        if (value.Status == "Unchanged") return row with { State = "Current" };
        if (value.Status != "Ready" || row.Kind is "StockOnly" or "CatalogThenStockOnly" ||
            row.Cause == "STOCK_CLOSED" || row.Cause == "UNKNOWN" && product.Price.HasValue)
            return row with { State = "Inspect", Detail = value.Reason ?? "Stok veya hata nedeni elle kontrol edilmeli." };
        return row with { State = "Ready" };
    }
}
