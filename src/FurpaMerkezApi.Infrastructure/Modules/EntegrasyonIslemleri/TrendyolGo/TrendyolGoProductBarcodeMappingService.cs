using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoProductBarcodeMappingService(
    AuthDbContext authDbContext,
    IClock clock,
    TrendyolGoStorageMode? storageMode = null)
{
    public async Task<TrendyolGoDirectPriceStockItem[]> ApplyAsync(
        long storeId,
        IReadOnlyCollection<TrendyolGoDirectPriceStockItem> items,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return [];
        }

        if (storageMode?.Enabled == false)
            return items.DistinctBy(item => item.Barcode, StringComparer.Ordinal).ToArray();

        var stockCodes = items.Select(item => item.StockCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var mappings = await authDbContext.TrendyolGoProductBarcodeMappings
            .AsNoTracking()
            .Where(item => item.StoreId == storeId && item.IsActive && stockCodes.Contains(item.StockCode))
            .ToArrayAsync(cancellationToken);
        var byStockAndUnit = mappings.ToDictionary(
            item => new StockUnitKey(item.StockCode, item.UnitPointer),
            item => item.TrendyolBarcode);

        return items
            .Select(item => byStockAndUnit.TryGetValue(
                    new StockUnitKey(item.StockCode, item.UnitPointer), out var barcode)
                ? item with { Barcode = barcode }
                : item)
            .DistinctBy(item => item.Barcode, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task RememberAsync(
        long storeId,
        IReadOnlyCollection<LearnedBarcodeMapping> mappings,
        CancellationToken cancellationToken)
    {
        if (storageMode?.Enabled == false || mappings.Count == 0)
        {
            return;
        }

        var normalized = mappings
            .Where(item => !string.IsNullOrWhiteSpace(item.StockCode) &&
                           !string.IsNullOrWhiteSpace(item.MikroBarcode) &&
                           !string.IsNullOrWhiteSpace(item.TrendyolBarcode) &&
                           item.UnitPointer > 0)
            .DistinctBy(item => new StockUnitKey(item.StockCode, item.UnitPointer))
            .ToArray();
        if (normalized.Length == 0)
        {
            return;
        }

        var stockCodes = normalized.Select(item => item.StockCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var existing = await authDbContext.TrendyolGoProductBarcodeMappings
            .Where(item => item.StoreId == storeId && stockCodes.Contains(item.StockCode))
            .ToArrayAsync(cancellationToken);
        var byStockAndUnit = existing.ToDictionary(
            item => new StockUnitKey(item.StockCode, item.UnitPointer));
        var now = clock.UtcNow;

        foreach (var mapping in normalized)
        {
            var key = new StockUnitKey(mapping.StockCode, mapping.UnitPointer);
            if (byStockAndUnit.TryGetValue(key, out var entity))
            {
                entity.Update(mapping.MikroBarcode, mapping.TrendyolBarcode, mapping.MatchSource, now);
                continue;
            }

            authDbContext.TrendyolGoProductBarcodeMappings.Add(new TrendyolGoProductBarcodeMapping(
                Guid.NewGuid(),
                storeId,
                mapping.StockCode,
                mapping.UnitPointer,
                mapping.MikroBarcode,
                mapping.TrendyolBarcode,
                mapping.MatchSource,
                now));
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
    }

    internal sealed record LearnedBarcodeMapping(
        string StockCode,
        int UnitPointer,
        string MikroBarcode,
        string TrendyolBarcode,
        string MatchSource = "StockCodeAndUnit");

    private readonly record struct StockUnitKey(string StockCode, int UnitPointer)
    {
        public bool Equals(StockUnitKey other) =>
            UnitPointer == other.UnitPointer &&
            string.Equals(StockCode, other.StockCode, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(StockCode), UnitPointer);
    }
}
