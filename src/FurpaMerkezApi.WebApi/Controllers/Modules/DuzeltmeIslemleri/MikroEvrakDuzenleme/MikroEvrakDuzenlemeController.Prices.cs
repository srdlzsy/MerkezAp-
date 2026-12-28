using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed partial class MikroEvrakDuzenlemeController
{
    private const string PricePrefix = "duzeltme-islemleri.mikro-evrak-duzenleme.price-";
    private const string PriceView = PricePrefix + "view";
    private const string PriceManage = PricePrefix + "manage";
    private const string PriceBulk = PricePrefix + "bulk-manage";
    private const string PriceAll = PricePrefix + "all-warehouses";

    private bool CanTargetPrice(int no) => no == 0
        ? User.HasPermission(PricePrefix + "general-manage")
        : no > 0 && (no == User.GetRequiredWarehouseNo() || User.HasPermission(PriceAll));

    private int? PriceScope(int? requested) => requested ??
        (User.HasPermission(PriceAll) ? null : User.GetRequiredWarehouseNo());

    [HttpGet("fiyat-degisiklikleri/secenekler")]
    [Authorize(Policy = PriceView)]
    [ProducesResponseType(typeof(PriceOptions), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PriceOptions>> GetPriceOptions(CancellationToken ct) =>
        Ok(await service.GetPriceOptionsAsync(PriceScope(null), ct));

    [HttpGet("fiyat-degisiklikleri/gecmis/{stockCode}")]
    [Authorize(Policy = PriceView)]
    [Authorize(Policy = PricePrefix + "history-view")]
    [ProducesResponseType(typeof(PriceHistoryItem[]), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PriceHistoryItem[]>> GetPriceHistory(string stockCode,
        [FromQuery(Name = "warehouseNo")] int? targetNo, [FromQuery] int? priceListNo,
        CancellationToken ct, [FromQuery] int take = 150)
    {
        if (targetNo.HasValue && !CanTargetPrice(targetNo.Value)) return Forbid();
        return Ok(await service.GetPriceHistoryAsync(stockCode, PriceScope(targetNo), priceListNo, take, ct));
    }

    [HttpPost("fiyat-degisiklikleri/onizleme")]
    [Authorize(Policy = PriceView)]
    [Authorize(Policy = PriceManage)]
    [ProducesResponseType(typeof(PriceChangeResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public Task<ActionResult<PriceChangeResult>> PreviewPrices([FromBody] PriceChangeRequest request, CancellationToken ct) =>
        RunPriceChangeAsync(request, true, ct);

    [HttpPost("fiyat-degisiklikleri")]
    [Authorize(Policy = PriceView)]
    [Authorize(Policy = PriceManage)]
    [ProducesResponseType(typeof(PriceChangeResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public Task<ActionResult<PriceChangeResult>> SavePrices([FromBody] PriceChangeRequest request, CancellationToken ct) =>
        RunPriceChangeAsync(request, false, ct);

    private async Task<ActionResult<PriceChangeResult>> RunPriceChangeAsync(PriceChangeRequest request, bool preview, CancellationToken ct)
    {
        if (request.WarehouseNos is null || request.Products is null) return BadRequest();
        if (request.WarehouseNos.Any(no => !CanTargetPrice(no)) ||
            ((request.Products.Length > 1 || request.WarehouseNos.Length > 1) && !User.HasPermission(PriceBulk)))
            return Forbid();
        var source = User.GetRequiredWarehouseNo();
        var result = await service.ChangePricesAsync(request, source, preview, ct);
        if (!preview && result.OrderNo.HasValue)
        {
            var single = result.Items.Length == 1 ? result.Items[0] : null;
            var price = single?.SalesPrice;
            var key = price == null ? $"{result.Serie}:{result.OrderNo}" :
                $"{price.StockCode}:{price.WarehouseNo}:{price.PriceListNo}:{price.PaymentPlanNo}:{price.UnitPointer}";
            var message = price == null ? $"{result.ChangedCount} fiyat değişti." :
                $"Depo {price.WarehouseNo}, eski fiyat {single!.PreviousPrice}, yeni fiyat {price.Price}.";
            await RecordReferenceFlowAsync(DocumentFlowType.StockSalesPrice, source, "SATISFIYATI", key,
                DocumentFlowStep.PriceUpdated, $"{result.Serie}/{result.OrderNo} • {message} {request.Reason?.Trim()}",
                price?.StockCode ?? $"{result.Serie}/{result.OrderNo}", ct, price?.WarehouseNo);
        }
        return Ok(result);
    }
}
