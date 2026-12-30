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
    [WarehouseScopePermission(AllWarehousesPolicy)]
    [ProducesResponseType(typeof(HomeWarehousePrioritiesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<HomeWarehousePrioritiesDto>> Get(
        [FromQuery] HomeWarehousePrioritiesHttpRequest request,
        CancellationToken cancellationToken)
    {
        return Ok(await prioritiesService.GetAsync(CreateRequest(request), cancellationToken));
    }

    [HttpGet("evraklar")]
    [WarehouseScopePermission(AllWarehousesPolicy)]
    [ProducesResponseType(typeof(HomePriorityPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<HomePriorityPageDto>> Documents(
        [FromQuery] HomePriorityDocumentsHttpRequest request, CancellationToken cancellationToken)
    {
        return Ok(await prioritiesService.GetDocumentsAsync(CreateRequest(request),
            request.PriorityCode, request.Page, request.PageSize, cancellationToken));
    }

    private HomeWarehousePrioritiesRequest CreateRequest(HomeWarehousePrioritiesHttpRequest request)
    {
        var date = request.EndDate ?? request.Date ?? DateOnly.FromDateTime(DateTime.Today);
        var warehouseNo = User.ResolveWarehouseScope(request.WarehouseNo, AllWarehousesPolicy);
        var scopes = new Dictionary<string, int?>();
        foreach (var module in HomePriorityModules.All)
        {
            if (!User.HasPermission(module + ".list")) continue;
            var scope = User.CanAccessAllWarehouses(module + ".all-warehouses")
                ? warehouseNo : User.GetRequiredWarehouseNo();
            if (warehouseNo == null || scope == warehouseNo) scopes.Add(module, scope);
        }
        var defaultRange = !request.Date.HasValue && !request.StartDate.HasValue && !request.EndDate.HasValue;
        return new HomeWarehousePrioritiesRequest(date, warehouseNo, ResolveWarehouseName(warehouseNo),
            User.GetRequiredUserId(), defaultRange ? date.AddDays(-29) : request.StartDate,
            defaultRange ? date : request.EndDate)
        {
            ModuleScopes = scopes,
            Refresh = request.Refresh
        };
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

public sealed class HomePriorityDocumentsHttpRequest : HomeWarehousePrioritiesHttpRequest
{
    [Required, MaxLength(80)]
    public string PriorityCode { get; init; } = string.Empty;
    [Range(1, 10000000)]
    public int Page { get; init; } = 1;
    [Range(1, 100)]
    public int PageSize { get; init; } = 50;
}

public class HomeWarehousePrioritiesHttpRequest
{
    public bool Refresh { get; init; }

    public DateOnly? Date { get; init; }

    /// <summary>Optional inclusive start date. Must be supplied together with EndDate.</summary>
    public DateOnly? StartDate { get; init; }

    /// <summary>Optional inclusive end date. Takes precedence over Date when a range is supplied.</summary>
    public DateOnly? EndDate { get; init; }

    [Range(1, int.MaxValue)]
    public int? WarehouseNo { get; init; }
}
