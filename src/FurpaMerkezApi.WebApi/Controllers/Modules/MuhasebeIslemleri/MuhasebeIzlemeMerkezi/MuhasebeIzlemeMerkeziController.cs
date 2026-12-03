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
}

public class MuhasebeIzlemeHttpRequest
{
    [Required]
    public DateTime? Date { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }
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
