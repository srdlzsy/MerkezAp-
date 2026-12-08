using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

[ApiController]
[Route("api/muhasebe-islemleri/izleme")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class MuhasebeIzlemeMerkeziController(IMuhasebeIzlemeMerkeziService service)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "muhasebe-islemleri";
    private const string ModuleName = "MuhasebeIslemleri";
    private const string MenuCode = "muhasebe-izleme-merkezi";
    private const string MenuName = "MuhasebeIzlemeMerkezi";
    private const string ListPolicy = "muhasebe-islemleri.muhasebe-izleme-merkezi.list";
    private const string DetailPolicy = "muhasebe-islemleri.muhasebe-izleme-merkezi.detail";

    [HttpGet("gunluk-ozet")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(MuhasebeGunlukKokpitDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<MuhasebeGunlukKokpitDto>> GetDailyOverview(
        [FromQuery] MuhasebeIzlemeHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, ListPolicy);
        return Ok(await service.GetGunlukKokpitAsync(
            new MuhasebeIzlemeRequest(request.Date!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("pos-mikro-mutabakat")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(PosMikroMutabakatDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PosMikroMutabakatDto>> GetPosReconciliation(
        [FromQuery] PosMikroMutabakatHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetPosMikroMutabakatAsync(
            new PosMikroMutabakatRequest(
                request.Date!.Value,
                warehouseNo,
                request.Status,
                request.Search,
                request.Take),
            cancellationToken));
    }

    [HttpGet("z-rapor-yevmiye-mutabakat")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(ZRaporYevmiyeMutabakatDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ZRaporYevmiyeMutabakatDto>> GetZReportReconciliation(
        [FromQuery] MuhasebeIzlemeHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetZRaporYevmiyeMutabakatAsync(
            new MuhasebeIzlemeRequest(request.Date!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("donem-analizi")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(DonemAnaliziDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DonemAnaliziDto>> GetPeriodAnalysis(
        [FromQuery] MuhasebeIzlemeAralikHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, ListPolicy);
        return Ok(await service.GetDonemAnaliziAsync(
            new MuhasebeIzlemeAralikRequest(request.StartDate!.Value, request.EndDate!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("tahsilat-banka-mutabakat")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(TahsilatBankaMutabakatDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TahsilatBankaMutabakatDto>> GetCollectionBankReconciliation(
        [FromQuery] MuhasebeIzlemeAralikHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetTahsilatBankaMutabakatAsync(
            new MuhasebeIzlemeAralikRequest(request.StartDate!.Value, request.EndDate!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("kdv-matrah-mutabakat")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(KdvMatrahMutabakatDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<KdvMatrahMutabakatDto>> GetVatCrossCheck(
        [FromQuery] MuhasebeIzlemeAralikHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetKdvMatrahMutabakatAsync(
            new MuhasebeIzlemeAralikRequest(request.StartDate!.Value, request.EndDate!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("ebelge-butunluk")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(EBelgeButunlukDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<EBelgeButunlukDto>> GetEDocumentIntegrity(
        [FromQuery] MuhasebeIzlemeAralikHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetEBelgeButunlukAsync(
            new MuhasebeIzlemeAralikRequest(request.StartDate!.Value, request.EndDate!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("yevmiye-saglik")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(YevmiyeSaglikDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<YevmiyeSaglikDto>> GetJournalHealth(
        [FromQuery] MuhasebeIzlemeAralikHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetYevmiyeSaglikAsync(
            new MuhasebeIzlemeAralikRequest(request.StartDate!.Value, request.EndDate!.Value, warehouseNo),
            cancellationToken));
    }

    [HttpGet("yevmiye-detay")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(YevmiyeFisDetayDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<YevmiyeFisDetayDto>> GetJournalDetail(
        [FromQuery] YevmiyeDetayHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetYevmiyeDetayAsync(
            new YevmiyeDetayRequest(request.Date!.Value, request.SlipNo, warehouseNo, request.ZNo),
            cancellationToken));
    }

    [HttpGet("stok-lojistik-etkisi")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(StokLojistikEtkisiDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<StokLojistikEtkisiDto>> GetInventoryLogisticsImpact(
        [FromQuery] MuhasebeIzlemeAralikHttpRequest request,
        CancellationToken cancellationToken)
    {
        var warehouseNo = User.ResolveWarehouseScopeForPolicy(request.WarehouseNo, DetailPolicy);
        return Ok(await service.GetStokLojistikEtkisiAsync(
            new MuhasebeIzlemeAralikRequest(request.StartDate!.Value, request.EndDate!.Value, warehouseNo),
            cancellationToken));
    }
}

public class MuhasebeIzlemeHttpRequest
{
    [Required]
    public DateTime? Date { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }
}

public sealed class MuhasebeIzlemeAralikHttpRequest
{
    [Required]
    public DateTime? StartDate { get; init; }

    [Required]
    public DateTime? EndDate { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }
}

public sealed class YevmiyeDetayHttpRequest
{
    [Required]
    public DateTime? Date { get; init; }

    [Range(1, int.MaxValue)]
    public int? SlipNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }

    [Range(1, int.MaxValue)]
    public int? ZNo { get; init; }
}

public sealed class PosMikroMutabakatHttpRequest : MuhasebeIzlemeHttpRequest
{
    [StringLength(30)]
    public string? Status { get; init; }

    [StringLength(100)]
    public string? Search { get; init; }

    [Range(0, 10000)]
    public int Take { get; init; } = 500;
}
