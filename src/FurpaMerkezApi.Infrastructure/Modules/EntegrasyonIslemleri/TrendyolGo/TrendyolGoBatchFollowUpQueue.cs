using System.Text.Json;
using System.Text.RegularExpressions;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBatchFollowUpQueue(
    AuthDbContext authDbContext,
    IClock clock,
    TrendyolGoDirectDelivery? direct = null) : ITrendyolGoBatchWorkflowQueries
{
    internal TrendyolGoDirectDelivery? Direct => direct;

    public Task<Guid> EnqueuePriceStockAsync(
        string batchRequestId,
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items,
        CancellationToken cancellationToken,
        bool autoCreateMissingCatalog = false,
        bool allowAlternateBarcodeRecovery = true) =>
        EnqueueAsync(
            TrendyolGoBatchFollowUpKind.PriceStock,
            batchRequestId,
            storeId,
            warehouseNo,
            new TrendyolGoBatchFollowUpPayload(items, [], autoCreateMissingCatalog, allowAlternateBarcodeRecovery),
            cancellationToken);

    public Task<Guid> EnqueueCatalogThenPriceStockAsync(
        string batchRequestId,
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items,
        IReadOnlyCollection<string> catalogBarcodes,
        CancellationToken cancellationToken) =>
        EnqueueAsync(
            TrendyolGoBatchFollowUpKind.CatalogThenPriceStock,
            batchRequestId,
            storeId,
            warehouseNo,
            new TrendyolGoBatchFollowUpPayload(items, catalogBarcodes, false),
            cancellationToken);

    public Task<Guid> EnqueueCatalogThenStockOnlyAsync(
        string batchRequestId,
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items,
        IReadOnlyCollection<string> catalogBarcodes,
        CancellationToken cancellationToken) =>
        EnqueueAsync(
            TrendyolGoBatchFollowUpKind.CatalogThenStockOnly,
            batchRequestId,
            storeId,
            warehouseNo,
            new TrendyolGoBatchFollowUpPayload(items, catalogBarcodes, false),
            cancellationToken);

    public Task<Guid> EnqueueSaleStatusAsync(
        string batchRequestId,
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items,
        CancellationToken cancellationToken) =>
        EnqueueAsync(
            TrendyolGoBatchFollowUpKind.SaleStatus,
            batchRequestId,
            storeId,
            warehouseNo,
            new TrendyolGoBatchFollowUpPayload(items, [], false),
            cancellationToken);

    public Task<Guid> EnqueueStockOnlyAsync(
        string batchRequestId,
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items,
        CancellationToken cancellationToken,
        bool autoCreateMissingCatalog = true,
        bool allowAlternateBarcodeRecovery = true) =>
        EnqueueAsync(
            TrendyolGoBatchFollowUpKind.StockOnly,
            batchRequestId,
            storeId,
            warehouseNo,
            new TrendyolGoBatchFollowUpPayload(items, [], autoCreateMissingCatalog, allowAlternateBarcodeRecovery),
            cancellationToken);

    private static readonly Regex SucceededCountRegex = new(@"Basarili\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FailedCountRegex = new(@"Hatali\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PendingCountRegex = new(@"Bekleyen\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AlternateRecoveredRegex = new(@"Farkli\s+barkodla\s+kayitli\s+(\d+)\s+urun", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CatalogCreatedRegex = new(@"Katalogda\s+olmayan\s+(\d+)\s+urun", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<IReadOnlyCollection<TrendyolGoBatchWorkflowDto>> ListAsync(
        int take,
        CancellationToken cancellationToken,
        int historySkip = 0)
    {
        if (direct is not null) return [];
        take = Math.Clamp(take, 1, 500);
        var query = authDbContext.TrendyolGoBatchFollowUpTasks
            .AsNoTracking()
            .Select(item => new
            {
                item.Id, item.Kind, item.BatchRequestId, item.StoreId, item.WarehouseNo,
                item.Status, item.AttemptCount, item.NextAttemptAtUtc, item.LastError,
                item.ResultSummary, item.CreatedAtUtc, item.CompletedAtUtc
            });
        var active = await query.Where(item => item.Status == TrendyolGoBatchFollowUpStatus.Pending ||
                item.Status == TrendyolGoBatchFollowUpStatus.Processing)
            .ToArrayAsync(cancellationToken);
        var history = await query.Where(item => item.Status != TrendyolGoBatchFollowUpStatus.Pending &&
                item.Status != TrendyolGoBatchFollowUpStatus.Processing)
            .OrderByDescending(item => item.CreatedAtUtc).ThenBy(item => item.Id)
            .Skip(Math.Max(0, historySkip)).Take(take)
            .ToArrayAsync(cancellationToken);

        return history.Concat(active).DistinctBy(item => item.Id).OrderByDescending(item => item.CreatedAtUtc)
            .Select(item =>
            {
                var summaryText = item.ResultSummary ?? string.Empty;
                var reporting = ReadReporting(item.Status, summaryText, item.LastError);
                return new TrendyolGoBatchWorkflowDto(
                    item.Id,
                    item.Kind.ToString(),
                    item.BatchRequestId,
                    item.StoreId,
                    item.WarehouseNo,
                    item.Status.ToString(),
                    item.AttemptCount,
                    item.NextAttemptAtUtc,
                    item.LastError,
                    item.ResultSummary,
                    item.CreatedAtUtc,
                    item.CompletedAtUtc,
                    reporting.SucceededItemCount,
                    reporting.FailedItemCount,
                    TryReadCount(AlternateRecoveredRegex, summaryText),
                    TryReadCount(CatalogCreatedRegex, summaryText),
                    reporting.Groups,
                    reporting);
            })
            .ToArray();
    }

    internal static TrendyolGoBatchReportingDto ReadReporting(
        TrendyolGoBatchFollowUpStatus status, string? summary, string? error)
    {
        int? Count(Regex pattern) => TryReadCount(pattern, error ?? "") ?? TryReadCount(pattern, summary ?? "");
        return TrendyolGoBatchReporting.FromWorkflow(status.ToString(),
            Count(SucceededCountRegex), Count(FailedCountRegex),
            TrendyolGoWorkflowIssueClassifier.Classify(error), Count(PendingCountRegex));
    }

    private static int? TryReadCount(Regex regex, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = regex.Match(text);
        return match.Success && int.TryParse(match.Groups[1].Value, out var count) ? count : null;
    }

    private async Task<Guid> EnqueueAsync(
        TrendyolGoBatchFollowUpKind kind,
        string batchRequestId,
        long storeId,
        int warehouseNo,
        TrendyolGoBatchFollowUpPayload payload,
        CancellationToken cancellationToken)
    {
        if (direct is not null)
            return direct.Track(kind, batchRequestId.Trim(), storeId, warehouseNo, payload);

        _ = cancellationToken; // Upstream accepted the batch; persist tracking even if the HTTP client disconnects.
        using var persistenceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var persistenceToken = persistenceTimeout.Token;
        var normalizedBatchId = batchRequestId.Trim();
        var existingId = await authDbContext.TrendyolGoBatchFollowUpTasks
            .Where(item => item.BatchRequestId == normalizedBatchId)
            .Select(item => (Guid?)item.Id)
            .SingleOrDefaultAsync(persistenceToken);
        if (existingId.HasValue)
        {
            return existingId.Value;
        }

        var task = new TrendyolGoBatchFollowUpTask(
            Guid.NewGuid(),
            kind,
            normalizedBatchId,
            storeId,
            warehouseNo,
            JsonSerializer.Serialize(payload),
            clock.UtcNow);
        authDbContext.TrendyolGoBatchFollowUpTasks.Add(task);
        await authDbContext.SaveChangesAsync(persistenceToken);
        return task.Id;
    }
}

internal sealed record TrendyolGoBatchFollowUpPayload(
    IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> Items,
    IReadOnlyCollection<string> CatalogBarcodes,
    bool AutoCreateMissingCatalog = false,
    bool AllowAlternateBarcodeRecovery = true,
    bool FailedOnly = false);

internal sealed record TrendyolGoDeferredPriceStockItem(
    string Barcode,
    string StockCode,
    decimal SellingPrice,
    int Quantity,
    int UnitPointer,
    string UnitName,
    int SalesBlocked,
    int OrderBlocked,
    int GoodsAcceptanceBlocked,
    DateTime? PriceUpdatedAtUtc,
    DateTime? WarehouseUpdatedAtUtc,
    int PriceListNo)
{
    public BranchPosPriceItem ToBranchPosItem() => new(
        StockCode,
        SellingPrice,
        UnitPointer,
        UnitName,
        SalesBlocked,
        OrderBlocked,
        GoodsAcceptanceBlocked,
        PriceUpdatedAtUtc,
        WarehouseUpdatedAtUtc,
        PriceListNo);
}
