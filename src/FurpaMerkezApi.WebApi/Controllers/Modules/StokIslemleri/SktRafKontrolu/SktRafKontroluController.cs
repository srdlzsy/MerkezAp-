using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.StokIslemleri.SktRafKontrolu;

[ApiController]
[Route("api/stok-islemleri/skt-raf-kontrolu")]
public sealed class SktRafKontroluController(IExpiryShelfControlService service)
    : ModuleMenuControllerBase("stok-islemleri", "StokIslemleri", "skt-raf-kontrolu", "SktRafKontrolu")
{
    private const string ListPolicy = "stok-islemleri.skt-raf-kontrolu.list";
    private const string DetailPolicy = "stok-islemleri.skt-raf-kontrolu.detail";
    private const string CreatePolicy = "stok-islemleri.skt-raf-kontrolu.create";
    private const string UpdatePolicy = "stok-islemleri.skt-raf-kontrolu.update";
    private const string AllWarehousesPolicy = "stok-islemleri.skt-raf-kontrolu.all-warehouses";

    [HttpGet("capabilities"), Authorize(Policy = ListPolicy)]
    public async Task<ActionResult<ExpiryShelfCapabilitiesDto>> Capabilities(CancellationToken cancellationToken) =>
        Ok(await service.GetCapabilitiesAsync(cancellationToken));

    [HttpGet, Authorize(Policy = ListPolicy)]
    public async Task<ActionResult<ExpiryShelfListResponse>> List(
        [FromQuery] ExpiryShelfListHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.ListAsync(new ExpiryShelfListRequest(
            User.ResolveWarehouseScope(request.WarehouseNo, AllWarehousesPolicy),
            request.Status,
            request.Search,
            request.ExpiryFrom,
            request.ExpiryTo,
            request.Take,
            request.IncludeMovementEstimates), cancellationToken));

    [HttpGet("oneriler"), Authorize(Policy = ListPolicy)]
    public async Task<ActionResult<IReadOnlyCollection<ExpiryShelfSuggestionDto>>> Suggestions(
        [FromQuery] ExpiryShelfSuggestionHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.SearchSuggestionsAsync(new ExpiryShelfSuggestionRequest(
            User.ResolveWarehouseNo(request.WarehouseNo, AllWarehousesPolicy),
            request.Search,
            request.OnlyExpiryFlagged,
            request.Take), cancellationToken));

    [HttpGet("{id:guid}"), Authorize(Policy = DetailPolicy)]
    public async Task<ActionResult<ExpiryShelfCheckDto>> Detail(Guid id, CancellationToken cancellationToken) =>
        Ok(await service.GetAsync(id, User.HasPermission(AllWarehousesPolicy) ? null : User.GetRequiredWarehouseNo(), cancellationToken));

    [HttpGet("gecmis"), Authorize(Policy = DetailPolicy)]
    public async Task<ActionResult<IReadOnlyCollection<ExpiryShelfCheckDto>>> History(
        [FromQuery] ExpiryShelfHistoryHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.HistoryAsync(
            User.ResolveWarehouseNo(request.WarehouseNo, AllWarehousesPolicy),
            request.StockCode,
            request.Take,
            cancellationToken));

    [HttpPost, Authorize(Policy = CreatePolicy)]
    public async Task<ActionResult<ExpiryShelfCheckDto>> Create(
        [FromBody] ExpiryShelfCreateHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.CreateAsync(new ExpiryShelfCreateRequest(
            request.ClientRequestId,
            User.ResolveWarehouseNo(request.WarehouseNo, AllWarehousesPolicy),
            request.StockCode,
            request.Barcode,
            request.Note,
            User.GetRequiredUserId(),
            request.Batches.Select(item => new ExpiryShelfBatchInput(item.ExpiryDate, item.Quantity)).ToArray()),
            cancellationToken));

    [HttpPost("{id:guid}/aksiyonlar"), Authorize(Policy = UpdatePolicy)]
    public async Task<ActionResult<ExpiryShelfCheckDto>> AddAction(
        Guid id,
        [FromBody] ExpiryShelfActionHttpRequest request,
        CancellationToken cancellationToken) =>
        Ok(await service.AddActionAsync(new ExpiryShelfActionRequest(
            id,
            request.BatchId,
            request.Type,
            request.Quantity,
            request.Note,
            User.GetRequiredUserId(),
            User.HasPermission(AllWarehousesPolicy) ? null : User.GetRequiredWarehouseNo()), cancellationToken));
}

public sealed class ExpiryShelfListHttpRequest
{
    [Range(1, int.MaxValue)] public int? WarehouseNo { get; init; }
    [StringLength(30)] public string? Status { get; init; }
    [StringLength(100)] public string? Search { get; init; }
    public DateOnly? ExpiryFrom { get; init; }
    public DateOnly? ExpiryTo { get; init; }
    [Range(1, 500)] public int Take { get; init; } = 200;
    public bool IncludeMovementEstimates { get; init; }
}

public sealed class ExpiryShelfSuggestionHttpRequest
{
    [Range(1, int.MaxValue)] public int? WarehouseNo { get; init; }
    [StringLength(100)] public string? Search { get; init; }
    public bool OnlyExpiryFlagged { get; init; } = true;
    [Range(1, 100)] public int Take { get; init; } = 30;
}

public sealed class ExpiryShelfHistoryHttpRequest
{
    [Range(1, int.MaxValue)] public int? WarehouseNo { get; init; }
    [Required, StringLength(50)] public string StockCode { get; init; } = string.Empty;
    [Range(1, 50)] public int Take { get; init; } = 10;
}

public sealed class ExpiryShelfCreateHttpRequest
{
    [Required, StringLength(100)] public string ClientRequestId { get; init; } = string.Empty;
    [Range(1, int.MaxValue)] public int? WarehouseNo { get; init; }
    [Required, StringLength(50)] public string StockCode { get; init; } = string.Empty;
    [StringLength(50)] public string? Barcode { get; init; }
    [StringLength(500)] public string? Note { get; init; }
    [Required, MinLength(1)] public IReadOnlyCollection<ExpiryShelfBatchHttpRequest> Batches { get; init; } = [];
}

public sealed class ExpiryShelfBatchHttpRequest
{
    public DateOnly ExpiryDate { get; init; }
    [Range(
        typeof(decimal),
        "0.001",
        "999999999999999.999",
        ParseLimitsInInvariantCulture = true,
        ConvertValueInInvariantCulture = true)]
    public decimal Quantity { get; init; }
}

public sealed class ExpiryShelfActionHttpRequest
{
    public Guid? BatchId { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter<ExpiryShelfActionType>))]
    public ExpiryShelfActionType Type { get; init; }
    [Range(
        typeof(decimal),
        "0.001",
        "999999999999999.999",
        ParseLimitsInInvariantCulture = true,
        ConvertValueInInvariantCulture = true)]
    public decimal? Quantity { get; init; }
    [StringLength(500)] public string? Note { get; init; }
}
