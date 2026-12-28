using FurpaMerkezApi.Application.Modules.SevkIslemleri.Common;

namespace FurpaMerkezApi.Application.Modules.MalKabulIslemleri.DepoMalKabulleri.Detail;

public sealed record IncomingEDespatchIdentity(
    int TargetWarehouseNo, int SourceWarehouseNo, string DocumentSerie, int DocumentOrderNo, bool IsReturn);

public interface IGetPendingWarehouseReceivingDetailUseCase
{
    Task<IncomingEDespatchIdentity> ResolveEDespatchAsync(
        WarehouseShippingDetailRequest request, CancellationToken cancellationToken);

    Task<WarehouseShippingDetailDto> ExecuteAsync(
        WarehouseShippingDetailRequest request,
        CancellationToken cancellationToken);
}
