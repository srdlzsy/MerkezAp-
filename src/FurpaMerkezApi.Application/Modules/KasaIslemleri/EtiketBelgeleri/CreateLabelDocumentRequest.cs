namespace FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed record CreateLabelDocumentRequest(
    int WarehouseNo,
    IReadOnlyCollection<CreateLabelDocumentLineRequest> Lines,
    Guid? ClientRequestId = null,
    Guid? RequestedByUserId = null);

public sealed record CreateLabelDocumentLineRequest(
    string ProductCode);
