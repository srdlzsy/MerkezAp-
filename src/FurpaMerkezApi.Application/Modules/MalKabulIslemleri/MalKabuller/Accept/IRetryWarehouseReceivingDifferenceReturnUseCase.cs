namespace FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;

public interface IRetryWarehouseReceivingDifferenceReturnUseCase
{
    Task<AcceptWarehouseReceivingResponse> ExecuteAsync(
        int warehouseNo, string documentSerie, int documentOrderNo, CancellationToken cancellationToken);
}
