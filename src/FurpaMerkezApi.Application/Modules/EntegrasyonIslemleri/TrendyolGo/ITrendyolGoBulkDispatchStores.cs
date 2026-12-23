namespace FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

public interface ITrendyolGoBulkDispatchStores
{
    Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> ListAsync(CancellationToken cancellationToken);
}
