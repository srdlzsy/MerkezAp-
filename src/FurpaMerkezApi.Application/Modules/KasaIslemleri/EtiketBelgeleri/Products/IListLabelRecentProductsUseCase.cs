namespace FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Products;

public interface IListLabelRecentProductsUseCase
{
    Task<IReadOnlyCollection<LabelDocumentProductDto>> ExecuteAsync(
        LabelRecentProductRequest request,
        CancellationToken cancellationToken);
}
