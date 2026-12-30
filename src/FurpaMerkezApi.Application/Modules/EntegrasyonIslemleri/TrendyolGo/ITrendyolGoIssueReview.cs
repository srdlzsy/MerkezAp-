namespace FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

public interface ITrendyolGoIssueReview
{
    Task<TrendyolGoIssueReviewResult> ReviewAsync(TrendyolGoIssueReviewRequest request, CancellationToken token);
}

public sealed record TrendyolGoIssueReviewRequest(DateOnly Date, long? StoreId = null,
    bool Verify = false, string[]? BatchIds = null);

public sealed record TrendyolGoIssueReviewResult(
    IReadOnlyList<TrendyolGoIssueRow> Items, int UnidentifiedBatches,
    string? PreviewHash, DateTime? VerifiedAtUtc);

public sealed record TrendyolGoIssueRow(long StoreId, int WarehouseNo, string Barcode, string StockCode,
    string Kind, string Cause, string State, string? Detail = null, string? TargetBarcode = null,
    string? ProductName = null);
