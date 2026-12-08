using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.Operations;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.OperasyonIslemleri;

[ApiController]
[Route("api/operations")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class OperationsController(IOperationsService operationsService)
    : ModuleMenuControllerBase(ModuleCode, ModuleName, MenuCode, MenuName)
{
    private const string ModuleCode = "operasyon-islemleri";
    private const string ModuleName = "OperasyonIslemleri";
    private const string MenuCode = "operations";
    private const string MenuName = "Operasyonlar";
    private const string ListPolicy = "operasyon-islemleri.operations.list";
    private const string DetailPolicy = "operasyon-islemleri.operations.detail";
    private const string CreatePolicy = "operasyon-islemleri.operations.create";
    private const string UpdatePolicy = "operasyon-islemleri.operations.update";

    [HttpGet("scalesfile")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(OperationJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OperationJobDto>> CreateScalesFileJob(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var response = await operationsService.QueueScalesFileAsync(
            User.ResolveWarehouseNoForPolicy(warehouseNo, CreatePolicy),
            User.GetRequiredUserId(),
            cancellationToken);

        return AcceptedAtAction(nameof(GetJob), new { jobId = response.JobId }, response);
    }

    [HttpGet("productbarcodeplunofile")]
    [HttpGet("productbarcodeplonofile")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(OperationJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OperationJobDto>> CreateProductBarcodePluNoFileJob(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var response = await operationsService.QueueProductBarcodePluNoFileAsync(
            User.ResolveWarehouseNoForPolicy(warehouseNo, CreatePolicy),
            User.GetRequiredUserId(),
            cancellationToken);

        return AcceptedAtAction(nameof(GetJob), new { jobId = response.JobId }, response);
    }

    [HttpGet("cashierfile")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(OperationJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OperationJobDto>> CashierFileJob(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var response = await operationsService.QueueCashierFileAsync(
            User.ResolveWarehouseNoForPolicy(warehouseNo, CreatePolicy),
            User.GetRequiredUserId(),
            cancellationToken);

        return AcceptedAtAction(nameof(GetJob), new { jobId = response.JobId }, response);
    }

    [HttpGet("promofile")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(OperationJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OperationJobDto>> PromoFile(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var response = await operationsService.QueuePromoFileAsync(
            User.ResolveWarehouseNoForPolicy(warehouseNo, CreatePolicy),
            User.GetRequiredUserId(),
            cancellationToken);

        return AcceptedAtAction(nameof(GetJob), new { jobId = response.JobId }, response);
    }

    [HttpGet("customerfile")]
    [HttpGet("einvoicevnofile")]
    [Authorize(Policy = CreatePolicy)]
    [ProducesResponseType(typeof(OperationJobDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<OperationJobDto>> CustomerFile(
        [FromQuery, Range(1, int.MaxValue)] int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var response = await operationsService.QueueCustomerFileAsync(
            User.ResolveWarehouseNoForPolicy(warehouseNo, CreatePolicy),
            User.GetRequiredUserId(),
            cancellationToken);

        return AcceptedAtAction(nameof(GetJob), new { jobId = response.JobId }, response);
    }

    [HttpGet("jobs/{jobId:guid}")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(OperationJobDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<OperationJobDetailDto>> GetJob(Guid jobId, CancellationToken cancellationToken)
    {
        var response = await operationsService.GetJobAsync(jobId, cancellationToken);
        _ = User.ResolveWarehouseNoForPolicy(response.WarehouseNo, DetailPolicy);

        return Ok(response);
    }

    [HttpGet("getauthorizationfile")]
    [HttpGet("authorization-files")]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<AuthorizationFileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<AuthorizationFileDto>>> GetAuthorizationFile(
        CancellationToken cancellationToken) =>
        Ok(await operationsService.GetAuthorizationFilesAsync(cancellationToken));

    [HttpPost("saveauthorizationfile")]
    [HttpPost("authorization-files")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SaveAuthorizationFile(
        [FromBody] IReadOnlyCollection<SaveAuthorizationFileHttpRequest> fileList,
        CancellationToken cancellationToken)
    {
        var warehouseNo = int.TryParse(User.FindFirstValue("warehouse_no"), out var parsedWarehouseNo)
            ? parsedWarehouseNo
            : 0;

        await operationsService.SaveAuthorizationFilesAsync(
            fileList
                .Select(item => new SaveAuthorizationFileItemRequest(
                    item.Id,
                    item.Name,
                    item.Z,
                    item.R,
                    item.X))
                .ToArray(),
            cancellationToken,
            User.GetRequiredUserId(),
            warehouseNo);

        return StatusCode(StatusCodes.Status201Created);
    }
}

public sealed class SaveAuthorizationFileHttpRequest
{
    [Range(1, int.MaxValue)]
    public int Id { get; init; }

    public DateTime? UpdateDate { get; init; }

    [Required(AllowEmptyStrings = false)]
    [StringLength(100)]
    public string Name { get; init; } = string.Empty;

    public bool Z { get; init; }

    public bool R { get; init; }

    public bool X { get; init; }
}
