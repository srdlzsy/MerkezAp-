using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBulkDispatchStores(
    FurpaDbContext furpaDbContext,
    TrendyolGoRuntimeSettingsProvider runtimeSettingsProvider,
    IOptionsMonitor<TrendyolGoOptions> options) : ITrendyolGoBulkDispatchStores
{
    public async Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> ListAsync(CancellationToken cancellationToken)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var settings = options.CurrentValue;
        HashSet<int>? onlineWarehouses = null;
        if (settings.BulkDispatchOnlineBranchesOnly)
        {
            var rows = await furpaDbContext.Database.SqlQuery<int>($"""
                SELECT DISTINCT Sube_No AS [Value]
                FROM dbo.Sube_Kasa_Tanimlari
                WHERE online_satis_yapabilir = 1
                """).ToArrayAsync(cancellationToken);
            onlineWarehouses = rows.ToHashSet();
        }
        return Filter(runtime.Stores.Select(store => new TrendyolGoStoreMappingDto(
            store.StoreId, store.WarehouseNo, store.StoreName)), onlineWarehouses,
            settings.BulkDispatchExcludedWarehouseNos);
    }

    internal static IReadOnlyCollection<TrendyolGoStoreMappingDto> Filter(
        IEnumerable<TrendyolGoStoreMappingDto> stores, IReadOnlySet<int>? onlineWarehouses,
        IReadOnlyCollection<int> excludedWarehouses) =>
        stores.Where(store => !excludedWarehouses.Contains(store.WarehouseNo) &&
                (onlineWarehouses is null || onlineWarehouses.Contains(store.WarehouseNo)))
            .DistinctBy(store => store.StoreId).OrderBy(store => store.WarehouseNo).ToArray();
}
