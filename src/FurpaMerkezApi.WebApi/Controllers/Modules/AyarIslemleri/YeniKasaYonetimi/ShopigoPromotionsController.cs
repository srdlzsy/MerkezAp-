using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.WebApi.Controllers.Modules.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Controllers.Modules.AyarIslemleri.YeniKasaYonetimi;

[ApiController]
[Route("api/ayar-islemleri/yeni-kasa-yonetimi/promosyonlar")]
[Authorize(Policy = "ayar-islemleri.yeni-kasa-yonetimi.list")]
[Authorize(Policy = "ayar-islemleri.yeni-kasa-yonetimi.promosyon-list")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
public sealed class ShopigoPromotionsController(IShopigoPromotionService service)
    : ModuleMenuControllerBase("ayar-islemleri", "AyarIslemleri", "yeni-kasa-yonetimi", "YeniKasaYonetimi")
{
    private const string Prefix = "ayar-islemleri.yeni-kasa-yonetimi.";

    [HttpGet]
    [ProducesResponseType(typeof(PromotionCatalog), StatusCodes.Status200OK)]
    public Task<PromotionCatalog> GetCatalog(CancellationToken ct) => service.CatalogAsync(ct);

    [HttpGet("urunler")]
    [ProducesResponseType(typeof(List<PromotionProduct>), StatusCodes.Status200OK)]
    public Task<List<PromotionProduct>> Products([FromQuery] string? q, [FromQuery] bool blocked, CancellationToken ct) =>
        service.ProductsAsync(q,blocked,ct);

    [HttpPost]
    [Authorize(Policy = Prefix + "promosyon-create")]
    [ProducesResponseType(typeof(PromotionItem), StatusCodes.Status200OK)]
    public Task<PromotionItem> Create([FromBody] PromotionInput request, CancellationToken ct) =>
        service.SaveAsync(null,request,ct);

    [HttpPut("{id:int}")]
    [Authorize(Policy = Prefix + "promosyon-update")]
    [ProducesResponseType(typeof(PromotionItem), StatusCodes.Status200OK)]
    public Task<PromotionItem> Update(int id, [FromBody] PromotionInput request, CancellationToken ct) =>
        service.SaveAsync(id,request,ct);

    [HttpPost("{id:int}/yayinla")]
    [Authorize(Policy = Prefix + "promosyon-publish")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Publish(int id, [FromBody] PromotionChange request, CancellationToken ct)
    {
        await service.ChangeStateAsync(id,request.Version,"publish",ct);
        return NoContent();
    }

    [HttpPost("{id:int}/durdur")]
    [Authorize(Policy = Prefix + "promosyon-publish")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Pause(int id, [FromBody] PromotionChange request, CancellationToken ct)
    {
        await service.ChangeStateAsync(id,request.Version,"pause",ct);
        return NoContent();
    }

    [HttpPost("{id:int}/arsivle")]
    [Authorize(Policy = Prefix + "promosyon-delete")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(int id, [FromBody] PromotionChange request, CancellationToken ct)
    {
        await service.ChangeStateAsync(id,request.Version,"delete",ct);
        return NoContent();
    }

    [HttpPut("haric")]
    [Authorize(Policy = Prefix + "promosyon-haric")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetBlock([FromBody] PromotionBlockChange request, CancellationToken ct)
    {
        await service.BlockAsync(request,ct);
        return NoContent();
    }

    [HttpGet("urun-gruplari/{id:int}")]
    [Authorize(Policy = Prefix + "urun-gruplari")]
    [ProducesResponseType(typeof(List<PromotionMember>), StatusCodes.Status200OK)]
    public Task<List<PromotionMember>> ProductMembers(int id, [FromQuery] string? q, [FromQuery] int offset, CancellationToken ct) =>
        service.MembersAsync(id,"product",q,offset,ct);

    [HttpPost("urun-gruplari")]
    [Authorize(Policy = Prefix + "urun-gruplari")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    public Task<int> SaveProductGroup([FromQuery] int? id, [FromBody] PromotionGroupChange request, CancellationToken ct) =>
        service.SaveGroupAsync(id,request with { Type = "product" },ct);

    [HttpPost("urun-gruplari/{id:int}/arsivle")]
    [Authorize(Policy = Prefix + "urun-gruplari")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ArchiveProductGroup(int id, [FromBody] PromotionChange request, CancellationToken ct)
    {
        await service.DeleteGroupAsync(id,"product",request.Version,ct);
        return NoContent();
    }

    [HttpGet("musteri-gruplari/{id:int}")]
    [Authorize(Policy = Prefix + "musteri-gruplari")]
    [ProducesResponseType(typeof(List<PromotionMember>), StatusCodes.Status200OK)]
    public Task<List<PromotionMember>> CustomerMembers(int id, [FromQuery] string? q, [FromQuery] int offset, CancellationToken ct) =>
        service.MembersAsync(id,"customer",q,offset,ct);

    [HttpPost("musteri-gruplari")]
    [Authorize(Policy = Prefix + "musteri-gruplari")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    public Task<int> SaveCustomerGroup([FromQuery] int? id, [FromBody] PromotionGroupChange request, CancellationToken ct) =>
        service.SaveGroupAsync(id,request with { Type = "customer" },ct);

    [HttpPost("musteri-gruplari/{id:int}/arsivle")]
    [Authorize(Policy = Prefix + "musteri-gruplari")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ArchiveCustomerGroup(int id, [FromBody] PromotionChange request, CancellationToken ct)
    {
        await service.DeleteGroupAsync(id,"customer",request.Version,ct);
        return NoContent();
    }
}
