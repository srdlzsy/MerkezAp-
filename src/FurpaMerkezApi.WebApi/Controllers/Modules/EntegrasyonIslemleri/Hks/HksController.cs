using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.Hks;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.Hks;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.EntegrasyonIslemleri.Hks;

[ApiController]
[Route("api/entegrasyon-islemleri/hks")]
[Authorize(Policy = "entegrasyon-islemleri.hks.page")]
public sealed class HksController(IHksService service) : ControllerBase
{
    [HttpGet("operations")]
    public ActionResult<IReadOnlyCollection<HksOperationDto>> GetOperations() =>
        Ok(service.GetOperations()
            .Where(operation => User.HasPermission(operation.PermissionCode))
            .ToArray());

    [HttpPost("operations/{code}")]
    [RequestSizeLimit(1024 * 1024)]
    public async Task<IActionResult> Execute(
        string code,
        [FromBody] JsonElement request,
        CancellationToken cancellationToken)
    {
        var operation = service.GetOperations().FirstOrDefault(item =>
            string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase));
        if (operation is null) return NotFound();
        if (!User.HasPermission(operation.PermissionCode)) return Forbid();

        try
        {
            return Ok(await service.ExecuteAsync(operation.Code, request, cancellationToken));
        }
        catch (HksUnavailableException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "HKS servisi kullanilamiyor",
                detail: exception.Message);
        }
        catch (ArgumentException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "HKS istegi gecersiz",
                detail: exception.Message);
        }
    }
}
