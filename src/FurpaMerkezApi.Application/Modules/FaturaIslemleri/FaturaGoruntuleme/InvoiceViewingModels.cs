using FurpaMerkezApi.Application.Modules.FaturaIslemleri.Common;

namespace FurpaMerkezApi.Application.Modules.FaturaIslemleri.FaturaGoruntuleme;

public sealed record InvoiceViewingListRequest(
    DateTime StartDate,
    DateTime EndDate,
    bool? IsProcessed,
    bool? IsPrinted,
    string? InvoiceId,
    string? DespatchId,
    string? CustomerTitle,
    string? CustomerTcknVkn,
    string? DocumentId,
    string? OrderDocumentId,
    string? Status,
    string? InvoiceType,
    decimal? MinInvoiceTotal,
    decimal? MaxInvoiceTotal,
    bool? HasDespatchId,
    InvoiceViewingSearchField? SearchField,
    string? SearchText,
    int PageNumber,
    int PageSize,
    bool ApplyDateFilterWithSearch = false,
    bool CheckMikroStatus = false,
    bool Paginate = false);

public sealed record InvoiceViewingSynchronizationRequest(
    DateTime StartDate,
    DateTime EndDate,
    bool IncludeStatuses);

public sealed record InvoiceViewingSynchronizationResponse(
    DateTime StartDate,
    DateTime EndDate,
    bool IncludeStatuses,
    int SourceTotalCount,
    int FetchedCount,
    int MatchedCount,
    int SkippedInvoiceDateOutOfRangeCount,
    int SkippedDuplicateDocumentCount,
    int InsertedCount,
    int UpdatedCount);

public sealed record InvoiceViewingSynchronizationProgressResponse(
    bool IsRunning,
    string Status,
    DateTime? StartDate,
    DateTime? EndDate,
    bool? IncludeStatuses,
    DateTime? QueryStartDate,
    DateTime? QueryEndDate,
    int PageIndex,
    int PageNumber,
    int PageSize,
    int TotalCount,
    int TotalPage,
    int FetchedCount,
    int MatchedCount,
    int SkippedInvoiceDateOutOfRangeCount,
    int SkippedDuplicateDocumentCount,
    int InsertedCount,
    int UpdatedCount,
    int LastPageItemCount,
    int LastPageMatchedCount,
    int LastPageSkippedInvoiceDateOutOfRangeCount,
    int LastPageSkippedDuplicateDocumentCount,
    int LastPageInsertedCount,
    int LastPageUpdatedCount,
    decimal ProgressPercent,
    DateTime? StartedAtUtc,
    DateTime? LastUpdatedAtUtc,
    DateTime? FinishedAtUtc,
    long ElapsedMs,
    string Message,
    bool? AutomaticSynchronizationEnabled = null,
    DateTime? SchedulerLastCheckedAtUtc = null,
    DateTime? SchedulerLastCheckedLocal = null,
    string? SchedulerStatus = null,
    string? SchedulerMessage = null,
    string? SchedulerCurrentSlot = null,
    string? SchedulerNextSlot = null,
    string? SchedulerLastQueuedSlot = null,
    DateTime? SchedulerLastQueuedAtUtc = null,
    string? SchedulerLastSkippedSlot = null,
    DateTime? SchedulerLastSkippedAtUtc = null,
    string? SchedulerLastMissedSlot = null,
    DateTime? SchedulerLastMissedAtUtc = null);

public sealed record InvoiceViewingDetailRequest(string DocumentId);

public sealed record InvoiceViewingRenderRequest(
    string DocumentId,
    InvoiceDocumentProfile Profile,
    bool? PreferEmbeddedXslt,
    bool FallbackToDefaultXslt);

public sealed record InvoiceViewingPrintedStateRequest(
    string DocumentId,
    bool IsPrinted,
    string Source);

public sealed record InvoiceViewingListResponse(
    int TotalCount,
    int PageNumber,
    int PageSize,
    IReadOnlyCollection<InvoiceViewingListItemDto> Items);

public sealed record InvoiceViewingListItemDto(
    string DocumentId,
    string InvoiceId,
    string CustomerTitle,
    string CustomerTcknVkn,
    DateTime? CreateDate,
    DateTime? InvoiceDate,
    string InvoiceType,
    decimal InvoiceTotal,
    string DespatchId,
    bool IsProcessed,
    bool IsPrinted,
    bool IsStandard,
    string StatusCode,
    string Status,
    string EnvelopeIdentifier,
    string EnvelopeStatusCode,
    string Message,
    decimal TaxTotal,
    decimal TaxExclusiveAmount,
    string DocumentCurrencyCode,
    decimal ExchangeRate,
    string OrderDocumentId,
    bool IsArchived,
    string InvoiceTipType,
    int InvoiceTipTypeCode,
    bool? IsSeen,
    bool? IsProcessedInMikro = null,
    string? MikroDocumentNo = null,
    DateTime? MikroDocumentDate = null,
    decimal? MikroTotal = null,
    decimal? MikroAmountDifference = null);

public sealed record InvoiceViewingDetailDto(
    InvoiceViewingListItemDto Summary,
    InvoiceRenderedDocumentDto Document);

public sealed record InvoiceViewingPrintedStateResponse(
    InvoiceViewingListItemDto Summary,
    string Source);

public enum InvoiceViewingSearchField
{
    InvoiceDate = 0,
    InvoiceId = 1,
    CustomerTitle = 2,
    CustomerTcknVkn = 3,
    InvoiceTotal = 4,
    DespatchId = 5,
    Any = 6,
    Status = 7,
    InvoiceType = 8,
    EnvelopeIdentifier = 9,
    OrderDocumentId = 10,
    Message = 11,
    DocumentId = 12
}
