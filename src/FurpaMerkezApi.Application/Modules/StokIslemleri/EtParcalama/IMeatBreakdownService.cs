namespace FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;

public interface IMeatBreakdownService
{
    Task<IReadOnlyCollection<MeatBreakdownTemplateDto>> ListTemplatesAsync(
        int? warehouseNo,
        bool includeInactive,
        CancellationToken cancellationToken);

    Task<MeatBreakdownTemplateDto> SaveTemplateAsync(
        SaveMeatBreakdownTemplateRequest request,
        string updatedBy,
        CancellationToken cancellationToken);

    Task<MeatBreakdownSourceSummaryDto> GetSourceSummaryAsync(
        int warehouseNo,
        string sourceStockCode,
        CancellationToken cancellationToken);

    Task<MeatBreakdownPreviewDto> PreviewAsync(
        MeatBreakdownPreviewRequest request,
        CancellationToken cancellationToken);

    Task<MeatBreakdownDocumentDetailDto> CreateAsync(
        CreateMeatBreakdownRequest request,
        CancellationToken cancellationToken);

    Task<MeatBreakdownReportDto> GetReportAsync(
        MeatBreakdownListRequest request,
        CancellationToken cancellationToken);

    Task<MeatBreakdownDocumentDetailDto> GetDetailAsync(
        int warehouseNo,
        string documentSerie,
        int documentOrderNo,
        CancellationToken cancellationToken);
}
