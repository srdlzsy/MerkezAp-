using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.WebApi.Extensions;
using FurpaMerkezApi.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers;

[ApiController]
[Authorize]
[Route("api/home/depo-oncelikleri")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class HomeWarehousePrioritiesController(
    IHomeWarehousePrioritiesService prioritiesService) : ControllerBase
{
    private const string AllWarehousesPolicy = "home.depo-oncelikleri.all-warehouses";

    [HttpGet]
    // An explicit range overrides Date; omitting it preserves the existing daily view.
    [WarehouseScopePermission(AllWarehousesPolicy)]
    [ProducesResponseType(typeof(HomeWarehousePrioritiesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<HomeWarehousePrioritiesDto>> Get(
        [FromQuery] HomeWarehousePrioritiesHttpRequest request,
        CancellationToken cancellationToken)
    {
        var date = request.EndDate ?? request.Date ?? DateOnly.FromDateTime(DateTime.Today);
        var warehouseNo = User.ResolveWarehouseScope(request.WarehouseNo, AllWarehousesPolicy);

        return Ok(await prioritiesService.GetAsync(
            new HomeWarehousePrioritiesRequest(
                date,
                warehouseNo,
                ResolveWarehouseName(warehouseNo),
                User.GetRequiredUserId(),
                request.StartDate,
                request.EndDate),
            cancellationToken));
    }

    private string? ResolveWarehouseName(int? warehouseNo)
    {
        if (!warehouseNo.HasValue || warehouseNo.Value != User.GetRequiredWarehouseNo())
        {
            return null;
        }

        return User.FindFirstValue("warehouse_name");
    }
}

public sealed class HomeWarehousePrioritiesHttpRequest
{
    public DateOnly? Date { get; init; }

    /// <summary>Optional inclusive start date. Must be supplied together with EndDate.</summary>
    public DateOnly? StartDate { get; init; }

    /// <summary>Optional inclusive end date. Takes precedence over Date when a range is supplied.</summary>
    public DateOnly? EndDate { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }
}
