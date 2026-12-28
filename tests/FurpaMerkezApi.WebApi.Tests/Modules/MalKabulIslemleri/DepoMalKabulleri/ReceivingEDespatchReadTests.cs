using System.Reflection;
using System.Security.Claims;
using FurpaMerkezApi.Application.Abstractions.Services;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.DepoMalKabulleri.Detail;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.Common;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.MalKabulIslemleri.DepoMalKabulleri;
using FurpaMerkezApi.WebApi.Controllers.Modules.SevkIslemleri.DepolarArasiSevkler;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.MalKabulIslemleri.DepoMalKabulleri;

public sealed class ReceivingEDespatchReadTests
{
    private const string ListPolicy = "mal-kabul-islemleri.depo-mal-kabulleri.list";
    private const string UpdatePolicy = "mal-kabul-islemleri.depo-mal-kabulleri.update";
    private const string CreatePolicy = "mal-kabul-islemleri.depo-mal-kabulleri.create";
    private const string ReceivingAllWarehouses = "mal-kabul-islemleri.depo-mal-kabulleri.all-warehouses";
    private const string OutgoingDetailPolicy = "sevk-islemleri.giden-depolar-arasi-sevkler.detail";
    private const string OutgoingAllWarehouses = "sevk-islemleri.giden-depolar-arasi-sevkler.all-warehouses";

