using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Detail;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.EligibleProducts;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.List;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.Common;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using FurpaMerkezApi.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.IadeIslemleri.DepoIadeleri;

[ApiController]
[Route("api/iade-islemleri/depo-iadeleri")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class DepoIadeleriController(
    IListWarehouseReturnsUseCase listWarehouseReturnsUseCase,
    IGetWarehouseReturnDetailUseCase getWarehouseReturnDetailUseCase,
    IListWarehouseReturnEligibleProductsUseCase listWarehouseReturnEligibleProductsUseCase,
    ICreateWarehouseReturnUseCase createWarehouseReturnUseCase,
    IUpdateWarehouseShippingDocumentUseCase updateWarehouseShippingDocumentUseCase,
    IDocumentFlowService documentFlowService,
    IEDespatchService eDespatchService)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "iade-islemleri";
    private const string ModuleName = "IadeIslemleri";
    private const string MenuCode = "giden-depo-iadeleri";
    private const string MenuName = "GidenDepoIadeleri";
    private const string OutgoingListPolicy = "iade-islemleri.giden-depo-iadeleri.list";
    private const string OutgoingDetailPolicy = "iade-islemleri.giden-depo-iadeleri.detail";
    private const string OutgoingCreatePolicy = "iade-islemleri.giden-depo-iadeleri.create";
    private const string OutgoingUpdatePolicy = "iade-islemleri.giden-depo-iadeleri.update";
    private const string IncomingListPolicy = "iade-islemleri.gelen-depo-iadeleri.list";
    private const string IncomingDetailPolicy = "iade-islemleri.gelen-depo-iadeleri.detail";

    [HttpGet("iade-edilebilir-urunler")]
    [Authorize(Policy = OutgoingCreatePolicy)]
    [ProducesResponseType(typeof(WarehouseReturnEligibleProductsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<WarehouseReturnEligibleProductsDto>> ListEligibleProducts(
        [FromQuery] WarehouseReturnEligibleProductsHttpRequest request,
        CancellationToken cancellationToken)
    {
        var sourceWarehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, OutgoingCreatePolicy);

        return Ok(await listWarehouseReturnEligibleProductsUseCase.ExecuteAsync(
            new WarehouseReturnEligibleProductsRequest(
                sourceWarehouseNo,
                request.TargetWarehouseNo,
                request.Search),
            cancellationToken));
    }

    [HttpGet]
    [Authorize(Policy = OutgoingListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<WarehouseShippingListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<WarehouseShippingListItemDto>>> List(
        [FromQuery] WarehouseOrderDateRangeHttpRequest request,
        CancellationToken cancellationToken) =>
        await ListByDirection(request, WarehouseShippingDirection.Outgoing, cancellationToken);

    [HttpGet("giden")]
    [Authorize(Policy = OutgoingListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<WarehouseShippingListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<WarehouseShippingListItemDto>>> ListOutgoing(
        [FromQuery] WarehouseOrderDateRangeHttpRequest request,
        CancellationToken cancellationToken) =>
        await ListByDirection(request, WarehouseShippingDirection.Outgoing, cancellationToken);

    [HttpGet("gelen")]
    [Authorize(Policy = IncomingListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<WarehouseShippingListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyCollection<WarehouseShippingListItemDto>>> ListIncoming(
        [FromQuery] WarehouseOrderDateRangeHttpRequest request,
        CancellationToken cancellationToken) =>
        await ListByDirection(request, WarehouseShippingDirection.Incoming, cancellationToken);

    [HttpGet("{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [ProducesResponseType(typeof(WarehouseShippingDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WarehouseShippingDetailDto>> Detail(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        await DetailByDirection(documentSerie, documentOrderNo, warehouseNo, WarehouseShippingDirection.Outgoing, cancellationToken);

    [HttpGet("giden/{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [ProducesResponseType(typeof(WarehouseShippingDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WarehouseShippingDetailDto>> DetailOutgoing(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        await DetailByDirection(documentSerie, documentOrderNo, warehouseNo, WarehouseShippingDirection.Outgoing, cancellationToken);

    [HttpGet("gelen/{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = IncomingDetailPolicy)]
    [ProducesResponseType(typeof(WarehouseShippingDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WarehouseShippingDetailDto>> DetailIncoming(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        await DetailByDirection(documentSerie, documentOrderNo, warehouseNo, WarehouseShippingDirection.Incoming, cancellationToken);

    [HttpPost]
    [Authorize(Policy = OutgoingCreatePolicy)]
    [ProducesResponseType(typeof(CreateWarehouseReturnResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateWarehouseReturnResponse>> Create(
        [FromBody] CreateWarehouseReturnHttpRequest request,
        CancellationToken cancellationToken) =>
        await CreateOutgoing(request, cancellationToken);

    [HttpGet("offline-sync/{clientRequestId:guid}")]
    [HttpGet("giden/offline-sync/{clientRequestId:guid}")]
    [Authorize(Policy = OutgoingCreatePolicy)]
    [ProducesResponseType(typeof(OfflineSyncStatusDto<CreateWarehouseReturnResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OfflineSyncStatusDto<CreateWarehouseReturnResponse>>> GetOfflineSyncStatus(
        Guid clientRequestId,
        CancellationToken cancellationToken) =>
        Ok(await createWarehouseReturnUseCase.GetOfflineSyncStatusAsync(
            User.GetRequiredUserId(),
            clientRequestId,
            cancellationToken));

    [HttpPut("{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = OutgoingUpdatePolicy)]
    [ProducesResponseType(typeof(UpdateWarehouseShippingDocumentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UpdateWarehouseShippingDocumentResponse>> Update(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromBody, Required] UpdateWarehouseShippingDocumentHttpRequest request,
        CancellationToken cancellationToken) =>
        await UpdateOutgoing(documentSerie, documentOrderNo, warehouseNo, request, cancellationToken);

    [HttpPut("giden/{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = OutgoingUpdatePolicy)]
    [ProducesResponseType(typeof(UpdateWarehouseShippingDocumentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UpdateWarehouseShippingDocumentResponse>> UpdateOutgoing(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromBody, Required] UpdateWarehouseShippingDocumentHttpRequest request,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, OutgoingUpdatePolicy);
        var response = await updateWarehouseShippingDocumentUseCase.ExecuteAsync(
            new UpdateWarehouseShippingDocumentRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo,
                IsReturn: true,
                request.MovementDate,
                request.DocumentDate,
                request.DocumentNo,
                request.TargetWarehouseNo,
                request.TransitWarehouseNo,
                request.Description,
                (request.Lines ?? Array.Empty<UpdateWarehouseShippingDocumentLineHttpRequest>())
                    .Select(line => new UpdateWarehouseShippingDocumentLineRequest(
                        line.MovementGuid,
                        line.Action,
                        line.RowNo,
                        line.StockCode,
                        line.Quantity,
                        line.UnitPrice,
                        line.Amount,
                        line.UnitPointer,
                        line.Description,
                        line.PartyCode,
                        line.LotNo,
                        line.ProjectCode,
                        line.CustomerResponsibilityCenter,
                        line.ProductResponsibilityCenter))
                    .ToArray(),
                RequestedByUserId: User.GetRequiredUserId()),
            cancellationToken);

        await documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.WarehouseReturn,
                    response.SourceWarehouseNo,
                    response.DocumentSerie,
                    response.DocumentOrderNo),
                DocumentFlowType.WarehouseReturn,
                response.SourceWarehouseNo,
                response.TargetWarehouseNo,
                response.DocumentSerie,
                response.DocumentOrderNo,
                DocumentFlowStep.DocumentUpdated,
                DocumentFlowStatus.Succeeded,
                "Depo iadesi guncellendi.",
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: request.DocumentNo),
            cancellationToken);

        return Ok(response);
    }

    [HttpPost("giden")]
    [Authorize(Policy = OutgoingCreatePolicy)]
    [ProducesResponseType(typeof(CreateWarehouseReturnResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateWarehouseReturnResponse>> CreateOutgoing(
        [FromBody] CreateWarehouseReturnHttpRequest request,
        CancellationToken cancellationToken)
    {
        var sourceWarehouseNo = User.ResolveWarehouseNoForPolicy(request.SourceWarehouseNo, OutgoingCreatePolicy);
        var response = await createWarehouseReturnUseCase.ExecuteAsync(
            new CreateWarehouseReturnRequest(
                sourceWarehouseNo,
                request.TargetWarehouseNo,
                request.TransitWarehouseNo ?? 60,
                request.MovementDate,
                request.DocumentDate,
                request.DocumentNo,
                request.Description,
                request.Lines
                    .Select(line => new CreateWarehouseReturnLineRequest(
                        line.StockCode,
                        line.Quantity,
                        line.UnitPrice,
                        line.UnitPointer,
                        line.Description,
                        line.PartyCode,
                        line.LotNo,
                        line.ProjectCode,
                        line.CustomerResponsibilityCenter,
                        line.ProductResponsibilityCenter))
                    .ToArray(),
                request.ClientRequestId,
                User.GetRequiredUserId(),
                request.ForceCreateNew),
            cancellationToken);

        await documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.WarehouseReturn,
                    response.SourceWarehouseNo,
                    response.DocumentSerie,
                    response.DocumentOrderNo),
                DocumentFlowType.WarehouseReturn,
                response.SourceWarehouseNo,
                response.TargetWarehouseNo,
                response.DocumentSerie,
                response.DocumentOrderNo,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Depo iadesi olusturuldu.",
                ChangedByUserId: User.GetRequiredUserId(),
                DocumentNo: response.DocumentNo),
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpPost("{documentSerie}/{documentOrderNo:int}/e-irsaliye")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [ProducesResponseType(typeof(SendEDespatchResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SendEDespatchResponse>> SendEDespatch(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromBody, Required] SendEDespatchHttpRequest request,
        CancellationToken cancellationToken) =>
        await SendOutgoingEDespatch(documentSerie, documentOrderNo, warehouseNo, request, cancellationToken);

    [HttpPost("giden/{documentSerie}/{documentOrderNo:int}/e-irsaliye")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [ProducesResponseType(typeof(SendEDespatchResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SendEDespatchResponse>> SendOutgoingEDespatch(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromBody, Required] SendEDespatchHttpRequest request,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, OutgoingDetailPolicy);

        return Ok(await eDespatchService.SendAsync(
            new SendEDespatchRequest(
                EDespatchDocumentType.WarehouseReturn,
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo,
                request.Plaque,
                request.DriverNameSurname,
                request.DriverTckn,
                request.DriverId,
                request.Deliverer,
                request.Receiver),
            cancellationToken));
    }

    [HttpGet("{documentSerie}/{documentOrderNo:int}/e-irsaliye/pdf")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [Produces("application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<IActionResult> GetEDespatchPdf(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken) =>
        await GetOutgoingEDespatchPdf(documentSerie, documentOrderNo, warehouseNo, cancellationToken);

    [HttpGet("giden/{documentSerie}/{documentOrderNo:int}/e-irsaliye/pdf")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [Produces("application/pdf")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<IActionResult> GetOutgoingEDespatchPdf(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, OutgoingDetailPolicy);
        var response = await eDespatchService.GetPdfAsync(
            new GetEDespatchPdfRequest(
                EDespatchDocumentType.WarehouseReturn,
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            cancellationToken);

        Response.Headers.ContentDisposition = $"inline; filename=\"{response.FileName}\"";

        return File(response.Content, "application/pdf");
    }

    [HttpGet("{documentSerie}/{documentOrderNo:int}/e-irsaliye/html")]
    [HttpGet("giden/{documentSerie}/{documentOrderNo:int}/e-irsaliye/html")]
    [Authorize(Policy = OutgoingDetailPolicy)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [Produces("application/json")]
    [ProducesResponseType(typeof(DocumentHtmlResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status504GatewayTimeout)]
    public async Task<ActionResult<DocumentHtmlResponse>> GetEDespatchHtml(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, OutgoingDetailPolicy);
        return Ok(await eDespatchService.GetHtmlAsync(
            new GetEDespatchPdfRequest(EDespatchDocumentType.WarehouseReturn, resolvedWarehouseNo,
                documentSerie, documentOrderNo), cancellationToken));
    }

    [HttpPut("{id}")]
    [Authorize(Policy = OutgoingUpdatePolicy)]
    [ProducesResponseType(typeof(ModuleActionScaffoldResponse), StatusCodes.Status501NotImplemented)]
    public ActionResult<ModuleActionScaffoldResponse> UpdateAction(string id, [FromBody] ModuleActionRequest request) =>
        UpdateNotImplemented(OutgoingUpdatePolicy, id);

    private async Task<ActionResult<IReadOnlyCollection<WarehouseShippingListItemDto>>> ListByDirection(
        WarehouseOrderDateRangeHttpRequest request,
        WarehouseShippingDirection direction,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(
            request.WarehouseNo,
            direction == WarehouseShippingDirection.Incoming ? IncomingListPolicy : OutgoingListPolicy);

        return Ok(await listWarehouseReturnsUseCase.ExecuteAsync(
            new WarehouseShippingListRequest(
                warehouseNo,
                request.StartDate!.Value,
                request.EndDate!.Value),
            direction,
            cancellationToken));
    }

    private async Task<ActionResult<WarehouseShippingDetailDto>> DetailByDirection(
        string documentSerie,
        int documentOrderNo,
        int? warehouseNo,
        WarehouseShippingDirection direction,
        CancellationToken cancellationToken)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(
            warehouseNo,
            direction == WarehouseShippingDirection.Incoming ? IncomingDetailPolicy : OutgoingDetailPolicy);

        return Ok(await getWarehouseReturnDetailUseCase.ExecuteAsync(
            new WarehouseShippingDetailRequest(
                resolvedWarehouseNo,
                documentSerie,
                documentOrderNo),
            direction,
            cancellationToken));
    }
}

[ValidateDocumentDateTolerance]
public sealed class CreateWarehouseReturnHttpRequest
{
    public Guid? ClientRequestId { get; init; }

    public bool ForceCreateNew { get; init; }

    [Range(1, int.MaxValue)]
    public int? SourceWarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int TargetWarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? TransitWarehouseNo { get; init; }

    public DateTime? MovementDate { get; init; }

    public DateTime? DocumentDate { get; init; }

    [StringLength(50)]
    public string? DocumentNo { get; init; }

    [StringLength(50)]
    public string? Description { get; init; }

    [Required]
    [MinLength(1)]
    public IReadOnlyCollection<CreateWarehouseReturnLineHttpRequest> Lines { get; init; } =
        Array.Empty<CreateWarehouseReturnLineHttpRequest>();
}

public sealed class WarehouseReturnEligibleProductsHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? TargetWarehouseNo { get; init; }

    [StringLength(100)]
    public string? Search { get; init; }
}

public sealed class CreateWarehouseReturnLineHttpRequest
{
    [Required]
    [StringLength(25)]
    public string StockCode { get; init; } = string.Empty;

    [Range(0.000001, CreateQuantityLimits.Maximum)]
    public double Quantity { get; init; }

    [Range(0, double.MaxValue)]
    public double UnitPrice { get; init; }

    [Range(1, byte.MaxValue)]
    public int UnitPointer { get; init; } = 1;

    [StringLength(50)]
    public string? Description { get; init; }

    [StringLength(25)]
    public string? PartyCode { get; init; }

    [Range(0, int.MaxValue)]
    public int LotNo { get; init; }

    [StringLength(25)]
    public string? ProjectCode { get; init; }

    [StringLength(25)]
    public string? CustomerResponsibilityCenter { get; init; }

    [StringLength(25)]
    public string? ProductResponsibilityCenter { get; init; }
}
