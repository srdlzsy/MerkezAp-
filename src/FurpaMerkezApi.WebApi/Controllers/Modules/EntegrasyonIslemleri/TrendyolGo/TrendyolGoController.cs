using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.EntegrasyonIslemleri.TrendyolGo;

[ApiController]
[Route("api/entegrasyon-islemleri/trendyol-go")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class TrendyolGoController(
    ITrendyolGoIntegrationService service,
    ITrendyolGoPriceStockWorkbench priceStockWorkbench,
    ITrendyolGoCatalogWorkbench catalogWorkbench,
    ITrendyolGoBatchWorkflowQueries batchWorkflowQueries,
    ITrendyolGoAdministrationService administrationService)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "entegrasyon-islemleri";
    private const string ModuleName = "EntegrasyonIslemleri";
    private const string MenuCode = "trendyol-go";
    private const string MenuName = "TrendyolGo";
    private const string PagePolicy = "entegrasyon-islemleri.trendyol-go.page";
    private const string OrdersViewPolicy = "entegrasyon-islemleri.trendyol-go.orders-view";
    private const string OrdersManagePolicy = "entegrasyon-islemleri.trendyol-go.orders-manage";
    private const string ClaimsViewPolicy = "entegrasyon-islemleri.trendyol-go.claims-view";
    private const string ClaimsManagePolicy = "entegrasyon-islemleri.trendyol-go.claims-manage";
    private const string PriceStockViewPolicy = "entegrasyon-islemleri.trendyol-go.price-stock-view";
    private const string PriceStockManagePolicy = "entegrasyon-islemleri.trendyol-go.price-stock-manage";
    private const string StoreProductsViewPolicy = "entegrasyon-islemleri.trendyol-go.store-products-view";
    private const string StoreProductsManagePolicy = "entegrasyon-islemleri.trendyol-go.store-products-manage";
    private const string CatalogViewPolicy = "entegrasyon-islemleri.trendyol-go.catalog-view";
    private const string CatalogManagePolicy = "entegrasyon-islemleri.trendyol-go.catalog-manage";
    private const string WorkflowsViewPolicy = "entegrasyon-islemleri.trendyol-go.workflows-view";
    private const string WorkflowsManagePolicy = "entegrasyon-islemleri.trendyol-go.workflows-manage";
    private const string ManagementViewPolicy = "entegrasyon-islemleri.trendyol-go.management-view";
    private const string ManagementManagePolicy = "entegrasyon-islemleri.trendyol-go.management-manage";
    private const string AdvancedViewPolicy = "entegrasyon-islemleri.trendyol-go.advanced-view";
    private const string AdvancedManagePolicy = "entegrasyon-islemleri.trendyol-go.advanced-manage";
    private const string AllWarehousesPolicy = "entegrasyon-islemleri.trendyol-go.all-warehouses";

    [HttpGet]
    [HttpGet("status")]
    [Authorize(Policy = PagePolicy)]
    [ProducesResponseType(typeof(TrendyolGoConnectionStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoConnectionStatusDto>> GetStatus(
        CancellationToken cancellationToken) =>
        Ok(await service.GetStatusAsync(cancellationToken));

    [HttpGet("stores")]
    [Authorize(Policy = PagePolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoStoreMappingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoStoreMappingDto>>> ListStores(
        CancellationToken cancellationToken) =>
        Ok(await GetAccessibleStoresAsync(cancellationToken));

    [HttpGet("bulk-dispatch-stores")]
    [Authorize(Policy = PagePolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoStoreMappingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoStoreMappingDto>>> ListBulkDispatchStores(
        [FromServices] ITrendyolGoBulkDispatchStores bulkStores, CancellationToken cancellationToken)
    {
        var stores = await bulkStores.ListAsync(cancellationToken);
        if (User.CanAccessAllWarehouses(AllWarehousesPolicy)) return Ok(stores);

        var warehouseNo = User.GetRequiredWarehouseNo();
        return Ok(stores.Where(store => store.WarehouseNo == warehouseNo).ToArray());
    }

    [HttpPost("branch-connection-checks")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoBranchConnectionResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoBranchConnectionResult>>> CheckBranchConnections(
        [FromBody] TrendyolGoBranchConnectionRequest request,
        [FromServices] ITrendyolGoBranchConnectionCheck checks, CancellationToken cancellationToken) =>
        Ok(await checks.CheckAsync(request, cancellationToken));

    [HttpGet("management")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoAdministrationOverview), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoAdministrationOverview>> GetManagementOverview(
        [FromQuery, MaxLength(100)] string? categorySearch = null,
        CancellationToken cancellationToken = default) =>
        Ok(await administrationService.GetOverviewAsync(categorySearch, cancellationToken));

    [HttpPut("management/settings")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoRuntimeSettingsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoRuntimeSettingsDto>> UpdateManagementSettings(
        [FromBody] TrendyolGoRuntimeSettingsHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpdateRuntimeSettingsAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpPut("management/stores")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoStoreSettingDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoStoreSettingDto>> UpsertManagementStore(
        [FromBody] TrendyolGoStoreSettingHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpsertStoreAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpDelete("management/stores/{storeId:long}")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteManagementStore(long storeId, CancellationToken cancellationToken)
    {
        await administrationService.DeleteStoreAsync(storeId, CurrentActor(), cancellationToken);
        return NoContent();
    }

    [HttpPost("management/categories/refresh")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoCategorySyncResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoCategorySyncResult>> RefreshManagementCategories(
        CancellationToken cancellationToken) =>
        Ok(await administrationService.RefreshCategoriesAsync(cancellationToken));

    [HttpPut("management/category-mappings")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoCategoryMappingDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoCategoryMappingDto>> UpsertCategoryMapping(
        [FromBody] TrendyolGoCategoryMappingHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpsertCategoryMappingAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpDelete("management/category-mappings/{id:guid}")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteCategoryMapping(Guid id, CancellationToken cancellationToken)
    {
        await administrationService.DeleteCategoryMappingAsync(id, CurrentActor(), cancellationToken);
        return NoContent();
    }

    [HttpPut("management/brand-mappings")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoBrandMappingDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoBrandMappingDto>> UpsertBrandMapping(
        [FromBody] TrendyolGoBrandMappingHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpsertBrandMappingAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpDelete("management/brand-mappings/{id:guid}")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteBrandMapping(Guid id, CancellationToken cancellationToken)
    {
        await administrationService.DeleteBrandMappingAsync(id, CurrentActor(), cancellationToken);
        return NoContent();
    }

    [HttpPut("management/product-overrides")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoProductCategoryOverrideDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoProductCategoryOverrideDto>> UpsertProductOverride(
        [FromBody] TrendyolGoProductCategoryOverrideHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpsertProductOverrideAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpPut("management/product-overrides/bulk")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoProductCategoryOverrideDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoProductCategoryOverrideDto>>> UpsertProductOverrides(
        [FromBody] TrendyolGoProductCategoryOverridesHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpsertProductOverridesAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpDelete("management/product-overrides/{id:guid}")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteProductOverride(Guid id, CancellationToken cancellationToken)
    {
        await administrationService.DeleteProductOverrideAsync(id, CurrentActor(), cancellationToken);
        return NoContent();
    }

    [HttpPut("management/product-brand-overrides/bulk")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoProductBrandOverrideDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoProductBrandOverrideDto>>> UpsertProductBrandOverrides(
        [FromBody] TrendyolGoProductBrandOverridesHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.UpsertProductBrandOverridesAsync(
            request.ToApplicationRequest(), CurrentActor(), cancellationToken));

    [HttpDelete("management/product-brand-overrides/{id:guid}")]
    [Authorize(Policy = ManagementManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteProductBrandOverride(Guid id, CancellationToken cancellationToken)
    {
        await administrationService.DeleteProductBrandOverrideAsync(id, CurrentActor(), cancellationToken);
        return NoContent();
    }

    [HttpPost("management/products/lookup-by-barcodes")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoBarcodeProductInfoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoBarcodeProductInfoDto>>> LookupProductsByBarcodes(
        [FromBody] TrendyolGoBarcodeLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await catalogWorkbench.LookupProductsByBarcodesAsync(request.Barcodes, cancellationToken));

    [HttpGet("management/mikro-catalog-lookups")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoMikroCatalogLookupsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoMikroCatalogLookupsDto>> GetMikroCatalogLookups(
        CancellationToken cancellationToken) =>
        Ok(await catalogWorkbench.ListMikroCatalogLookupsAsync(cancellationToken));

    [HttpGet("management/mikro-products")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoMikroProductInfoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoMikroProductInfoDto>>> SearchMikroProducts(
        [FromQuery, MaxLength(120)] string? search = null,
        [FromQuery, Range(1, 100)] int take = 30,
        CancellationToken cancellationToken = default) =>
        Ok(await catalogWorkbench.SearchMikroProductsAsync(search, take, cancellationToken));

    [HttpPost("management/products/lookup-by-stock-codes")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoMikroProductInfoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoMikroProductInfoDto>>> LookupProductsByStockCodes(
        [FromBody] TrendyolGoStockCodeLookupHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await catalogWorkbench.LookupProductsByStockCodesAsync(request.StockCodes, cancellationToken));

    [HttpPost("workflow-issues/review")]
    [Authorize(Policy = WorkflowsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [Authorize(Policy = PriceStockViewPolicy)]
    [Authorize(Policy = CatalogViewPolicy)]
    [ProducesResponseType(typeof(TrendyolGoIssueReviewResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoIssueReviewResult>> ReviewIssues(
        [FromServices] ITrendyolGoIssueReview review, [FromBody] TrendyolGoIssueReviewRequest request,
        CancellationToken cancellationToken) => Ok(await review.ReviewAsync(request, cancellationToken));

    [HttpGet("batch-workflows")]
    [Authorize(Policy = WorkflowsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoBatchWorkflowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoBatchWorkflowDto>>> ListBatchWorkflows(
        [FromQuery, Range(1, 500)] int take = 100,
        [FromQuery, Range(0, int.MaxValue)] int historySkip = 0,
        CancellationToken cancellationToken = default) =>
        Ok(await batchWorkflowQueries.ListAsync(take, cancellationToken, historySkip));

    [HttpGet("workflow-status")]
    [Authorize(Policy = WorkflowsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoWorkflowStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoWorkflowStatusDto>> GetWorkflowStatus(
        [FromQuery, Range(1, 500)] int take = 100,
        [FromQuery, Range(0, int.MaxValue)] int historySkip = 0,
        CancellationToken cancellationToken = default)
    {
        var workflows = await batchWorkflowQueries.ListAsync(take, cancellationToken, historySkip);
        var branchTasks = await administrationService.ListBranchPosSyncTasksAsync(take, cancellationToken, historySkip);
        var branchPosPriceSyncEnabled = await administrationService.IsBranchPosPriceSyncEnabledAsync(cancellationToken);
        return Ok(new TrendyolGoWorkflowStatusDto(workflows, branchTasks, branchPosPriceSyncEnabled));
    }

    [HttpGet("branch-pos-sync-tasks/daily-totals")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<TrendyolGoBranchPosDailyTotalDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<TrendyolGoBranchPosDailyTotalDto>>> GetBranchPosDailyTotals(
        [FromQuery] DateOnly date, CancellationToken cancellationToken) =>
        Ok(await administrationService.GetBranchPosDailyTotalsAsync(date, cancellationToken));

    [HttpPost("branch-pos-sync-tasks/{taskId:guid}/retry")]
    [Authorize(Policy = WorkflowsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoBranchPosSyncTaskDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoBranchPosSyncTaskDto>> RetryBranchPosSyncTask(
        Guid taskId,
        CancellationToken cancellationToken) =>
        Ok(await administrationService.RetryBranchPosSyncTaskAsync(taskId, cancellationToken));

    [HttpGet("connection-test")]
    [Authorize(Policy = ManagementViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoConnectionStatusDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoConnectionStatusDto>> TestConnection(
        [FromQuery, Range(1, long.MaxValue)] long storeId,
        CancellationToken cancellationToken) =>
        Ok(await service.TestConnectionAsync(storeId, cancellationToken));

    [HttpGet("orders")]
    [Authorize(Policy = OrdersViewPolicy)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    public async Task<ActionResult<JsonElement>> ListOrders(
        [FromQuery] TrendyolGoOrderListHttpRequest request,
        CancellationToken cancellationToken)
    {
        var applicationRequest = request.ToApplicationRequest();
        if (!User.CanAccessAllWarehouses(AllWarehousesPolicy))
        {
            applicationRequest = applicationRequest with
            {
                StoreId = await ResolveAccessibleStoreIdAsync(request.StoreId, cancellationToken)
            };
        }

        return Ok(await service.ListOrdersAsync(applicationRequest, cancellationToken));
    }

    [HttpGet("orders/by-number/{orderNumber}")]
    [Authorize(Policy = OrdersViewPolicy)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    public async Task<ActionResult<JsonElement>> GetOrderByNumber(
        string orderNumber,
        CancellationToken cancellationToken)
    {
        var order = await service.GetOrderByNumberAsync(orderNumber, cancellationToken);
        await EnsureJsonStoreAccessAsync(order, cancellationToken);
        return Ok(order);
    }

    [HttpPut("packages/{packageId}/picked")]
    [Authorize(Policy = OrdersManagePolicy)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AcceptOrder(
        string packageId,
        CancellationToken cancellationToken)
    {
        await EnsurePackageAccessAsync(packageId, cancellationToken);
        var response = await service.AcceptOrderAsync(packageId, cancellationToken);
        return response.HasValue ? Ok(response.Value) : NoContent();
    }

    [HttpGet("orders/{orderId}/invoice-amount")]
    [Authorize(Policy = OrdersViewPolicy)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    public async Task<ActionResult<JsonElement>> GetInvoiceAmountRange(
        string orderId,
        [FromQuery, Range(1, long.MaxValue)] long? storeId,
        CancellationToken cancellationToken,
        [FromQuery, StringLength(200)] string? packageId = null)
    {
        if (!User.CanAccessAllWarehouses(AllWarehousesPolicy))
        {
            await ResolveAccessibleStoreIdAsync(storeId, cancellationToken);
            var package = await service.GetOrdersByPackageIdsAsync(
                [string.IsNullOrWhiteSpace(packageId) ? orderId : packageId.Trim()], cancellationToken);
            var order = FindOrder(package, orderId);
            if (!order.HasValue)
            {
                throw new ForbiddenAccessException("Requested order could not be verified against the Trendyol Go package.");
            }
            await EnsureJsonStoreAccessAsync(order.Value, cancellationToken);
        }

        return Ok(await service.GetInvoiceAmountRangeAsync(orderId, cancellationToken));
    }

    [HttpPut("packages/{packageId}/invoiced")]
    [Authorize(Policy = OrdersManagePolicy)]
    [ProducesResponseType(typeof(JsonElement), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkOrderInvoiced(
        string packageId,
        [FromBody] TrendyolGoInvoiceHttpRequest request,
        CancellationToken cancellationToken)
    {
        await EnsurePackageAccessAsync(packageId, cancellationToken);
        var response = await service.MarkOrderInvoicedAsync(
            packageId,
            request.ToApplicationRequest(),
            cancellationToken);
        return response.HasValue ? Ok(response.Value) : NoContent();
    }

    [HttpGet("brands")]
    [Authorize(Policy = CatalogViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<ActionResult<JsonElement>> ListBrands(
        [FromQuery, Range(0, int.MaxValue)] int page = 0,
        [FromQuery, Range(1, 200)] int size = 50,
        [FromQuery, MaxLength(200)] string? name = null,
        CancellationToken cancellationToken = default) =>
        Ok(await service.ListBrandsAsync(page, size, name, cancellationToken));

    [HttpGet("products")]
    [Authorize(Policy = StoreProductsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<ActionResult<JsonElement>> ListProducts(
        [FromQuery] TrendyolGoProductListHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.ListProductsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPost("products")]
    [Authorize(Policy = AdvancedManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> CreateProducts(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.CreateProductsAsync(payload, cancellationToken));

    [HttpPut("products")]
    [Authorize(Policy = AdvancedManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> UpdateProducts(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.UpdateProductsAsync(payload, cancellationToken));

    [HttpPost("products/price-and-inventory")]
    [Authorize(Policy = AdvancedManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> UpdatePriceAndInventory(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.UpdatePriceAndInventoryAsync(payload, cancellationToken));

    [HttpGet("price-stock/preview")]
    [Authorize(Policy = PriceStockViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoPriceStockPreview), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoPriceStockPreview>> PreviewPriceStock(
        [FromQuery, Range(1, long.MaxValue)] long storeId,
        [FromQuery, RegularExpression("^(?i:actionable|all|issues)$")] string view = "actionable",
        CancellationToken cancellationToken = default) =>
        Ok(await priceStockWorkbench.PreviewAsync(storeId, view, cancellationToken));

    [HttpPost("price-stock/preview/refresh")]
    [Authorize(Policy = PriceStockViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoPriceStockRefreshStatus), StatusCodes.Status202Accepted)]
    public async Task<ActionResult<TrendyolGoPriceStockRefreshStatus>> RefreshPriceStockPreview(
        [FromQuery, Range(1, long.MaxValue)] long storeId,
        CancellationToken cancellationToken) =>
        Accepted(await priceStockWorkbench.RequestRefreshAsync(storeId, cancellationToken));

    [HttpPost("price-stock/dispatch")]
    [Authorize(Policy = PriceStockManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoPriceStockDispatch), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoPriceStockDispatch>> DispatchPriceStock(
        [FromBody] TrendyolGoPriceStockDispatchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await priceStockWorkbench.DispatchAsync(
            request.StoreId, request.PreviewHash, request.ResolveMode(),
            request.Barcodes, cancellationToken));

    [HttpGet("price-stock/direct-preview")]
    [Authorize(Policy = PriceStockViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoDirectPriceStockPreview), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoDirectPriceStockPreview>> PreviewDirectPriceStock(
        [FromQuery, Range(1, long.MaxValue)] long storeId,
        [FromQuery, RegularExpression("^(?i:all|changed)$")] string mode = "changed",
        [FromQuery] DateTime? sinceDate = null,
        [FromQuery] bool? onlyFlaggedChanged = null,
        [FromQuery, MaxLength(100)] string? search = null,
        [FromQuery, Range(0, int.MaxValue)] int take = 0,
        [FromQuery] bool syncWebProductPrices = false,
        CancellationToken cancellationToken = default) =>
        Ok(await priceStockWorkbench.DirectPreviewAsync(
            new TrendyolGoDirectPriceStockQueryRequest(storeId, mode, sinceDate, onlyFlaggedChanged, search, take, syncWebProductPrices),
            cancellationToken));

    [HttpPost("price-stock/direct-dispatch")]
    [Authorize(Policy = PriceStockManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoDirectPriceStockDispatchResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoDirectPriceStockDispatchResult>> DispatchDirectPriceStock(
        [FromBody] TrendyolGoDirectPriceStockDispatchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await priceStockWorkbench.DirectDispatchAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpGet("catalog/preview")]
    [Authorize(Policy = CatalogViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoCatalogPreview), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoCatalogPreview>> PreviewCatalog(
        [FromQuery, Range(1, long.MaxValue)] long storeId,
        [FromQuery, RegularExpression("^(?i:actionable|all|issues|existing)$")] string view = "actionable",
        [FromQuery, MaxLength(100)] string? search = null,
        [FromQuery, Range(0, int.MaxValue)] int take = 0,
        CancellationToken cancellationToken = default) =>
        Ok(await catalogWorkbench.PreviewAsync(storeId, view, search, take, cancellationToken));

    [HttpPost("catalog/dispatch")]
    [Authorize(Policy = CatalogManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoCatalogDispatch), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoCatalogDispatch>> DispatchCatalog(
        [FromBody] TrendyolGoCatalogDispatchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await catalogWorkbench.DispatchAsync(
            request.StoreId, request.PreviewHash, request.SendAll,
            request.Barcodes, cancellationToken));

    [HttpPost("catalog/auto-create")]
    [Authorize(Policy = CatalogManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    [ProducesResponseType(typeof(TrendyolGoCatalogAutoCreateResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<TrendyolGoCatalogAutoCreateResult>> AutoCreateCatalog(
        [FromBody] TrendyolGoAutoCreateCatalogHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await catalogWorkbench.AutoCreateProductsAsync(request.StoreId, request.Barcodes, cancellationToken));

    [HttpGet("products/batch-requests/{batchRequestId}")]
    [Authorize(Policy = WorkflowsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<ActionResult<JsonElement>> GetProductBatchResult(
        string batchRequestId,
        CancellationToken cancellationToken) =>
        Ok(await service.GetTrackedProductBatchResultAsync(batchRequestId, cancellationToken));

    [HttpPut("products/sale-on")]
    [Authorize(Policy = StoreProductsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> EnableProducts(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.SetProductsSaleStatusAsync(true, payload, cancellationToken));

    [HttpPut("products/sale-off")]
    [Authorize(Policy = StoreProductsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> DisableProducts(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.SetProductsSaleStatusAsync(false, payload, cancellationToken));

    [HttpPost("products/seller-attributes")]
    [Authorize(Policy = StoreProductsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> UpdateProductAttributes(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.UpdateProductAttributesAsync(payload, cancellationToken));

    [HttpGet("packages/by-ids")]
    [Authorize(Policy = AdvancedViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<ActionResult<JsonElement>> GetOrdersByPackageIds(
        [FromQuery, MinLength(1), MaxLength(200)] string[] id,
        CancellationToken cancellationToken) =>
        Ok(await service.GetOrdersByPackageIdsAsync(id, cancellationToken));

    [HttpPut("packages/{packageId}/items/unsupplied")]
    [Authorize(Policy = OrdersManagePolicy)]
    public async Task<IActionResult> MarkItemsUnsupplied(
        string packageId,
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken)
    {
        await EnsurePackageAccessAsync(packageId, cancellationToken);
        return OptionalJson(await service.MarkItemsUnsuppliedAsync(packageId, payload, cancellationToken));
    }

    [HttpPut("packages/{packageId}/mark-alternative")]
    [Authorize(Policy = OrdersManagePolicy)]
    public async Task<IActionResult> MarkAlternativeItems(
        string packageId,
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken)
    {
        await EnsurePackageAccessAsync(packageId, cancellationToken);
        return OptionalJson(await service.MarkAlternativeItemsAsync(packageId, payload, cancellationToken));
    }

    [HttpPut("packages/{packageId}/manual-shipped")]
    [Authorize(Policy = OrdersManagePolicy)]
    public async Task<IActionResult> MarkManualShipment(
        string packageId,
        CancellationToken cancellationToken)
    {
        await EnsurePackageAccessAsync(packageId, cancellationToken);
        return OptionalJson(await service.MarkManualShipmentAsync(packageId, false, cancellationToken));
    }

    [HttpPut("packages/{packageId}/manual-delivered")]
    [Authorize(Policy = OrdersManagePolicy)]
    public async Task<IActionResult> MarkManualDelivery(
        string packageId,
        CancellationToken cancellationToken)
    {
        await EnsurePackageAccessAsync(packageId, cancellationToken);
        return OptionalJson(await service.MarkManualShipmentAsync(packageId, true, cancellationToken));
    }

    [HttpPost("invoice-links")]
    [Authorize(Policy = OrdersManagePolicy)]
    public async Task<IActionResult> SendInvoiceLink(
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("shipmentPackageId", out var id) ||
            id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String) ||
            !long.TryParse(id.ToString(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var packageId) || packageId <= 0 ||
            !payload.TryGetProperty("invoiceLink", out var link) || link.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(link.GetString()))
            throw new ArgumentException("Geçerli paket numarası ve fatura bağlantısı gerekli.");

        if (!User.CanAccessAllWarehouses(AllWarehousesPolicy))
        {
            var key = packageId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var response = await service.GetOrdersByPackageIdsAsync([key], cancellationToken);
            var rows = response.ValueKind == JsonValueKind.Object && response.TryGetProperty("content", out var content)
                ? content : response;
            var package = rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 1 ? rows[0] : rows;
            if (package.ValueKind != JsonValueKind.Object ||
                !(package.TryGetProperty("shipmentPackageId", out var returnedId) || package.TryGetProperty("id", out returnedId)) ||
                returnedId.ToString() != key || !package.TryGetProperty("storeId", out var storeId) ||
                storeId.ValueKind != JsonValueKind.Number || !storeId.TryGetInt64(out var owner) ||
                !(await GetAccessibleStoresAsync(cancellationToken)).Any(store => store.StoreId == owner))
                throw new ForbiddenAccessException("Fatura için paket ve mağaza eşleşmesi doğrulanamadı.");
        }

        // Send exactly the identifier that was verified. Never forward caller-supplied store overrides.
        payload = JsonSerializer.SerializeToElement(new { shipmentPackageId = packageId, invoiceLink = link.GetString() });
        return OptionalJson(await service.SendInvoiceLinkAsync(payload, cancellationToken));
    }

    [HttpGet("claims")]
    [Authorize(Policy = ClaimsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<ActionResult<JsonElement>> ListClaims(
        [FromQuery] TrendyolGoClaimListHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.ListClaimsAsync(request.ToApplicationRequest(), cancellationToken));

    [HttpPut("claims/{claimId}/accept")]
    [Authorize(Policy = ClaimsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> AcceptClaim(
        string claimId,
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.AcceptClaimAsync(claimId, payload, cancellationToken));

    [HttpPut("claims/{claimId}/reject")]
    [Authorize(Policy = ClaimsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> RejectClaim(
        string claimId,
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.RejectClaimAsync(claimId, payload, cancellationToken));

    [HttpGet("claims/{claimId}/items/objectionable")]
    [Authorize(Policy = ClaimsViewPolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<ActionResult<JsonElement>> GetObjectionableClaimItems(
        string claimId,
        CancellationToken cancellationToken) =>
        Ok(await service.GetObjectionableClaimItemsAsync(claimId, cancellationToken));

    [HttpPost("claims/{claimId}/items/objections")]
    [Authorize(Policy = ClaimsManagePolicy)]
    [Authorize(Policy = AllWarehousesPolicy)]
    public async Task<IActionResult> CreateClaimObjection(
        string claimId,
        [FromBody] JsonElement payload,
        CancellationToken cancellationToken) =>
        OptionalJson(await service.CreateClaimObjectionAsync(claimId, payload, cancellationToken));

    private IActionResult OptionalJson(JsonElement? response) =>
        response.HasValue ? Ok(response.Value) : NoContent();

    private async Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> GetAccessibleStoresAsync(
        CancellationToken cancellationToken)
    {
        var stores = await service.ListStoresAsync(cancellationToken);
        if (User.CanAccessAllWarehouses(AllWarehousesPolicy))
        {
            return stores;
        }

        var warehouseNo = User.GetRequiredWarehouseNo();
        return stores
            .Where(store => store.WarehouseNo == warehouseNo)
            .OrderBy(store => store.StoreId)
            .ToArray();
    }

    private async Task<long> ResolveAccessibleStoreIdAsync(
        long? requestedStoreId,
        CancellationToken cancellationToken)
    {
        var stores = await GetAccessibleStoresAsync(cancellationToken);
        if (requestedStoreId is > 0 && stores.Any(store => store.StoreId == requestedStoreId.Value))
        {
            return requestedStoreId.Value;
        }

        if (requestedStoreId is > 0)
        {
            throw new ForbiddenAccessException("Current user is not allowed to access the requested Trendyol Go store.");
        }

        return stores.FirstOrDefault()?.StoreId
            ?? throw new ForbiddenAccessException("Current warehouse has no active Trendyol Go store mapping.");
    }

    private static JsonElement? FindOrder(JsonElement payload, string orderId)
    {
        if (payload.ValueKind == JsonValueKind.Object)
        {
            if (payload.TryGetProperty("orderId", out var id) &&
                id.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
                string.Equals(id.ToString(), orderId, StringComparison.Ordinal) &&
                payload.TryGetProperty("storeId", out _))
            {
                return payload;
            }

            foreach (var property in payload.EnumerateObject())
            {
                if (FindOrder(property.Value, orderId) is { } order) return order;
            }
        }
        else if (payload.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in payload.EnumerateArray())
            {
                if (FindOrder(item, orderId) is { } order) return order;
            }
        }

        return null;
    }

    private async Task EnsurePackageAccessAsync(string packageId, CancellationToken cancellationToken)
    {
        if (User.CanAccessAllWarehouses(AllWarehousesPolicy))
        {
            return;
        }

        var package = await service.GetOrdersByPackageIdsAsync([packageId], cancellationToken);
        await EnsureJsonStoreAccessAsync(package, cancellationToken);
    }

    private async Task EnsureJsonStoreAccessAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        if (User.CanAccessAllWarehouses(AllWarehousesPolicy))
        {
            return;
        }

        var allowedStoreIds = (await GetAccessibleStoresAsync(cancellationToken))
            .Select(store => store.StoreId)
            .ToHashSet();
        var payloadStoreIds = new HashSet<long>();
        CollectStoreIds(payload, payloadStoreIds);

        if (payloadStoreIds.Count == 0 || payloadStoreIds.Any(storeId => !allowedStoreIds.Contains(storeId)))
        {
            throw new ForbiddenAccessException("Current user is not allowed to access this Trendyol Go order.");
        }
    }

    private static void CollectStoreIds(JsonElement element, ISet<long> storeIds)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, "storeId", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.Number &&
                    property.Value.TryGetInt64(out var storeId))
                {
                    storeIds.Add(storeId);
                }

                CollectStoreIds(property.Value, storeIds);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectStoreIds(item, storeIds);
            }
        }
    }

    private string CurrentActor() => User.Identity?.Name?.Trim() is { Length: > 0 } actor ? actor : "system";
}

public sealed class TrendyolGoRuntimeSettingsHttpRequest
{
    [Range(1, 1000)] public int PriceListNo { get; init; }
    [Range(0, 100000)] public int PaymentPlanNo { get; init; }
    [Range(0, 100000)] public int StockReserveQuantity { get; init; }
    public bool BranchPosPriceSyncEnabled { get; init; }
    public bool UseStockSummaryTable { get; init; } = true;

    public TrendyolGoRuntimeSettingsUpdate ToApplicationRequest() =>
        new(PriceListNo, PaymentPlanNo, StockReserveQuantity, BranchPosPriceSyncEnabled, UseStockSummaryTable);
}

public sealed class TrendyolGoStoreSettingHttpRequest
{
    [Range(1, long.MaxValue)] public long StoreId { get; init; }
    [Range(1, int.MaxValue)] public int WarehouseNo { get; init; }
    [Required, MaxLength(300)] public string StoreName { get; init; } = string.Empty;
    [Range(0, 100000)] public int? StockReserveQuantity { get; init; }
    public bool IsActive { get; init; } = true;

    public TrendyolGoStoreSettingUpdate ToApplicationRequest() =>
        new(StoreId, WarehouseNo, StoreName, StockReserveQuantity, IsActive);
}

public sealed class TrendyolGoCategoryMappingHttpRequest
{
    public Guid? Id { get; init; }
    [Required, MaxLength(100)] public string MikroCategoryCode { get; init; } = string.Empty;
    [MaxLength(100)] public string? MikroMainGroupCode { get; init; }
    [Range(1, long.MaxValue)] public long CategoryId { get; init; }

    public TrendyolGoCategoryMappingUpdate ToApplicationRequest() =>
        new(Id, MikroCategoryCode, MikroMainGroupCode, CategoryId);
}

public sealed class TrendyolGoBrandMappingHttpRequest
{
    public Guid? Id { get; init; }
    [Required, MaxLength(100)] public string MikroBrandCode { get; init; } = string.Empty;
    [Range(1, long.MaxValue)] public long TrendyolBrandId { get; init; }
    [MaxLength(300)] public string? TrendyolBrandName { get; init; }

    public TrendyolGoBrandMappingUpdate ToApplicationRequest() =>
        new(Id, MikroBrandCode, TrendyolBrandId, TrendyolBrandName);
}

public sealed class TrendyolGoProductCategoryOverrideHttpRequest
{
    public Guid? Id { get; init; }
    [Required, MaxLength(100)] public string StockCode { get; init; } = string.Empty;
    [Range(1, long.MaxValue)] public long CategoryId { get; init; }

    public TrendyolGoProductCategoryOverrideUpdate ToApplicationRequest() =>
        new(Id, StockCode, CategoryId);
}

public sealed class TrendyolGoProductCategoryOverridesHttpRequest
{
    [Required, MinLength(1)]
    public IReadOnlyCollection<string> StockCodes { get; init; } = [];

    [Range(1, long.MaxValue)]
    public long CategoryId { get; init; }

    public TrendyolGoProductCategoryOverridesUpdate ToApplicationRequest() =>
        new(StockCodes, CategoryId);
}

public sealed class TrendyolGoProductBrandOverridesHttpRequest
{
    [Required, MinLength(1)]
    public IReadOnlyCollection<string> StockCodes { get; init; } = [];

    [Range(1, long.MaxValue)]
    public long TrendyolBrandId { get; init; }

    [MaxLength(200)]
    public string? TrendyolBrandName { get; init; }

    public TrendyolGoProductBrandOverridesUpdate ToApplicationRequest() =>
        new(StockCodes, TrendyolBrandId, TrendyolBrandName);
}

public sealed class TrendyolGoBarcodeLookupHttpRequest
{
    [Required, MinLength(1), MaxLength(2000)]
    public IReadOnlyCollection<string> Barcodes { get; init; } = [];
}

public sealed class TrendyolGoStockCodeLookupHttpRequest
{
    [Required, MinLength(1), MaxLength(2000)]
    public IReadOnlyCollection<string> StockCodes { get; init; } = [];
}

public sealed class TrendyolGoOrderListHttpRequest
{
    [Range(1, long.MaxValue)]
    public long? StoreId { get; init; }

    [Range(0, long.MaxValue)]
    public long? StartDate { get; init; }

    [Range(0, long.MaxValue)]
    public long? EndDate { get; init; }

    [Range(-1, int.MaxValue)]
    public int Page { get; init; } = -1;

    [Range(1, 200)]
    public int Size { get; init; } = 50;

    public string[] Status { get; init; } = [];

    [RegularExpression("^(?i:ASC|DESC)$")]
    public string SortDirection { get; init; } = "DESC";

    public TrendyolGoOrderListRequest ToApplicationRequest() =>
        new(StoreId, StartDate, EndDate, Page, Size, Status, SortDirection.ToUpperInvariant());
}

public sealed class TrendyolGoInvoiceHttpRequest
{
    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal? InvoiceAmount { get; init; }

    [Range(0, 10)]
    public int? BagCount { get; init; }

    [Url]
    [MaxLength(2048)]
    public string? ReceiptLink { get; init; }

    [Range(typeof(decimal), "0", "79228162514264337593543950335")]
    public decimal? InvoiceTaxAmount { get; init; }

    public TrendyolGoInvoiceRequest ToApplicationRequest() =>
        new(InvoiceAmount, BagCount, ReceiptLink, InvoiceTaxAmount);
}

public sealed class TrendyolGoProductListHttpRequest
{
    [Range(1, long.MaxValue)]
    public long StoreId { get; init; }

    public string? ListType { get; init; }

    [MaxLength(40)]
    public string? Barcode { get; init; }

    [MaxLength(100)]
    public string? StockCode { get; init; }

    [Range(0, long.MaxValue)]
    public long? StartDate { get; init; }

    [Range(0, long.MaxValue)]
    public long? EndDate { get; init; }

    public long[] BrandIds { get; init; } = [];

    [Range(0, int.MaxValue)]
    public int Page { get; init; }

    [Range(1, 100)]
    public int Size { get; init; } = 50;

    public TrendyolGoProductListRequest ToApplicationRequest() =>
        new(StoreId, ListType, Barcode, StockCode, StartDate, EndDate, BrandIds, Page, Size);
}

public sealed class TrendyolGoClaimListHttpRequest
{
    [MaxLength(50)]
    public string? ClaimItemStatus { get; init; }

    [Range(0, long.MaxValue)]
    public long? StartDate { get; init; }

    [Range(0, long.MaxValue)]
    public long? EndDate { get; init; }

    [Range(0, int.MaxValue)]
    public int Page { get; init; }

    [Range(1, 200)]
    public int Size { get; init; } = 50;

    public TrendyolGoClaimListRequest ToApplicationRequest() =>
        new(ClaimItemStatus, StartDate, EndDate, Page, Size);
}

public sealed class TrendyolGoPriceStockDispatchHttpRequest
{
    [Range(1, long.MaxValue)]
    public long StoreId { get; init; }

    [Required]
    public string PreviewHash { get; init; } = string.Empty;

    public bool SendAll { get; init; }

    [RegularExpression("^(?i:selected|changed|all-existing)$")]
    public string? Mode { get; init; }

    [MaxLength(10000)]
    public string[] Barcodes { get; init; } = [];

    public TrendyolGoPriceStockDispatchMode ResolveMode()
    {
        if (string.IsNullOrWhiteSpace(Mode))
        {
            return SendAll
                ? TrendyolGoPriceStockDispatchMode.Changed
                : TrendyolGoPriceStockDispatchMode.Selected;
        }

        return Mode.Trim().ToLowerInvariant() switch
        {
            "selected" => TrendyolGoPriceStockDispatchMode.Selected,
            "changed" => TrendyolGoPriceStockDispatchMode.Changed,
            "all-existing" => TrendyolGoPriceStockDispatchMode.AllExisting,
            _ => throw new ArgumentException("mode must be selected, changed or all-existing.")
        };
    }
}

public sealed class TrendyolGoCatalogDispatchHttpRequest
{
    [Range(1, long.MaxValue)]
    public long StoreId { get; init; }

    [Required]
    public string PreviewHash { get; init; } = string.Empty;

    public bool SendAll { get; init; }

    [MaxLength(10000)]
    public string[] Barcodes { get; init; } = [];
}

public sealed class TrendyolGoAutoCreateCatalogHttpRequest
{
    [Range(1, long.MaxValue)]
    public long StoreId { get; init; }

    [Required, MinLength(1), MaxLength(10000)]
    public string[] Barcodes { get; init; } = [];
}

public sealed class TrendyolGoDirectPriceStockDispatchHttpRequest
{
    public long[] StoreIds { get; init; } = [];

    public bool AllStores { get; init; }

    [RegularExpression("^(?i:all|changed)$")]
    public string Mode { get; init; } = "changed";

    public DateTime? SinceDate { get; init; }

    public bool? OnlyFlaggedChanged { get; init; }

    [MaxLength(100)]
    public string? Search { get; init; }

    public string[] Barcodes { get; init; } = [];

    public bool AutoCreateMissingCatalog { get; init; } = true;

    public bool SyncWebProductStocks { get; init; }

    public bool SyncWebProductPrices { get; init; }

    public bool EnforceBulkStoreEligibility { get; init; }

    public TrendyolGoDirectPriceStockDispatchRequest ToApplicationRequest() =>
        new(StoreIds, AllStores, Mode, SinceDate, OnlyFlaggedChanged, Search, Barcodes, AutoCreateMissingCatalog, SyncWebProductStocks, EnforceBulkStoreEligibility, SyncWebProductPrices);
}
