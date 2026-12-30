using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBatchFollowUpProcessor(
    AuthDbContext authDbContext,
    MikroDbContext mikroDbContext,
    ITrendyolGoIntegrationService trendyol,
    ITrendyolGoPriceStockSnapshotRefresher snapshotRefresher,
    TrendyolGoPriceStockSnapshotCoordinator snapshotCoordinator,
    ITrendyolGoCatalogWorkbench catalogWorkbench,
    TrendyolGoBranchPosPriceSyncService branchPosPriceSync,
    TrendyolGoBatchFollowUpQueue queue,
    TrendyolGoProductBarcodeMappingService barcodeMappingService,
    IClock clock,
    ILogger<TrendyolGoBatchFollowUpProcessor> logger,
    Microsoft.Extensions.Options.IOptionsMonitor<TrendyolGoOptions> options,
    TrendyolGoPriceStockWorkbench workbench)
{
    private static readonly TimeSpan MaximumTrackingAge = TimeSpan.FromHours(3.75);
    private const int TargetedStockCodeLookupLimit = 250;
    private const int TargetedStockCodeLookupParallelism = 6;

    internal static TimeSpan ResolvePollDelay(int attemptCount) => attemptCount switch
    {
        <= 1 => TimeSpan.FromSeconds(5),
        <= 3 => TimeSpan.FromSeconds(10),
        _ => TimeSpan.FromSeconds(20)
    };

    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var candidates = await authDbContext.TrendyolGoBatchFollowUpTasks
            .AsNoTracking()
            .Where(item =>
                (item.Status == TrendyolGoBatchFollowUpStatus.Pending ||
                 item.Status == TrendyolGoBatchFollowUpStatus.Processing) &&
                item.NextAttemptAtUtc <= now)
            .OrderBy(item => item.NextAttemptAtUtc).ThenBy(item => item.CreatedAtUtc).ThenBy(item => item.Id)
            .Select(item => new { item.Id, item.Status, item.CreatedAtUtc, item.BatchRequestId, item.AttemptCount })
            .Take(20).ToArrayAsync(cancellationToken);
        foreach (var candidate in candidates)
        {
            await using var lease = await TrendyolGoBatchProcessingLock.TryAcquireAsync(
                authDbContext, candidate.Id, cancellationToken);
            if (lease is null) continue;
            if (await ProcessClaimedAsync(candidate.Id, candidate.Status, candidate.CreatedAtUtc,
                candidate.BatchRequestId, candidate.AttemptCount, now, lease.Token) != 0) return 1;
        }
        return 0;
    }

    private async Task<int> ProcessClaimedAsync(Guid id, TrendyolGoBatchFollowUpStatus status,
        DateTime created, string batchId, int attempts, DateTime now, CancellationToken cancellationToken)
    {
        var claimed = await authDbContext.TrendyolGoBatchFollowUpTasks
            .Where(item => item.Id == id &&
                           item.Status == status &&
                           item.NextAttemptAtUtc <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, TrendyolGoBatchFollowUpStatus.Processing)
                .SetProperty(item => item.NextAttemptAtUtc, now.AddMinutes(2)), cancellationToken);
        if (claimed == 0)
        {
            return 0;
        }

        // Poll without reading the entire product list until the package has a final result.
        TrendyolGoBatchFollowUpTask task;
        BranchPosPriceItem[] verifiedPosItems = [];
        try
        {
            if (now - created >= MaximumTrackingAge)
            {
                task = await authDbContext.TrendyolGoBatchFollowUpTasks.SingleAsync(x => x.Id == id, cancellationToken);
                task.MarkFailed("Trendyol paket sonucu takip süresi içinde doğrulanamadı. " + task.LastError, now);
                await authDbContext.SaveChangesAsync(cancellationToken);
                return 1;
            }

            var response = await trendyol.GetProductBatchResultAsync(TrendyolGoBatchFollowUpQueue.ProviderId(batchId), cancellationToken);
            var parsed = TrendyolGoBatchResultParser.Parse(response);
            if (!parsed.IsFailed && !parsed.IsCompleted)
            {
                var next = clock.UtcNow.Add(ResolvePollDelay(attempts));
                string? error = parsed.Status is "COMPLETED" or "SUCCESS" or "SUCCEEDED" && parsed.Reporting?.PendingItemCount is not > 0
                    ? "Paket sonucu eksik veya tutarsız." : null;
                await authDbContext.TrendyolGoBatchFollowUpTasks
                    .Where(x => x.Id == id && x.Status == TrendyolGoBatchFollowUpStatus.Processing)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, TrendyolGoBatchFollowUpStatus.Pending)
                        .SetProperty(x => x.AttemptCount, x => x.AttemptCount + 1)
                        .SetProperty(x => x.LastError, error)
                        .SetProperty(x => x.NextAttemptAtUtc, next), cancellationToken);
                return 1;
            }

            task = await authDbContext.TrendyolGoBatchFollowUpTasks.SingleAsync(x => x.Id == id, cancellationToken);
            var payload = DeserializePayload(task);
            if (parsed.IsFailed)
            {
                task.MarkFailed(BuildFailureMessage(parsed), now);
            }
            else if (!MatchesSubmission(payload, parsed))
            {
                task.ScheduleRetry("Paket sonucu gönderilen barkodlarla uyuşmuyor.",
                    clock.UtcNow.Add(ResolvePollDelay(task.AttemptCount)));
            }
            else
            {
                if (payload.CatalogBarcodes.Count > 0)
                    parsed = StoreResult(payload, parsed);
                switch (task.Kind)
                {
                    case TrendyolGoBatchFollowUpKind.PriceStock:
                        verifiedPosItems = SelectSuccessfulItems(payload.Items, parsed)
                            .Select(item => item.ToBranchPosItem()).ToArray();
                        await CompletePriceStockAsync(task, payload, parsed, verifiedPosItems, cancellationToken);
                        break;
                    case TrendyolGoBatchFollowUpKind.CatalogThenPriceStock:
                    case TrendyolGoBatchFollowUpKind.CatalogThenStockOnly:
                        await CompleteCatalogAndQueuePriceStockAsync(task, payload, parsed, cancellationToken);
                        break;
                    case TrendyolGoBatchFollowUpKind.SaleStatus:
                        await CompleteSaleStatusAsync(task, payload, parsed, cancellationToken);
                        break;
                    case TrendyolGoBatchFollowUpKind.StockOnly:
                        await CompleteStockOnlyAsync(task, payload, parsed, cancellationToken);
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported Trendyol Go batch kind: {task.Kind}.");
                }
            }

            if (task.Status == TrendyolGoBatchFollowUpStatus.Succeeded && options.CurrentValue.QueueMaintenance.Enabled)
                task.DiscardSucceededPayload();
            else if (task.Status is TrendyolGoBatchFollowUpStatus.PartiallySucceeded or TrendyolGoBatchFollowUpStatus.Failed
                     && parsed.IsCompleted && parsed.FailedBarcodes.Count > 0 && parsed.FailedBarcodes.Count == parsed.FailedItemCount)
            {
                var rejected = payload.Items.Where(item => parsed.FailedBarcodes.Contains(item.Barcode)).ToArray();
                if (rejected.Length == parsed.FailedItemCount)
                {
                    var codes = rejected.ToDictionary(x => x.Barcode, x =>
                        TrendyolGoWorkflowIssueClassifier.ClassifyOne(
                            parsed.FailureReasonsByBarcode?.GetValueOrDefault(x.Barcode)?.FirstOrDefault() ?? "UPSTREAM_REJECTED").Code);
                    task.SetFailureDetails(JsonSerializer.Serialize(payload with
                    {
                        Items = rejected, CatalogBarcodes = [], FailedOnly = true, IssueCodes = codes
                    }));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Do not persist staged POS work or a compacted payload on the retry path.
            authDbContext.ChangeTracker.Clear();
            task = await authDbContext.TrendyolGoBatchFollowUpTasks.SingleAsync(x => x.Id == id, cancellationToken);
            // Catalog recovery is independent of delivery of the already confirmed prices.
            // A subsequent poll reuses the same source id, even when recovery failed mid-request.
            if (verifiedPosItems.Length > 0)
                await branchPosPriceSync.StageForBatchAsync(task, verifiedPosItems, cancellationToken);
            var failureTime = clock.UtcNow;
            if (failureTime - task.CreatedAtUtc >= MaximumTrackingAge)
            {
                task.MarkFailed(exception.Message, failureTime);
            }
            else
            {
                task.ScheduleRetry(exception.Message, failureTime.Add(ResolvePollDelay(task.AttemptCount)));
            }

            await authDbContext.SaveChangesAsync(cancellationToken);
            logger.LogWarning(
                exception,
                "Trendyol Go batch follow-up deferred. BatchRequestId={BatchRequestId}, Kind={Kind}",
                task.BatchRequestId,
                task.Kind);
            return 1;
        }

        // If this commit fails the claim expires and the complete operation is retried.
        await authDbContext.SaveChangesAsync(cancellationToken);
        return 1;
    }

    private async Task CompletePriceStockAsync(
        TrendyolGoBatchFollowUpTask task,
        TrendyolGoBatchFollowUpPayload payload,
        TrendyolGoParsedBatchResult parsed,
        BranchPosPriceItem[] successfulItems,
        CancellationToken cancellationToken)
    {
        var recovery = await RecoverMissingProductsAsync(
            task,
            payload,
            parsed,
            cancellationToken);
        var posQueued = false;
        if (successfulItems.Length > 0)
        {
            posQueued = await branchPosPriceSync.StageForBatchAsync(
                task,
                successfulItems,
                cancellationToken);
        }

        var completedAt = clock.UtcNow;
        var posNote = posQueued
            ? "Basarili urunler sube POS kuyruguna yazildi."
            : successfulItems.Length > 0
                ? "Sube kasa aktarimi kapali."
                : "Sube POS kuyruguna urun yazilmadi.";
        var summary =
            $"TGO fiyat/stok batch tamamlandi. {BuildCountSummary(parsed, successfulItems.Length)} " +
            posNote +
            (recovery.AlternateBarcodeRecoveredCount > 0
                ? $" Farkli barkodla kayitli {recovery.AlternateBarcodeRecoveredCount} urun Trendyol barkodu ile otomatik yeniden gonderildi."
                : string.Empty) +
            (recovery.CatalogCreatedCount > 0
                ? $" Katalogda olmayan {recovery.CatalogCreatedCount} urun otomatik katalog akisina alindi."
                : !string.IsNullOrWhiteSpace(recovery.CatalogFailureMessage)
                    ? $" Otomatik katalog acilamadi: {recovery.CatalogFailureMessage}"
                    : string.Empty);

        if (parsed.FailedItemCount > 0)
        {
            var error = BuildFailureMessage(parsed);
            if (!string.IsNullOrWhiteSpace(recovery.CatalogFailureMessage))
            {
                error = $"{error} | Otomatik katalog: {recovery.CatalogFailureMessage}";
            }

            if (successfulItems.Length == 0 &&
                recovery.AlternateBarcodeRecoveredCount == 0 &&
                recovery.CatalogCreatedCount == 0)
            {
                task.MarkFailed(error, completedAt);
            }
            else
            {
                task.MarkPartiallySucceeded(summary, error, completedAt);
            }
            return;
        }

        task.MarkSucceeded(summary, completedAt);
    }

    private async Task CompleteSaleStatusAsync(
        TrendyolGoBatchFollowUpTask task,
        TrendyolGoBatchFollowUpPayload payload,
        TrendyolGoParsedBatchResult parsed,
        CancellationToken cancellationToken)
    {
        var successfulItems = SelectSuccessfulItems(payload.Items, parsed);
        var posQueued = false;
        if (successfulItems.Length > 0)
        {
            posQueued = await branchPosPriceSync.StageForBatchAsync(
                task,
                successfulItems.Select(item => item.ToBranchPosItem()).ToArray(),
                cancellationToken);
        }

        var completedAt = clock.UtcNow;
        var summary =
            $"TGO satis kapatma batch'i tamamlandi. {BuildCountSummary(parsed, successfulItems.Length)} " +
            (posQueued
                ? "Basarili urunler sube POS kuyruguna yazildi."
                : successfulItems.Length > 0
                    ? "Sube kasa aktarimi kapali."
                    : "Sube POS kuyruguna urun yazilmadi.");

        if (parsed.FailedItemCount == 0)
        {
            task.MarkSucceeded(summary, completedAt);
            return;
        }

        var error = BuildFailureMessage(parsed);
        if (successfulItems.Length == 0)
        {
            task.MarkFailed(error, completedAt);
        }
        else
        {
            task.MarkPartiallySucceeded(summary, error, completedAt);
        }
    }

    private async Task CompleteStockOnlyAsync(
        TrendyolGoBatchFollowUpTask task,
        TrendyolGoBatchFollowUpPayload payload,
        TrendyolGoParsedBatchResult parsed,
        CancellationToken cancellationToken)
    {
        var successfulItems = SelectSuccessfulItems(payload.Items, parsed);
        var recovery = await RecoverMissingProductsAsync(task, payload, parsed, cancellationToken);
        var completedAt = clock.UtcNow;
        var summary =
            $"TGO stok senkron batch'i tamamlandi. {BuildCountSummary(parsed, successfulItems.Length)} " +
            "Sube POS kuyruguna yazilmadi (sadece stok guncellemesi)." +
            (recovery.AlternateBarcodeRecoveredCount > 0
                ? $" Farkli barkodla kayitli {recovery.AlternateBarcodeRecoveredCount} urun dogru Trendyol barkoduyla yeniden kuyruga alindi ve esleme kaydedildi."
                : string.Empty) +
            (recovery.CatalogCreatedCount > 0
                ? $" Katalogda olmayan {recovery.CatalogCreatedCount} urun katalog akisina alindi; katalog kabulunden sonra yalniz stok gonderilecek."
                : !string.IsNullOrWhiteSpace(recovery.CatalogFailureMessage)
                    ? $" Katalog islemi tamamlanamadi: {recovery.CatalogFailureMessage}"
                    : string.Empty);

        if (parsed.FailedItemCount == 0)
        {
            task.MarkSucceeded(summary, completedAt);
            return;
        }

        var error = BuildFailureMessage(parsed);
        if (!string.IsNullOrWhiteSpace(recovery.CatalogFailureMessage))
        {
            error = $"{error} | Otomatik katalog: {recovery.CatalogFailureMessage}";
        }

        if (successfulItems.Length == 0 &&
            recovery.AlternateBarcodeRecoveredCount == 0 &&
            recovery.CatalogCreatedCount == 0)
        {
            task.MarkFailed(error, completedAt);
        }
        else
        {
            task.MarkPartiallySucceeded(summary, error, completedAt);
        }
    }

    private async Task<MissingProductRecoveryOutcome> RecoverMissingProductsAsync(
        TrendyolGoBatchFollowUpTask task,
        TrendyolGoBatchFollowUpPayload payload,
        TrendyolGoParsedBatchResult parsed,
        CancellationToken cancellationToken)
    {
        if ((!payload.AllowAlternateBarcodeRecovery && !payload.AutoCreateMissingCatalog) ||
            parsed.FailedBarcodes.Count == 0 ||
            !ReportsMissingCatalog(parsed.FailureReasons))
        {
            return MissingProductRecoveryOutcome.None;
        }

        var failedItems = payload.Items
            .Where(item =>
            {
                if (!parsed.FailedBarcodes.Contains(item.Barcode))
                {
                    return false;
                }

                if (parsed.FailureReasonsByBarcode is not null &&
                    parsed.FailureReasonsByBarcode.TryGetValue(item.Barcode, out var itemReasons) &&
                    itemReasons.Count > 0)
                {
                    return ReportsMissingCatalog(itemReasons);
                }

                return true;
            })
            .DistinctBy(item => item.Barcode, StringComparer.Ordinal)
            .ToArray();
        if (failedItems.Length == 0)
        {
            return MissingProductRecoveryOutcome.None;
        }

        var alternateRecoveredCount = 0;
        var remainingItems = failedItems;
        var snapshotRefreshed = false;

        if (payload.AllowAlternateBarcodeRecovery)
        {
            var stockCodes = failedItems
                .Select(item => item.StockCode?.Trim())
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (stockCodes.Length > 0)
            {
                var candidateProducts = await ResolveTrendyolProductsForStockCodesAsync(
                    task.StoreId,
                    stockCodes!,
                    cancellationToken,
                    () => snapshotRefreshed = true);

                if (candidateProducts.Count > 0)
                {
                    var mikroActiveBarcodes = await ReadMikroActiveBarcodesAsync(stockCodes!, cancellationToken);
                    var matchResult = MatchAlternateBarcodes(failedItems, candidateProducts, mikroActiveBarcodes);
                    if (matchResult.Matched.Count > 0)
                    {
                        await barcodeMappingService.RememberAsync(
                            task.StoreId,
                            matchResult.LearnedMappings,
                            cancellationToken);
                        await DispatchCurrentAsync(task, matchResult.Matched, false, cancellationToken);

                        alternateRecoveredCount = matchResult.Matched.Count;
                        logger.LogInformation(
                            "Trendyol Go alternate-barcode recovery queued. StoreId={StoreId}, WarehouseNo={WarehouseNo}, RecoveredCount={RecoveredCount}, RemainingCount={RemainingCount}",
                            task.StoreId,
                            task.WarehouseNo,
                            alternateRecoveredCount,
                            matchResult.Unmatched.Count);
                    }

                    remainingItems = matchResult.Unmatched.ToArray();
                }
            }
        }

        if (!payload.AutoCreateMissingCatalog || remainingItems.Length == 0)
        {
            return new MissingProductRecoveryOutcome(alternateRecoveredCount, 0, null);
        }

        if (remainingItems.Length > TrendyolGoCatalogWorkbench.TargetedAutoCreateLookupLimit &&
            !snapshotRefreshed)
        {
            await snapshotRefresher.RefreshSnapshotAsync(task.StoreId, cancellationToken);
            snapshotRefreshed = true;
        }

        TrendyolGoCatalogAutoCreateResult autoResult;
        try
        {
            autoResult = await catalogWorkbench.AutoCreateProductsAsync(
                task.StoreId,
                remainingItems.Select(item => item.Barcode).ToArray(),
                cancellationToken);
        }
        catch (HttpRequestException exception)
            when (TrendyolGoCatalogWorkbench.IsDuplicateCatalogCreateRejection(exception))
        {
            logger.LogInformation(
                "Trendyol Go catalog auto-create was already accepted for another batch. The current batch will not submit the same products again. StoreId={StoreId}, WarehouseNo={WarehouseNo}, ProductCount={ProductCount}",
                task.StoreId,
                task.WarehouseNo,
                remainingItems.Length);
            return new MissingProductRecoveryOutcome(
                alternateRecoveredCount,
                0,
                "Bu urunler icin katalog olusturma istegi daha once alinmis; tekrarli istek gonderilmedi. Sonuc sonraki stok senkronunda kontrol edilecek.");
        }
        if (autoResult.CreatedCount + autoResult.ReusedCount <= 0)
        {
            return new MissingProductRecoveryOutcome(alternateRecoveredCount, 0, autoResult.ErrorMessage);
        }

        var deferredByBarcode = remainingItems.ToDictionary(item => item.Barcode, StringComparer.Ordinal);
        var submissions = autoResult.BatchSubmissions ?? [];
        if (submissions.Count == 0)
        {
            throw new InvalidOperationException(
                "Katalog istegi kabul edildi ancak otomatik takip icin batch bilgisi donmedi.");
        }

        foreach (var submission in submissions)
        {
            var submissionItems = submission.Barcodes
                .Where(deferredByBarcode.ContainsKey)
                .Select(barcode => deferredByBarcode[barcode])
                .ToArray();
            if (submissionItems.Length == 0)
            {
                throw new InvalidOperationException(
                    $"Katalog batch {submission.BatchRequestId} icin takip edilecek urun bulunamadi.");
            }

            if (IsStockOnlyFlow(task.Kind))
            {
                await queue.EnqueueCatalogThenStockOnlyAsync(
                    submission.BatchRequestId,
                    task.StoreId,
                    task.WarehouseNo,
                    submissionItems,
                    submission.ExpectedBarcodes ?? submission.Barcodes,
                    cancellationToken);
            }
            else
            {
                await queue.EnqueueCatalogThenPriceStockAsync(
                    submission.BatchRequestId,
                    task.StoreId,
                    task.WarehouseNo,
                    submissionItems,
                    submission.ExpectedBarcodes ?? submission.Barcodes,
                    cancellationToken);
            }
        }

        return new MissingProductRecoveryOutcome(alternateRecoveredCount, autoResult.CreatedCount + autoResult.ReusedCount, autoResult.ErrorMessage);
    }

    internal static bool HasFreshSnapshot(
        TrendyolGoPriceStockSnapshot? snapshot,
        DateTime utcNow,
        bool snapshotRefreshed,
        TimeSpan? freshWindow = null) =>
        snapshotRefreshed ||
        (snapshot is not null &&
         utcNow - snapshot.GeneratedAtUtc <= (freshWindow ?? TrendyolGoPriceStockSnapshotWorker.GetRefreshInterval(new TrendyolGoOptions())));

    private async Task<IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct>> ResolveTrendyolProductsForStockCodesAsync(
        long storeId,
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken,
        Action markSnapshotRefreshed)
    {
        if (stockCodes.Count <= TargetedStockCodeLookupLimit)
        {
            return await LookupTrendyolProductsByStockCodesAsync(storeId, stockCodes, cancellationToken);
        }

        await snapshotRefresher.RefreshSnapshotAsync(storeId, cancellationToken);
        markSnapshotRefreshed();
        return snapshotCoordinator.GetState(storeId).Snapshot?.Products ?? [];
    }

    private async Task<IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct>> LookupTrendyolProductsByStockCodesAsync(
        long storeId,
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(TargetedStockCodeLookupParallelism, TargetedStockCodeLookupParallelism);
        var tasks = stockCodes.Select(async stockCode =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var response = await trendyol.ListProductsAsync(
                    new TrendyolGoProductListRequest(storeId, "ALL_PRODUCT", null, stockCode, null, null, [], 0, 50),
                    cancellationToken);
                if (!response.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                {
                    return [];
                }

                return content.EnumerateArray()
                    .Select(TrendyolGoPriceStockWorkbench.ReadProduct)
                    .ToArray();
            }
            finally
            {
                gate.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results.SelectMany(items => items).ToArray();
    }

    private async Task<IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct>> LookupTrendyolProductsByBarcodesAsync(
        long storeId,
        IReadOnlyCollection<string> barcodes,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(TargetedStockCodeLookupParallelism, TargetedStockCodeLookupParallelism);
        var tasks = barcodes.Select(async barcode =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var response = await trendyol.ListProductsAsync(
                    new TrendyolGoProductListRequest(storeId, "ALL_PRODUCT", barcode, null, null, null, [], 0, 10),
                    cancellationToken);
                if (!response.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                {
                    return [];
                }

                return content.EnumerateArray()
                    .Select(TrendyolGoPriceStockWorkbench.ReadProduct)
                    .ToArray();
            }
            finally
            {
                gate.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results.SelectMany(items => items).DistinctBy(item => item.Barcode, StringComparer.Ordinal).ToArray();
    }

    internal static bool ReportsMissingCatalog(IReadOnlyCollection<string> failureReasons)
    {
        var normalized = string.Join(' ', failureReasons).ToLowerInvariant();
        var referencesProduct = normalized.Contains("product", StringComparison.Ordinal) ||
            normalized.Contains("catalog", StringComparison.Ordinal) ||
            normalized.Contains("katalog", StringComparison.Ordinal) ||
            normalized.Contains("urun", StringComparison.Ordinal) ||
            normalized.Contains("ürün", StringComparison.Ordinal);
        var reportsMissing = normalized.Contains("not found", StringComparison.Ordinal) ||
            normalized.Contains("not_found", StringComparison.Ordinal) ||
            normalized.Contains("notfound", StringComparison.Ordinal) ||
            normalized.Contains("missing", StringComparison.Ordinal) ||
            normalized.Contains("bulunamad", StringComparison.Ordinal) ||
            normalized.Contains("mevcut degil", StringComparison.Ordinal) ||
            normalized.Contains("mevcut değil", StringComparison.Ordinal);
        return referencesProduct && reportsMissing;
    }

    internal static AlternateBarcodeMatchResult MatchAlternateBarcodes(
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> failedItems,
        IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct> snapshotProducts,
        IReadOnlyCollection<MikroActiveBarcode> mikroActiveBarcodes)
    {
        var trendyolBarcodesByStockCode = snapshotProducts
            .Where(product => !string.IsNullOrWhiteSpace(product.StockCode) && !string.IsNullOrWhiteSpace(product.Barcode))
            .GroupBy(product => product.StockCode!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(product => product.Barcode.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);

        var mikroBarcodesByStockAndUnit = mikroActiveBarcodes
            .Where(item => !string.IsNullOrWhiteSpace(item.StockCode) && !string.IsNullOrWhiteSpace(item.Barcode))
            .GroupBy(item => new StockUnitKey(item.StockCode.Trim(), item.UnitPointer))
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(item => item.Barcode.Trim())
                    .ToHashSet(StringComparer.Ordinal));

        var matched = new List<TrendyolGoDeferredPriceStockItem>();
        var learnedMappings = new List<TrendyolGoProductBarcodeMappingService.LearnedBarcodeMapping>();
        var unmatched = new List<TrendyolGoDeferredPriceStockItem>();
        var assignedTargetBarcodes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in failedItems)
        {
            var stockCode = item.StockCode?.Trim();
            if (string.IsNullOrWhiteSpace(stockCode) ||
                !trendyolBarcodesByStockCode.TryGetValue(stockCode, out var trendyolBarcodes) ||
                !mikroBarcodesByStockAndUnit.TryGetValue(new StockUnitKey(stockCode, item.UnitPointer), out var mikroBarcodes))
            {
                unmatched.Add(item);
                continue;
            }

            var candidates = trendyolBarcodes
                .Where(barcode =>
                    !string.Equals(barcode, item.Barcode, StringComparison.Ordinal) &&
                    mikroBarcodes.Contains(barcode))
                .ToArray();

            if (candidates.Length == 1 && assignedTargetBarcodes.Add(candidates[0]))
            {
                matched.Add(item with { Barcode = candidates[0] });
                learnedMappings.Add(new TrendyolGoProductBarcodeMappingService.LearnedBarcodeMapping(
                    stockCode,
                    item.UnitPointer,
                    item.Barcode,
                    candidates[0]));
            }
            else
            {
                unmatched.Add(item);
            }
        }

        return new AlternateBarcodeMatchResult(matched, unmatched, learnedMappings);
    }

    internal async Task<MikroActiveBarcode[]> ReadMikroActiveBarcodesAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        if (stockCodes.Count == 0)
        {
            return [];
        }

        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var results = new List<MikroActiveBarcode>();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 60;
            var formattedBarcode = TrendyolGoBarcodeRule.SqlBarcodeExpression("b.bar_kodu");
            command.CommandText = $"""
                SELECT DISTINCT
                    LTRIM(RTRIM(b.bar_stokkodu)) AS StockCode,
                    {formattedBarcode} AS Barcode,
                    COALESCE(CAST(b.bar_birimpntr AS int), 1) AS UnitPointer
                FROM dbo.BARKOD_TANIMLARI AS b WITH (NOLOCK)
                WHERE COALESCE(b.bar_iptal, 0) = 0
                  AND NULLIF(LTRIM(RTRIM(b.bar_kodu)), '') IS NOT NULL
                  AND LTRIM(RTRIM(b.bar_stokkodu)) IN (
                      SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@stockCodesJson)
                  );
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@stockCodesJson";
            parameter.Value = JsonSerializer.Serialize(stockCodes);
            command.Parameters.Add(parameter);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var stockCode = Convert.ToString(reader["StockCode"], CultureInfo.InvariantCulture)?.Trim();
                var barcode = Convert.ToString(reader["Barcode"], CultureInfo.InvariantCulture)?.Trim();
                var unitPointer = Convert.ToInt32(reader["UnitPointer"], CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(stockCode) && !string.IsNullOrWhiteSpace(barcode))
                {
                    results.Add(new MikroActiveBarcode(stockCode, barcode, unitPointer));
                }
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return results.ToArray();
    }

    internal sealed record MikroActiveBarcode(string StockCode, string Barcode, int UnitPointer);

    internal sealed record AlternateBarcodeMatchResult(
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> Matched,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> Unmatched,
        IReadOnlyCollection<TrendyolGoProductBarcodeMappingService.LearnedBarcodeMapping> LearnedMappings);

    private readonly record struct StockUnitKey(string StockCode, int UnitPointer)
    {
        public bool Equals(StockUnitKey other) =>
            UnitPointer == other.UnitPointer &&
            string.Equals(StockCode, other.StockCode, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(StockCode), UnitPointer);
    }

    private sealed record MissingProductRecoveryOutcome(
        int AlternateBarcodeRecoveredCount,
        int CatalogCreatedCount,
        string? CatalogFailureMessage)
    {
        public static MissingProductRecoveryOutcome None { get; } = new(0, 0, null);
    }

    private async Task CompleteCatalogAndQueuePriceStockAsync(
        TrendyolGoBatchFollowUpTask task,
        TrendyolGoBatchFollowUpPayload payload,
        TrendyolGoParsedBatchResult parsed,
        CancellationToken cancellationToken)
    {
        var expectedCatalogBarcodes = payload.Items.Select(x => x.Barcode)
            .Where(code => parsed.FailedItemCount == 0 || parsed.SuccessfulBarcodes.Contains(code))
            .ToHashSet(StringComparer.Ordinal);

        if (expectedCatalogBarcodes.Count == 0)
        {
            task.MarkFailed(BuildFailureMessage(parsed), clock.UtcNow);
            return;
        }

        IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct> visibleProducts;
        if (expectedCatalogBarcodes.Count <= TargetedStockCodeLookupLimit)
        {
            visibleProducts = await LookupTrendyolProductsByBarcodesAsync(
                task.StoreId, expectedCatalogBarcodes, cancellationToken);
        }
        else
        {
            await snapshotRefresher.RefreshSnapshotAsync(task.StoreId, cancellationToken);
            visibleProducts = snapshotCoordinator.GetState(task.StoreId).Snapshot?.Products
                ?? throw new InvalidOperationException("Refreshed Trendyol Go catalog snapshot is unavailable.");
        }

        var existingBarcodes = visibleProducts
            .Select(item => item.Barcode)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToHashSet(StringComparer.Ordinal);

        var notVisibleYet = expectedCatalogBarcodes.Where(barcode => !existingBarcodes.Contains(barcode)).ToArray();
        if (notVisibleYet.Length > 0)
        {
            task.ScheduleRetry(null, clock.UtcNow.Add(ResolvePollDelay(task.AttemptCount)));
            return;
        }

        var eligibleItems = payload.Items
            .Where(item => expectedCatalogBarcodes.Contains(item.Barcode) && existingBarcodes.Contains(item.Barcode))
            .DistinctBy(item => item.Barcode, StringComparer.Ordinal)
            .ToArray();
        if (eligibleItems.Length == 0)
        {
            task.MarkFailed("Katalog batch tamamlandi ancak fiyat/stok gonderilecek urun bulunamadi.", clock.UtcNow);
            return;
        }

        var queuedPriceBatches = await DispatchCurrentAsync(task, eligibleItems, true, cancellationToken);

        var completedAt = clock.UtcNow;
        var nextOperation = IsStockOnlyFlow(task.Kind) ? "stok" : "fiyat/stok";
        var summary =
            $"Katalog batch tamamlandi. {eligibleItems.Length} urun icin {queuedPriceBatches} {nextOperation} batch'i otomatik kuyruga alindi. " +
            BuildCountSummary(parsed, expectedCatalogBarcodes.Count);
        if (parsed.FailedItemCount > 0)
        {
            task.MarkPartiallySucceeded(summary, BuildFailureMessage(parsed), completedAt);
        }
        else
        {
            task.MarkSucceeded(summary, completedAt);
        }
    }

    private async Task<int> DispatchCurrentAsync(TrendyolGoBatchFollowUpTask task,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items, bool allowRecovery, CancellationToken token)
    {
        var current = await workbench.RefreshDeferredAsync(task.StoreId, task.WarehouseNo, items, token);
        var submitted = 0;
        foreach (var chunk in current.Where(x => x.SalesBlocked != 0).Chunk(1000))
        {
            var payload = JsonSerializer.SerializeToElement(new
            {
                items = chunk.Select(x => new { barcode = x.Barcode, saleOffReason = "SELLER_CLOSED", storeId = task.StoreId })
            });
            var result = await trendyol.SetProductsSaleStatusAsync(false, payload, token);
            await queue.EnqueueSaleStatusAsync(RequireBatchRequestId(result, "deferred sale-off"),
                task.StoreId, task.WarehouseNo, chunk, token);
            submitted++;
        }
        foreach (var chunk in current.Where(x => x.SalesBlocked == 0).Chunk(1000))
        {
            var stockOnly = IsStockOnlyFlow(task.Kind);
            var response = await trendyol.UpdatePriceAndInventoryAsync(stockOnly
                ? BuildDeferredStockOnlyPayload(task.StoreId, chunk)
                : BuildDeferredPriceStockPayload(task.StoreId, chunk), token);
            var batchId = RequireBatchRequestId(response, "deferred price-stock dispatch");
            if (stockOnly)
                await queue.EnqueueStockOnlyAsync(batchId, task.StoreId, task.WarehouseNo, chunk, token,
                    autoCreateMissingCatalog: false, allowAlternateBarcodeRecovery: false);
            else
                await queue.EnqueuePriceStockAsync(batchId, task.StoreId, task.WarehouseNo, chunk, token,
                    autoCreateMissingCatalog: false, allowAlternateBarcodeRecovery: allowRecovery);
            submitted++;
        }
        return submitted;
    }

    internal static TrendyolGoParsedBatchResult StoreResult(
        TrendyolGoBatchFollowUpPayload payload, TrendyolGoParsedBatchResult parsed)
    {
        var scope = payload.Items.Select(x => x.Barcode).ToHashSet(StringComparer.Ordinal);
        if (scope.Count == 0 || !scope.IsSubsetOf(payload.CatalogBarcodes))
            throw new InvalidOperationException("Mağaza satırları katalog paketiyle uyuşmuyor.");
        if (scope.Count == payload.CatalogBarcodes.Count) return parsed;
        var failures = parsed.FailedItemCount == parsed.ItemCount
            ? scope : parsed.FailedBarcodes.Where(scope.Contains).ToHashSet(StringComparer.Ordinal);
        return parsed with
        {
            ItemCount = scope.Count, FailedItemCount = failures.Count,
            SuccessfulBarcodes = scope.Except(failures).ToHashSet(StringComparer.Ordinal),
            FailedBarcodes = failures, Reporting = null,
            FailureReasons = failures.SelectMany(x => parsed.FailureReasonsByBarcode?.GetValueOrDefault(x) ?? []).Distinct().ToArray()
        };
    }

    internal static bool MatchesSubmission(TrendyolGoBatchFollowUpPayload payload, TrendyolGoParsedBatchResult parsed)
    {
        var expected = payload.CatalogBarcodes.Count > 0
            ? payload.CatalogBarcodes
            : payload.Items.Select(item => item.Barcode).ToArray();
        if (!parsed.IsCompleted || parsed.ItemCount <= 0 || parsed.ItemCount != expected.Count) return false;
        if (parsed.Reporting?.Source == "upstream_counts")
            return parsed.FailedItemCount == 0 || parsed.FailedItemCount == parsed.ItemCount;

        return parsed.SuccessfulBarcodes.Count + parsed.FailedBarcodes.Count == expected.Count &&
            parsed.FailedBarcodes.Count == parsed.FailedItemCount &&
            !parsed.SuccessfulBarcodes.Overlaps(parsed.FailedBarcodes) &&
            expected.Distinct(StringComparer.Ordinal).Count() == expected.Count &&
            expected.All(code => parsed.SuccessfulBarcodes.Contains(code) || parsed.FailedBarcodes.Contains(code));
    }

    internal static TrendyolGoDeferredPriceStockItem[] SelectSuccessfulItems(
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items,
        TrendyolGoParsedBatchResult parsed)
    {
        if (!parsed.IsCompleted || parsed.ItemCount != items.Count) return [];
        if (parsed.FailedItemCount == 0 && parsed.Reporting?.Source != "rows" &&
            parsed.SuccessfulBarcodes.Count == 0) return items.ToArray();
        return items.Where(item => parsed.SuccessfulBarcodes.Contains(item.Barcode) &&
            !parsed.FailedBarcodes.Contains(item.Barcode)).ToArray();
    }

    private static bool IsStockOnlyFlow(TrendyolGoBatchFollowUpKind kind) =>
        kind is TrendyolGoBatchFollowUpKind.StockOnly or TrendyolGoBatchFollowUpKind.CatalogThenStockOnly;

    private static JsonElement BuildDeferredStockOnlyPayload(
        long storeId,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items) =>
        JsonSerializer.SerializeToElement(new
        {
            items = items.Select(item => new
            {
                barcode = item.Barcode,
                quantity = item.Quantity,
                storeId
            }).ToArray()
        });

    private static JsonElement BuildDeferredPriceStockPayload(
        long storeId,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items) =>
        JsonSerializer.SerializeToElement(new
        {
            items = items.Select(item => new
            {
                barcode = item.Barcode,
                sellingPrice = item.SellingPrice,
                quantity = item.Quantity,
                storeId
            }).ToArray()
        });

    private static TrendyolGoBatchFollowUpPayload DeserializePayload(TrendyolGoBatchFollowUpTask task) =>
        JsonSerializer.Deserialize<TrendyolGoBatchFollowUpPayload>(task.PayloadJson)
        ?? throw new InvalidOperationException("Trendyol Go follow-up payload is invalid.");

    internal static string RequireBatchRequestId(JsonElement? response, string operation)
    {
        if (response.HasValue &&
            response.Value.TryGetProperty("batchRequestId", out var property) &&
            property.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(property.GetString()))
        {
            return property.GetString()!.Trim();
        }

        throw new InvalidOperationException($"Trendyol Go {operation} was accepted without a batchRequestId.");
    }

    private static string BuildCountSummary(TrendyolGoParsedBatchResult parsed, int fallbackSucceeded) =>
        $"Basarili={parsed.Reporting?.SucceededItemCount ?? fallbackSucceeded}, " +
        $"Hatali={parsed.Reporting?.FailedItemCount ?? parsed.FailedItemCount}." +
        (parsed.Reporting?.PendingItemCount is { } pending ? $" Bekleyen={pending}." : string.Empty);

    internal static string BuildFailureMessage(TrendyolGoParsedBatchResult parsed)
    {
        if (parsed.Reporting is { Source: "rows", Groups.Count: > 0 } reporting)
        {
            // Keep every category count inside LastError's 2000-character limit; raw messages remain in the batch response.
            var barcode = reporting.FailedItemCount == 1 && parsed.FailedBarcodes.Count == 1
                ? parsed.FailedBarcodes.Single() : null;
            var hint = barcode is { Length: > 0 and <= 32 } && barcode.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
                ? $" Barkod={barcode}" : string.Empty;
            var summaries = reporting.Groups.Select((issue, index) =>
                $"[{issue.Code}] {issue.Title} ({issue.AffectedItemCount} urun):{(index == 0 ? hint : string.Empty)}");
            return $"Trendyol Go batch basarisiz. {BuildCountSummary(parsed, parsed.SuccessfulBarcodes.Count)} {string.Join(" | ", summaries)}";
        }

        if (parsed.FailureReasons.Count == 0)
        {
            return $"Trendyol Go batch basarisiz. Hatali={parsed.FailedItemCount}. TGO hata ayrintisi dondurmedi.";
        }

        var reasons = string.Join(" | ", parsed.FailureReasons.Take(5));
        return $"Trendyol Go batch basarisiz. Hatali={parsed.FailedItemCount}. {reasons}";
    }
}
