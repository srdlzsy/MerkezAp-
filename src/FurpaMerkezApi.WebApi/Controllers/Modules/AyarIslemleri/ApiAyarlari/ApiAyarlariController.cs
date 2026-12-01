using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using FurpaMerkezApi.WebApi.Extensions;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.AyarIslemleri.ApiAyarlari;

[ApiController]
[Route("api/ayar-islemleri/api-ayarlari")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class ApiAyarlariController(IApiRuntimeSettingsService settingsService)
    : ModuleMenuControllerBase("ayar-islemleri", "AyarIslemleri", "api-ayarlari", "ApiAyarlari")
{
    private const string ListPolicy = "ayar-islemleri.api-ayarlari.list";
    private const string DetailPolicy = "ayar-islemleri.api-ayarlari.detail";
    private const string UpdatePolicy = "ayar-islemleri.api-ayarlari.update";
    private const string CriticalSettingsPermission = "ayar-islemleri.api-ayarlari.critical-settings";

    [HttpGet]
    [Authorize(Policy = ListPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<ApiRuntimeSettingSectionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<ApiRuntimeSettingSectionDto>>> List(
        CancellationToken cancellationToken) =>
        Ok(await settingsService.ListAsync(cancellationToken));

    [HttpGet("bolumler/{sectionName}")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(ApiRuntimeSettingSectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiRuntimeSettingSectionDto>> Detail(
        [Required] string sectionName,
        CancellationToken cancellationToken) =>
        Ok(await settingsService.GetAsync(sectionName, cancellationToken));

    [HttpGet("bolumler/{sectionName}/gecmis")]
    [Authorize(Policy = DetailPolicy)]
    [ProducesResponseType(typeof(IReadOnlyCollection<ApiRuntimeSettingAuditDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyCollection<ApiRuntimeSettingAuditDto>>> History(
        [Required] string sectionName,
        [FromQuery, Range(1, 200)] int take = 50,
        CancellationToken cancellationToken = default) =>
        Ok(await settingsService.GetHistoryAsync(sectionName, take, cancellationToken));

    [HttpPut("bolumler/{sectionName}")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(ApiRuntimeSettingSectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiRuntimeSettingSectionDto>> Update(
        [Required] string sectionName,
        [FromBody] ApiRuntimeSettingUpdateRequest request,
        CancellationToken cancellationToken)
    {
        await EnsureCriticalPermissionAsync(sectionName, cancellationToken);
        return Ok(await settingsService.UpdateAsync(
            sectionName,
            request,
            ResolveActor(),
            cancellationToken));
    }

    [HttpPost("bolumler/{sectionName}/varsayilana-don")]
    [Authorize(Policy = UpdatePolicy)]
    [ProducesResponseType(typeof(ApiRuntimeSettingSectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiRuntimeSettingSectionDto>> Reset(
        [Required] string sectionName,
        [FromBody] ApiRuntimeSettingResetRequest request,
        CancellationToken cancellationToken)
    {
        await EnsureCriticalPermissionAsync(sectionName, cancellationToken);
        return Ok(await settingsService.ResetAsync(
            sectionName,
            request,
            ResolveActor(),
            cancellationToken));
    }

    private async Task EnsureCriticalPermissionAsync(string sectionName, CancellationToken cancellationToken)
    {
        var section = await settingsService.GetAsync(sectionName, cancellationToken);
        if (section.IsCritical && !User.HasPermission(CriticalSettingsPermission))
        {
            throw new ForbiddenAccessException(
                $"Bu kritik API ayarini degistirmek icin '{CriticalSettingsPermission}' yetkisi gerekir.");
        }
    }

    private string ResolveActor() =>
        User.Identity?.Name ?? User.GetRequiredUserId().ToString("D");
}
