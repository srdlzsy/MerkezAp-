namespace FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;

public sealed record AcceptWarehouseReceivingResponse(
    string DocumentSerie,
    int DocumentOrderNo,
    int WarehouseNo,
    int SourceWarehouseNo,
    int TransitWarehouseNo,
    byte ShippingState,
    bool IsReturn,
    int LineCount,
    double TotalShippedQuantity,
    double TotalReceivedQuantity,
    double TotalMissingQuantity,
    double TotalExcessQuantity,
    bool HasDiscrepancy,
    string DifferenceResolutionStatus,
    string WriteConnectionName,
    IReadOnlyCollection<AcceptWarehouseReceivingLineResultDto> Lines,
    WarehouseReceivingDifferenceReturnDto? DifferenceReturn = null);

public sealed record WarehouseReceivingDifferenceReturnDto(
    string Status,
    string? DocumentSerie = null,
    int? DocumentOrderNo = null,
    string? Message = null);

public sealed record AcceptWarehouseReceivingLineResultDto(
    Guid MovementGuid,
    int LineNo,
    string StockCode,
    double ShippedQuantity,
    double ReceivedQuantity,
    double DifferenceQuantity,
    string DifferenceType);
