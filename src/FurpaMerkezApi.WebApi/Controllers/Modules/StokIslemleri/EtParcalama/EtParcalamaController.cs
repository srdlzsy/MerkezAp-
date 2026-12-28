using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.StokIslemleri.EtParcalama;

[ApiController]
[Route("api/stok-islemleri/et-parcalama")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class EtParcalamaController(
    IMeatBreakdownService meatBreakdownService,
    IDocumentFlowService documentFlowService)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "stok-islemleri";
    private const string ModuleName = "StokIslemleri";
    private const string MenuCode = "et-parcalama";
    private const string MenuName = "EtParcalama";
    private const string ListPolicy = "stok-islemleri.et-parcalama.list";
    private const string DetailPolicy = "stok-islemleri.et-parcalama.detail";
    private const string CreatePolicy = "stok-islemleri.et-parcalama.create";
    private const string UpdatePolicy = "stok-islemleri.et-parcalama.update";

    [HttpGet("sablonlar")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<MeatBreakdownTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<MeatBreakdownTemplateDto>>> ListTemplates(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var scopedWarehouseNo = User.ResolveWarehouseScopeForPolicy(warehouseNo, ListPolicy);
        return Ok(await meatBreakdownService.ListTemplatesAsync(scopedWarehouseNo, includeInactive, cancellationToken));
    }

    [HttpPost("sablonlar")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(MeatBreakdownTemplateDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MeatBreakdownTemplateDto>> SaveTemplate(
        [FromBody] SaveMeatBreakdownTemplateHttpRequest request,
        CancellationToken cancellationToken = default)
    {
        var updatedBy = User.Identity?.Name ?? User.GetRequiredUserId().ToString();
        return Ok(await meatBreakdownService.SaveTemplateAsync(
            new SaveMeatBreakdownTemplateRequest(
                request.TemplateId,
                request.Name!,
                request.SourceStockCode!,
                request.MinExpectedYieldPercent,
                request.MaxExpectedYieldPercent,
                request.IsActive,
                request.Notes,
                request.Lines
                    .Select(l => new SaveMeatBreakdownTemplateLineRequest(
                        l.OutputStockCode!,
                        l.LineCategory ?? MeatBreakdownConstants.CategoryMainMeat,
                        l.ExpectedRatioPercent,
                        l.SortOrder,
                        l.IsActive))
                    .ToArray()),
            updatedBy,
            cancellationToken));
    }

    [HttpGet("kaynak-ozet")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(MeatBreakdownSourceSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MeatBreakdownSourceSummaryDto>> GetSourceSummary(
        [FromQuery, Required, MaxLength(25)] string sourceStockCode,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken = default)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(warehouseNo, CreatePolicy);
        return Ok(await meatBreakdownService.GetSourceSummaryAsync(
            resolvedWarehouseNo,
            sourceStockCode,
            cancellationToken));
    }

    [HttpPost("onizleme")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(MeatBreakdownPreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MeatBreakdownPreviewDto>> Preview(
        [FromBody] MeatBreakdownPreviewHttpRequest request,
        CancellationToken cancellationToken = default)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, CreatePolicy);
        return Ok(await meatBreakdownService.PreviewAsync(
            new MeatBreakdownPreviewRequest(
                resolvedWarehouseNo,
                request.SourceStockCode!,
                request.SourceQuantityKg!.Value,
                request.SourceUnitCostOverride,
                request.OutputLines
                    .Select(l => new MeatBreakdownInputLine(
                        l.OutputStockCode!,
                        l.QuantityKg!.Value,
                        l.LineCategory,
                        l.SalesUnitPriceOverride))
                    .ToArray()),
            cancellationToken));
    }

    [HttpPost]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(MeatBreakdownDocumentDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MeatBreakdownDocumentDetailDto>> Create(
        [FromBody] CreateMeatBreakdownHttpRequest request,
        CancellationToken cancellationToken = default)
    {
        var resolvedWarehouseNo = User.ResolveWarehouseNoForPolicy(request.WarehouseNo, CreatePolicy);
        var userId = User.GetRequiredUserId();
        var response = await meatBreakdownService.CreateAsync(
            new CreateMeatBreakdownRequest(
                resolvedWarehouseNo,
                request.MovementDate,
                request.DocumentDate,
                request.DocumentNo,
                request.Description,
                request.SourceStockCode!,
                request.SourceQuantityKg!.Value,
                request.SourceUnitCostOverride,
                request.OutputLines
                    .Select(l => new MeatBreakdownInputLine(
                        l.OutputStockCode!,
                        l.QuantityKg!.Value,
                        l.LineCategory,
                        l.SalesUnitPriceOverride))
                    .ToArray(),
                request.ClientRequestId,
                userId,
                request.ForceCreateNew),
            cancellationToken);

        await documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    DocumentFlowType.Virman,
                    response.WarehouseNo,
                    response.DocumentSerie,
                    response.DocumentOrderNo),
                DocumentFlowType.Virman,
                response.WarehouseNo,
                null,
                response.DocumentSerie,
                response.DocumentOrderNo,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                $"Et parcalama virman fisi olusturuldu ({response.SourceStockCode}, {response.SourceQuantityKg:0.###} kg -> {response.TotalOutputKg:0.###} kg, %{response.YieldPercent:0.##}).",
                ChangedByUserId: userId,
                DocumentNo: response.DocumentNo),
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, response);
    }

    [HttpGet]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(MeatBreakdownReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MeatBreakdownReportDto>> GetReport(
        [FromQuery] MeatBreakdownReportQueryHttpRequest request,
        CancellationToken cancellationToken = default)
    {
        var scopedWarehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, ListPolicy);
        var startDate = request.StartDate ?? DateTime.Today.AddDays(-30);
        var endDate = request.EndDate ?? DateTime.Today;
        return Ok(await meatBreakdownService.GetReportAsync(
            new MeatBreakdownListRequest(
                scopedWarehouseNo,
                startDate,
                endDate,
                request.SourceStockCode),
            cancellationToken));
    }

    [HttpGet("{documentSerie}/{documentOrderNo:int}")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(MeatBreakdownDocumentDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MeatBreakdownDocumentDetailDto>> GetDetail(
        string documentSerie,
        int documentOrderNo,
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken = default)
    {
        var scopedWarehouseNo = User.ResolveWarehouseScopeForPolicy(warehouseNo, DetailPolicy) ?? 0;
        return Ok(await meatBreakdownService.GetDetailAsync(
            scopedWarehouseNo,
            documentSerie,
            documentOrderNo,
            cancellationToken));
    }
}

public sealed class SaveMeatBreakdownTemplateHttpRequest
{
    [MaxLength(64)]
    public string? TemplateId { get; init; }

    [Required, MaxLength(120)]
    public string? Name { get; init; }

    [Required, MaxLength(25)]
    public string? SourceStockCode { get; init; }

    [Range(0, 100)]
    public decimal MinExpectedYieldPercent { get; init; } = 88m;

    [Range(1, 100)]
    public decimal MaxExpectedYieldPercent { get; init; } = 100m;

    public bool IsActive { get; init; } = true;

    [MaxLength(500)]
    public string? Notes { get; init; }

    [Required, MinLength(1)]
    public IReadOnlyCollection<SaveMeatBreakdownTemplateLineHttpRequest> Lines { get; init; } = [];
}

public sealed class SaveMeatBreakdownTemplateLineHttpRequest
{
    [Required, MaxLength(25)]
    public string? OutputStockCode { get; init; }

    [MaxLength(30)]
    public string? LineCategory { get; init; } = MeatBreakdownConstants.CategoryMainMeat;

    [Range(0, 100)]
    public decimal? ExpectedRatioPercent { get; init; }

    public int SortOrder { get; init; }

    public bool IsActive { get; init; } = true;
}

public sealed class MeatBreakdownInputLineHttpRequest
{
    [Required, MaxLength(25)]
    public string? OutputStockCode { get; init; }

    [Required, Range(0.001, 100000)]
    public decimal? QuantityKg { get; init; }

    [MaxLength(30)]
    public string? LineCategory { get; init; }

    [Range(0, 1000000)]
    public decimal? SalesUnitPriceOverride { get; init; }
}

public sealed class MeatBreakdownPreviewHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Required, MaxLength(25)]
    public string? SourceStockCode { get; init; }

    [Required, Range(0.001, 100000)]
    public decimal? SourceQuantityKg { get; init; }

    [Range(0, 1000000)]
    public decimal? SourceUnitCostOverride { get; init; }

    [Required, MinLength(1)]
    public IReadOnlyCollection<MeatBreakdownInputLineHttpRequest> OutputLines { get; init; } = [];
}

public sealed class CreateMeatBreakdownHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public DateTime? MovementDate { get; init; }

    public DateTime? DocumentDate { get; init; }

    [MaxLength(50)]
    public string? DocumentNo { get; init; }

    [MaxLength(50)]
    public string? Description { get; init; }

    [Required, MaxLength(25)]
    public string? SourceStockCode { get; init; }

    [Required, Range(0.001, 100000)]
    public decimal? SourceQuantityKg { get; init; }

    [Range(0, 1000000)]
    public decimal? SourceUnitCostOverride { get; init; }

    [Required, MinLength(1)]
    public IReadOnlyCollection<MeatBreakdownInputLineHttpRequest> OutputLines { get; init; } = [];

    public Guid? ClientRequestId { get; init; }

    public bool ForceCreateNew { get; init; }
}

public sealed class MeatBreakdownReportQueryHttpRequest
{
    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    public DateTime? StartDate { get; init; }

    public DateTime? EndDate { get; init; }

    [MaxLength(25)]
    public string? SourceStockCode { get; init; }
}
