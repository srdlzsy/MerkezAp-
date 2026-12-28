using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoCatalogWorkbench(
    ITrendyolGoIntegrationService trendyol,
    MikroDbContext mikroDbContext,
    AuthDbContext authDbContext,
    TrendyolGoPriceStockSnapshotCoordinator snapshotCoordinator,
    IOptionsMonitor<TrendyolGoOptions> options,
    TrendyolGoRuntimeSettingsProvider runtimeSettingsProvider,
    Func<ITrendyolGoPriceStockSnapshotRefresher>? onDemandRefresher = null) : ITrendyolGoCatalogWorkbench
{
    private static readonly HashSet<int> AllowedVatRates = [0, 1, 10, 20];
    private const string UnsupportedCharacters = "?/&%+^'*_";
    internal const int TargetedAutoCreateLookupLimit = 250;
    private const int TargetedLookupParallelism = 6;
    private const int PeerSamplesPerCode = 3;
    private const int MaxTotalPeerLookups = 30;

    public async Task<TrendyolGoCatalogPreview> PreviewAsync(
        long storeId, string view, string? search, int take, CancellationToken cancellationToken)
    {
        if (take < 0)
        {
            throw new ArgumentException("take cannot be negative.");
        }

        var normalizedView = NormalizeView(view);
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(storeId);
        var snapshotState = snapshotCoordinator.GetState(storeId);
        if (snapshotState.Snapshot is null && onDemandRefresher is not null)
        {
            await snapshotCoordinator.RefreshAsync(storeId, onDemandRefresher(), cancellationToken);
            snapshotState = snapshotCoordinator.GetState(storeId);
        }
        if (snapshotState.Snapshot is null)
        {
            if (snapshotState.RefreshState is SnapshotRefreshState.None or SnapshotRefreshState.Failed)
            {
                snapshotCoordinator.RequestRefresh(storeId);
                snapshotState = snapshotCoordinator.GetState(storeId);
            }

            return new TrendyolGoCatalogPreview(
                store.StoreId,
                store.WarehouseNo,
                store.StoreName,
                string.Empty,
                0, 0, 0, 0, 0,
                normalizedView,
                0,
                [],
                snapshotState.RefreshState == SnapshotRefreshState.Failed ? "Failed" : "Preparing",
                snapshotState.RefreshError,
                SnapshotGeneratedAtUtc: snapshotState.Snapshot?.GeneratedAtUtc);
        }

        var snapshot = await BuildSnapshotAsync(storeId, cancellationToken);
        var filteredRows = FilterRows(snapshot.Rows, normalizedView, search);
        var visible = take > 0 ? filteredRows.Take(take).ToArray() : filteredRows.ToArray();
        var snapshotStatus = snapshotState.RefreshState switch
        {
            SnapshotRefreshState.Refreshing => "Refreshing",
            SnapshotRefreshState.Failed => "Failed",
            _ => "Ready"
        };
        return new TrendyolGoCatalogPreview(
            snapshot.StoreId, snapshot.WarehouseNo, snapshot.StoreName, snapshot.PreviewHash,
            snapshot.Rows.Count, snapshot.Rows.Count(item => item.Status == "Existing"),
            snapshot.Rows.Count(item => item.Status == "Ready"),
            snapshot.Rows.Count(item => item.Status == "MappingRequired"),
            snapshot.Rows.Count(item => item.Status == "Skipped"),
            normalizedView, visible.Length, visible, snapshotStatus, snapshotState.RefreshError,
            snapshot.Rows.Count(item => item.Status == "ExistingStockCode"),
            snapshotState.Snapshot.GeneratedAtUtc);
    }

    public async Task<TrendyolGoCatalogDispatch> DispatchAsync(
        long storeId, string previewHash, bool sendAll,
        IReadOnlyCollection<string> barcodes, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(previewHash) || barcodes.Count > 10000 ||
            barcodes.Any(string.IsNullOrWhiteSpace) ||
            barcodes.Count != barcodes.Distinct(StringComparer.Ordinal).Count() ||
            (!sendAll && barcodes.Count == 0))
        {
            throw new ArgumentException(
                "A preview hash and either sendAll or distinct barcodes are required.");
        }

        var snapshot = await BuildSnapshotAsync(storeId, cancellationToken);
        if (!string.Equals(snapshot.PreviewHash, previewHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Mikro product data, catalog mappings or Trendyol catalog changed. Refresh the catalog preview before sending.");
        }

        var selected = SelectRows(snapshot.Rows, sendAll, barcodes);
        if (selected.Length == 0)
        {
            throw new ArgumentException("There are no catalog rows ready to create.");
        }

        var responses = new List<JsonElement?>();
        foreach (var batch in selected.Chunk(1000))
        {
            var payload = JsonSerializer.SerializeToElement(new
            {
                items = batch.Select(item => new
                {
                    barcode = item.Barcode,
                    vatRate = item.VatRate!.Value,
                    title = NormalizeTitle(item.ProductName),
                    stockCode = item.StockCode,
                    brandId = item.TrendyolBrandId!.Value,
                    categoryId = item.TrendyolCategoryId!.Value
                }).ToArray()
            });
            try
            {
                responses.Add(await trendyol.CreateProductsAsync(payload, cancellationToken));
            }
            catch (HttpRequestException exception) when (IsDuplicateCatalogCreateRejection(exception))
            {
                throw new OperationConflictException(
                    OperationConflictErrorCodes.TrendyolGoCatalogCreatePending,
                    "Bu urunler icin Trendyol Go katalog olusturma istegi zaten alinmis. Katalog onizlemesini yenileyip urunlerin sonucunu kontrol edin; ayni istegi yeniden gondermeyin.",
                    retryable: false,
                    innerException: exception);
            }
        }

        return new TrendyolGoCatalogDispatch(
            storeId, snapshot.WarehouseNo, selected.Length, responses.Count,
            "Batch sonuclarini kontrol edin. Urunler kabul edilip TGO katalogunda gorundukten sonra price-stock all-existing gonderimi yapin.",
            responses);
    }

    internal static bool IsDuplicateCatalogCreateRejection(Exception exception)
    {
        var message = exception.Message;
        return message.Contains("tekrarlı ürün oluşturma", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("tekrarli urun olusturma", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("duplicate product create", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<TrendyolGoCatalogAutoCreateResult> AutoCreateProductsAsync(
        long storeId,
        IReadOnlyCollection<string> barcodes,
        CancellationToken cancellationToken)
    {
        if (barcodes.Count == 0)
        {
            return new TrendyolGoCatalogAutoCreateResult(0, [], null);
        }

        var distinctBarcodes = barcodes
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .Select(b => b.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (distinctBarcodes.Length == 0)
        {
            return new TrendyolGoCatalogAutoCreateResult(0, [], null);
        }

        var config = options.CurrentValue;
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(storeId);

        var mikroProducts = await ReadMikroCatalogByBarcodesAsync(
            store.WarehouseNo, runtime.PriceListNo, runtime.PaymentPlanNo, distinctBarcodes, cancellationToken);

        var missingInMikro = distinctBarcodes
            .Except(mikroProducts.Select(p => p.Barcode).Where(b => !string.IsNullOrWhiteSpace(b))!, StringComparer.Ordinal)
            .ToArray();

        if (mikroProducts.Length == 0)
        {
            var notFoundMsg = missingInMikro.Length > 0
                ? $"Mikro'da bu barkodlara ait stok karti bulunamadi: {string.Join(", ", missingInMikro)}."
                : "Mikro'da bu barkodlara ait uygun stok karti bulunamadi.";
            return new TrendyolGoCatalogAutoCreateResult(
                0,
                [],
                notFoundMsg);
        }

        var approvedRules = await LoadApprovedCategoryRulesAsync(cancellationToken);
        var approvedBrandMappings = await LoadBrandMappingsAsync(config.Catalog.BrandMappings, cancellationToken);
        var approvedProductBrandOverrides = await LoadProductBrandOverridesAsync(cancellationToken);
        var duplicateBarcodes = mikroProducts
            .Where(item => !string.IsNullOrWhiteSpace(item.Barcode))
            .GroupBy(item => item.Barcode!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        var eligibleCandidates = mikroProducts
            .Where(product => CanPotentiallyAutoCreate(product, duplicateBarcodes))
            .ToArray();

        IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct> storeProducts;
        var storeSnapshot = snapshotCoordinator.GetState(storeId).Snapshot;
        var freshSnapshotWindow = TrendyolGoPriceStockSnapshotWorker.GetRefreshInterval(config);
        var usedStoreSnapshot = false;
        var candidateStockCodes = eligibleCandidates
            .Select(item => item.StockCode.Trim())
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (eligibleCandidates.Length == 0)
        {
            storeProducts = storeSnapshot?.Products ?? [];
        }
        else if (ShouldVerifyCatalogCandidatesLive(candidateStockCodes.Length))
        {
            // These barcodes reached this method after Trendyol reported them missing.
            // Verify their stock codes live so a still-fresh but contradicted snapshot
            // cannot incorrectly classify a deleted product as Existing.
            storeProducts = await LookupStoreProductsByStockCodesAsync(
                storeId,
                candidateStockCodes,
                cancellationToken);
        }
        else
        {
            var requiredSnapshot = RequireCatalogSnapshot(storeId);
            storeProducts = requiredSnapshot.Products;
            usedStoreSnapshot = true;
        }

        var existingBarcodes = storeProducts
            .Select(item => item.Barcode)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToHashSet(StringComparer.Ordinal);
        var existingStockCodes = BuildExistingStockCodeMap(storeProducts);

        var activeCandidates = eligibleCandidates
            .Where(product =>
                (string.IsNullOrWhiteSpace(product.Barcode) || !existingBarcodes.Contains(product.Barcode.Trim())) &&
                !existingStockCodes.ContainsKey(product.StockCode))
            .ToArray();

        var neededBrandCodes = activeCandidates
            .Select(item => item.BrandCode?.Trim())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var neededCategoryCodes = activeCandidates
            .Where(item => ResolveApprovedCategory(item, approvedRules).CategoryId is null)
            .SelectMany(item => new[] { item.CategoryCode?.Trim(), item.MainGroupCode?.Trim() })
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var mappingProducts = neededBrandCodes.Length > 0 || neededCategoryCodes.Length > 0
            ? await ReadMikroMappingProductsAsync(neededBrandCodes!, neededCategoryCodes!, cancellationToken)
            : [];

        var mappingMikroByBarcode = mappingProducts
            .Concat(mikroProducts)
            .Where(item => !string.IsNullOrWhiteSpace(item.Barcode))
            .GroupBy(item => item.Barcode!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var mappingSourceProducts = new List<TrendyolGoPriceStockWorkbench.TrendyolProduct>(storeProducts);
        if (!usedStoreSnapshot)
        {
            mappingSourceProducts.AddRange(snapshotCoordinator.GetCachedProductsGeneratedSince(
                DateTime.UtcNow - freshSnapshotWindow));
        }

        var brandMappings = InferMappings(
            mappingSourceProducts, mappingMikroByBarcode,
            item => item.BrandCode, item => item.BrandId,
            approvedBrandMappings);
        var categoryMappings = InferMappings(
            mappingSourceProducts, mappingMikroByBarcode,
            item => item.EffectiveCategoryCode, item => item.CategoryId,
            config.Catalog.CategoryMappings);

        if (!usedStoreSnapshot && activeCandidates.Length > 0 && mappingProducts.Count > 0)
        {
            var unresolvedBrandCodes = neededBrandCodes
                .Where(code => !brandMappings.ContainsKey(code!))
                .Select(code => code!)
                .ToArray();
            var unresolvedCategoryCodes = activeCandidates
                .Where(item => ResolveApprovedCategory(item, approvedRules).CategoryId is null)
                .Select(item => item.EffectiveCategoryCode?.Trim())
                .Where(code => !string.IsNullOrWhiteSpace(code) && !categoryMappings.ContainsKey(code!))
                .Select(code => code!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var peerBarcodes = SelectPeerLookupBarcodes(
                mappingProducts,
                activeCandidates.Select(item => item.StockCode).ToHashSet(StringComparer.OrdinalIgnoreCase),
                unresolvedBrandCodes,
                unresolvedCategoryCodes,
                PeerSamplesPerCode,
                MaxTotalPeerLookups);

            if (peerBarcodes.Length > 0)
            {
                var peerProducts = await LookupStoreProductsByBarcodesAsync(
                    storeId,
                    peerBarcodes,
                    cancellationToken);
                if (peerProducts.Count > 0)
                {
                    mappingSourceProducts.AddRange(peerProducts);
                    brandMappings = InferMappings(
                        mappingSourceProducts, mappingMikroByBarcode,
                        item => item.BrandCode, item => item.BrandId,
                        approvedBrandMappings);
                    categoryMappings = InferMappings(
                        mappingSourceProducts, mappingMikroByBarcode,
                        item => item.EffectiveCategoryCode, item => item.CategoryId,
                        config.Catalog.CategoryMappings);
                }
            }
        }

        var rows = new List<TrendyolGoCatalogRow>();
        var validRowsToCreate = new List<TrendyolGoCatalogRow>();

        foreach (var product in mikroProducts)
        {
            var approvedCategory = ResolveApprovedCategory(product, approvedRules);
            long? approvedBrandId = approvedProductBrandOverrides.TryGetValue(product.StockCode, out var overrideBrandId)
                ? overrideBrandId
                : null;
            var row = BuildRow(
                product,
                existingBarcodes,
                duplicateBarcodes,
                brandMappings,
                categoryMappings,
                config.Catalog.DefaultBrandId,
                config.Catalog.DefaultCategoryId,
                existingStockCodes,
                approvedCategory.CategoryId,
                approvedCategory.Source,
                approvedBrandId);
            rows.Add(row);
            if (row.Status == "Ready")
            {
                validRowsToCreate.Add(row);
            }
        }

        if (validRowsToCreate.Count == 0)
        {
            var issues = rows
                .Where(r => r.Status != "Ready")
                .Select(r => $"{r.Barcode ?? r.StockCode} ({r.ProductName}): {r.Reason ?? r.Status}")
                .ToList();
            if (missingInMikro.Length > 0)
            {
                issues.Add($"Mikro'da bulunamayan barkodlar: {string.Join(", ", missingInMikro)}");
            }
            var errorMessage = issues.Count > 0
                ? $"Katalog olusturma kriterlerini karsilayan urun bulunamadi: {string.Join("; ", issues)}"
                : "Yeni ve katalog kurallarina uygun urun bulunamadi. Mevcut urunler yeniden olusturulmadi.";
            return new TrendyolGoCatalogAutoCreateResult(
                0,
                [],
                errorMessage);
        }

        var batchRequestIds = new List<string>();
        var batchSubmissions = new List<TrendyolGoCatalogBatchSubmission>();
        foreach (var batch in validRowsToCreate.Chunk(1000))
        {
            var payload = JsonSerializer.SerializeToElement(new
            {
                items = batch.Select(item => new
                {
                    barcode = item.Barcode,
                    vatRate = item.VatRate!.Value,
                    title = NormalizeTitle(item.ProductName),
                    stockCode = item.StockCode,
                    brandId = item.TrendyolBrandId!.Value,
                    categoryId = item.TrendyolCategoryId!.Value
                }).ToArray()
            });
            var response = await trendyol.CreateProductsAsync(payload, cancellationToken);
            var batchId = TrendyolGoBatchFollowUpProcessor.RequireBatchRequestId(
                response,
                "catalog create");
            batchRequestIds.Add(batchId);
            batchSubmissions.Add(new TrendyolGoCatalogBatchSubmission(
                batchId,
                batch.Select(item => item.Barcode!).ToArray()));
        }

        return new TrendyolGoCatalogAutoCreateResult(
            validRowsToCreate.Count,
            batchRequestIds,
            null,
            batchSubmissions);
    }

    private async Task<CatalogSnapshot> BuildSnapshotAsync(long storeId, CancellationToken cancellationToken)
    {
        var config = options.CurrentValue;
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var store = runtime.RequireStore(storeId);
        var priceStockSnapshot = RequireCatalogSnapshot(storeId);
        var mikroProducts = await ReadMikroCatalogAsync(
            store.WarehouseNo, runtime.PriceListNo, runtime.PaymentPlanNo, cancellationToken);
        var existingBarcodes = priceStockSnapshot.Products
            .Select(item => item.Barcode)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToHashSet(StringComparer.Ordinal);
        var existingStockCodes = BuildExistingStockCodeMap(priceStockSnapshot.Products);
        var mikroByBarcode = mikroProducts
            .Where(item => !string.IsNullOrWhiteSpace(item.Barcode))
            .GroupBy(item => item.Barcode!, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);

        var brandMappings = InferMappings(
            priceStockSnapshot.Products, mikroByBarcode,
            item => item.BrandCode, item => item.BrandId,
            await LoadBrandMappingsAsync(config.Catalog.BrandMappings, cancellationToken));
        var categoryMappings = InferMappings(
            priceStockSnapshot.Products, mikroByBarcode,
            item => item.EffectiveCategoryCode, item => item.CategoryId,
            config.Catalog.CategoryMappings);
        var approvedRules = await LoadApprovedCategoryRulesAsync(cancellationToken);
        var approvedProductBrandOverrides = await LoadProductBrandOverridesAsync(cancellationToken);
        var duplicateBarcodes = mikroProducts
            .Where(item => !string.IsNullOrWhiteSpace(item.Barcode))
            .GroupBy(item => item.Barcode!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);

        var rows = mikroProducts.Select(product =>
            {
                var approvedCategory = ResolveApprovedCategory(product, approvedRules);
                long? approvedBrandId = approvedProductBrandOverrides.TryGetValue(product.StockCode, out var overrideBrandId)
                    ? overrideBrandId
                    : null;
                return BuildRow(
                    product,
                    existingBarcodes,
                    duplicateBarcodes,
                    brandMappings,
                    categoryMappings,
                    config.Catalog.DefaultBrandId,
                    config.Catalog.DefaultCategoryId,
                    existingStockCodes,
                    approvedCategory.CategoryId,
                    approvedCategory.Source,
                    approvedBrandId);
            })
            .OrderBy(item => item.StockCode, StringComparer.Ordinal)
            .ToArray();
        var hashData = JsonSerializer.SerializeToUtf8Bytes(new { storeId, rows });
        return new CatalogSnapshot(
            storeId, store.WarehouseNo, store.StoreName,
            Convert.ToHexString(SHA256.HashData(hashData)), rows);
    }

    internal static TrendyolGoCatalogRow BuildRow(
        MikroCatalogProduct product,
        IReadOnlySet<string> existingBarcodes,
        IReadOnlySet<string> duplicateBarcodes,
        IReadOnlyDictionary<string, long> brandMappings,
        IReadOnlyDictionary<string, long> categoryMappings,
        long defaultBrandId = 0,
        long defaultCategoryId = 0,
        IReadOnlyDictionary<string, string>? existingStockCodes = null,
        long? approvedCategoryId = null,
        string? categoryMappingSource = null,
        long? approvedBrandId = null)
    {
        var barcode = string.IsNullOrWhiteSpace(product.Barcode) ? null : product.Barcode.Trim();
        _ = defaultBrandId;
        _ = defaultCategoryId;
        var brandId = approvedBrandId ?? ResolveMapping(product.BrandCode, brandMappings);
        var categoryId = approvedCategoryId
            ?? ResolveMapping(product.EffectiveCategoryCode, categoryMappings);
        categoryMappingSource ??= approvedCategoryId.HasValue
            ? "ApprovedRule"
            : ResolveMapping(product.EffectiveCategoryCode, categoryMappings).HasValue
                ? "ExistingCatalog"
                : null;
        string? reason = null;
        var status = "Ready";

        if (barcode is not null && existingBarcodes.Contains(barcode))
        {
            status = "Existing";
        }
        else if (existingStockCodes is not null &&
                 existingStockCodes.TryGetValue(product.StockCode, out var existingBarcode))
        {
            status = "ExistingStockCode";
            reason = $"Ayni stok kodu Trendyol Go katalogunda {existingBarcode} barkoduyla mevcut. " +
                     "Mikro ve Trendyol barkodlarini esitleyin; yeni urun olusturulmadi.";
        }
        else if (product.Blocked)
        {
            status = "Skipped";
            reason = "Urun Mikro'da pasif veya satisa kapali.";
        }
        else if (barcode is null)
        {
            status = "Skipped";
            reason = "Aktif urun barkodu yok.";
        }
        else if (barcode.Any(char.IsWhiteSpace) || barcode.Any(UnsupportedCharacters.Contains))
        {
            status = "Skipped";
            reason = "Barkod Trendyol'un kabul etmedigi karakterler iceriyor.";
        }
        else if (duplicateBarcodes.Contains(barcode))
        {
            status = "Skipped";
            reason = "Ayni Mikro barkodu birden fazla stok kartinda kullaniliyor.";
        }
        else if (product.VatRate is null || !AllowedVatRates.Contains(product.VatRate.Value))
        {
            status = "Skipped";
            reason = "Mikro perakende KDV orani Trendyol icin 0, 1, 10 veya 20 olmali.";
        }
        else if (product.Price is null or <= 0)
        {
            status = "Skipped";
            reason = "Secili depo icin Trendyol satis fiyati yok veya sifir.";
        }
        else if (string.IsNullOrWhiteSpace(NormalizeTitle(product.ProductName)))
        {
            status = "Skipped";
            reason = "Urun adi Trendyol kurallarina gore bos kaliyor.";
        }
        else if (brandId is null || categoryId is null)
        {
            status = "MappingRequired";
            reason = brandId is null && categoryId is null
                ? "Trendyol marka ve kategori eslemesi gerekli."
                : brandId is null
                    ? "Trendyol marka eslemesi gerekli."
                    : "Trendyol kategori eslemesi gerekli.";
        }

        return new TrendyolGoCatalogRow(
            product.StockCode, product.ProductName, barcode,
            product.BrandCode, brandId, product.CategoryCode, product.MainGroupCode, categoryId,
            categoryMappingSource, product.VatRate, product.Price, status, reason,
            product.BrandName, product.CategoryName);
    }

    internal static IReadOnlyDictionary<string, string> BuildExistingStockCodeMap(
        IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct> products) =>
        products
            .Where(item => !string.IsNullOrWhiteSpace(item.StockCode) &&
                           !string.IsNullOrWhiteSpace(item.Barcode))
            .GroupBy(item => item.StockCode!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(item => item.Barcode).Distinct(StringComparer.Ordinal).Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.First().Barcode,
                StringComparer.OrdinalIgnoreCase);

    internal static bool ShouldVerifyCatalogCandidatesLive(int candidateCount) =>
        candidateCount is > 0 and <= TargetedAutoCreateLookupLimit;

    internal static TrendyolGoCatalogRow[] SelectRows(
        IReadOnlyCollection<TrendyolGoCatalogRow> rows,
        bool sendAll,
        IReadOnlyCollection<string> barcodes)
    {
        if (sendAll)
        {
            return rows.Where(item => item.Status == "Ready").ToArray();
        }

        var selected = barcodes.Select(barcode =>
            rows.SingleOrDefault(item => string.Equals(item.Barcode, barcode, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Barcode {barcode} was not found in the catalog preview."))
            .ToArray();
        if (selected.Any(item => item.Status != "Ready"))
        {
            throw new ArgumentException("Only catalog rows with Ready status can be created.");
        }

        return selected;
    }

    private TrendyolGoPriceStockSnapshot RequireCatalogSnapshot(long storeId)
    {
        var snapshot = snapshotCoordinator.GetState(storeId).Snapshot;
        if (snapshot is not null)
        {
            return snapshot;
        }

        snapshotCoordinator.RequestRefresh(storeId);
        throw new InvalidOperationException(
            "Trendyol katalogu henuz hazir degil. Fiyat-stok onizlemesini yenileyip snapshot tamamlandiktan sonra tekrar deneyin.");
    }

    internal static Dictionary<string, long> InferMappings(
        IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct> trendyolProducts,
        IReadOnlyDictionary<string, MikroCatalogProduct> mikroByBarcode,
        Func<MikroCatalogProduct, string?> mikroCode,
        Func<TrendyolGoPriceStockWorkbench.TrendyolProduct, long?> trendyolId,
        IReadOnlyDictionary<string, long> configuredMappings)
    {
        var inferred = trendyolProducts
            .Where(item => mikroByBarcode.ContainsKey(item.Barcode))
            .Select(item => new { Code = mikroCode(mikroByBarcode[item.Barcode]), Id = trendyolId(item) })
            .Where(item => !string.IsNullOrWhiteSpace(item.Code) && item.Id is > 0)
            .GroupBy(item => item.Code!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => new { group.Key, Ids = group.Select(item => item.Id!.Value).Distinct().ToArray() })
            .Where(item => item.Ids.Length == 1)
            .ToDictionary(item => item.Key, item => item.Ids[0], StringComparer.OrdinalIgnoreCase);

        foreach (var mapping in configuredMappings.Where(item => item.Value > 0))
        {
            inferred[mapping.Key.Trim()] = mapping.Value;
        }

        return inferred;
    }

    internal static bool CanPotentiallyAutoCreate(
        MikroCatalogProduct product,
        IReadOnlySet<string> duplicateBarcodes)
    {
        var barcode = string.IsNullOrWhiteSpace(product.Barcode) ? null : product.Barcode.Trim();
        return !product.Blocked &&
               barcode is not null &&
               !barcode.Any(char.IsWhiteSpace) &&
               !barcode.Any(UnsupportedCharacters.Contains) &&
               !duplicateBarcodes.Contains(barcode) &&
               product.VatRate is not null &&
               AllowedVatRates.Contains(product.VatRate.Value) &&
               product.Price is > 0 &&
               !string.IsNullOrWhiteSpace(NormalizeTitle(product.ProductName));
    }

    internal static string[] SelectPeerLookupBarcodes(
        IReadOnlyCollection<MikroCatalogProduct> mappingProducts,
        IReadOnlySet<string> excludedStockCodes,
        IReadOnlyCollection<string> unresolvedBrandCodes,
        IReadOnlyCollection<string> unresolvedCategoryCodes,
        int samplesPerCode,
        int maxTotalLookups)
    {
        if (mappingProducts.Count == 0 ||
            (unresolvedBrandCodes.Count == 0 && unresolvedCategoryCodes.Count == 0) ||
            samplesPerCode <= 0 ||
            maxTotalLookups <= 0)
        {
            return [];
        }

        var selected = new List<string>(Math.Min(maxTotalLookups, 32));
        var selectedSet = new HashSet<string>(StringComparer.Ordinal);

        void CollectForCode(string code, Func<MikroCatalogProduct, string?> selector)
        {
            var takenForCode = 0;
            foreach (var product in mappingProducts)
            {
                if (selected.Count >= maxTotalLookups || takenForCode >= samplesPerCode)
                {
                    break;
                }

                if (excludedStockCodes.Contains(product.StockCode) ||
                    string.IsNullOrWhiteSpace(product.Barcode))
                {
                    continue;
                }

                var candidateCode = selector(product)?.Trim();
                if (!string.Equals(candidateCode, code, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var barcode = product.Barcode.Trim();
                if (barcode.Any(char.IsWhiteSpace) || barcode.Any(UnsupportedCharacters.Contains))
                {
                    continue;
                }

                if (selectedSet.Add(barcode))
                {
                    selected.Add(barcode);
                    takenForCode++;
                }
            }
        }

        foreach (var brandCode in unresolvedBrandCodes)
        {
            CollectForCode(brandCode, static product => product.BrandCode);
        }

        foreach (var categoryCode in unresolvedCategoryCodes)
        {
            CollectForCode(categoryCode, static product => product.EffectiveCategoryCode);
        }

        return selected.ToArray();
    }

    private async Task<IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct>> LookupStoreProductsByStockCodesAsync(
        long storeId,
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(TargetedLookupParallelism, TargetedLookupParallelism);
        var tasks = stockCodes.Select(async stockCode =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var response = await trendyol.ListProductsAsync(
                    new TrendyolGoProductListRequest(storeId, "ALL_PRODUCT", null, stockCode, null, null, [], 0, 50),
                    cancellationToken);
                return ReadProductsFromListResponse(response);
            }
            finally
            {
                gate.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results
            .SelectMany(items => items)
            .DistinctBy(item => item.Barcode, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task<IReadOnlyCollection<TrendyolGoPriceStockWorkbench.TrendyolProduct>> LookupStoreProductsByBarcodesAsync(
        long storeId,
        IReadOnlyCollection<string> barcodes,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(TargetedLookupParallelism, TargetedLookupParallelism);
        var tasks = barcodes.Select(async barcode =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var response = await trendyol.ListProductsAsync(
                    new TrendyolGoProductListRequest(storeId, "ALL_PRODUCT", barcode, null, null, null, [], 0, 10),
                    cancellationToken);
                return ReadProductsFromListResponse(response);
            }
            finally
            {
                gate.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        return results
            .SelectMany(items => items)
            .DistinctBy(item => item.Barcode, StringComparer.Ordinal)
            .ToArray();
    }

    private static TrendyolGoPriceStockWorkbench.TrendyolProduct[] ReadProductsFromListResponse(JsonElement response)
    {
        if (!response.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return content.EnumerateArray()
            .Select(TrendyolGoPriceStockWorkbench.ReadProduct)
            .Where(item => !string.IsNullOrWhiteSpace(item.Barcode))
            .ToArray();
    }

    internal async Task<ApprovedCategoryRules> LoadApprovedCategoryRulesAsync(
        CancellationToken cancellationToken)
    {
        if (!runtimeSettingsProvider.StorageEnabled)
            return new ApprovedCategoryRules(
                new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase),
                new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));
        var mappings = await authDbContext.TrendyolGoCategoryMappings
            .AsNoTracking()
            .Where(item => item.IsActive)
            .ToArrayAsync(cancellationToken);
        var overrides = await authDbContext.TrendyolGoProductCategoryOverrides
            .AsNoTracking()
            .Where(item => item.IsActive)
            .ToArrayAsync(cancellationToken);
        return new ApprovedCategoryRules(
            mappings.ToDictionary(item => item.MappingKey, item => item.CategoryId, StringComparer.OrdinalIgnoreCase),
            overrides.ToDictionary(item => item.StockCode, item => item.CategoryId, StringComparer.OrdinalIgnoreCase));
    }

    internal async Task<IReadOnlyDictionary<string, long>> LoadBrandMappingsAsync(
        IReadOnlyDictionary<string, long> configuredMappings,
        CancellationToken cancellationToken)
    {
        var merged = new Dictionary<string, long>(configuredMappings, StringComparer.OrdinalIgnoreCase);
        if (!runtimeSettingsProvider.StorageEnabled) return merged;
        var databaseMappings = await authDbContext.TrendyolGoBrandMappings
            .AsNoTracking()
            .Where(item => item.IsActive)
            .Select(item => new { item.MikroBrandCode, item.TrendyolBrandId })
            .ToArrayAsync(cancellationToken);
        foreach (var mapping in databaseMappings)
        {
            merged[mapping.MikroBrandCode] = mapping.TrendyolBrandId;
        }

        return merged;
    }

    internal async Task<IReadOnlyDictionary<string, long>> LoadProductBrandOverridesAsync(
        CancellationToken cancellationToken)
    {
        if (!runtimeSettingsProvider.StorageEnabled)
            return new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var overrides = await authDbContext.TrendyolGoProductBrandOverrides
            .AsNoTracking()
            .Where(item => item.IsActive)
            .Select(item => new { item.StockCode, item.TrendyolBrandId })
            .ToArrayAsync(cancellationToken);
        return overrides.ToDictionary(
            item => item.StockCode,
            item => item.TrendyolBrandId,
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyCollection<TrendyolGoBarcodeProductInfoDto>> LookupProductsByBarcodesAsync(
        IReadOnlyCollection<string> barcodes,
        CancellationToken cancellationToken)
    {
        var distinctRequested = barcodes
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (distinctRequested.Length > 2000)
        {
            throw new ArgumentException("Tek istekte en fazla 2000 barkod sorgulanabilir.", nameof(barcodes));
        }

        if (distinctRequested.Length == 0)
        {
            return [];
        }

        var expandedBarcodes = TrendyolGoBarcodeRule.ExpandLookupBarcodes(distinctRequested);
        var byBarcode = new Dictionary<string, TrendyolGoBarcodeProductInfoDto>(StringComparer.Ordinal);
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            foreach (var chunk in expandedBarcodes.Chunk(500))
            {
                await using var command = connection.CreateCommand();
                command.CommandType = CommandType.Text;
                command.CommandTimeout = 60;
                var parameterNames = new string[chunk.Length];
                for (var index = 0; index < chunk.Length; index++)
                {
                    var name = $"@b{index}";
                    parameterNames[index] = name;
                    AddParameter(command, name, chunk[index]);
                }

                command.CommandText = $"""
                    SELECT LTRIM(RTRIM(b.bar_kodu)) AS RawBarcode,
                           LTRIM(RTRIM(s.sto_kod)) AS StockCode,
                           COALESCE(LTRIM(RTRIM(s.sto_isim)), '') AS ProductName
                    FROM dbo.BARKOD_TANIMLARI AS b WITH (NOLOCK)
                    INNER JOIN dbo.STOKLAR AS s WITH (NOLOCK) ON s.sto_kod = b.bar_stokkodu
                    WHERE b.bar_kodu IN ({string.Join(", ", parameterNames)});
                    """;

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var rawBarcode = reader.GetString(0);
                    var stockCode = reader.GetString(1);
                    var productName = reader.GetString(2);
                    var formatted = TrendyolGoBarcodeRule.FormatBarcode(rawBarcode) ?? rawBarcode;
                    byBarcode.TryAdd(rawBarcode, new TrendyolGoBarcodeProductInfoDto(rawBarcode, stockCode, productName));
                    if (!string.Equals(formatted, rawBarcode, StringComparison.Ordinal))
                    {
                        byBarcode.TryAdd(formatted, new TrendyolGoBarcodeProductInfoDto(formatted, stockCode, productName));
                    }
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

        var results = new List<TrendyolGoBarcodeProductInfoDto>(distinctRequested.Length);
        foreach (var barcode in distinctRequested)
        {
            if (byBarcode.TryGetValue(barcode, out var found))
            {
                results.Add(found);
            }
        }

        return results;
    }

    public async Task<TrendyolGoMikroCatalogLookupsDto> ListMikroCatalogLookupsAsync(
        CancellationToken cancellationToken)
    {
        var brands = new List<TrendyolGoMikroLookupItemDto>();
        var categories = new List<TrendyolGoMikroLookupItemDto>();
        var mainGroups = new List<TrendyolGoMikroLookupItemDto>();

        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 60;
            command.CommandText = """
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT LTRIM(RTRIM(b.mrk_kod)) AS Code,
                       COALESCE(NULLIF(LTRIM(RTRIM(b.mrk_ismi)), ''), LTRIM(RTRIM(b.mrk_kod))) AS Name,
                       COUNT(s.sto_kod) AS ProductCount
                FROM dbo.STOK_MARKALARI AS b WITH (NOLOCK)
                LEFT JOIN dbo.STOKLAR AS s WITH (NOLOCK)
                  ON s.sto_marka_kodu = b.mrk_kod
                 AND COALESCE(s.sto_iptal, 0) = 0
                 AND COALESCE(s.sto_pasif_fl, 0) = 0
                 AND COALESCE(s.sto_webe_gonderilecek_fl, 0) = 1
                WHERE NULLIF(LTRIM(RTRIM(b.mrk_kod)), '') IS NOT NULL
                GROUP BY LTRIM(RTRIM(b.mrk_kod)),
                         COALESCE(NULLIF(LTRIM(RTRIM(b.mrk_ismi)), ''), LTRIM(RTRIM(b.mrk_kod)))
                ORDER BY COUNT(s.sto_kod) DESC, Name ASC;

                SELECT LTRIM(RTRIM(c.ktg_kod)) AS Code,
                       COALESCE(NULLIF(LTRIM(RTRIM(c.ktg_isim)), ''), LTRIM(RTRIM(c.ktg_kod))) AS Name,
                       COUNT(s.sto_kod) AS ProductCount
                FROM dbo.STOK_KATEGORILERI AS c WITH (NOLOCK)
                LEFT JOIN dbo.STOKLAR AS s WITH (NOLOCK)
                  ON s.sto_kategori_kodu = c.ktg_kod
                 AND COALESCE(s.sto_iptal, 0) = 0
                 AND COALESCE(s.sto_pasif_fl, 0) = 0
                 AND COALESCE(s.sto_webe_gonderilecek_fl, 0) = 1
                WHERE NULLIF(LTRIM(RTRIM(c.ktg_kod)), '') IS NOT NULL
                GROUP BY LTRIM(RTRIM(c.ktg_kod)),
                         COALESCE(NULLIF(LTRIM(RTRIM(c.ktg_isim)), ''), LTRIM(RTRIM(c.ktg_kod)))
                ORDER BY COUNT(s.sto_kod) DESC, Name ASC;

                SELECT LTRIM(RTRIM(s.sto_anagrup_kod)) AS Code,
                       LTRIM(RTRIM(s.sto_anagrup_kod)) AS Name,
                       COUNT(*) AS ProductCount
                FROM dbo.STOKLAR AS s WITH (NOLOCK)
                WHERE COALESCE(s.sto_iptal, 0) = 0
                  AND COALESCE(s.sto_pasif_fl, 0) = 0
                  AND COALESCE(s.sto_webe_gonderilecek_fl, 0) = 1
                  AND NULLIF(LTRIM(RTRIM(s.sto_anagrup_kod)), '') IS NOT NULL
                GROUP BY LTRIM(RTRIM(s.sto_anagrup_kod))
                ORDER BY COUNT(*) DESC, Code ASC;
                """;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                brands.Add(new TrendyolGoMikroLookupItemDto(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2)));
            }

            if (await reader.NextResultAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    categories.Add(new TrendyolGoMikroLookupItemDto(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetInt32(2)));
                }
            }

            if (await reader.NextResultAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    mainGroups.Add(new TrendyolGoMikroLookupItemDto(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetInt32(2)));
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

        return new TrendyolGoMikroCatalogLookupsDto(brands, categories, mainGroups);
    }

    public async Task<IReadOnlyCollection<TrendyolGoMikroProductInfoDto>> SearchMikroProductsAsync(
        string? search,
        int take,
        CancellationToken cancellationToken)
    {
        var safeTake = Math.Clamp(take, 1, 100);
        var trimmed = search?.Trim() ?? string.Empty;
        var results = new List<TrendyolGoMikroProductInfoDto>(safeTake);

        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 30;
            var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("b.bar_kodu");
            command.CommandText = $"""
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT TOP (@take)
                       LTRIM(RTRIM(s.sto_kod)) AS StockCode,
                       COALESCE(LTRIM(RTRIM(s.sto_isim)), '') AS ProductName,
                       bc.Barcode,
                       NULLIF(LTRIM(RTRIM(s.sto_marka_kodu)), '') AS BrandCode,
                       NULLIF(LTRIM(RTRIM(m.mrk_ismi)), '') AS BrandName,
                       NULLIF(LTRIM(RTRIM(s.sto_kategori_kodu)), '') AS CategoryCode,
                       NULLIF(LTRIM(RTRIM(k.ktg_isim)), '') AS CategoryName
                FROM dbo.STOKLAR AS s WITH (NOLOCK)
                LEFT JOIN dbo.STOK_MARKALARI AS m WITH (NOLOCK) ON m.mrk_kod = s.sto_marka_kodu
                LEFT JOIN dbo.STOK_KATEGORILERI AS k WITH (NOLOCK) ON k.ktg_kod = s.sto_kategori_kodu
                OUTER APPLY (
                    SELECT TOP (1) {barcodeExpression} AS Barcode
                    FROM dbo.BARKOD_TANIMLARI AS b WITH (NOLOCK)
                    WHERE b.bar_stokkodu = s.sto_kod
                      AND COALESCE(b.bar_iptal, 0) = 0
                      AND NULLIF(LTRIM(RTRIM(b.bar_kodu)), '') IS NOT NULL
                    ORDER BY b.bar_create_date DESC, b.bar_kodu ASC
                ) AS bc
                WHERE COALESCE(s.sto_iptal, 0) = 0
                  AND COALESCE(s.sto_pasif_fl, 0) = 0
                  AND (
                      @term = ''
                      OR s.sto_kod LIKE @likeTerm
                      OR s.sto_isim LIKE @likeTerm
                      OR EXISTS (
                          SELECT 1
                          FROM dbo.BARKOD_TANIMLARI AS bx WITH (NOLOCK)
                          WHERE bx.bar_stokkodu = s.sto_kod
                            AND COALESCE(bx.bar_iptal, 0) = 0
                            AND bx.bar_kodu LIKE @likeTerm
                      )
                  )
                ORDER BY COALESCE(s.sto_webe_gonderilecek_fl, 0) DESC,
                         CASE WHEN s.sto_kod = @term THEN 0 ELSE 1 END,
                         s.sto_isim ASC;
                """;
            AddParameter(command, "@take", safeTake);
            AddParameter(command, "@term", trimmed);
            AddParameter(command, "@likeTerm", $"%{trimmed}%");

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                results.Add(new TrendyolGoMikroProductInfoDto(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return results;
    }

    public async Task<IReadOnlyCollection<TrendyolGoMikroProductInfoDto>> LookupProductsByStockCodesAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        var distinctCodes = stockCodes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (distinctCodes.Length > 2000)
        {
            throw new ArgumentException("Tek istekte en fazla 2000 stok kodu sorgulanabilir.", nameof(stockCodes));
        }

        if (distinctCodes.Length == 0)
        {
            return [];
        }

        var results = new List<TrendyolGoMikroProductInfoDto>(distinctCodes.Length);
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("b.bar_kodu");
            foreach (var chunk in distinctCodes.Chunk(500))
            {
                await using var command = connection.CreateCommand();
                command.CommandType = CommandType.Text;
                command.CommandTimeout = 60;
                var parameterNames = new string[chunk.Length];
                for (var index = 0; index < chunk.Length; index++)
                {
                    var name = $"@s{index}";
                    parameterNames[index] = name;
                    AddParameter(command, name, chunk[index]);
                }

                command.CommandText = $"""
                    SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                    SELECT LTRIM(RTRIM(s.sto_kod)) AS StockCode,
                           COALESCE(LTRIM(RTRIM(s.sto_isim)), '') AS ProductName,
                           bc.Barcode,
                           NULLIF(LTRIM(RTRIM(s.sto_marka_kodu)), '') AS BrandCode,
                           NULLIF(LTRIM(RTRIM(m.mrk_ismi)), '') AS BrandName,
                           NULLIF(LTRIM(RTRIM(s.sto_kategori_kodu)), '') AS CategoryCode,
                           NULLIF(LTRIM(RTRIM(k.ktg_isim)), '') AS CategoryName
                    FROM dbo.STOKLAR AS s WITH (NOLOCK)
                    LEFT JOIN dbo.STOK_MARKALARI AS m WITH (NOLOCK) ON m.mrk_kod = s.sto_marka_kodu
                    LEFT JOIN dbo.STOK_KATEGORILERI AS k WITH (NOLOCK) ON k.ktg_kod = s.sto_kategori_kodu
                    OUTER APPLY (
                        SELECT TOP (1) {barcodeExpression} AS Barcode
                        FROM dbo.BARKOD_TANIMLARI AS b WITH (NOLOCK)
                        WHERE b.bar_stokkodu = s.sto_kod
                          AND COALESCE(b.bar_iptal, 0) = 0
                          AND NULLIF(LTRIM(RTRIM(b.bar_kodu)), '') IS NOT NULL
                        ORDER BY b.bar_create_date DESC, b.bar_kodu ASC
                    ) AS bc
                    WHERE s.sto_kod IN ({string.Join(", ", parameterNames)});
                    """;

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    results.Add(new TrendyolGoMikroProductInfoDto(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6)));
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

        return results;
    }

    internal static ApprovedCategoryResolution ResolveApprovedCategory(
        MikroCatalogProduct product,
        ApprovedCategoryRules rules)
    {
        if (rules.ProductOverrides.TryGetValue(product.StockCode, out var productCategoryId))
        {
            return new ApprovedCategoryResolution(productCategoryId, "ProductOverride");
        }

        if (!string.IsNullOrWhiteSpace(product.CategoryCode))
        {
            var exactKey = TrendyolGoCategoryMapping.BuildKey(product.CategoryCode, product.MainGroupCode);
            if (rules.CategoryMappings.TryGetValue(exactKey, out var exactCategoryId))
            {
                return new ApprovedCategoryResolution(exactCategoryId, "CategoryAndMainGroupRule");
            }

            var categoryKey = TrendyolGoCategoryMapping.BuildKey(product.CategoryCode, null);
            if (rules.CategoryMappings.TryGetValue(categoryKey, out var categoryId))
            {
                return new ApprovedCategoryResolution(categoryId, "CategoryRule");
            }
        }

        return new ApprovedCategoryResolution(null, null);
    }

    private async Task<MikroCatalogProduct[]> ReadMikroCatalogAsync(
        int warehouseNo, int priceListNo, int paymentPlanNo,
        CancellationToken cancellationToken)
    {
        var result = new List<MikroCatalogProduct>();
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 300;
            var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("barcode.Barcode");
            var rankedBarcodesCte = TrendyolGoBarcodeRule.SqlRankedBarcodesCte();
            command.CommandText = $"""
                WITH {rankedBarcodesCte}
                SELECT stock.sto_kod AS StockCode,
                       COALESCE(stock.sto_isim, '') AS ProductName,
                       {barcodeExpression} AS Barcode,
                       NULLIF(LTRIM(RTRIM(stock.sto_marka_kodu)), '') AS BrandCode,
                       NULLIF(LTRIM(RTRIM(brand.mrk_ismi)), '') AS BrandName,
                       NULLIF(LTRIM(RTRIM(stock.sto_kategori_kodu)), '') AS CategoryCode,
                       NULLIF(LTRIM(RTRIM(category.ktg_isim)), '') AS CategoryName,
                       NULLIF(LTRIM(RTRIM(stock.sto_anagrup_kod)), '') AS MainGroupCode,
                       CAST(tax.Rate AS decimal(9, 2)) AS VatRate,
                       price.Price,
                       CASE WHEN COALESCE(stock.sto_iptal, 0) = 1
                                  OR COALESCE(stock.sto_pasif_fl, 0) = 1
                                  OR COALESCE(stock.sto_satis_dursun, 0) <> 0
                                  OR COALESCE(detail.sdp_Pasif_fl, 0) = 1
                                  OR COALESCE(detail.sdp_satisdursun, 0) <> 0
                                  OR COALESCE(stock.sto_webe_gonderilecek_fl, 0) = 0
                            THEN 1 ELSE 0 END AS Blocked
                FROM dbo.STOKLAR AS stock
                LEFT JOIN RankedBarcodes AS barcode
                  ON barcode.StockCode = stock.sto_kod AND barcode.RowNo = 1
                LEFT JOIN dbo.STOK_MARKALARI AS brand WITH (NOLOCK)
                  ON brand.mrk_kod = stock.sto_marka_kodu
                LEFT JOIN dbo.STOK_KATEGORILERI AS category WITH (NOLOCK)
                  ON category.ktg_kod = stock.sto_kategori_kodu
                LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail
                  ON detail.sdp_depo_kod = stock.sto_kod AND detail.sdp_depo_no = @warehouseNo
                LEFT JOIN dbo.fn_hs_vergi_oran_listesi() AS tax
                  ON tax.DepartmentNo = COALESCE(stock.sto_perakende_vergi, 0)
                OUTER APPLY
                (
                    SELECT TOP (1) priceRow.sfiyat_fiyati AS Price
                    FROM dbo.STOK_SATIS_FIYAT_LISTELERI AS priceRow
                    WHERE priceRow.sfiyat_stokkod = stock.sto_kod
                      AND priceRow.sfiyat_deposirano = @warehouseNo
                      AND priceRow.sfiyat_listesirano = @priceListNo
                      AND priceRow.sfiyat_odemeplan = @paymentPlanNo
                      AND priceRow.sfiyat_birim_pntr = COALESCE(barcode.UnitPointer, 1)
                      AND COALESCE(priceRow.sfiyat_iptal, 0) = 0
                    ORDER BY COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date) DESC
                ) AS price
                WHERE NULLIF(LTRIM(RTRIM(stock.sto_kod)), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(stock.sto_isim)), '') IS NOT NULL
                  AND COALESCE(stock.sto_webe_gonderilecek_fl, 0) = 1
                ORDER BY stock.sto_kod;
                """;
            AddParameter(command, "@warehouseNo", warehouseNo);
            AddParameter(command, "@priceListNo", priceListNo);
            AddParameter(command, "@paymentPlanNo", paymentPlanNo);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var vatRate = reader["VatRate"] is DBNull
                    ? null
                    : (int?)decimal.ToInt32(Convert.ToDecimal(reader["VatRate"], CultureInfo.InvariantCulture));
                result.Add(new MikroCatalogProduct(
                    Convert.ToString(reader["StockCode"], CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader["ProductName"], CultureInfo.InvariantCulture) ?? string.Empty,
                    reader["Barcode"] is DBNull ? null : Convert.ToString(reader["Barcode"], CultureInfo.InvariantCulture),
                    reader["BrandCode"] is DBNull ? null : Convert.ToString(reader["BrandCode"], CultureInfo.InvariantCulture),
                    reader["CategoryCode"] is DBNull ? null : Convert.ToString(reader["CategoryCode"], CultureInfo.InvariantCulture),
                    reader["MainGroupCode"] is DBNull ? null : Convert.ToString(reader["MainGroupCode"], CultureInfo.InvariantCulture),
                    vatRate,
                    reader["Price"] is DBNull ? null : Convert.ToDecimal(reader["Price"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader["Blocked"], CultureInfo.InvariantCulture) != 0,
                    reader["BrandName"] is DBNull ? null : Convert.ToString(reader["BrandName"], CultureInfo.InvariantCulture),
                    reader["CategoryName"] is DBNull ? null : Convert.ToString(reader["CategoryName"], CultureInfo.InvariantCulture)));
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return result.ToArray();
    }

    private async Task<IReadOnlyCollection<MikroCatalogProduct>> ReadMikroMappingProductsAsync(
        IReadOnlyCollection<string> brandCodes,
        IReadOnlyCollection<string> categoryCodes,
        CancellationToken cancellationToken)
    {
        if (brandCodes.Count == 0 && categoryCodes.Count == 0)
        {
            return [];
        }

        var result = new List<MikroCatalogProduct>();
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 30;
            var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("barcode.bar_kodu");
            command.CommandText = $"""
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT {barcodeExpression} AS Barcode,
                       stock.sto_kod AS StockCode,
                       COALESCE(stock.sto_isim, '') AS ProductName,
                       NULLIF(LTRIM(RTRIM(stock.sto_marka_kodu)), '') AS BrandCode,
                       NULLIF(LTRIM(RTRIM(stock.sto_kategori_kodu)), '') AS CategoryCode,
                       NULLIF(LTRIM(RTRIM(stock.sto_anagrup_kod)), '') AS MainGroupCode
                FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                INNER JOIN dbo.BARKOD_TANIMLARI AS barcode WITH (NOLOCK)
                  ON barcode.bar_stokkodu = stock.sto_kod
                WHERE COALESCE(barcode.bar_iptal, 0) = 0
                  AND COALESCE(stock.sto_iptal, 0) = 0
                  AND COALESCE(stock.sto_pasif_fl, 0) = 0
                  AND COALESCE(stock.sto_webe_gonderilecek_fl, 0) = 1
                  AND NULLIF(LTRIM(RTRIM(barcode.bar_kodu)), '') IS NOT NULL
                  AND (
                      stock.sto_marka_kodu IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@brandCodesJson))
                      OR stock.sto_kategori_kodu IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@categoryCodesJson))
                      OR stock.sto_anagrup_kod IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@categoryCodesJson))
                  );
                """;

            AddParameter(command, "@brandCodesJson", JsonSerializer.Serialize(brandCodes));
            AddParameter(command, "@categoryCodesJson", JsonSerializer.Serialize(categoryCodes));

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new MikroCatalogProduct(
                    Convert.ToString(reader["StockCode"], CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader["ProductName"], CultureInfo.InvariantCulture) ?? string.Empty,
                    reader["Barcode"] is DBNull ? null : Convert.ToString(reader["Barcode"], CultureInfo.InvariantCulture),
                    reader["BrandCode"] is DBNull ? null : Convert.ToString(reader["BrandCode"], CultureInfo.InvariantCulture),
                    reader["CategoryCode"] is DBNull ? null : Convert.ToString(reader["CategoryCode"], CultureInfo.InvariantCulture),
                    reader["MainGroupCode"] is DBNull ? null : Convert.ToString(reader["MainGroupCode"], CultureInfo.InvariantCulture),
                    null,
                    null,
                    false));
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

    private async Task<MikroCatalogProduct[]> ReadMikroCatalogByBarcodesAsync(
        int warehouseNo, int priceListNo, int paymentPlanNo,
        IReadOnlyCollection<string> barcodes,
        CancellationToken cancellationToken)
    {
        var result = new List<MikroCatalogProduct>();
        var connection = mikroDbContext.Database.GetDbConnection();
        var closeConnection = connection.State == ConnectionState.Closed;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandType = CommandType.Text;
            command.CommandTimeout = 120;
            var barcodeExpression = TrendyolGoBarcodeRule.SqlBarcodeExpression("barcode.Barcode");
            var lookupBarcodes = TrendyolGoBarcodeRule.ExpandLookupBarcodes(barcodes);
            var rankedBarcodesCte = TrendyolGoBarcodeRule.SqlRankedBarcodesCte(
                "LTRIM(RTRIM(barcode.bar_kodu)) IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@lookupBarcodesJson))");
            command.CommandText = $"""
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                WITH {rankedBarcodesCte}
                SELECT stock.sto_kod AS StockCode,
                       COALESCE(stock.sto_isim, '') AS ProductName,
                       {barcodeExpression} AS Barcode,
                       NULLIF(LTRIM(RTRIM(stock.sto_marka_kodu)), '') AS BrandCode,
                       NULLIF(LTRIM(RTRIM(brand.mrk_ismi)), '') AS BrandName,
                       NULLIF(LTRIM(RTRIM(stock.sto_kategori_kodu)), '') AS CategoryCode,
                       NULLIF(LTRIM(RTRIM(category.ktg_isim)), '') AS CategoryName,
                       NULLIF(LTRIM(RTRIM(stock.sto_anagrup_kod)), '') AS MainGroupCode,
                       CAST(tax.Rate AS decimal(9, 2)) AS VatRate,
                       price.Price,
                       CASE WHEN COALESCE(stock.sto_iptal, 0) = 1
                                  OR COALESCE(stock.sto_pasif_fl, 0) = 1
                                  OR COALESCE(stock.sto_satis_dursun, 0) <> 0
                                  OR COALESCE(detail.sdp_Pasif_fl, 0) = 1
                                  OR COALESCE(detail.sdp_satisdursun, 0) <> 0
                                  OR COALESCE(stock.sto_webe_gonderilecek_fl, 0) = 0
                            THEN 1 ELSE 0 END AS Blocked
                FROM dbo.STOKLAR AS stock WITH (NOLOCK)
                INNER JOIN RankedBarcodes AS barcode
                  ON barcode.StockCode = stock.sto_kod AND barcode.RowNo = 1
                LEFT JOIN dbo.STOK_MARKALARI AS brand WITH (NOLOCK)
                  ON brand.mrk_kod = stock.sto_marka_kodu
                LEFT JOIN dbo.STOK_KATEGORILERI AS category WITH (NOLOCK)
                  ON category.ktg_kod = stock.sto_kategori_kodu
                LEFT JOIN dbo.STOK_DEPO_DETAYLARI AS detail WITH (NOLOCK)
                  ON detail.sdp_depo_kod = stock.sto_kod AND detail.sdp_depo_no = @warehouseNo
                LEFT JOIN dbo.fn_hs_vergi_oran_listesi() AS tax
                  ON tax.DepartmentNo = COALESCE(stock.sto_perakende_vergi, 0)
                OUTER APPLY
                (
                    SELECT TOP (1) priceRow.sfiyat_fiyati AS Price
                    FROM dbo.STOK_SATIS_FIYAT_LISTELERI AS priceRow WITH (NOLOCK)
                    WHERE priceRow.sfiyat_stokkod = stock.sto_kod
                      AND priceRow.sfiyat_deposirano = @warehouseNo
                      AND priceRow.sfiyat_listesirano = @priceListNo
                      AND priceRow.sfiyat_odemeplan = @paymentPlanNo
                      AND priceRow.sfiyat_birim_pntr = COALESCE(barcode.UnitPointer, 1)
                      AND COALESCE(priceRow.sfiyat_iptal, 0) = 0
                    ORDER BY COALESCE(priceRow.sfiyat_lastup_date, priceRow.sfiyat_create_date) DESC
                ) AS price
                WHERE {barcodeExpression} IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(@barcodesJson));
                """;

            AddParameter(command, "@warehouseNo", warehouseNo);
            AddParameter(command, "@priceListNo", priceListNo);
            AddParameter(command, "@paymentPlanNo", paymentPlanNo);
            AddParameter(command, "@barcodesJson", JsonSerializer.Serialize(barcodes));
            AddParameter(command, "@lookupBarcodesJson", JsonSerializer.Serialize(lookupBarcodes));

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var vatRate = reader["VatRate"] is DBNull
                    ? null
                    : (int?)decimal.ToInt32(Convert.ToDecimal(reader["VatRate"], CultureInfo.InvariantCulture));
                result.Add(new MikroCatalogProduct(
                    Convert.ToString(reader["StockCode"], CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader["ProductName"], CultureInfo.InvariantCulture) ?? string.Empty,
                    reader["Barcode"] is DBNull ? null : Convert.ToString(reader["Barcode"], CultureInfo.InvariantCulture),
                    reader["BrandCode"] is DBNull ? null : Convert.ToString(reader["BrandCode"], CultureInfo.InvariantCulture),
                    reader["CategoryCode"] is DBNull ? null : Convert.ToString(reader["CategoryCode"], CultureInfo.InvariantCulture),
                    reader["MainGroupCode"] is DBNull ? null : Convert.ToString(reader["MainGroupCode"], CultureInfo.InvariantCulture),
                    vatRate,
                    reader["Price"] is DBNull ? null : Convert.ToDecimal(reader["Price"], CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader["Blocked"], CultureInfo.InvariantCulture) != 0,
                    reader["BrandName"] is DBNull ? null : Convert.ToString(reader["BrandName"], CultureInfo.InvariantCulture),
                    reader["CategoryName"] is DBNull ? null : Convert.ToString(reader["CategoryName"], CultureInfo.InvariantCulture)));
            }
        }
        finally
        {
            if (closeConnection)
            {
                await connection.CloseAsync();
            }
        }

        return result.ToArray();
    }

    private static IEnumerable<TrendyolGoCatalogRow> FilterRows(
        IReadOnlyCollection<TrendyolGoCatalogRow> rows, string view, string? search)
    {
        IEnumerable<TrendyolGoCatalogRow> filtered = view switch
        {
            "all" => rows,
            "issues" => rows.Where(item => item.Status is "MappingRequired" or "Skipped"),
            "existing" => rows.Where(item => item.Status == "Existing"),
            _ => rows.Where(item => item.Status == "Ready")
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filtered = filtered.Where(item =>
                item.StockCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                item.ProductName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (item.Barcode?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.MikroBrandCode?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.MikroBrandName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.MikroCategoryCode?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.MikroCategoryName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (item.Reason?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return filtered;
    }

    private static string NormalizeView(string view) => view.Trim().ToLowerInvariant() switch
    {
        "actionable" or "all" or "issues" or "existing" => view.Trim().ToLowerInvariant(),
        _ => throw new ArgumentException("view must be actionable, all, issues or existing.")
    };

    private static long? ResolveMapping(string? code, IReadOnlyDictionary<string, long> mappings) =>
        !string.IsNullOrWhiteSpace(code) && mappings.TryGetValue(code.Trim(), out var id) ? id : null;

    internal static string NormalizeTitle(string title)
    {
        var sanitized = new string(title.Select(character =>
            UnsupportedCharacters.Contains(character) ? ' ' : character).ToArray());
        sanitized = string.Join(' ', sanitized.Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return sanitized.Length <= 100 ? sanitized : sanitized[..100].TrimEnd();
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    internal sealed record MikroCatalogProduct(
        string StockCode, string ProductName, string? Barcode,
        string? BrandCode, string? CategoryCode, string? MainGroupCode,
        int? VatRate, decimal? Price, bool Blocked,
        string? BrandName = null, string? CategoryName = null)
    {
        public MikroCatalogProduct(
            string stockCode,
            string productName,
            string? barcode,
            string? brandCode,
            string? categoryCode,
            int? vatRate,
            decimal? price,
            bool blocked)
            : this(stockCode, productName, barcode, brandCode, categoryCode, null, vatRate, price, blocked)
        {
        }

        public string? EffectiveCategoryCode =>
            !string.IsNullOrWhiteSpace(CategoryCode) ? CategoryCode : MainGroupCode;
    }

    internal sealed record ApprovedCategoryRules(
        IReadOnlyDictionary<string, long> CategoryMappings,
        IReadOnlyDictionary<string, long> ProductOverrides);

    internal sealed record ApprovedCategoryResolution(long? CategoryId, string? Source);

    private sealed record CatalogSnapshot(
        long StoreId, int WarehouseNo, string StoreName, string PreviewHash,
        IReadOnlyCollection<TrendyolGoCatalogRow> Rows);
}
