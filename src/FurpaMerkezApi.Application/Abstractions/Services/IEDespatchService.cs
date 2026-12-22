namespace FurpaMerkezApi.Application.Abstractions.Services;

public interface IEDespatchService
{
    Task<SendEDespatchResponse> SendAsync(
        SendEDespatchRequest request,
        CancellationToken cancellationToken = default);

    Task<GetEDespatchPdfResponse> GetPdfAsync(
        GetEDespatchPdfRequest request,
        CancellationToken cancellationToken = default);

    Task<DocumentHtmlResponse> GetHtmlAsync(
        GetEDespatchPdfRequest request,
        CancellationToken cancellationToken = default);

    Task<GetEDespatchStatusResponse> GetStatusAsync(
        GetEDespatchStatusRequest request,
        CancellationToken cancellationToken = default);
}
