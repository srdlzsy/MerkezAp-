using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoPriceStockWorkbench(
    ITrendyolGoIntegrationService trendyol,
    MikroDbContext mikroDbContext,
    TrendyolGoBatchFollowUpQueue batchFollowUpQueue,
    TrendyolGoProductBarcodeMappingService barcodeMappingService,
    TrendyolGoPriceStockSnapshotCoordinator snapshotCoordinator,
    ITrendyolGoCatalogWorkbench catalogWorkbench,
    IOptionsMonitor<TrendyolGoOptions> options,
    TrendyolGoRuntimeSettingsProvider runtimeSettingsProvider,
    ITrendyolGoBulkDispatchStores? bulkDispatchStores = null) :
    ITrendyolGoPriceStockWorkbench,
    ITrendyolGoPriceStockSnapshotRefresher
{
    private readonly SemaphoreSlim mikroReadGate = new(1, 1);

    public async Task<TrendyolGoPriceStockPreview> PreviewAsync(
        long storeId, string view, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedView = NormalizeView(view);
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(storeId);
        var stockReserveQuantity = runtime.ResolveStockReserveQuantity(store);
        var state = snapshotCoordinator.GetState(storeId);
        var isStale = IsStale(state.Snapshot);
        if ((state.Snapshot is null || isStale) && CanAutomaticallyRetry(state))
        {
            await snapshotCoordinator.RefreshAsync(storeId, this, cancellationToken);
            state = snapshotCoordinator.GetState(storeId);
            isStale = IsStale(state.Snapshot);
        }

        var snapshot = state.Snapshot;
        if (snapshot is null)
        {
            return new TrendyolGoPriceStockPreview(
                storeId, store.WarehouseNo, store.StoreName, stockReserveQuantity,
                0, 0, string.Empty, 0, 0, 0,
                normalizedView, 0, [], GetSnapshotStatus(state), true,
                null, state.RefreshStartedAtUtc, state.RefreshCompletedAtUtc,
                state.RefreshError);
        }

        var visibleRows = FilterRows(snapshot.Rows, normalizedView);
        return new TrendyolGoPriceStockPreview(
            snapshot.StoreId, snapshot.WarehouseNo, snapshot.StoreName, snapshot.StockReserveQuantity,
            snapshot.TotalPages, snapshot.TotalElements, snapshot.PreviewHash,
            snapshot.ReadyCount, snapshot.UnchangedCount, snapshot.SkippedCount,
            normalizedView, visibleRows.Length, visibleRows,
            GetSnapshotStatus(state), isStale, snapshot.GeneratedAtUtc,
            state.RefreshStartedAtUtc, state.RefreshCompletedAtUtc,
            state.RefreshError);
    }

    public async Task<TrendyolGoPriceStockRefreshStatus> RequestRefreshAsync(
        long storeId,
        CancellationToken cancellationToken)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(storeId);
        var accepted = await snapshotCoordinator.RefreshAsync(storeId, this, cancellationToken);
        var state = snapshotCoordinator.GetState(storeId);
        return new TrendyolGoPriceStockRefreshStatus(
            storeId, store.WarehouseNo, store.StoreName,
            GetSnapshotStatus(state), accepted, state.Snapshot is not null,
            IsStale(state.Snapshot), state.Snapshot?.GeneratedAtUtc,
            state.RefreshStartedAtUtc, state.RefreshCompletedAtUtc,
            state.RefreshError);
    }

    public async Task RefreshSnapshotAsync(long storeId, CancellationToken cancellationToken)
    {
        var snapshot = await BuildFullPreviewSnapshotAsync(storeId, cancellationToken);
        snapshotCoordinator.Publish(snapshot);
    }

    public async Task<TrendyolGoPriceStockDispatch> DispatchAsync(
        long storeId, string previewHash, TrendyolGoPriceStockDispatchMode mode,
        IReadOnlyCollection<string> barcodes, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(previewHash) || barcodes.Count > 10000 ||
            barcodes.Any(string.IsNullOrWhiteSpace) ||
            barcodes.Count != barcodes.Distinct(StringComparer.Ordinal).Count() ||
            (mode == TrendyolGoPriceStockDispatchMode.Selected && barcodes.Count == 0))
        {
            throw new ArgumentException(
                "A preview hash and either a bulk dispatch mode or distinct barcodes are required.");
        }

        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(storeId);
        var stockReserveQuantity = runtime.ResolveStockReserveQuantity(store);
        var snapshot = snapshotCoordinator.GetState(storeId).Snapshot
            ?? throw new InvalidOperationException(
                "Price-stock preview is still preparing. Wait for the snapshot before sending.");
        if (!string.Equals(snapshot.PreviewHash, previewHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Price, stock or Trendyol product data changed. Refresh the preview before sending.");
        }

        if (snapshot.WarehouseNo != store.WarehouseNo)
            throw new InvalidOperationException("Mağaza depo eşleştirmesi değişti. Önizlemeyi yenileyin.");
        var selected = SelectRows(snapshot.Rows, mode, barcodes);
        if (selected.Length == 0)
        {
            throw new ArgumentException("There are no eligible price-stock rows to send.");
        }

        var responses = new List<JsonElement?>();
        var direct = batchFollowUpQueue.Direct;
        await using var lease = direct is null ? null : await direct.BeginAsync(storeId, store.WarehouseNo, cancellationToken);
        TrendyolGoDirectOutcome? outcome = null;
        try
        {
            foreach (var batch in selected.Chunk(1000))
            {
                var mikro = await ReadMikroProductsAsync(
                    snapshot.WarehouseNo, batch.Select(item => item.Barcode).ToArray(),
                    runtime.PriceListNo, runtime.PaymentPlanNo, runtime.UseStockSummaryTable, cancellationToken);
                EnsureSelectedValuesAreCurrent(batch, snapshot.Products, mikro, stockReserveQuantity);
                var payload = JsonSerializer.SerializeToElement(new
                {
                    items = batch.Select(item => new
                    {
                        barcode = item.Barcode,
                        sellingPrice = item.MikroPrice!.Value,
                        quantity = item.MikroQuantity!.Value,
                        storeId
                    }).ToArray()
                });
                var response = await trendyol.UpdatePriceAndInventoryAsync(payload, cancellationToken);
                responses.Add(response);
                var batchRequestId = TrendyolGoBatchFollowUpProcessor.RequireBatchRequestId(
                    response,
                    "price-stock dispatch");
                var deferredItems = batch
                    .Select(item => mikro.GetValueOrDefault(item.Barcode))
                    .Zip(batch, (mikroItem, previewItem) => (mikroItem, previewItem))
                    .Where(pair => pair.mikroItem?.StockCode is not null && pair.mikroItem.Price is not null)
                    .Select(pair => ToDeferredItem(
                        pair.previewItem.Barcode,
                        pair.mikroItem!,
                        pair.previewItem.MikroQuantity!.Value,
                        runtime.PriceListNo))
                    .ToArray();
                await batchFollowUpQueue.EnqueuePriceStockAsync(
                    batchRequestId,
                    storeId,
                    snapshot.WarehouseNo,
                    deferredItems,
                    cancellationToken);
            }
        }
        finally
        {
            if (lease is not null)
                outcome = await direct!.FinishAsync(lease.Token);
        }

        snapshotCoordinator.Invalidate(storeId);
        return new TrendyolGoPriceStockDispatch(
            storeId, snapshot.WarehouseNo, ToWireValue(mode),
            selected.Length, responses.Count, responses, outcome);
    }

    public async Task<TrendyolGoDirectPriceStockPreview> DirectPreviewAsync(
        TrendyolGoDirectPriceStockQueryRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(request.StoreId);
        var stockReserveQuantity = runtime.ResolveStockReserveQuantity(store);

        var items = await QueryDirectMikroProductsAsync(
            store.WarehouseNo,
            request.Mode,
            request.SinceDate,
            request.OnlyFlaggedChanged,
            request.Search,
            request.Take,
            barcodes: null,
            runtime.PriceListNo,
            runtime.PaymentPlanNo,
            stockReserveQuantity,
            runtime.UseStockSummaryTable,
            cancellationToken,
            includeChangedSaleOffProducts: request.SyncWebProductPrices,
            syncWebProductPrices: request.SyncWebProductPrices);

        return new TrendyolGoDirectPriceStockPreview(
            store.StoreId,
            store.WarehouseNo,
            store.StoreName,
            stockReserveQuantity,
            request.Mode.Trim().ToLowerInvariant(),
            request.SinceDate,
            items.Count,
            items,
            runtime.UseStockSummaryTable);
    }

    public async Task<TrendyolGoDirectPriceStockDispatchResult> DirectDispatchAsync(
        TrendyolGoDirectPriceStockDispatchRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var configuredStores = runtime.Stores
            .Select(item => new TrendyolGoStoreMappingOptions
            {
                StoreId = item.StoreId,
                WarehouseNo = item.WarehouseNo,
                StoreName = item.StoreName,
                StockReserveQuantity = item.StockReserveQuantity
            })
            .ToArray();

        if (request.AllStores || request.EnforceBulkStoreEligibility)
        {
            var eligible = await (bulkDispatchStores ?? throw new InvalidOperationException(
                "Toplu gonderim sube uygunluk servisi bulunamadi.")).ListAsync(cancellationToken);
            var eligibleIds = eligible.Select(store => store.StoreId).ToHashSet();
            configuredStores = configuredStores.Where(store => eligibleIds.Contains(store.StoreId)).ToArray();
            if (configuredStores.Length == 0)
                throw new InvalidOperationException("Toplu gonderime uygun online sube bulunamadi. Magaza eslestirmelerini ve online satis iznini kontrol edin.");
        }
        var targetStores = ResolveDirectTargetStores(configuredStores, request);

        var direct = batchFollowUpQueue.Direct;
        var storeResults = new List<TrendyolGoDirectStoreDispatchResult>();
        var totalItemsDispatched = 0;

        foreach (var store in targetStores)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dispatchedItemCount = 0;
            var completedBatchCount = 0;
            var priceStockBatchCount = 0;
            var saleOffBatchCount = 0;
            var stockSyncItemCount = 0;
            var stockSyncBatchCount = 0;
            var catalogCreatedCount = 0;
            var batchRequestIds = new List<string>();
            var catalogBatchRequestIds = new List<string>();
            var followUpTaskIds = new List<Guid>();
            var warnings = new List<string>();
            await using var lease = direct is null ? null : await direct.BeginAsync(store.StoreId, store.WarehouseNo, cancellationToken);

            try
            {
                var stockReserveQuantity = store.StockReserveQuantity ?? runtime.StockReserveQuantity;
                var items = await QueryDirectMikroProductsAsync(
                    store.WarehouseNo,
                    request.Mode,
                    request.SinceDate,
                    request.OnlyFlaggedChanged,
                    request.Search,
                    take: 0,
                    request.Barcodes,
                    runtime.PriceListNo,
                    runtime.PaymentPlanNo,
                    stockReserveQuantity,
                    runtime.UseStockSummaryTable,
                    cancellationToken,
                    includeChangedSaleOffProducts: true,
                    syncWebProductPrices: request.SyncWebProductPrices);

                // The full price query already includes inventory. Never send the same products as stock-only.
                var stockOnlySync = request.SyncWebProductStocks && !request.SyncWebProductPrices;
                if (items.Count == 0 && !stockOnlySync)
                {
                    storeResults.Add(new TrendyolGoDirectStoreDispatchResult(
                        store.StoreId, store.WarehouseNo, store.StoreName,
                        0, 0, true, "Gonderilecek uygun fiyat/stok kalemi bulunamadi.", []));
                    continue;
                }

                var distinctItems = await barcodeMappingService.ApplyAsync(
                    store.StoreId,
                    items.DistinctBy(i => i.Barcode, StringComparer.Ordinal).ToArray(),
                    cancellationToken);
                var handledBarcodes = distinctItems.Select(i => i.Barcode).ToHashSet(StringComparer.Ordinal);
                var saleOffItems = distinctItems.Where(item => item.SalesBlocked != 0).ToArray();
                var activeItems = distinctItems.Where(item => item.SalesBlocked == 0).ToArray();

                foreach (var chunk in saleOffItems.Chunk(1000))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var response = await trendyol.SetProductsSaleStatusAsync(
                        false,
                        BuildSaleOffPayload(store.StoreId, chunk),
                        cancellationToken);
                    var batchId = TrendyolGoBatchFollowUpProcessor.RequireBatchRequestId(
                        response,
                        "sale-off dispatch");
                    batchRequestIds.Add(batchId);
                    followUpTaskIds.Add(await batchFollowUpQueue.EnqueueSaleStatusAsync(
                        batchId,
                        store.StoreId,
                        store.WarehouseNo,
                        chunk.Select(item => ToDeferredItem(item, runtime.PriceListNo)).ToArray(),
                        cancellationToken));
                    dispatchedItemCount += chunk.Length;
                    completedBatchCount++;
                    saleOffBatchCount++;
                }

                foreach (var chunk in activeItems.Chunk(1000))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var payload = JsonSerializer.SerializeToElement(new
                    {
                        items = chunk.Select(item => new
                        {
                            barcode = item.Barcode,
                            sellingPrice = item.SellingPrice,
                            quantity = item.Quantity,
                            storeId = store.StoreId
                        }).ToArray()
                    });

                    JsonElement? response = null;
                    try
                    {
                        response = await trendyol.UpdatePriceAndInventoryAsync(payload, cancellationToken);
                    }
                    catch (Exception ex) when (direct is null && ShouldAutoCreateMissingCatalog(request.AutoCreateMissingCatalog, ex))
                    {
                        var chunkBarcodes = chunk.Select(item => item.Barcode).ToArray();
                        if (chunkBarcodes.Length > TrendyolGoCatalogWorkbench.TargetedAutoCreateLookupLimit)
                        {
                            // Trendyol has just contradicted the cached catalog by reporting
                            // these products missing. A large recovery set is cheaper and safer
                            // to verify with one full refresh than hundreds of targeted calls.
                            await RefreshSnapshotAsync(store.StoreId, cancellationToken);
                        }
                        var autoResult = await catalogWorkbench.AutoCreateProductsAsync(store.StoreId, chunkBarcodes, cancellationToken);
                        if (autoResult.CreatedCount + autoResult.ReusedCount <= 0)
                        {
                            throw new InvalidOperationException(
                                autoResult.ErrorMessage ?? "Eksik Trendyol katalog urunleri olusturulamadi.",
                                ex);
                        }

                        catalogCreatedCount += autoResult.CreatedCount;
                        catalogBatchRequestIds.AddRange(autoResult.BatchRequestIds);
                        var deferredChunk = chunk.Select(item => ToDeferredItem(item, runtime.PriceListNo)).ToArray();
                        var submissions = autoResult.BatchSubmissions ?? [];
                        if (submissions.Count == 0)
                        {
                            throw new InvalidOperationException(
                                "Katalog istegi kabul edildi ancak otomatik takip icin batch bilgisi donmedi.",
                                ex);
                        }

                        foreach (var submission in submissions)
                        {
                            var submissionBarcodeSet = submission.Barcodes.ToHashSet(StringComparer.Ordinal);
                            var submissionItems = deferredChunk
                                .Where(item => submissionBarcodeSet.Contains(item.Barcode))
                                .ToArray();
                            followUpTaskIds.Add(await batchFollowUpQueue.EnqueueCatalogThenPriceStockAsync(
                                submission.BatchRequestId,
                                store.StoreId,
                                store.WarehouseNo,
                                submissionItems,
                                submission.Barcodes,
                                cancellationToken));
                        }

                        dispatchedItemCount += autoResult.CreatedCount + autoResult.ReusedCount;
                        if (autoResult.CreatedCount + autoResult.ReusedCount < chunk.Length)
                        {
                            warnings.Add(
                                $"{chunk.Length - autoResult.CreatedCount - autoResult.ReusedCount} urun katalog kurallarini gecemedi; bu urunler gonderilmedi.");
                        }

                        continue;
                    }

                    dispatchedItemCount += chunk.Length;
                    completedBatchCount++;
                    priceStockBatchCount++;
                    var batchId = TrendyolGoBatchFollowUpProcessor.RequireBatchRequestId(
                        response,
                        "direct price-stock dispatch");
                    batchRequestIds.Add(batchId);
                    followUpTaskIds.Add(await batchFollowUpQueue.EnqueuePriceStockAsync(
                        batchId,
                        store.StoreId,
                        store.WarehouseNo,
                        chunk.Select(item => ToDeferredItem(item, runtime.PriceListNo)).ToArray(),
                        cancellationToken,
                        request.AutoCreateMissingCatalog));
                }

                if (stockOnlySync)
                {
                    var webActiveItems = await QueryDirectWebActiveStockItemsAsync(
                        store.WarehouseNo,
                        runtime.PriceListNo,
                        runtime.PaymentPlanNo,
                        stockReserveQuantity,
                        runtime.UseStockSummaryTable,
                        cancellationToken);
                    var mappedWebActiveItems = await barcodeMappingService.ApplyAsync(
                        store.StoreId,
                        webActiveItems
                            .DistinctBy(item => item.Barcode, StringComparer.Ordinal)
                            .ToArray(),
                        cancellationToken);
                    var stockOnlyItems = mappedWebActiveItems
                        .Where(item => !handledBarcodes.Contains(item.Barcode))
                        .ToArray();

                    var skippedDuplicateChunks = 0;
                    foreach (var chunk in stockOnlyItems.Chunk(1000))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        JsonElement? stockResponse;
                        try
                        {
                            stockResponse = await trendyol.UpdatePriceAndInventoryAsync(
                                BuildStockOnlyPayload(store.StoreId, chunk),
                                cancellationToken);
                        }
                        catch (Exception ex) when (IsDuplicateRequestWindowError(ex))
                        {
                            skippedDuplicateChunks++;
                            continue;
                        }

                        var batchId = TrendyolGoBatchFollowUpProcessor.RequireBatchRequestId(
                            stockResponse,
                            "stock-only dispatch");
                        batchRequestIds.Add(batchId);
                        followUpTaskIds.Add(await batchFollowUpQueue.EnqueueStockOnlyAsync(
                            batchId,
                            store.StoreId,
                            store.WarehouseNo,
                            chunk.Select(item => ToDeferredItem(item, runtime.PriceListNo)).ToArray(),
                            cancellationToken));
                        dispatchedItemCount += chunk.Length;
                        completedBatchCount++;
                        stockSyncItemCount += chunk.Length;
                        stockSyncBatchCount++;
                    }

                    if (skippedDuplicateChunks > 0)
                    {
                        warnings.Add(
                            $"Stok senkronu: {skippedDuplicateChunks} paket son 15 dakika icinde ayni stokla gonderildigi icin Trendyol tarafindan atlandi.");
                    }
                }

                if (dispatchedItemCount == 0 && warnings.Count == 0)
                {
                    storeResults.Add(new TrendyolGoDirectStoreDispatchResult(
                        store.StoreId, store.WarehouseNo, store.StoreName,
                        0, 0, true, "Gonderilecek uygun fiyat/stok kalemi bulunamadi.", []));
                    continue;
                }

                totalItemsDispatched += dispatchedItemCount;
                var warningMessage = warnings.Count == 0 ? null : string.Join(" | ", warnings);
                var workflowStatus = warnings.Count > 0
                    ? "QueuedWithWarnings"
                    : catalogCreatedCount > 0
                        ? "CatalogAndPriceStockQueued"
                        : (priceStockBatchCount > 0 || saleOffBatchCount > 0) && stockSyncBatchCount > 0
                            ? "PriceStockAndStockSyncQueued"
                            : stockSyncBatchCount > 0
                                ? "StockOnlyQueued"
                                : saleOffBatchCount > 0 && priceStockBatchCount > 0
                                    ? "PriceStockAndSaleOffQueued"
                                    : saleOffBatchCount > 0 ? "SaleOffQueued" : "PriceStockQueued";
                storeResults.Add(new TrendyolGoDirectStoreDispatchResult(
                    store.StoreId, store.WarehouseNo, store.StoreName,
                    dispatchedItemCount, completedBatchCount, warnings.Count == 0, warningMessage, batchRequestIds,
                    catalogCreatedCount, catalogBatchRequestIds, followUpTaskIds,
                    workflowStatus,
                    stockSyncItemCount, stockSyncBatchCount));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (lease is not null) await direct!.FinishAsync(lease.Token);
                throw;
            }
            catch (Exception ex)
            {
                totalItemsDispatched += dispatchedItemCount;
                storeResults.Add(new TrendyolGoDirectStoreDispatchResult(
                    store.StoreId, store.WarehouseNo, store.StoreName,
                    dispatchedItemCount, completedBatchCount, false, ex.Message, batchRequestIds,
                    catalogCreatedCount, catalogBatchRequestIds, followUpTaskIds, "Failed",
                    stockSyncItemCount, stockSyncBatchCount));
            }

            // An error sending a later chunk must not discard earlier accepted packages.
            if (lease is not null)
            {
                var outcome = await direct!.FinishAsync(lease.Token);
                var result = storeResults[^1];
                var success = result.Success && outcome.Success;
                var errors = new[] { result.ErrorMessage, outcome.PosError }
                    .Concat(outcome.Packages.Select(x => x.Error)).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct();
                storeResults[^1] = result with
                {
                    Success = success,
                    ErrorMessage = success ? null : string.Join(" | ", errors),
                    FollowUpTaskIds = [],
                    WorkflowStatus = success ? "DirectCompleted" : "DirectReview",
                    DirectOutcome = outcome
                };
                snapshotCoordinator.Invalidate(store.StoreId);
            }
        }

        var totalCatalogCreated = storeResults.Sum(s => s.CatalogCreatedCount);
        var totalStockSyncItems = storeResults.Sum(s => s.StockSyncItemCount);
        return new TrendyolGoDirectPriceStockDispatchResult(
            targetStores.Count,
            totalItemsDispatched,
            storeResults,
            totalCatalogCreated,
            totalStockSyncItems);
    }

    internal static IReadOnlyList<TrendyolGoStoreMappingOptions> ResolveDirectTargetStores(
        IReadOnlyList<TrendyolGoStoreMappingOptions> configuredStores,
        TrendyolGoDirectPriceStockDispatchRequest request)
    {
        if (request.AllStores)
        {
            if (configuredStores.Count == 0)
            {
                throw new InvalidOperationException("No Trendyol Go stores are configured.");
            }

            return configuredStores;
        }

        if (request.StoreIds is not { Count: > 0 } storeIds)
        {
            throw new ArgumentException(
                "Either AllStores must be true or at least one StoreId must be provided.");
        }

        var requestedStoreIds = storeIds.Distinct().ToHashSet();
        var targetStores = configuredStores
            .Where(store => requestedStoreIds.Contains(store.StoreId))
            .ToArray();
        if (targetStores.Length != requestedStoreIds.Count)
        {
            var configuredStoreIds = targetStores.Select(store => store.StoreId).ToHashSet();
            var missingStoreIds = requestedStoreIds.Where(id => !configuredStoreIds.Contains(id));
            throw new ArgumentException(
                $"Unknown Trendyol Go store IDs: {string.Join(", ", missingStoreIds)}.");
        }

        return targetStores;
    }

    internal static JsonElement BuildSaleOffPayload(
        long storeId,
        IReadOnlyCollection<TrendyolGoDirectPriceStockItem> items) =>
        JsonSerializer.SerializeToElement(new
        {
            items = items.Select(item => new
            {
                barcode = item.Barcode,
                saleOffReason = "SELLER_CLOSED",
                storeId
            }).ToArray()
        });

    internal static JsonElement BuildStockOnlyPayload(
        long storeId,
        IReadOnlyCollection<TrendyolGoDirectPriceStockItem> items) =>
        JsonSerializer.SerializeToElement(new
        {
            items = items.Select(item => new
            {
                barcode = item.Barcode,
                quantity = item.Quantity,
                storeId
            }).ToArray()
        });

    internal static bool IsDuplicateRequestWindowError(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (string.IsNullOrWhiteSpace(message))
            {
                continue;
            }

            if (message.Contains("15 dakika", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("15 minutes", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("repeatedly send the same request", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("aynı isteği tekrarlı", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("ayni istegi tekrarli", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private const string DirectSaleBlockedExpression = """
        (COALESCE(stock.sto_iptal, 0) = 1
         OR COALESCE(stock.sto_pasif_fl, 0) = 1
         OR COALESCE(stock.sto_satis_dursun, 0) <> 0
         OR COALESCE(detail.sdp_Pasif_fl, 0) = 1
         OR COALESCE(detail.sdp_satisdursun, 0) <> 0
         OR COALESCE(stock.sto_webe_gonderilecek_fl, 0) = 0
         OR COALESCE(priceRow.sfiyat_iptal, 0) = 1
         OR COALESCE(priceRow.sfiyat_fiyati, 0) <= 0)
        """;

    private const string DirectStockSummaryCte = """
        StockSummary AS (
            SELECT
                sho_StokKodu AS StockCode,
                SUM((sho_GirisNormal + sho_GirisIade) - (sho_CikisNormal + sho_CikisIade)) AS Quantity
            FROM dbo.STOK_HAREKETLERI_OZET WITH (NOLOCK)
            WHERE sho_Depo = @warehouseNo
              AND sho_HareketCins NOT IN (9, 15)
            GROUP BY sho_StokKodu
        )
        """;

    private async Task<IReadOnlyList<TrendyolGoDirectPriceStockItem>> QueryDirectWebActiveStockItemsAsync(
        int warehouseNo,
        int priceListNo,
        int paymentPlanNo,
        int stockReserveQuantity,
        bool useStockSummaryTable,
        CancellationToken cancellationToken) =>
        await QueryDirectMikroProductsCoreAsync(
            warehouseNo,
            mode: "all",
            sinceDate: null,
            onlyFlaggedChanged: null,
            search: null,
            take: 0,
            barcodes: null,
            priceListNo,
            paymentPlanNo,
            stockReserveQuantity,
            useStockSummaryTable,
            onlyActiveWebProducts: true,
            cancellationToken);

    private async Task<IReadOnlyList<TrendyolGoDirectPriceStockItem>> QueryDirectMikroProductsAsync(
        int warehouseNo,
        string mode,
        DateTime? sinceDate,
        bool? onlyFlaggedChanged,
        string? search,
        int take,
        IReadOnlyCollection<string>? barcodes,
        int priceListNo,
        int paymentPlanNo,
        int stockReserveQuantity,
        bool useStockSummaryTable,
        CancellationToken cancellationToken,
        bool includeChangedSaleOffProducts = false,
        bool syncWebProductPrices = false) =>
        await QueryDirectMikroProductsCoreAsync(
            warehouseNo,
            mode,
            sinceDate,
            onlyFlaggedChanged,
            search,
            take,
            barcodes,
            priceListNo,
            paymentPlanNo,
            stockReserveQuantity,
            useStockSummaryTable,
            onlyActiveWebProducts: false,
            cancellationToken,
            includeChangedSaleOffProducts,
            syncWebProductPrices);

    private async Task<IReadOnlyList<TrendyolGoDirectPriceStockItem>> QueryDirectMikroProductsCoreAsync(
        int warehouseNo,
        string mode,
        DateTime? sinceDate,
        bool? onlyFlaggedChanged,
        string? search,
        int take,
        IReadOnlyCollection<string>? barcodes,
        int priceListNo,
        int paymentPlanNo,
        int stockReserveQuantity,
        bool useStockSummaryTable,
        bool onlyActiveWebProducts,
        CancellationToken cancellationToken,
        bool includeChangedSaleOffProducts = false,
        bool syncWebProductPrices = false)
    {
        var isAllMode = string.Equals(mode?.Trim(), "all", StringComparison.OrdinalIgnoreCase);
        var flaggedOnly = onlyFlaggedChanged == true;

        await mikroReadGate.WaitAsync(cancellationToken);
        try
        {
            var connection = mikroDbContext.Database.GetDbConnection();
            var closeConnection = connection.State == ConnectionState.Closed;
            if (closeConnection)
            {
                await connection.OpenAsync(cancellationToken);
            }

            try
            {
                using var command = connection.CreateCommand();
                command.CommandType = CommandType.Text;
                command.CommandTimeout = 300;

                var whereClauses = new List<string>();

                if (onlyActiveWebProducts)
                {
                    whereClauses.Add($"NOT {DirectSaleBlockedExpression}");
                }
                else if (!isAllMode)
                {
                    whereClauses.Add(BuildDirectChangedFilter(
                        sinceDate.HasValue, flaggedOnly, includeChangedSaleOffProducts, syncWebProductPrices));
                    if (sinceDate.HasValue)
                    {
                        AddParameter(command, "@sinceDate", sinceDate.Value.Date);
                    }
                }

                var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("barcode.Barcode");

                if (!string.IsNullOrWhiteSpace(search))
                {
                    whereClauses.Add($"(barcode.Barcode LIKE @searchPattern OR {barcodeExpression} LIKE @searchPattern OR stock.sto_kod LIKE @searchPattern OR stock.sto_isim LIKE @searchPattern)");
                    AddParameter(command, "@searchPattern", $"%{search.Trim()}%");
                }

                if (barcodes is { Count: > 0 })
                {
                    var barcodeList = barcodes
                        .Where(b => !string.IsNullOrWhiteSpace(b))
                        .Select(b => b.Trim())
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    if (barcodeList.Length > 0)
                    {
                        whereClauses.Add($"{barcodeExpression} IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@barcodesJson))");
                        AddParameter(command, "@barcodesJson", JsonSerializer.Serialize(barcodeList));
                    }
                }

                command.CommandText = BuildDirectProductQuery(whereClauses, take, useStockSummaryTable);

                AddParameter(command, "@warehouseNo", warehouseNo);
                AddParameter(command, "@priceListNo", priceListNo);
                AddParameter(command, "@paymentPlanNo", paymentPlanNo);

                var items = new List<TrendyolGoDirectPriceStockItem>();
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var rawQuantity = reader["Quantity"] is DBNull ? 0m : Convert.ToDecimal(reader["Quantity"], CultureInfo.InvariantCulture);
                    var warehouseQuantity = NormalizeWarehouseQuantity(rawQuantity);
                    var salesBlocked = Convert.ToInt32(reader["SalesBlocked"], CultureInfo.InvariantCulture);
                    var sellableQuantity = salesBlocked == 0
                        ? CalculateSellableQuantity(rawQuantity, stockReserveQuantity)
                        : 0;

                    items.Add(new TrendyolGoDirectPriceStockItem(
                        Barcode: Convert.ToString(reader["Barcode"], CultureInfo.InvariantCulture) ?? string.Empty,
                        StockCode: Convert.ToString(reader["StockCode"], CultureInfo.InvariantCulture) ?? string.Empty,
                        ProductName: Convert.ToString(reader["ProductName"], CultureInfo.InvariantCulture) ?? string.Empty,
                        SellingPrice: Convert.ToDecimal(reader["SellingPrice"], CultureInfo.InvariantCulture),
                        Quantity: sellableQuantity,
                        PriceChangedFlag: Convert.ToInt32(reader["PriceChanged"], CultureInfo.InvariantCulture) != 0,
                        PriceLastUpDate: reader["PriceLastUpDate"] is DBNull ? null : Convert.ToDateTime(reader["PriceLastUpDate"], CultureInfo.InvariantCulture),
                        WarehouseNo: warehouseNo,
                        UnitPointer: Convert.ToInt32(reader["UnitPointer"], CultureInfo.InvariantCulture),
                        UnitName: Convert.ToString(reader["UnitName"], CultureInfo.InvariantCulture) ?? string.Empty,
                        SalesBlocked: salesBlocked,
                        OrderBlocked: Convert.ToInt32(reader["OrderBlocked"], CultureInfo.InvariantCulture),
                        GoodsAcceptanceBlocked: Convert.ToInt32(reader["GoodsAcceptanceBlocked"], CultureInfo.InvariantCulture),
                        WarehouseLastUpDate: reader["WarehouseLastUpDate"] is DBNull
                            ? null
                            : Convert.ToDateTime(reader["WarehouseLastUpDate"], CultureInfo.InvariantCulture),
                        WarehouseQuantity: warehouseQuantity,
                        StockReserveQuantity: stockReserveQuantity));
                }

                return items;
            }
            finally
            {
                if (closeConnection)
                {
                    await connection.CloseAsync();
                }
            }
        }
        finally
        {
            mikroReadGate.Release();
        }
    }

    internal static string BuildDirectChangedFilter(
        bool hasSinceDate, bool flaggedOnly, bool includeChangedSaleOffProducts = false, bool syncWebProductPrices = false)
    {
        var startDate = hasSinceDate ? "@sinceDate" : "CAST(GETDATE() AS date)";
        var endDate = $"DATEADD(DAY, 1, {startDate})";
        var priceDate = "COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date)";
        var priceFilter = $"({priceDate} >= {startDate} AND {priceDate} < {endDate})";
        if (flaggedOnly)
            priceFilter = $"({priceFilter} AND COALESCE(priceRow.sfiyat_degisti, 0) = 1)";

        // Only widen the date predicate. Store, barcode and search filters apply to both branches.
        if (syncWebProductPrices)
            priceFilter = $"({priceFilter} OR NOT {DirectSaleBlockedExpression})";

        if (!includeChangedSaleOffProducts)
            return priceFilter;

        // Closing a product must not depend on its last price update or price-change flag.
        return $"""
            ({priceFilter} OR ({DirectSaleBlockedExpression}
                AND ((detail.sdp_lastup_date >= {startDate} AND detail.sdp_lastup_date < {endDate})
                  OR (stock.sto_lastup_date >= {startDate} AND stock.sto_lastup_date < {endDate})
                  OR ({priceDate} >= {startDate} AND {priceDate} < {endDate}))))
            """;
    }

    internal static string BuildDirectProductQuery(
        IReadOnlyCollection<string> whereClauses, int take, bool useStockSummaryTable)
    {
        var topClause = take > 0 ? $"TOP ({take})" : "";
        var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("barcode.Barcode");
        var rankedBarcodesCte = TrendyolGoBarcodeRule.SqlRankedBarcodesCte();
        var cteBlock = useStockSummaryTable
            ? $"{rankedBarcodesCte},\n{DirectStockSummaryCte}"
            : rankedBarcodesCte;
        var quantitySelect = useStockSummaryTable
            ? "CASE WHEN ABS(COALESCE(stockSummary.Quantity, 0)) <= 1E-8 THEN 0 ELSE ROUND(COALESCE(stockSummary.Quantity, 0), 8) END AS Quantity"
            : "CASE WHEN stock.sto_kod IS NULL THEN 0 ELSE dbo.fn_DepodakiMiktar(stock.sto_kod, @warehouseNo, CONVERT(date, GETDATE())) END AS Quantity";
        var stockSummaryJoin = useStockSummaryTable
            ? "LEFT JOIN StockSummary AS stockSummary ON stockSummary.StockCode = stock.sto_kod"
            : string.Empty;

        return $"""
                    WITH {cteBlock}
                    SELECT {topClause}
                        {barcodeExpression} AS Barcode,
                        stock.sto_kod AS StockCode,
                        stock.sto_isim AS ProductName,
                        COALESCE(unitDefinition.sto_birim_ad, stock.sto_birim1_ad, '') AS UnitName,
                        COALESCE(barcode.UnitPointer, 1) AS UnitPointer,
                        COALESCE(priceRow.sfiyat_fiyati, 0) AS SellingPrice,
                        COALESCE(priceRow.sfiyat_degisti, 0) AS PriceChanged,
                        COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date) AS PriceLastUpDate,
                        CASE WHEN {DirectSaleBlockedExpression} THEN 1 ELSE 0 END AS SalesBlocked,
                        COALESCE(detail.sdp_sipdursun, 0) AS OrderBlocked,
                        COALESCE(detail.sdp_malkabuldursun, 0) AS GoodsAcceptanceBlocked,
                        (SELECT MAX(changedAt)
                         FROM (VALUES
                             (detail.sdp_lastup_date),
                             (stock.sto_lastup_date),
                             (COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date))
                         ) AS changeDates(changedAt)) AS WarehouseLastUpDate,
                        {quantitySelect}
                    FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                    INNER JOIN RankedBarcodes AS barcode
                        ON barcode.StockCode = stock.sto_kod AND barcode.RowNo = 1
                    CROSS APPLY (
                        SELECT TOP (1) candidate.*
                        FROM dbo.STOK_SATIS_FIYAT_LISTELERI AS candidate WITH (NOLOCK)
                        WHERE candidate.sfiyat_stokkod = stock.sto_kod
                          AND candidate.sfiyat_deposirano = @warehouseNo
                          AND candidate.sfiyat_listesirano = @priceListNo
                          AND candidate.sfiyat_odemeplan = @paymentPlanNo
                          AND candidate.sfiyat_birim_pntr = COALESCE(barcode.UnitPointer, 1)
                        ORDER BY COALESCE(candidate.sfiyat_lastup_date, candidate.sfiyat_create_date) DESC,
                                 candidate.sfiyat_Guid DESC
                    ) AS priceRow
                    LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                        ON detail.sdp_depo_kod = stock.sto_kod
                       AND detail.sdp_depo_no = @warehouseNo
                    LEFT JOIN dbo.STOK_BIRIM_TANIMLARI_DIKEY AS unitDefinition WITH (NOLOCK)
                        ON unitDefinition.sto_kod = stock.sto_kod
                       AND unitDefinition.sto_birimID = COALESCE(barcode.UnitPointer, 1)
                    {stockSummaryJoin}
                    WHERE {(whereClauses.Count == 0 ? "1 = 1" : string.Join(" AND ", whereClauses))}
                    ORDER BY COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date) DESC, stock.sto_kod ASC;
                    """;
    }

    private async Task<CatalogPage> LoadCatalogPageAsync(
        long storeId, int page, int size, CancellationToken cancellationToken)
    {
        var catalog = await trendyol.ListProductsAsync(
            new TrendyolGoProductListRequest(storeId, "ALL_PRODUCT", null, null, null, null, [], page, size),
            cancellationToken);
        if (!catalog.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Trendyol Go product response has no content array.");
        }

        var products = content.EnumerateArray().Select(ReadProduct).ToArray();
        return new CatalogPage(
            ReadInt(catalog, "totalPages") ?? 0,
            ReadLong(catalog, "totalElements") ?? 0,
            products);
    }

    private async Task<TrendyolGoPriceStockSnapshot> BuildFullPreviewSnapshotAsync(
        long storeId, CancellationToken cancellationToken)
    {
        var config = options.CurrentValue;
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        if (runtime.PriceListNo < 1 || runtime.PaymentPlanNo < 0 ||
            config.PreviewRefreshIntervalSeconds is < 60 or > 86400)
        {
            throw new InvalidOperationException("Trendyol Go price-stock configuration is invalid.");
        }

        var store = runtime.RequireStore(storeId);
        var stockReserveQuantity = runtime.ResolveStockReserveQuantity(store);
        var fetchPageSize = Math.Clamp(config.PreviewFetchPageSize, 1, 100);
        var firstPage = await LoadCatalogPageAsync(storeId, 0, fetchPageSize, cancellationToken);
        var pageParallelism = Math.Clamp(config.PreviewPageParallelism, 1, 5);
        using var pageGate = new SemaphoreSlim(pageParallelism, pageParallelism);
        var otherPageTasks = Enumerable.Range(1, Math.Max(firstPage.TotalPages - 1, 0))
            .Select(async page =>
            {
                await pageGate.WaitAsync(cancellationToken);
                try
                {
                    return await LoadCatalogPageAsync(storeId, page, fetchPageSize, cancellationToken);
                }
                finally
                {
                    pageGate.Release();
                }
            })
            .ToArray();

        var pages = new List<CatalogPage> { firstPage };
        if (otherPageTasks.Length > 0)
        {
            pages.AddRange(await Task.WhenAll(otherPageTasks));
        }

        var products = pages.SelectMany(item => item.Products).ToArray();
        var barcodes = products.Select(item => item.Barcode)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var mikro = await ReadMikroProductsInBatchesAsync(
            store.WarehouseNo, barcodes, runtime.PriceListNo, runtime.PaymentPlanNo, runtime.UseStockSummaryTable, cancellationToken);
        var duplicateBarcodes = products.GroupBy(item => item.Barcode, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        var rows = products.Select(product =>
        {
            var row = BuildRow(product, mikro.GetValueOrDefault(product.Barcode), stockReserveQuantity);
            return duplicateBarcodes.Contains(product.Barcode)
                ? row with { Status = "Skipped", Reason = "Trendyol katalogunda barkod tekrari var." }
                : row;
        }).ToArray();
        var hashData = JsonSerializer.SerializeToUtf8Bytes(new
        {
            storeId,
            fetchPageSize,
            firstPage.TotalPages,
            firstPage.TotalElements,
            rows
        });
        return new TrendyolGoPriceStockSnapshot(
            storeId, store.WarehouseNo, store.StoreName, stockReserveQuantity,
            firstPage.TotalPages, firstPage.TotalElements,
            Convert.ToHexString(SHA256.HashData(hashData)), DateTime.UtcNow,
            products, rows);
    }

    internal async Task<TrendyolGoDeferredPriceStockItem[]> RefreshDeferredAsync(long storeId, int warehouseNo,
        IReadOnlyCollection<TrendyolGoDeferredPriceStockItem> items, CancellationToken token)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(token);
        var store = runtime.RequireStore(storeId);
        if (store.WarehouseNo != warehouseNo)
            throw new InvalidOperationException("Mağaza depo eşleştirmesi değişti. Otomatik gönderim durduruldu.");
        var mikro = await ReadMikroProductsInBatchesAsync(warehouseNo,
            items.Select(x => x.Barcode).Distinct(StringComparer.Ordinal).ToArray(),
            runtime.PriceListNo, runtime.PaymentPlanNo, runtime.UseStockSummaryTable, token);
        var reserve = runtime.ResolveStockReserveQuantity(store);
        return items.Select(x => RefreshItem(x, mikro.GetValueOrDefault(x.Barcode), reserve, runtime.PriceListNo)).ToArray();
    }

    internal static TrendyolGoDeferredPriceStockItem RefreshItem(TrendyolGoDeferredPriceStockItem original,
        MikroProduct? current, int reserve, int priceList)
    {
        if (current?.StockCode is null || !string.Equals(current.StockCode.Trim(), original.StockCode.Trim(), StringComparison.OrdinalIgnoreCase)
            || original.UnitPointer != 1 || current.UnitPointer != 1 || current.Price is null ||
            (!current.Blocked && current.Quantity is null))
            throw new InvalidOperationException($"Güncel Mikro kaydı veya ana birim doğrulanamadı. Barkod {original.Barcode}.");
        var blocked = current.Blocked || current.SalesBlocked != 0 || current.Price <= 0;
        return ToDeferredItem(original.Barcode, current with { SalesBlocked = blocked ? 1 : 0 },
            blocked ? 0 : CalculateSellableQuantity(current.Quantity!.Value, reserve), priceList);
    }

    private async Task<Dictionary<string, MikroProduct>> ReadMikroProductsInBatchesAsync(
        int warehouseNo,
        IReadOnlyCollection<string> barcodes,
        int priceListNo,
        int paymentPlanNo,
        bool useStockSummaryTable,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, MikroProduct>(StringComparer.Ordinal);
        foreach (var batch in barcodes.Chunk(1000))
        {
            var items = await ReadMikroProductsAsync(
                warehouseNo, batch, priceListNo, paymentPlanNo, useStockSummaryTable, cancellationToken);
            foreach (var item in items)
            {
                result[item.Key] = item.Value;
            }
        }

        return result;
    }
    private static void EnsureSelectedValuesAreCurrent(
        IReadOnlyCollection<TrendyolGoPriceStockRow> selected,
        IReadOnlyCollection<TrendyolProduct> products,
        IReadOnlyDictionary<string, MikroProduct> mikro,
        int stockReserveQuantity)
    {
        foreach (var selectedRow in selected)
        {
            var product = products.Single(item => item.Barcode == selectedRow.Barcode);
            var currentRow = BuildRow(
                product,
                mikro.GetValueOrDefault(selectedRow.Barcode),
                stockReserveQuantity);
            if (currentRow.Status == "Skipped" || currentRow.StockCode != selectedRow.StockCode ||
                currentRow.MikroPrice != selectedRow.MikroPrice ||
                currentRow.MikroQuantity != selectedRow.MikroQuantity)
            {
                throw new InvalidOperationException(
                    $"Mikro price or stock changed for barcode {selectedRow.Barcode}. Refresh the preview before sending.");
            }
        }
    }

    private static TrendyolGoPriceStockRow[] ResolveSelectedRows(
        IReadOnlyCollection<TrendyolGoPriceStockRow> rows, IReadOnlyCollection<string> barcodes)
    {
        var selected = barcodes.Select(barcode => rows.SingleOrDefault(item => item.Barcode == barcode)
            ?? throw new ArgumentException($"Barcode {barcode} was not found in the preview.")).ToArray();
        if (selected.Any(item => item.Status != "Ready"))
        {
            throw new ArgumentException("Only ready preview rows can be sent.");
        }

        return selected;
    }

    internal static TrendyolGoPriceStockRow[] SelectRows(
        IReadOnlyCollection<TrendyolGoPriceStockRow> rows,
        TrendyolGoPriceStockDispatchMode mode,
        IReadOnlyCollection<string> barcodes) =>
        mode switch
        {
            TrendyolGoPriceStockDispatchMode.Selected => ResolveSelectedRows(rows, barcodes),
            TrendyolGoPriceStockDispatchMode.Changed =>
                rows.Where(item => item.Status == "Ready").ToArray(),
            TrendyolGoPriceStockDispatchMode.AllExisting =>
                rows.Where(item => item.Status is "Ready" or "Unchanged").ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported dispatch mode.")
        };

    private static string ToWireValue(TrendyolGoPriceStockDispatchMode mode) => mode switch
    {
        TrendyolGoPriceStockDispatchMode.Selected => "selected",
        TrendyolGoPriceStockDispatchMode.Changed => "changed",
        TrendyolGoPriceStockDispatchMode.AllExisting => "all-existing",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported dispatch mode.")
    };

    private static TrendyolGoPriceStockRow[] FilterRows(
        IReadOnlyCollection<TrendyolGoPriceStockRow> rows, string view) =>
        view switch
        {
            "all" => rows.ToArray(),
            "issues" => rows.Where(item => item.Status == "Skipped").ToArray(),
            _ => rows.Where(item => item.Status == "Ready").ToArray()
        };

    private static string NormalizeView(string view) => view.Trim().ToLowerInvariant() switch
    {
        "actionable" or "all" or "issues" => view.Trim().ToLowerInvariant(),
        _ => throw new ArgumentException("view must be actionable, all or issues.")
    };

    private bool IsStale(TrendyolGoPriceStockSnapshot? snapshot) =>
        snapshot is null || DateTime.UtcNow - snapshot.GeneratedAtUtc >=
        TrendyolGoPriceStockSnapshotWorker.GetRefreshInterval(options.CurrentValue);

    private bool CanAutomaticallyRetry(
        TrendyolGoPriceStockSnapshotCoordinator.SnapshotState state) =>
        state.RefreshState != SnapshotRefreshState.Failed ||
        state.RefreshCompletedAtUtc is null ||
        DateTime.UtcNow - state.RefreshCompletedAtUtc.Value >=
        TrendyolGoPriceStockSnapshotWorker.GetRefreshInterval(options.CurrentValue);

    private static string GetSnapshotStatus(
        TrendyolGoPriceStockSnapshotCoordinator.SnapshotState state)
    {
        if (state.Snapshot is null)
        {
            return state.RefreshState == SnapshotRefreshState.Failed ? "Failed" : "Preparing";
        }

        return state.RefreshState switch
        {
            SnapshotRefreshState.Queued or SnapshotRefreshState.Refreshing => "Refreshing",
            SnapshotRefreshState.Failed => "Failed",
            _ => "Ready"
        };
    }


    private async Task<Dictionary<string, MikroProduct>> ReadMikroProductsAsync(
        int warehouseNo,
        IReadOnlyCollection<string> barcodes,
        int priceListNo,
        int paymentPlanNo,
        bool useStockSummaryTable,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, MikroProduct>(StringComparer.Ordinal);
        if (barcodes.Count == 0)
        {
            return result;
        }

        await mikroReadGate.WaitAsync(cancellationToken);
        try
        {
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;
            var valueRows = barcodes.Select((_, index) => $"(@barcode{index})");
            var quantitySelect = useStockSummaryTable
                ? """
                  CASE WHEN stock.sto_kod IS NULL THEN NULL
                       ELSE stockSummary.Quantity END AS Quantity,
                  """
                : """
                  CASE WHEN stock.sto_kod IS NULL THEN NULL
                       ELSE dbo.fn_DepodakiMiktar(stock.sto_kod, @warehouseNo, CONVERT(date, GETDATE())) END AS Quantity,
                  """;
            var stockSummaryOuterApply = useStockSummaryTable
                ? """
                  OUTER APPLY
                  (
                      SELECT CASE WHEN ABS(COALESCE(SUM((sho_GirisNormal + sho_GirisIade) - (sho_CikisNormal + sho_CikisIade)), 0)) <= 1E-8
                                  THEN 0
                                  ELSE ROUND(COALESCE(SUM((sho_GirisNormal + sho_GirisIade) - (sho_CikisNormal + sho_CikisIade)), 0), 8)
                             END AS Quantity
                      FROM dbo.STOK_HAREKETLERI_OZET WITH (NOLOCK, INDEX = NDX_STOK_HAREKETLERI_OZET_01)
                      WHERE sho_StokKodu = stock.sto_kod
                        AND sho_Depo = @warehouseNo
                        AND sho_HareketCins NOT IN (9, 15)
                  ) AS stockSummary
                  """
                : string.Empty;
            command.CommandText = $"""
                SELECT requested.Barcode, stock.sto_kod AS StockCode, stock.sto_isim AS StockName,
                       price.Price, COALESCE(price.UnitPointer, barcode.bar_birimpntr, 1) AS UnitPointer,
                       COALESCE(unitDefinition.sto_birim_ad, '') AS UnitName,
                       COALESCE(detail.sdp_satisdursun, 0) AS SalesBlocked,
                       COALESCE(detail.sdp_sipdursun, 0) AS OrderBlocked,
                       COALESCE(detail.sdp_malkabuldursun, 0) AS GoodsAcceptanceBlocked,
                       price.PriceUpdatedAt,
                       (SELECT MAX(changedAt) FROM (VALUES (detail.sdp_lastup_date), (stock.sto_lastup_date),
                          (price.PriceUpdatedAt)) AS changes(changedAt)) AS WarehouseUpdatedAt,
                       {quantitySelect}
                       CASE WHEN COALESCE(stock.sto_iptal, 0) = 1
                                      OR COALESCE(stock.sto_pasif_fl, 0) = 1 OR COALESCE(detail.sdp_Pasif_fl, 0) = 1
                                      OR COALESCE(stock.sto_satis_dursun, 0) <> 0 OR COALESCE(detail.sdp_satisdursun, 0) <> 0
                                      OR COALESCE(price.Cancelled, 0) = 1
                                      OR COALESCE(stock.sto_webe_gonderilecek_fl, 0) = 0
                            THEN 1 ELSE 0 END AS Blocked
                FROM (VALUES {string.Join(",", valueRows)}) AS requested(Barcode)
                LEFT JOIN dbo.BARKOD_TANIMLARI AS barcode
                  ON COALESCE(barcode.bar_iptal, 0) = 0
                 AND (
                     LTRIM(RTRIM(barcode.bar_kodu)) = requested.Barcode
                     OR (
                         requested.Barcode LIKE '{TrendyolGoBarcodeRule.ProduceBarcodePrefix}%'
                         AND LEN(SUBSTRING(requested.Barcode, {TrendyolGoBarcodeRule.ProduceBarcodePrefix.Length + 1}, 100)) <= {TrendyolGoBarcodeRule.MaxScaleBarcodeLength}
                         AND LEFT(SUBSTRING(requested.Barcode, {TrendyolGoBarcodeRule.ProduceBarcodePrefix.Length + 1}, 100), 2) IN ('27', '29')
                         AND LTRIM(RTRIM(barcode.bar_kodu)) = SUBSTRING(requested.Barcode, {TrendyolGoBarcodeRule.ProduceBarcodePrefix.Length + 1}, 100)
                     )
                 )
                LEFT JOIN dbo.STOKLAR AS stock ON stock.sto_kod = barcode.bar_stokkodu
                LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail
                  ON detail.sdp_depo_kod = stock.sto_kod AND detail.sdp_depo_no = @warehouseNo
                LEFT JOIN dbo.STOK_BIRIM_TANIMLARI_DIKEY AS unitDefinition
                  ON unitDefinition.sto_kod = stock.sto_kod
                 AND unitDefinition.sto_birimID = COALESCE(barcode.bar_birimpntr, 1)
                {stockSummaryOuterApply}
                OUTER APPLY
                (
                    SELECT TOP (1) priceRow.sfiyat_fiyati AS Price,
                           priceRow.sfiyat_birim_pntr AS UnitPointer,
                           priceRow.sfiyat_iptal AS Cancelled,
                           COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date) AS PriceUpdatedAt
                    FROM dbo.STOK_SATIS_FIYAT_LISTELERI AS priceRow
                    WHERE priceRow.sfiyat_stokkod = stock.sto_kod
                        AND priceRow.sfiyat_deposirano = @warehouseNo
                        AND priceRow.sfiyat_listesirano = @priceListNo
                        AND priceRow.sfiyat_odemeplan = @paymentPlanNo
                        AND priceRow.sfiyat_birim_pntr = COALESCE(barcode.bar_birimpntr, 1)
                    ORDER BY COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date) DESC,
                             priceRow.sfiyat_Guid DESC
                ) AS price;
                """;
            AddParameter(command, "@warehouseNo", warehouseNo);
            AddParameter(command, "@priceListNo", priceListNo);
            AddParameter(command, "@paymentPlanNo", paymentPlanNo);
            var index = 0;
            foreach (var barcode in barcodes)
            {
                AddParameter(command, $"@barcode{index++}", barcode);
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var barcode = Convert.ToString(reader["Barcode"], CultureInfo.InvariantCulture) ?? string.Empty;
                if (result.ContainsKey(barcode))
                {
                    // An ambiguous barcode cannot authorize a price or stock change.
                    result[barcode] = result[barcode] with { StockCode = null, Blocked = true };
                    continue;
                }
                result[barcode] = new MikroProduct(
                    reader["StockCode"] is DBNull ? null : Convert.ToString(reader["StockCode"], CultureInfo.InvariantCulture),
                    reader["StockName"] is DBNull ? string.Empty : Convert.ToString(reader["StockName"], CultureInfo.InvariantCulture) ?? string.Empty,
                    reader["Price"] is DBNull ? null : Convert.ToDecimal(reader["Price"], CultureInfo.InvariantCulture),
                    reader["Quantity"] is DBNull ? null : Convert.ToDecimal(reader["Quantity"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader["Blocked"], CultureInfo.InvariantCulture) != 0,
                    Convert.ToInt32(reader["UnitPointer"], CultureInfo.InvariantCulture),
                    Convert.ToString(reader["UnitName"], CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToInt32(reader["SalesBlocked"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader["OrderBlocked"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader["GoodsAcceptanceBlocked"], CultureInfo.InvariantCulture),
                    reader["PriceUpdatedAt"] is DBNull ? null : Convert.ToDateTime(reader["PriceUpdatedAt"], CultureInfo.InvariantCulture),
                    reader["WarehouseUpdatedAt"] is DBNull ? null : Convert.ToDateTime(reader["WarehouseUpdatedAt"], CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return result;
        }
        finally
        {
            mikroReadGate.Release();
        }
    }

    internal static TrendyolGoPriceStockRow BuildRow(
        TrendyolProduct product,
        MikroProduct? mikro,
        int stockReserveQuantity = 0)
    {
        var price = mikro?.Price;
        int? warehouseQuantity = mikro?.Quantity is decimal rawQuantity
            ? NormalizeWarehouseQuantity(rawQuantity)
            : null;
        int? quantity = mikro?.Quantity is decimal availableQuantity
            ? CalculateSellableQuantity(availableQuantity, stockReserveQuantity)
            : null;
        var reason = string.IsNullOrWhiteSpace(product.Barcode) ? "Trendyol barkodu bos."
            : mikro?.StockCode is null ? "Mikro barkod eslesmesi yok."
            : mikro.UnitPointer != 1 ? "Ana birim dışındaki barkod için stok ve kasa fiyatı gönderilemez."
            : mikro.Blocked ? "Urun Mikro'da pasif veya satisa kapali."
            : price is null or <= 0 ? "Mikro satis fiyati yok veya sifir."
            : quantity is null ? "Mikro stok miktari okunamadi."
            : null;
        var changed = reason is null && (product.Price != price || (product.Quantity ?? 0) != quantity);
        return new TrendyolGoPriceStockRow(
            product.Barcode, mikro?.StockCode, mikro?.StockName ?? product.Title,
            product.Price, product.Quantity, price, quantity,
            reason is not null ? "Skipped" : changed ? "Ready" : "Unchanged", reason,
            warehouseQuantity, stockReserveQuantity);
    }

    internal static int ResolveStockReserveQuantity(
        TrendyolGoOptions config,
        TrendyolGoStoreMappingOptions store)
    {
        var quantity = store.StockReserveQuantity ?? config.StockReserveQuantity;
        if (quantity is < 0 or > 100000)
        {
            throw new InvalidOperationException(
                $"Trendyol Go stock reserve for warehouse {store.WarehouseNo} must be between 0 and 100000.");
        }

        return quantity;
    }

    internal static int CalculateSellableQuantity(decimal rawQuantity, int stockReserveQuantity)
    {
        if (stockReserveQuantity < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stockReserveQuantity),
                "Stock reserve quantity cannot be negative.");
        }

        var warehouseQuantity = NormalizeWarehouseQuantity(rawQuantity);
        return warehouseQuantity > stockReserveQuantity ? warehouseQuantity : 0;
    }

    private static int NormalizeWarehouseQuantity(decimal rawQuantity) =>
        (int)Math.Clamp(decimal.Floor(rawQuantity), 0, int.MaxValue);

    internal static TrendyolProduct ReadProduct(JsonElement product)
    {
        if (product.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Trendyol Go product row is invalid.");
        }

        return new TrendyolProduct(
            ReadString(product, "barcode") ?? string.Empty,
            ReadString(product, "title") ?? string.Empty,
            ReadDecimal(product, "sellingPrice"),
            ReadInt(product, "quantity"),
            ReadNestedLong(product, "brand", "id"),
            ReadNestedLong(product, "category", "id"),
            ReadInt(product, "vatRate"),
            ReadString(product, "stockCode"),
            product.TryGetProperty("onSale", out var sale) && sale.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? sale.GetBoolean() : null,
            product.TryGetProperty("rejectedReasons", out var rejection) && rejection.ValueKind != JsonValueKind.Null
                && rejection.ToString() != "[]" ? rejection.ToString() : null);
    }

    private static string? ReadString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;

    private static decimal? ReadDecimal(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            ? property.GetDecimal() : null;

    private static int? ReadInt(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            ? property.GetInt32() : null;

    private static long? ReadLong(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            ? property.GetInt64() : null;

    private static long? ReadNestedLong(JsonElement value, string parentName, string name) =>
        value.TryGetProperty(parentName, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? ReadLong(parent, name)
            : null;

    internal static bool ShouldAutoCreateMissingCatalog(bool enabled, Exception exception) =>
        enabled && IsMissingCatalogError(exception);

    internal static bool IsMissingCatalogError(Exception ex)
    {
        if (ex is not HttpRequestException)
        {
            return false;
        }

        var message = ex.Message;
        var referencesProduct = message.Contains("catalog", StringComparison.OrdinalIgnoreCase)
            || message.Contains("product", StringComparison.OrdinalIgnoreCase)
            || message.Contains("urun", StringComparison.OrdinalIgnoreCase)
            || message.Contains("ürün", StringComparison.OrdinalIgnoreCase);
        var reportsMissing = message.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("bulunamadi", StringComparison.OrdinalIgnoreCase)
            || message.Contains("bulunamadı", StringComparison.OrdinalIgnoreCase)
            || message.Contains("bulunmuyor", StringComparison.OrdinalIgnoreCase)
            || message.Contains("tanimli degil", StringComparison.OrdinalIgnoreCase)
            || message.Contains("tanımlı değil", StringComparison.OrdinalIgnoreCase)
            || message.Contains("mevcut degil", StringComparison.OrdinalIgnoreCase)
            || message.Contains("mevcut değil", StringComparison.OrdinalIgnoreCase);
        return referencesProduct && reportsMissing;
    }

    private static TrendyolGoDeferredPriceStockItem ToDeferredItem(
        string barcode,
        MikroProduct item,
        int quantity,
        int priceListNo) => new(
        barcode,
        item.StockCode!,
        item.Price!.Value,
        quantity,
        item.UnitPointer,
        item.UnitName,
        item.SalesBlocked,
        item.OrderBlocked,
        item.GoodsAcceptanceBlocked,
        item.PriceUpdatedAtUtc,
        item.WarehouseUpdatedAtUtc,
        priceListNo);

    private static TrendyolGoDeferredPriceStockItem ToDeferredItem(
        TrendyolGoDirectPriceStockItem item,
        int priceListNo) => new(
        item.Barcode,
        item.StockCode,
        item.SellingPrice,
        item.Quantity,
        item.UnitPointer,
        item.UnitName,
        item.SalesBlocked,
        item.OrderBlocked,
        item.GoodsAcceptanceBlocked,
        item.PriceLastUpDate,
        item.WarehouseLastUpDate,
        priceListNo);

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    internal sealed record TrendyolProduct(
        string Barcode, string Title, decimal? Price, int? Quantity,
        long? BrandId = null, long? CategoryId = null, int? VatRate = null,
        string? StockCode = null, bool? OnSale = null, string? Rejection = null);
    internal sealed record MikroProduct(
        string? StockCode, string StockName, decimal? Price, decimal? Quantity, bool Blocked,
        int UnitPointer = 1, string UnitName = "", int SalesBlocked = 0, int OrderBlocked = 0,
        int GoodsAcceptanceBlocked = 0, DateTime? PriceUpdatedAtUtc = null,
        DateTime? WarehouseUpdatedAtUtc = null);

    private sealed record CatalogPage(
        int TotalPages, long TotalElements, IReadOnlyCollection<TrendyolProduct> Products);
}
