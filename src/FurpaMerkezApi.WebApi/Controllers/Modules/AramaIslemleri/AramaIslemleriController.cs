using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ProductAvailability;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ProductCustomerSuggestions;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ProductLatestTag;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchCustomers;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchWarehouses;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.WebApi.Compatibility;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.AramaIslemleri;

[ApiController]
[Authorize]
[Route("api/arama-islemleri")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
public sealed class AramaIslemleriController(
    ISearchProductsUseCase searchProductsUseCase,
    IGetProductAvailabilityUseCase getProductAvailabilityUseCase,
    ISearchCustomersUseCase searchCustomersUseCase,
    ISearchWarehousesUseCase searchWarehousesUseCase,
    ISearchSourceWarehousesUseCase searchSourceWarehousesUseCase,
    IResolveBarcodeUseCase resolveBarcodeUseCase,
    IGetProductCustomerSuggestionsUseCase getProductCustomerSuggestionsUseCase,
    IGetProductLatestTagUseCase getProductLatestTagUseCase,
    IOptionsMonitor<CompanyReceivingRulesOptions> companyReceivingRulesOptions) : ControllerBase
{
    private const string PriceLookupPolicy = "arama-islemleri.fiyat-gor.list";
    private const string BarcodeCustomerLookupPolicy = "arama-islemleri.cari-bul.list";
    private const string ProductAvailabilityPolicy = "arama-islemleri.var-yok.list";

    [HttpGet("urunler")]
    [ProducesResponseType(typeof(IReadOnlyCollection<ProductLookupItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<ProductLookupItemDto>>> SearchProducts(
        [FromQuery] ProductSearchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNo(request.WarehouseNo);

        var products = await searchProductsUseCase.ExecuteAsync(
            new ProductSearchRequest(
                warehouseNo,
                request.Barcode,
                request.StockCode,
                request.StockName,
                request.CompanyCode ?? request.SupplierCode,
                request.Take,
                request.IncludeDelisted,
                request.SourceWarehouseNo,
                request.OperationType),
            cancellationToken);

        return Ok(ShouldAdaptLegacyTerminal(request.OperationType)
            ? CompanyReceivingLegacyTerminalCompatibility.Adapt(products)
            : products);
    }

    [HttpGet("fiyat-gor")]
    [Authorize(Policy = PriceLookupPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<ProductLookupItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyCollection<ProductLookupItemDto>>> GetProductPrices(
        [FromQuery] ProductSearchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, PriceLookupPolicy);

        return Ok(await searchProductsUseCase.ExecuteAsync(
            new ProductSearchRequest(
                warehouseNo,
                request.Barcode,
                request.StockCode,
                request.StockName,
                request.CompanyCode ?? request.SupplierCode,
                request.Take,
                request.IncludeDelisted,
                request.SourceWarehouseNo),
            cancellationToken));
    }

    [HttpGet("barkodlar/{barcode}/fiyat")]
    [Authorize(Policy = PriceLookupPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<ProductLookupItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyCollection<ProductLookupItemDto>>> GetProductPricesByBarcode(
        string barcode,
        [FromQuery] ProductBarcodePriceLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedBarcode = NormalizeOrNull(barcode)
            ?? throw new ArgumentException("Barcode is required.", nameof(barcode));
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, PriceLookupPolicy);

        return Ok(await searchProductsUseCase.ExecuteAsync(
            new ProductSearchRequest(
                warehouseNo,
                normalizedBarcode,
                null,
                null,
                null,
                request.Take,
                request.IncludeDelisted,
                request.SourceWarehouseNo),
            cancellationToken));
    }

    [HttpGet("var-yok")]
    [Authorize(Policy = ProductAvailabilityPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<ProductAvailabilityItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyCollection<ProductAvailabilityItemDto>>> GetProductAvailability(
        [FromQuery] ProductAvailabilityHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, ProductAvailabilityPolicy);

        return Ok(await getProductAvailabilityUseCase.ExecuteAsync(
            new ProductAvailabilityRequest(
                warehouseNo,
                request.Barcode,
                request.StockCode,
                request.StockName,
                request.Take,
                request.IncludeDelisted),
            cancellationToken));
    }

    [HttpGet("urunler/{stockCode}/son-kunye")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ProductLatestTagDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ProductLatestTagDto?>> GetProductLatestTag(
        string stockCode,
        [FromQuery] ProductLatestTagHttpRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedStockCode = NormalizeOrNull(stockCode)
            ?? throw new ArgumentException("Stock code is required.", nameof(stockCode));
        var warehouseNo = ResolveWarehouseNo(request.WarehouseNo);

        return Ok(await getProductLatestTagUseCase.ExecuteAsync(
            new ProductLatestTagRequest(
                warehouseNo,
                normalizedStockCode),
            cancellationToken));
    }

    [HttpGet("cariler")]
    [ProducesResponseType(typeof(IReadOnlyCollection<CustomerLookupItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<CustomerLookupItemDto>>> SearchCustomers(
        [FromQuery] CustomerSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await searchCustomersUseCase.ExecuteAsync(
            new CustomerSearchRequest(
                request.SearchText,
                request.Take),
            cancellationToken));

    [HttpGet("depolar")]
    [ProducesResponseType(typeof(IReadOnlyCollection<WarehouseLookupItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<WarehouseLookupItemDto>>> SearchWarehouses(
        [FromQuery] WarehouseSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await searchWarehousesUseCase.ExecuteAsync(
            new WarehouseSearchRequest(
                request.SearchText,
                request.LookupWarehouseNo,
                request.Take),
            cancellationToken));

    [HttpGet("depolar/kaynaklar")]
    [ProducesResponseType(typeof(IReadOnlyCollection<SourceWarehouseLookupItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<SourceWarehouseLookupItemDto>>> SearchSourceWarehouses(
        [FromQuery] SourceWarehouseSearchHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await searchSourceWarehousesUseCase.ExecuteAsync(
            new SourceWarehouseSearchRequest(
                request.SearchText,
                request.Take),
            cancellationToken));

    [HttpGet("barkodlar/{barcode}/cozumle")]
    [ProducesResponseType(typeof(BarcodeResolutionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<BarcodeResolutionDto>> ResolveBarcode(
        string barcode,
        [FromQuery] BarcodeResolutionHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNo(request.WarehouseNo);

        var resolution = await resolveBarcodeUseCase.ExecuteAsync(
            new BarcodeResolutionRequest(
                warehouseNo,
                barcode,
                request.ScreenCode,
                request.OperationType,
                request.TargetWarehouseNo,
                request.SourceWarehouseNo,
                request.CompanyCode ?? request.SupplierCode,
                request.IsRefund),
            cancellationToken);

        return Ok(ShouldAdaptLegacyTerminal(request.OperationType, request.ScreenCode)
            ? CompanyReceivingLegacyTerminalCompatibility.Adapt(resolution)
            : resolution);
    }

    [HttpGet("cari-bul")]
    [Authorize(Policy = BarcodeCustomerLookupPolicy)]
    [ProducesResponseType(typeof(BarcodeCustomerSuggestionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<BarcodeCustomerSuggestionResponse>> FindCustomersByBarcode(
        [FromQuery] BarcodeCustomerLookupHttpRequest request,
        CancellationToken cancellationToken)
    {
        var barcode = NormalizeOrNull(request.Barcode)
            ?? throw new ArgumentException("Barcode is required.", nameof(request.Barcode));
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, BarcodeCustomerLookupPolicy);

        return Ok(await FindCustomersByBarcodeAsync(
            warehouseNo,
            barcode,
            request.Take,
            cancellationToken));
    }

    [HttpGet("barkodlar/{barcode}/cariler")]
    [Authorize(Policy = BarcodeCustomerLookupPolicy)]
    [ProducesResponseType(typeof(BarcodeCustomerSuggestionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<BarcodeCustomerSuggestionResponse>> FindCustomersByBarcodePath(
        string barcode,
        [FromQuery] BarcodeCustomerLookupByPathHttpRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedBarcode = NormalizeOrNull(barcode)
            ?? throw new ArgumentException("Barcode is required.", nameof(barcode));
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, BarcodeCustomerLookupPolicy);

        return Ok(await FindCustomersByBarcodeAsync(
            warehouseNo,
            normalizedBarcode,
            request.Take,
            cancellationToken));
    }

    [HttpGet("urunler/{stockCode}/cari-onerileri")]
    [ProducesResponseType(typeof(ProductCustomerSuggestionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ProductCustomerSuggestionResponse>> GetProductCustomerSuggestions(
        string stockCode,
        [FromQuery] ProductCustomerSuggestionHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNo(request.WarehouseNo);

        return Ok(await getProductCustomerSuggestionsUseCase.ExecuteAsync(
            new ProductCustomerSuggestionRequest(
                stockCode,
                request.Take,
                warehouseNo),
            cancellationToken));
    }

    private async Task<BarcodeCustomerSuggestionResponse> FindCustomersByBarcodeAsync(
        int warehouseNo,
        string barcode,
        int take,
        CancellationToken cancellationToken)
    {
        var resolved = await resolveBarcodeUseCase.ExecuteAsync(
            new BarcodeResolutionRequest(
                warehouseNo,
                barcode,
                "cari-bul"),
            cancellationToken);

        if (!resolved.IsFound || string.IsNullOrWhiteSpace(resolved.StockCode))
        {
            return new BarcodeCustomerSuggestionResponse(
                false,
                resolved.Barcode,
                resolved.WarehouseNo,
                resolved.ResolutionSource,
                resolved.StockCode,
                resolved.StockName,
                resolved.MatchedBarcode,
                resolved.PrimaryBarcode,
                resolved.CaseBarcode,
                resolved.UnitsPerCase,
                resolved.DefaultSupplierCode,
                resolved.DefaultSupplierName,
                Array.Empty<ProductCustomerSuggestionDto>(),
                resolved.UnitMultiplier);
        }

        var suggestions = await getProductCustomerSuggestionsUseCase.ExecuteAsync(
            new ProductCustomerSuggestionRequest(resolved.StockCode, take, warehouseNo),
            cancellationToken);

        return new BarcodeCustomerSuggestionResponse(
            suggestions.IsProductFound,
            resolved.Barcode,
            resolved.WarehouseNo,
            resolved.ResolutionSource,
            resolved.StockCode,
            suggestions.StockName ?? resolved.StockName,
            resolved.MatchedBarcode,
            resolved.PrimaryBarcode,
            resolved.CaseBarcode,
            resolved.UnitsPerCase,
            suggestions.DefaultSupplierCode ?? resolved.DefaultSupplierCode,
            suggestions.DefaultSupplierName ?? resolved.DefaultSupplierName,
            suggestions.Suggestions,
            resolved.UnitMultiplier);
    }

    private int ResolveWarehouseNo(int? warehouseNo)
    {
        if (warehouseNo.HasValue)
        {
            return warehouseNo.Value;
        }

        if (User.Identity?.IsAuthenticated == true)
        {
            return User.GetRequiredWarehouseNo();
        }

        throw new ArgumentException("Warehouse no is required.", nameof(ProductLatestTagHttpRequest.WarehouseNo));
    }

    private static string? NormalizeOrNull(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private bool ShouldAdaptLegacyTerminal(string? operationType, string? screenCode = null) =>
        CompanyReceivingLegacyTerminalCompatibility.ShouldAdapt(
            companyReceivingRulesOptions.CurrentValue.LegacyTerminalDecisionCompatibilityEnabled,
            User.FindFirstValue("client_type"),
            Request.Headers[CompanyReceivingLegacyTerminalCompatibility.ClientVersionHeader].FirstOrDefault(),
            operationType,
            screenCode);
}

public sealed class ProductSearchHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public string? Barcode { get; init; }

    public string? StockCode { get; init; }

    public string? StockName { get; init; }

    public string? SupplierCode { get; init; }

    public string? CompanyCode { get; init; }

    [Range(1, int.MaxValue)]
    public int? SourceWarehouseNo { get; init; }

    public bool IncludeDelisted { get; init; } = true;

    public string? OperationType { get; init; }

    [Range(1, 150)]
    public int Take { get; init; } = 150;
}

public sealed class CustomerSearchHttpRequest
{
    [Required]
    [MinLength(2)]
    public string SearchText { get; init; } = string.Empty;

    [Range(1, 100)]
    public int Take { get; init; } = 20;
}

public sealed class WarehouseSearchHttpRequest
{
    public string? SearchText { get; init; }

    [FromQuery(Name = "WarehouseNo")]
    [Range(1, int.MaxValue)]
    public int? LookupWarehouseNo { get; init; }

    [Range(1, 200)]
    public int Take { get; init; } = 100;
}

public sealed class SourceWarehouseSearchHttpRequest
{
    public string? SearchText { get; init; }

    [Range(1, 200)]
    public int Take { get; init; } = 100;
}

public sealed class ProductBarcodePriceLookupHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? SourceWarehouseNo { get; init; }

    public bool IncludeDelisted { get; init; } = true;

    [Range(1, 100)]
    public int Take { get; init; } = 20;
}

public sealed class ProductAvailabilityHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public string? Barcode { get; init; }

    public string? StockCode { get; init; }

    public string? StockName { get; init; }

    public bool IncludeDelisted { get; init; } = true;

    [Range(1, 100)]
    public int Take { get; init; } = 20;
}

public sealed class ProductLatestTagHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }
}

public sealed class BarcodeResolutionHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [StringLength(64)]
    public string? OperationType { get; init; }

    [Range(1, int.MaxValue)]
    public int? TargetWarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? SourceWarehouseNo { get; init; }

    [StringLength(25)]
    public string? SupplierCode { get; init; }

    [StringLength(25)]
    public string? CompanyCode { get; init; }

    public bool? IsRefund { get; init; }

    [StringLength(64)]
    public string? ScreenCode { get; init; }
}

public sealed class BarcodeCustomerLookupHttpRequest
{
    [Required(AllowEmptyStrings = false)]
    [StringLength(128)]
    public string Barcode { get; init; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, 25)]
    public int Take { get; init; } = 10;
}

public sealed class BarcodeCustomerLookupByPathHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, 25)]
    public int Take { get; init; } = 10;
}

public sealed class ProductCustomerSuggestionHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, 25)]
    public int Take { get; init; } = 10;
}
