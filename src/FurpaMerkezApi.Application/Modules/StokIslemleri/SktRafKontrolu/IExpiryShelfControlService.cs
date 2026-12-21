using FurpaMerkezApi.Domain.Entities;

namespace FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;

public interface IExpiryShelfControlService
{
    Task<ExpiryShelfCapabilitiesDto> GetCapabilitiesAsync(CancellationToken cancellationToken);
    Task<ExpiryShelfListResponse> ListAsync(ExpiryShelfListRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<ExpiryShelfSuggestionDto>> SearchSuggestionsAsync(
        ExpiryShelfSuggestionRequest request,
        CancellationToken cancellationToken);
    Task<ExpiryShelfCheckDto> CreateAsync(ExpiryShelfCreateRequest request, CancellationToken cancellationToken);
    Task<ExpiryShelfCheckDto> GetAsync(Guid id, int? allowedWarehouseNo, CancellationToken cancellationToken);
    Task<IReadOnlyCollection<ExpiryShelfCheckDto>> HistoryAsync(
        int warehouseNo,
        string stockCode,
        int take,
        CancellationToken cancellationToken);
    Task<ExpiryShelfCheckDto> AddActionAsync(ExpiryShelfActionRequest request, CancellationToken cancellationToken);
}

public sealed record ExpiryShelfCapabilitiesDto(
    bool Enabled,
    int CriticalDays,
    int ApproachingDays,
    int TrackedDays,
    int RecheckAfterDays,
    IReadOnlyCollection<string> ActionTypes);

public sealed record ExpiryShelfListRequest(
    int? WarehouseNo,
    string? Status,
    string? Search,
    DateOnly? ExpiryFrom,
    DateOnly? ExpiryTo,
    int Take,
    bool IncludeMovementEstimates = false);

public sealed record ExpiryShelfListResponse(
    int TotalCount,
    ExpiryShelfSummaryDto Summary,
    IReadOnlyCollection<ExpiryShelfListItemDto> Items,
    IReadOnlyCollection<ExpiryShelfMovementEstimateDto>? MovementEstimates = null);

public sealed record ExpiryShelfMovementEstimateDto(
    int WarehouseNo,
    string StockCode,
    decimal ObservedQuantity,
    decimal? EnteredQuantity,
    decimal? ExitedQuantity,
    decimal? EstimatedRemaining,
    DateTime? CheckedAtUtc,
    string Status);

public sealed record ExpiryShelfSummaryDto(
    int Expired,
    int Critical,
    int Approaching,
    int RecheckDue,
    int Tracked,
    int Safe);

public sealed record ExpiryShelfListItemDto(
    Guid CheckId,
    Guid BatchId,
    int WarehouseNo,
    string StockCode,
    string StockName,
    string UnitName,
    string? Barcode,
    DateOnly ExpiryDate,
    decimal Quantity,
    int DaysRemaining,
    string Status,
    string CheckedByName,
    DateTime CheckedAtUtc,
    string? Note,
    string? LatestAction,
    DateTime? LatestActionAtUtc,
    bool RequiresIntegerQuantity = false);

public sealed record ExpiryShelfSuggestionRequest(int WarehouseNo, string? Search, bool OnlyExpiryFlagged, int Take);

public sealed record ExpiryShelfSuggestionDto(
    string StockCode,
    string StockName,
    string UnitName,
    bool RequiresIntegerQuantity,
    string? Barcode,
    bool IsExpiryFlagged,
    int? ShelfLifeDays,
    DateTime? LastCheckedAtUtc);

public sealed record ExpiryShelfCreateRequest(
    string ClientRequestId,
    int WarehouseNo,
    string StockCode,
    string? Barcode,
    string? Note,
    Guid UserId,
    IReadOnlyCollection<ExpiryShelfBatchInput> Batches);

public sealed record ExpiryShelfBatchInput(DateOnly ExpiryDate, decimal Quantity);

public sealed record ExpiryShelfActionRequest(
    Guid CheckId,
    Guid? BatchId,
    ExpiryShelfActionType Type,
    decimal? Quantity,
    string? Note,
    Guid UserId,
    int? AllowedWarehouseNo);

public sealed record ExpiryShelfCheckDto(
    Guid Id,
    string ClientRequestId,
    int WarehouseNo,
    string StockCode,
    string StockName,
    string UnitName,
    bool RequiresIntegerQuantity,
    string? Barcode,
    string? Note,
    Guid CheckedByUserId,
    string CheckedByName,
    DateTime CheckedAtUtc,
    IReadOnlyCollection<ExpiryShelfBatchDto> Batches,
    IReadOnlyCollection<ExpiryShelfActionDto> Actions);

public sealed record ExpiryShelfBatchDto(
    Guid Id,
    DateOnly ExpiryDate,
    decimal Quantity,
    int DaysRemaining,
    string Status);

public sealed record ExpiryShelfActionDto(
    Guid Id,
    Guid? BatchId,
    string Type,
    decimal? Quantity,
    string? Note,
    string PerformedByName,
    DateTime PerformedAtUtc);
