namespace FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;

public interface IYeniKasaAnalizleriService
{
    Task<IReadOnlyCollection<YeniKasaSubeDto>> GetSubelerAsync(int? warehouseNo, CancellationToken cancellationToken);

    Task<YeniKasaDashboardOzetDto> GetDashboardOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<YeniKasaCiroOzetItemDto>> GetCiroOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<YeniKasaKasaOzetItemDto>> GetKasaOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<YeniKasaFisMutabakatItemDto>> GetFisMutabakatiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<YeniKasaAnomalyItemDto>> GetAnomalilerAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<YeniKasaPaymentMethodItemDto>> GetOdemeTipleriAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<YeniKasaSaglikOzetItemDto>> GetSaglikOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken);

    Task<YeniKasaFisDetayDto?> GetFisDetayiAsync(
        YeniKasaFisDetayRequest request,
        CancellationToken cancellationToken);
}
