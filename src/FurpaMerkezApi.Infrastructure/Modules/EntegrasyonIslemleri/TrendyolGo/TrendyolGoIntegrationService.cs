using System.Globalization;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed partial class TrendyolGoIntegrationService(
    TrendyolGoApiClient apiClient,
    IOptionsMonitor<TrendyolGoOptions> options,
    TrendyolGoRuntimeSettingsProvider runtimeSettingsProvider,
    AuthDbContext? history = null,
    IMemoryCache? cache = null,
    TrendyolGoPriceStockSnapshotCoordinator? snapshots = null)
    : ITrendyolGoIntegrationService
{
    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Created",
        "Picking",
        "Invoiced",
        "Shipped",
        "Cancelled",
        "Delivered",
        "Returned",
        "UnPacked",
        "UnSupplied"
    };

    public Task<TrendyolGoConnectionStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        var currentOptions = options.CurrentValue;
        return Task.FromResult(CreateStatus(
            currentOptions,
            reachable: null,
            upstreamStatusCode: null,
            currentOptions.Enabled ? "Yapılandırma hazır." : "Entegrasyon kapalı."));
    }

    public async Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> ListStoresAsync(
        CancellationToken cancellationToken)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        return runtime.Stores
            .Select(store => new TrendyolGoStoreMappingDto(
                store.StoreId,
                store.WarehouseNo,
                store.StoreName))
            .ToArray();
    }

    public async Task<TrendyolGoConnectionStatusDto> TestConnectionAsync(
        long storeId,
        CancellationToken cancellationToken)
    {
        if (storeId <= 0)
        {
            throw new ArgumentException("storeId must be greater than zero.", nameof(storeId));
        }

        var currentOptions = options.CurrentValue;
        var path = BuildOrdersPath(new TrendyolGoOrderListRequest(
            storeId,
            StartDate: null,
            EndDate: null,
            Page: 0,
            Size: 1,
            Statuses: [],
            SortDirection: "DESC"));
        var response = await apiClient.GetAsync(path, cancellationToken);

        return CreateStatus(
            currentOptions,
            response.IsSuccessStatusCode,
            response.StatusCode,
            response.IsSuccessStatusCode
                ? "Trendyol Go connection succeeded."
                : $"Trendyol Go returned HTTP {response.StatusCode}: {ReadErrorMessage(response.RawBody)}");
    }

    public async Task<JsonElement> ListOrdersAsync(
        TrendyolGoOrderListRequest request,
        CancellationToken cancellationToken)
    {
        ValidateOrderListRequest(request);
        var response = await apiClient.GetAsync(BuildOrdersPath(request), cancellationToken);
        return ReadRequiredJson(response, "Order list");
    }

    public async Task<JsonElement> GetOrderByNumberAsync(
        string orderNumber,
        CancellationToken cancellationToken)
    {
        orderNumber = RequireIdentifier(orderNumber, nameof(orderNumber));
        var supplierId = GetSupplierId();
        var response = await apiClient.GetAsync(
            $"/integrator/order/grocery/suppliers/{supplierId}/packages/order-number/{Uri.EscapeDataString(orderNumber)}",
            cancellationToken);
        return ReadRequiredJson(response, "Order detail");
    }

    public async Task<JsonElement?> AcceptOrderAsync(
        string packageId,
        CancellationToken cancellationToken)
    {
        packageId = RequireIdentifier(packageId, nameof(packageId));
        var supplierId = GetSupplierId();
        var response = await apiClient.PutAsync(
            $"/integrator/order/grocery/suppliers/{supplierId}/packages/{Uri.EscapeDataString(packageId)}/picked",
            payload: null,
            cancellationToken);
        return ReadOptionalJson(response, "Order acceptance");
    }

    public async Task<JsonElement> GetInvoiceAmountRangeAsync(
        string orderId,
        CancellationToken cancellationToken)
    {
        orderId = RequireIdentifier(orderId, nameof(orderId));
        var supplierId = GetSupplierId();
        var response = await apiClient.GetAsync(
            $"/integrator/order/grocery/suppliers/{supplierId}/orders/{Uri.EscapeDataString(orderId)}/invoice-amount",
            cancellationToken);
        return ReadRequiredJson(response, "Invoice amount range");
    }

    public async Task<JsonElement?> MarkOrderInvoicedAsync(
        string packageId,
        TrendyolGoInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        packageId = RequireIdentifier(packageId, nameof(packageId));

        if (request.BagCount is < 0 or > 10)
        {
            throw new ArgumentException("bagCount must be between 0 and 10.", nameof(request));
        }

        if (request.InvoiceAmount < 0 || request.InvoiceTaxAmount < 0)
        {
            throw new ArgumentException("Invoice amounts cannot be negative.", nameof(request));
        }

        var supplierId = GetSupplierId();
        var response = await apiClient.PutAsync(
            $"/integrator/order/grocery/suppliers/{supplierId}/packages/{Uri.EscapeDataString(packageId)}/invoiced",
            new
            {
                request.InvoiceAmount,
                request.BagCount,
                request.ReceiptLink,
                request.InvoiceTaxAmount
            },
            cancellationToken);
        return ReadOptionalJson(response, "Order invoiced notification");
    }

    public async Task<JsonElement> ListBrandsAsync(
        int page,
        int size,
        string? name,
        CancellationToken cancellationToken)
    {
        if (page < 0 || size is < 1 or > 200)
        {
            throw new ArgumentException("Brand page must be non-negative and size must be between 1 and 200.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return ReadRequiredJson(
                await apiClient.GetAsync($"/integrator/product/grocery/brands?page={page}&size={size}", cancellationToken),
                "Brand list");
        }

        var candidates = BuildBrandSearchCandidates(name);
        JsonElement lastResult = default;
        var hasLastResult = false;
        foreach (var candidate in candidates)
        {
            var path = $"/integrator/product/grocery/brands/by-name?name={Uri.EscapeDataString(candidate)}";
            var response = ReadRequiredJson(await apiClient.GetAsync(path, cancellationToken), "Brand list");
            lastResult = response;
            hasLastResult = true;
            if (HasBrandResults(response))
            {
                return response;
            }
        }

        return hasLastResult
            ? lastResult
            : JsonSerializer.SerializeToElement(Array.Empty<object>());
    }

    internal static IReadOnlyList<string> BuildBrandSearchCandidates(string rawName)
    {
        var trimmed = rawName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return [];
        }

        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? value)
        {
            var cleaned = value?.Trim();
            if (!string.IsNullOrWhiteSpace(cleaned) && seen.Add(cleaned))
            {
                candidates.Add(cleaned);
            }
        }

        // Trendyol Go's brands/by-name endpoint returns [] for Turkish diacritics (Ü, İ, Ö, Ç, Ş, Ğ, ı),
        // while matching the exact same brands once folded to ASCII (e.g. "ÜLKER" -> "ULKER", "KİRİ" -> "KIRI").
        var ascii = FoldTurkishToAscii(trimmed);
        AddCandidate(ascii);
        AddCandidate(trimmed);

        var rawParts = ascii
            .Split([' ', '-', '/', '.', '_', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var meaningfulTokens = rawParts
            .Where(token => token.Length >= 3)
            .ToArray();
        if (rawParts.Length > 1 && meaningfulTokens.Length > 0)
        {
            AddCandidate(meaningfulTokens[0]);
            if (meaningfulTokens.Length > 1)
            {
                AddCandidate($"{meaningfulTokens[0]} {meaningfulTokens[1]}");
            }
        }
        else if (rawParts.Length == 1 && meaningfulTokens.Length == 1 && meaningfulTokens[0].Length >= 8)
        {
            // Concatenated brand names in Mikro (e.g. "LAVACHEQUIRIT" -> "LAVACH" matches "La Vache Qui Rit")
            AddCandidate(meaningfulTokens[0][..6]);
        }

        return candidates;
    }

    private static string FoldTurkishToAscii(string value) =>
        value
            .Replace('Ç', 'C').Replace('ç', 'c')
            .Replace('Ğ', 'G').Replace('ğ', 'g')
            .Replace('İ', 'I').Replace('ı', 'i')
            .Replace('Ö', 'O').Replace('ö', 'o')
            .Replace('Ş', 'S').Replace('ş', 's')
            .Replace('Ü', 'U').Replace('ü', 'u');

    private static bool HasBrandResults(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            return element.GetArrayLength() > 0;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in new[] { "brands", "content", "items" })
            {
                if (element.TryGetProperty(property, out var list) &&
                    list.ValueKind == JsonValueKind.Array &&
                    list.GetArrayLength() > 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public async Task<JsonElement> ListCategoriesAsync(CancellationToken cancellationToken)
    {
        const int pageSize = 500;
        const int maxPages = 50;

        var firstPage = ReadRequiredJson(
            await apiClient.GetAsync($"/integrator/product/grocery/categories?page=0&size={pageSize}", cancellationToken),
            "Category list");
        if (!TryReadCategoryPage(firstPage, out var firstPageItems))
        {
            return firstPage;
        }

        var items = new List<JsonElement>();
        foreach (var item in firstPageItems)
        {
            items.Add(item.Clone());
        }

        var page = 1;
        var lastPageCount = firstPageItems.Count;
        var totalPages = ReadTotalPages(firstPage);
        var seenPages = new HashSet<string>(StringComparer.Ordinal) { firstPage.GetRawText() };
        while ((page < totalPages || (totalPages <= 0 && lastPageCount >= pageSize)) && page < maxPages)
        {
            var nextPage = ReadRequiredJson(
                await apiClient.GetAsync($"/integrator/product/grocery/categories?page={page}&size={pageSize}", cancellationToken),
                "Category list");
            if (!seenPages.Add(nextPage.GetRawText()) ||
                !TryReadCategoryPage(nextPage, out var nextPageItems))
            {
                break;
            }

            foreach (var item in nextPageItems)
            {
                items.Add(item.Clone());
            }

            lastPageCount = nextPageItems.Count;
            totalPages = Math.Max(totalPages, ReadTotalPages(nextPage));
            page++;
        }

        return JsonSerializer.SerializeToElement(items);
    }

    private static bool TryReadCategoryPage(JsonElement response, out IReadOnlyList<JsonElement> items)
    {
        if (response.ValueKind == JsonValueKind.Array)
        {
            items = response.EnumerateArray().ToArray();
            return true;
        }

        if (response.ValueKind == JsonValueKind.Object)
        {
            foreach (var propertyName in new[] { "content", "items", "categories" })
            {
                if (response.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Array)
                {
                    items = value.EnumerateArray().ToArray();
                    return true;
                }
            }
        }

        items = [];
        return false;
    }

    private static int ReadTotalPages(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        foreach (var propertyName in new[] { "totalPages", "pageCount" })
        {
            if (response.TryGetProperty(propertyName, out var value) &&
                value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out var totalPages))
            {
                return Math.Max(0, totalPages);
            }
        }

        return 0;
    }

    public async Task<JsonElement?> CreateProductsAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        ValidateItemsPayload(payload, 1000, "Product create");
        try
        {
            return ReadOptionalJson(
                await apiClient.PostAsync(ProductRootPath(), payload, cancellationToken),
                "Product create");
        }
        finally { snapshots?.InvalidateReviews(payload); }
    }

    public async Task<JsonElement?> UpdateProductsAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        ValidateItemsPayload(payload, 1000, "Product update");
        try
        {
            return ReadOptionalJson(
                await apiClient.PutAsync(ProductRootPath(), payload, cancellationToken),
                "Product update");
        }
        finally { snapshots?.InvalidateReviews(payload); }
    }

    public async Task<JsonElement?> UpdatePriceAndInventoryAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        await ValidatePriceAndInventoryPayloadAsync(payload, cancellationToken);
        try
        {
            return ReadOptionalJson(
                await apiClient.PostAsync($"{ProductRootPath()}/price-and-inventory", payload, cancellationToken),
                "Price and inventory update");
        }
        finally { snapshots?.InvalidateReviews(payload); }
    }

    public async Task<JsonElement> ListProductsAsync(
        TrendyolGoProductListRequest request,
        CancellationToken cancellationToken)
    {
        if (request.StoreId <= 0 || request.Page < 0 || request.Size is < 1 or > 100)
        {
            throw new ArgumentException("storeId must be positive, page non-negative and size between 1 and 100.");
        }

        var allowedListTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OUT_OF_STOCK", "REJECTED", "ON_SALE", "ALL_PRODUCT", "NOT_ON_SALE", "LOCKED"
        };
        if (!string.IsNullOrWhiteSpace(request.ListType) && !allowedListTypes.Contains(request.ListType))
        {
            throw new ArgumentException($"Unsupported product listType '{request.ListType}'.");
        }

        var query = new List<string>
        {
            $"page={request.Page}",
            $"size={request.Size}"
        };
        AddQuery(query, "listType", request.ListType);
        AddQuery(query, "barcode", request.Barcode);
        AddQuery(query, "stockCode", request.StockCode);
        AddQuery(query, "startDate", request.StartDate);
        AddQuery(query, "endDate", request.EndDate);
        query.AddRange(request.BrandIds.Select(id => $"brandIds={id.ToString(CultureInfo.InvariantCulture)}"));

        var response = await apiClient.GetAsync(
            $"/integrator/product/grocery/suppliers/{GetSupplierId()}/stores/{request.StoreId}/products?{string.Join('&', query)}",
            cancellationToken);
        return ReadRequiredJson(response, "Product list");
    }

    public async Task<JsonElement?> SetProductsSaleStatusAsync(
        bool enabled,
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        ValidateItemsPayload(payload, 1000, enabled ? "Product sale-on" : "Product sale-off");
        try
        {
            return ReadOptionalJson(
                await apiClient.PutAsync(
                    $"{ProductRootPath()}/{(enabled ? "sale-on" : "sale-off")}",
                    payload,
                    cancellationToken),
                enabled ? "Product sale-on" : "Product sale-off");
        }
        finally { snapshots?.InvalidateReviews(payload); }
    }

    public async Task<JsonElement?> UpdateProductAttributesAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        ValidateItemsPayload(payload, 1000, "Product attribute update");
        return ReadOptionalJson(
            await apiClient.PostAsync($"{ProductRootPath()}/seller-attributes", payload, cancellationToken),
            "Product attribute update");
    }

    public async Task<JsonElement> GetOrdersByPackageIdsAsync(
        IReadOnlyCollection<string> packageIds,
        CancellationToken cancellationToken)
    {
        if (packageIds.Count is < 1 or > 200)
        {
            throw new ArgumentException("At least one and at most 200 package IDs must be supplied.", nameof(packageIds));
        }

        var query = string.Join('&', packageIds.Select(id =>
            $"id={Uri.EscapeDataString(RequireIdentifier(id, nameof(packageIds)))}"));
        return ReadRequiredJson(
            await apiClient.GetAsync($"{OrderPackagesRootPath()}/ids?{query}", cancellationToken),
            "Order packages by IDs");
    }

    public Task<JsonElement?> MarkItemsUnsuppliedAsync(
        string packageId,
        JsonElement payload,
        CancellationToken cancellationToken) =>
        PutPackageOperationAsync(packageId, "items/unsupplied", payload, "Unsupplied item notification", cancellationToken);

    public Task<JsonElement?> MarkAlternativeItemsAsync(
        string packageId,
        JsonElement payload,
        CancellationToken cancellationToken) =>
        PutPackageOperationAsync(packageId, "mark-alternative", payload, "Alternative item notification", cancellationToken);

    public Task<JsonElement?> MarkManualShipmentAsync(
        string packageId,
        bool delivered,
        CancellationToken cancellationToken) =>
        PutPackageOperationAsync(
            packageId,
            delivered ? "manual-delivered" : "manual-shipped",
            payload: null,
            delivered ? "Manual delivery notification" : "Manual shipment notification",
            cancellationToken);

    public async Task<JsonElement?> SendInvoiceLinkAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        RequireObjectPayload(payload, "Invoice link");
        return ReadOptionalJson(
            await apiClient.PostAsync(
                $"/integrator/invoice/grocery/suppliers/{GetSupplierId()}/supplier-invoice-links/instant",
                payload,
                cancellationToken),
            "Invoice link");
    }

    public async Task<JsonElement> ListClaimsAsync(
        TrendyolGoClaimListRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Page < 0 || request.Size is < 1 or > 200)
        {
            throw new ArgumentException("Claim page must be non-negative and size must be between 1 and 200.");
        }

        var query = new List<string> { $"page={request.Page}", $"size={request.Size}" };
        AddQuery(query, "claimItemStatus", request.ClaimItemStatus);
        AddQuery(query, "startDate", request.StartDate);
        AddQuery(query, "endDate", request.EndDate);
        return ReadRequiredJson(
            await apiClient.GetAsync($"{ClaimRootPath()}?{string.Join('&', query)}", cancellationToken),
            "Claim list");
    }

    public Task<JsonElement?> AcceptClaimAsync(
        string claimId,
        JsonElement payload,
        CancellationToken cancellationToken) =>
        PutClaimOperationAsync(claimId, "accept", payload, "Claim acceptance", cancellationToken);

    public Task<JsonElement?> RejectClaimAsync(
        string claimId,
        JsonElement payload,
        CancellationToken cancellationToken) =>
        PutClaimOperationAsync(claimId, "reject", payload, "Claim rejection", cancellationToken);

    public async Task<JsonElement> GetObjectionableClaimItemsAsync(
        string claimId,
        CancellationToken cancellationToken)
    {
        claimId = RequireIdentifier(claimId, nameof(claimId));
        return ReadRequiredJson(
            await apiClient.GetAsync(
                $"{ClaimRootPath()}/{Uri.EscapeDataString(claimId)}/items/objectionable",
                cancellationToken),
            "Objectionable claim items");
    }

    public async Task<JsonElement?> CreateClaimObjectionAsync(
        string claimId,
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        claimId = RequireIdentifier(claimId, nameof(claimId));
        RequireObjectPayload(payload, "Claim objection");
        return ReadOptionalJson(
            await apiClient.PostAsync(
                $"{ClaimRootPath()}/{Uri.EscapeDataString(claimId)}/items/objections",
                payload,
                cancellationToken),
            "Claim objection");
    }

    private long GetSupplierId()
    {
        var supplierId = options.CurrentValue.SupplierId;

        if (supplierId <= 0)
        {
            throw new InvalidOperationException("TrendyolGo:SupplierId must be configured.");
        }

        return supplierId;
    }

    private string ProductRootPath() =>
        $"/integrator/product/grocery/suppliers/{GetSupplierId()}/products";

    private string OrderPackagesRootPath() =>
        $"/integrator/order/grocery/suppliers/{GetSupplierId()}/packages";

    private string ClaimRootPath() =>
        $"/integrator/claim/grocery/suppliers/{GetSupplierId()}/claims";

    private async Task<JsonElement?> PutPackageOperationAsync(
        string packageId,
        string operation,
        object? payload,
        string operationName,
        CancellationToken cancellationToken)
    {
        packageId = RequireIdentifier(packageId, nameof(packageId));
        if (payload is JsonElement element)
        {
            RequireObjectPayload(element, operationName);
        }

        return ReadOptionalJson(
            await apiClient.PutAsync(
                $"{OrderPackagesRootPath()}/{Uri.EscapeDataString(packageId)}/{operation}",
                payload,
                cancellationToken),
            operationName);
    }

    private async Task<JsonElement?> PutClaimOperationAsync(
        string claimId,
        string operation,
        JsonElement payload,
        string operationName,
        CancellationToken cancellationToken)
    {
        claimId = RequireIdentifier(claimId, nameof(claimId));
        RequireObjectPayload(payload, operationName);
        return ReadOptionalJson(
            await apiClient.PutAsync(
                $"{ClaimRootPath()}/{Uri.EscapeDataString(claimId)}/{operation}",
                payload,
                cancellationToken),
            operationName);
    }

    private static void ValidateItemsPayload(JsonElement payload, int maximumItemCount, string operationName)
    {
        RequireObjectPayload(payload, operationName);
        if (!payload.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException($"{operationName} payload must contain an items array.");
        }

        var itemCount = items.GetArrayLength();
        if (itemCount is < 1 || itemCount > maximumItemCount)
        {
            throw new ArgumentException(
                $"{operationName} payload must contain between 1 and {maximumItemCount} items.");
        }
    }

    private async Task ValidatePriceAndInventoryPayloadAsync(
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        ValidateItemsPayload(payload, 1000, "Price and inventory update");
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        var configured = runtime.Stores.Select(s => s.StoreId).ToHashSet();
        foreach (var item in payload.GetProperty("items").EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("barcode", out var barcode) ||
                barcode.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(barcode.GetString()))
            {
                throw new ArgumentException("Every price and inventory item must contain a barcode.");
            }

            ValidateNonNegativeNumber(item, "sellingPrice");
            ValidateNonNegativeNumber(item, "quantity");

            if (item.TryGetProperty("storeId", out var storeId) && storeId.ValueKind != JsonValueKind.Null)
            {
                if (!storeId.TryGetInt64(out var value) || value <= 0)
                {
                    throw new ArgumentException("storeId must be a positive integer when supplied.");
                }

                if (!configured.Contains(value))
                {
                    throw new ArgumentException($"storeId {value} is not configured for Trendyol Go.");
                }
            }
        }
    }

    private static void ValidateNonNegativeNumber(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number) || number < 0)
        {
            throw new ArgumentException($"{propertyName} must be a non-negative number when supplied.");
        }
    }

    private static void RequireObjectPayload(JsonElement payload, string operationName)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"{operationName} payload must be a JSON object.");
        }
    }

    private static void AddQuery(List<string> query, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            query.Add($"{name}={Uri.EscapeDataString(value.Trim())}");
        }
    }

    private static void AddQuery(List<string> query, string name, long? value)
    {
        if (value.HasValue)
        {
            query.Add($"{name}={value.Value.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private string BuildOrdersPath(TrendyolGoOrderListRequest request)
    {
        var query = new List<string>();
        if (request.StoreId.HasValue)
        {
            query.Add($"storeId={request.StoreId.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        query.Add($"page={request.Page.ToString(CultureInfo.InvariantCulture)}");
        query.Add($"size={request.Size.ToString(CultureInfo.InvariantCulture)}");
        query.Add($"sortDirection={Uri.EscapeDataString(request.SortDirection)}");

        if (request.StartDate.HasValue)
        {
            query.Add($"startDate={request.StartDate.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (request.EndDate.HasValue)
        {
            query.Add($"endDate={request.EndDate.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        query.AddRange(request.Statuses.Select(status => $"status={Uri.EscapeDataString(status)}"));
        return $"/integrator/order/grocery/suppliers/{GetSupplierId()}/packages?{string.Join('&', query)}";
    }

    private static void ValidateOrderListRequest(TrendyolGoOrderListRequest request)
    {
        if (request.StoreId is <= 0)
        {
            throw new ArgumentException("storeId must be greater than zero.", nameof(request));
        }

        if (request.Page < 0)
        {
            throw new ArgumentException("page cannot be negative.", nameof(request));
        }

        if (request.Size is < 1 or > 200)
        {
            throw new ArgumentException("size must be between 1 and 200.", nameof(request));
        }

        if (!request.SortDirection.Equals("ASC", StringComparison.OrdinalIgnoreCase) &&
            !request.SortDirection.Equals("DESC", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("sortDirection must be ASC or DESC.", nameof(request));
        }

        var invalidStatus = request.Statuses.FirstOrDefault(status => !AllowedStatuses.Contains(status));

        if (invalidStatus is not null)
        {
            throw new ArgumentException($"Unsupported Trendyol Go order status '{invalidStatus}'.", nameof(request));
        }
    }

    private static string RequireIdentifier(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{parameterName} is required.", parameterName);
        }

        return value.Trim();
    }

    private static JsonElement ReadRequiredJson(TrendyolGoApiResponse response, string operationName) =>
        ReadOptionalJson(response, operationName)
        ?? throw new HttpRequestException($"Trendyol Go {operationName} returned an empty response.");

    private static JsonElement? ReadOptionalJson(TrendyolGoApiResponse response, string operationName)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Trendyol Go {operationName} failed with HTTP {response.StatusCode}: {ReadErrorMessage(response.RawBody)}");
        }

        if (string.IsNullOrWhiteSpace(response.RawBody))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(response.RawBody);
            return document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException(
                $"Trendyol Go {operationName} returned invalid JSON.",
                exception);
        }
    }

    private static string ReadErrorMessage(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return "Empty response body.";
        }

        try
        {
            using var document = JsonDocument.Parse(rawBody);
            var root = document.RootElement;

            foreach (var propertyName in new[] { "message", "errorDescription", "error" })
            {
                if (root.TryGetProperty(propertyName, out var property) &&
                    property.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(property.GetString()))
                {
                    return property.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            // The upstream may return a plain-text gateway error.
        }

        return rawBody.Length <= 500 ? rawBody : rawBody[..500];
    }

    private static TrendyolGoConnectionStatusDto CreateStatus(
        TrendyolGoOptions currentOptions,
        bool? reachable,
        int? upstreamStatusCode,
        string message) =>
        new(
            currentOptions.Enabled,
            currentOptions.Environment,
            currentOptions.BaseUrl,
            currentOptions.SupplierId,
            currentOptions.IntegrationReferenceCode,
            HasCredentials(currentOptions),
            reachable,
            upstreamStatusCode,
            message,
            DateTime.UtcNow,
            currentOptions.ManagementStorageEnabled,
            currentOptions.IsDirect ? "Doğrudan aktarım etkin. Mağaza ayarları dosyadan okunur. Kalıcı kuyruk ve otomatik tekrar yoktur."
                : currentOptions.ManagementStorageEnabled ? null : TrendyolGoStorageMode.DisabledMessage,
            currentOptions.ExecutionMode);

    private static bool HasCredentials(TrendyolGoOptions currentOptions) =>
        !string.IsNullOrWhiteSpace(currentOptions.AuthorizationToken) ||
        (!string.IsNullOrWhiteSpace(currentOptions.ApiKey) &&
         !string.IsNullOrWhiteSpace(currentOptions.ApiSecret));
}
