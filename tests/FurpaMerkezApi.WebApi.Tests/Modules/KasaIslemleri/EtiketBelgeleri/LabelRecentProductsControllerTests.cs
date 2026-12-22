using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Products;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class LabelRecentProductsControllerTests
{
    [Fact]
    public async Task DefaultRequest_UsesSessionWarehouseAnd200Products()
    {
        var service = new RecordingUseCase();
        var controller = CreateController(service);
        var result = await controller.ListRecentProducts(null, null, CancellationToken.None);
        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(new LabelRecentProductRequest(116, 200), service.Request);
        var method = typeof(EtiketBelgeleriController).GetMethod(nameof(EtiketBelgeleriController.ListRecentProducts))!;
        var authorization = Assert.Single(method.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>());
        Assert.Equal("kasa-islemleri.etiket-belgeleri.list", authorization.Policy);
    }

    [Fact]
    public async Task OtherWarehouse_IsRejectedWithoutScopePermission()
    {
        var service = new RecordingUseCase();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            CreateController(service).ListRecentProducts(117, 200, CancellationToken.None));
        Assert.Null(service.Request);
    }

    [Fact]
    public async Task AllWarehousesPermission_AllowsRequestedWarehouseAndCount()
    {
        var service = new RecordingUseCase();
        await CreateController(service, "kasa-islemleri.etiket-belgeleri.all-warehouses")
            .ListRecentProducts(117, 350, CancellationToken.None);
        Assert.Equal(new LabelRecentProductRequest(117, 350), service.Request);
    }

    private static EtiketBelgeleriController CreateController(RecordingUseCase service, params string[] permissions)
    {
        var claims = new List<Claim> { new("warehouse_no", "116") };
        claims.AddRange(permissions.Select(permission => new Claim(AuthorizationConstants.PermissionClaimType, permission)));
        return new EtiketBelgeleriController(null!, null!, null!, null!, null!, null!, service, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) } }
        };
    }

    private sealed class RecordingUseCase : IListLabelRecentProductsUseCase
    {
        public LabelRecentProductRequest? Request { get; private set; }
        public Task<IReadOnlyCollection<LabelDocumentProductDto>> ExecuteAsync(LabelRecentProductRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult<IReadOnlyCollection<LabelDocumentProductDto>>([]);
        }
    }
}
