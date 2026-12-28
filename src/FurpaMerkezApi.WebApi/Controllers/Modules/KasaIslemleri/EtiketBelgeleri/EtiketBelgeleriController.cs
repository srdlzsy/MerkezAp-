using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Create;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Detail;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.List;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Products;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Tags;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.KasaIslemleri.EtiketBelgeleri;

[ApiController]
[Route("api/kasa-islemleri/etiket-belgeleri")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class EtiketBelgeleriController(
    IListLabelDocumentsUseCase listLabelDocumentsUseCase,
    IGetLabelDocumentProductsUseCase getLabelDocumentProductsUseCase,
    IGetLabelProductUseCase getLabelProductUseCase,
    ICreateLabelDocumentUseCase createLabelDocumentUseCase,
    IListLabelPriceChangedProductsUseCase listLabelPriceChangedProductsUseCase,
    IListLabelActivePromotionProductsUseCase listLabelActivePromotionProductsUseCase,
    IListLabelRecentProductsUseCase listLabelRecentProductsUseCase,
    IListLabelTagsUseCase listLabelTagsUseCase)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "kasa-islemleri";
    private const string ModuleName = "KasaIslemleri";
    private const string MenuCode = "etiket-belgeleri";
    private const string MenuName = "EtiketBelgeleri";
    private const string ListPolicy = "kasa-islemleri.etiket-belgeleri.list";
    private const string DetailPolicy = "kasa-islemleri.etiket-belgeleri.detail";
    private const string CreatePolicy = "kasa-islemleri.etiket-belgeleri.create";
    private const string UpdatePolicy = "kasa-islemleri.etiket-belgeleri.update";

    [HttpGet]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelDocumentListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<LabelDocumentListItemDto>>> ListRecent(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromQuery, Range(1, 100)] int? take,
        CancellationToken cancellationToken) =>
        await ListRecentInternal(warehouseNo, take, cancellationToken);

    [HttpGet("son")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelDocumentListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<LabelDocumentListItemDto>>> ListLastDocuments(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromQuery, Range(1, 100)] int? take,
        CancellationToken cancellationToken) =>
        await ListRecentInternal(warehouseNo, take, cancellationToken);

    [HttpGet("tumu")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelDocumentListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<LabelDocumentListItemDto>>> ListAll(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var response = await listLabelDocumentsUseCase.ExecuteAsync(
            new LabelDocumentListRequest(User.ResolveWarehouseScopeForPolicy(warehouseNo, ListPolicy)),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("{documentId:int}")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelDocumentProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyCollection<LabelDocumentProductDto>>> Detail(
        int documentId,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, DetailPolicy);
        var response = await getLabelDocumentProductsUseCase.ExecuteAsync(
            new LabelDocumentDetailRequest(
                resolvedWarehouseNo,
                documentId),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("urun-detayi")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(LabelDocumentProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LabelDocumentProductDto>> ProductDetail(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromQuery, Required, StringLength(25)] string productCode,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, DetailPolicy);
        var response = await getLabelProductUseCase.ExecuteAsync(
            new LabelProductDetailRequest(resolvedWarehouseNo, productCode),
            cancellationToken);

        return response is null
            ? NotFound(new ProblemDetails
            {
                Title = "Urun bulunamadi",
                Detail = $"{productCode.Trim()} kodlu urun icin etiket bilgisi bulunamadi.",
                Status = StatusCodes.Status404NotFound
            })
            : Ok(response);
    }

    [HttpGet("etiketler")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelTagDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<IReadOnlyCollection<LabelTagDto>>> Tags(
        [FromQuery] LabelTagListHttpRequest request,
        CancellationToken cancellationToken) =>
        TagsCore(request, cancellationToken);

    private async Task<ActionResult<IReadOnlyCollection<LabelTagDto>>> TagsCore(
        LabelTagListHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, ListPolicy);
        var response = await listLabelTagsUseCase.ExecuteAsync(
            new LabelTagListRequest(warehouseNo, request.DateToGet!.Value),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("fiyati-degisen-urunler")]
    [HttpGet("get-by-date-for-label")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelPriceChangedProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<LabelPriceChangedProductDto>>> GetByDateForLabel(
        [FromQuery] LabelPriceChangedProductListHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, ListPolicy);
        var response = await listLabelPriceChangedProductsUseCase.ExecuteAsync(
            new LabelPriceChangedProductRequest(
                warehouseNo,
                request.ParseDateTimeFilter()),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("aktif-promosyonlu-urunler")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelActivePromotionProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<LabelActivePromotionProductDto>>> ListActivePromotionProducts(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, ListPolicy);
        var response = await listLabelActivePromotionProductsUseCase.ExecuteAsync(
            new LabelActivePromotionProductRequest(resolvedWarehouseNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpGet("son-gelen-urunler")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<LabelDocumentProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<LabelDocumentProductDto>>> ListRecentProducts(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromQuery, Range(1, LabelRecentProductRequest.MaximumTake)] int? take,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, ListPolicy);
        var response = await listLabelRecentProductsUseCase.ExecuteAsync(
            new LabelRecentProductRequest(resolvedWarehouseNo, take ?? 200), cancellationToken);
        return Ok(response);
    }

    [HttpPost]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(CreateLabelDocumentResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateLabelDocumentResponse>> Create(
        [FromBody] CreateLabelDocumentHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, CreatePolicy);
        var response = await createLabelDocumentUseCase.ExecuteAsync(
            new CreateLabelDocumentRequest(
                warehouseNo,
                request.Lines
                    .Select(line => new CreateLabelDocumentLineRequest(line.ProductCode))
                    .ToArray(),
                request.ClientRequestId,
                request.ClientRequestId.HasValue ? User.GetRequiredUserId() : null),
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpPut("{id}")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(ModuleActionScaffoldResponse), StatusCodes.Status501NotImplemented)]
    public ActionResult<ModuleActionScaffoldResponse> Update(string id, [FromBody] ModuleActionRequest request) =>
        UpdateNotImplemented(UpdatePolicy, id);

    private async Task<ActionResult<IReadOnlyCollection<LabelDocumentListItemDto>>> ListRecentInternal(
        int? warehouseNo,
        int? take,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, ListPolicy);
        var response = await listLabelDocumentsUseCase.ExecuteAsync(
            new LabelDocumentListRequest(
                resolvedWarehouseNo,
                take ?? 10),
            cancellationToken);

        return Ok(response);
    }
}

public sealed class LabelTagListHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    public DateTime? DateToGet { get; init; }
}

public sealed class LabelPriceChangedProductListHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    public string? DateTimeFilter { get; init; }

    public DateTime ParseDateTimeFilter()
    {
        if (string.IsNullOrWhiteSpace(DateTimeFilter))
        {
            throw new ArgumentException("Date time filter is required.", nameof(DateTimeFilter));
        }

        if (DateTime.TryParseExact(
                DateTimeFilter,
                "dd.MM.yyyy HH:mm:ss",
                System.Globalization.CultureInfo.GetCultureInfo("tr-TR"),
                System.Globalization.DateTimeStyles.None,
                out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException(
            "Date time filter must match format 'dd.MM.yyyy HH:mm:ss'.",
            nameof(DateTimeFilter));
    }
}

public sealed class CreateLabelDocumentHttpRequest
{
    public Guid? ClientRequestId { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required]
    [MinLength(1)]
    public IReadOnlyCollection<CreateLabelDocumentLineHttpRequest> Lines { get; init; } =
        Array.Empty<CreateLabelDocumentLineHttpRequest>();
}

public sealed class CreateLabelDocumentLineHttpRequest
{
    [Required]
    [StringLength(25)]
    public string ProductCode { get; init; } = string.Empty;
}