    [Theory]
    [InlineData(nameof(DepoMalKabulleriController.GetEDespatchPdf), "pdf")]
    [InlineData(nameof(DepoMalKabulleriController.GetEDespatchHtml), "html")]
    public void ViewRoutes_RequireOnlyReceivingListPermission(string methodName, string format)
    {
        var method = typeof(DepoMalKabulleriController).GetMethod(methodName)!;

        Assert.Equal(ListPolicy, Assert.Single(method.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        Assert.Equal($"{{documentSerie}}/{{documentOrderNo:int}}/e-irsaliye/{format}",
            Assert.Single(method.GetCustomAttributes<HttpGetAttribute>()).Template);
        Assert.True(method.GetCustomAttribute<ResponseCacheAttribute>()!.NoStore);
        Assert.Empty(method.GetCustomAttributes<AllowAnonymousAttribute>());
    }

    [Theory]
    [InlineData(ListPolicy, true)]
    [InlineData(CreatePolicy, false)]
    [InlineData(UpdatePolicy, false)]
    [InlineData(OutgoingDetailPolicy, false)]
    [InlineData("", false)]
    public async Task ReadAuthorization_DoesNotDependOnReceivingWriteOrOutgoingPermissions(string permission, bool allowed)
    {
        var user = Principal(permission.Length > 0 ? [permission] : []);
        var context = new AuthorizationHandlerContext([new PermissionRequirement(ListPolicy)], user, null);

        await new PermissionAuthorizationHandler().HandleAsync(context);

        Assert.Equal(allowed, context.HasSucceeded);
    }

    [Fact]
    public async Task ReadOnlyViewer_CannotAuthorizeAcceptanceOrShipmentViews()
    {
        var user = Principal([ListPolicy]);
        var acceptMethod = typeof(DepoMalKabulleriController).GetMethod(nameof(DepoMalKabulleriController.AcceptWarehouseReceiving))!;
        var outgoingMethod = typeof(DepolarArasiSevklerController).GetMethod(nameof(DepolarArasiSevklerController.GetOutgoingEDespatchPdf))!;
        Assert.Equal(UpdatePolicy, Assert.Single(acceptMethod.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        Assert.Equal(OutgoingDetailPolicy, Assert.Single(outgoingMethod.GetCustomAttributes<AuthorizeAttribute>()).Policy);
        foreach (var policy in new[] { UpdatePolicy, CreatePolicy, OutgoingDetailPolicy })
        {
            var context = new AuthorizationHandlerContext([new PermissionRequirement(policy)], user, null);
            await new PermissionAuthorizationHandler().HandleAsync(context);
            Assert.False(context.HasSucceeded);
        }
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, 120)]
    [InlineData(true, null)]
    [InlineData(true, 120)]
    public async Task OwnIncomingDocument_UsesTargetScopeAndStoredSourceForRendition(bool html, int? warehouseNo)
    {
        var (controller, receiving, renditions) = Create();

        var result = await Read(controller, html, warehouseNo);

        var lookup = Assert.Single(receiving.Requests);
        Assert.Equal(120, lookup.WarehouseNo);
        Assert.Equal("F50", lookup.DocumentSerie);
        Assert.Equal(123, lookup.DocumentOrderNo);
        var view = Assert.Single(renditions.Requests);
        Assert.Equal(50, view.WarehouseNo);
        Assert.Equal(EDespatchDocumentType.InterWarehouseShipment, view.DocumentType);
        Assert.Equal("F50", view.DocumentSerie);
        Assert.Equal(123, view.DocumentOrderNo);
        if (html)
        {
            var response = Assert.IsType<DocumentHtmlResponse>(Assert.IsType<OkObjectResult>(result).Value);
            Assert.Equal("<html>receiving</html>", response.HtmlContent);
            Assert.Equal(1, renditions.HtmlReads);
            Assert.Equal(0, renditions.PdfReads);
        }
        else
        {
            var response = Assert.IsType<FileContentResult>(result);
            Assert.Equal("application/pdf", response.ContentType);
            Assert.Equal("test-pdf"u8.ToArray(), response.FileContents);
            Assert.Equal("inline; filename=\"document.pdf\"", controller.Response.Headers.ContentDisposition.ToString());
            Assert.Equal(1, renditions.PdfReads);
            Assert.Equal(0, renditions.HtmlReads);
        }
    }

    [Theory]
    [InlineData(false, 50)]
    [InlineData(true, 50)]
    [InlineData(false, 121)]
    [InlineData(true, 121)]
    public async Task ForeignWarehouseQuery_IsDeniedBeforeAnyDocumentLookup(bool html, int warehouseNo)
    {
        var (controller, receiving, renditions) = Create();

        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Read(controller, html, warehouseNo));

        Assert.Empty(receiving.Requests);
        Assert.Empty(renditions.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignDocumentTarget_IsDeniedBeforeRenditionRead(bool html)
    {
        var (controller, receiving, renditions) = Create(targetWarehouseNo: 121);

        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Read(controller, html, 120));

        Assert.Equal(120, Assert.Single(receiving.Requests).WarehouseNo);
        Assert.Empty(renditions.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingReceivingDocument_DoesNotFallBackToUnscopedRendition(bool html)
    {
        var (controller, receiving, renditions) = Create();
        receiving.NotFound = true;

        await Assert.ThrowsAsync<KeyNotFoundException>(() => Read(controller, html, 120));

        Assert.Single(receiving.Requests);
        Assert.Empty(renditions.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceivingAllWarehouses_StillRequiresMatchingDocumentTarget(bool html)
    {
        var (controller, receiving, renditions) = Create(targetWarehouseNo: 121, extraPermission: ReceivingAllWarehouses);

        await Read(controller, html, 121);

        Assert.Equal(121, Assert.Single(receiving.Requests).WarehouseNo);
        Assert.Equal(50, Assert.Single(renditions.Requests).WarehouseNo);
        renditions.Requests.Clear();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Read(controller, html, 122));
        Assert.Empty(renditions.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrelatedAllWarehousesPermission_CannotWidenReceivingScope(bool html)
    {
        var (controller, receiving, renditions) = Create(extraPermission: OutgoingAllWarehouses);

        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Read(controller, html, 121));

        Assert.Empty(receiving.Requests);
        Assert.Empty(renditions.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncomingReturn_UsesWarehouseReturnRenditionIdentity(bool html)
    {
        var (controller, _, renditions) = Create(isReturn: true);

        await Read(controller, html, 120);

        Assert.Equal(EDespatchDocumentType.WarehouseReturn, Assert.Single(renditions.Requests).DocumentType);
    }

    private static async Task<IActionResult> Read(DepoMalKabulleriController controller, bool html, int? warehouseNo) =>
        html ? (await controller.GetEDespatchHtml("F50", 123, warehouseNo, CancellationToken.None)).Result!
            : await controller.GetEDespatchPdf("F50", 123, warehouseNo, CancellationToken.None);

    private static (DepoMalKabulleriController, ReceivingDetailStub, RenditionStub) Create(
        int targetWarehouseNo = 120, bool isReturn = false, string? extraPermission = null)
    {
        var receiving = new ReceivingDetailStub(new WarehouseShippingDetailDto(new WarehouseShippingHeaderDto(
            null, null, "FRM123", "F50", 123, 50, "Source", targetWarehouseNo, "Target", 60, 0, isReturn,
            string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, [], 0, 0, 0), []));
        var renditions = new RenditionStub();
        var permissions = extraPermission is null ? new[] { ListPolicy } : new[] { ListPolicy, extraPermission };
        var controller = new DepoMalKabulleriController(null!, receiving, null!, null!, null!, renditions)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = Principal(permissions) }
            }
        };
        return (controller, receiving, renditions);
    }

    private static ClaimsPrincipal Principal(IEnumerable<string> permissions) => new(new ClaimsIdentity(
        new[] { new Claim("warehouse_no", "120") }
            .Concat(permissions.Select(permission => new Claim(AuthorizationConstants.PermissionClaimType, permission))), "Test"));

    private sealed class ReceivingDetailStub(WarehouseShippingDetailDto detail) : IGetPendingWarehouseReceivingDetailUseCase
    {
        public List<WarehouseShippingDetailRequest> Requests { get; } = [];
        public bool NotFound { get; set; }

        public async Task<IncomingEDespatchIdentity> ResolveEDespatchAsync(WarehouseShippingDetailRequest request, CancellationToken cancellationToken)
        {
            var header = (await ExecuteAsync(request, cancellationToken)).Header;
            return new(header.TargetWarehouseNo, header.SourceWarehouseNo, header.DocumentSerie,
                header.DocumentOrderNo, header.IsReturn);
        }

        public Task<WarehouseShippingDetailDto> ExecuteAsync(WarehouseShippingDetailRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return NotFound ? Task.FromException<WarehouseShippingDetailDto>(new KeyNotFoundException()) : Task.FromResult(detail);
        }
    }

    private sealed class RenditionStub : IEDespatchService
    {
        public List<GetEDespatchPdfRequest> Requests { get; } = [];
        public int PdfReads { get; private set; }
        public int HtmlReads { get; private set; }

        public Task<GetEDespatchPdfResponse> GetPdfAsync(GetEDespatchPdfRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            PdfReads++;
            return Task.FromResult(new GetEDespatchPdfResponse("document.pdf", "test-pdf"u8.ToArray()));
        }

        public Task<DocumentHtmlResponse> GetHtmlAsync(GetEDespatchPdfRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            HtmlReads++;
            return Task.FromResult(new DocumentHtmlResponse("<html>receiving</html>"));
        }

        public Task<SendEDespatchResponse> SendAsync(SendEDespatchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Receiving views must not send e-despatches.");

        public Task<GetEDespatchStatusResponse> GetStatusAsync(GetEDespatchStatusRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Receiving views must not change or poll submission state.");
    }
}
