using System.Reflection;
using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.KasaIslemleri;

public sealed class YeniKasaAnalizleriControllerTests
{
    [Theory]
    [InlineData("kasa-islemleri.yeni-kasa-analizleri.list", 101)]
    [InlineData("kasa-islemleri.kasa-cirolari.all-warehouses", 101)]
    [InlineData("kasa-islemleri.yeni-kasa-analizleri.all-warehouses", null)]
    public async Task ScopeAppliesToPaymentListAndUuidLookup(string permission, int? expected)
    {
        var service = DispatchProxy.Create<IYeniKasaAnalizleriService, CaptureScope>();
        var capture = (CaptureScope)(object)service;
        var controller = new YeniKasaAnalizleriController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("warehouse_no", "101"),
                        new Claim(AuthorizationConstants.PermissionClaimType, permission)
                    }, "test"))
                }
            }
        };

        await controller.OdemeTipleri(new() { StartDate = DateTime.Today, EndDate = DateTime.Today }, default);
        await controller.FisDetay(new() { Uuid = "abc" }, default);
        await controller.DashboardOzeti(new() { StartDate = DateTime.Today, EndDate = DateTime.Today }, default);
        await controller.Subeler(default);
        Assert.Equal(new int?[] { expected, expected, expected, expected }, capture.Scopes);
        if (expected.HasValue)
        {
            await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
                controller.FisDetay(new() { Uuid = "abc", WarehouseNo = 102 }, default));
        }
    }

    public class CaptureScope : DispatchProxy
    {
        public List<int?> Scopes { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IYeniKasaAnalizleriService.GetSubelerAsync))
            {
                Scopes.Add((int?)args![0]);
                return Task.FromResult<IReadOnlyCollection<YeniKasaSubeDto>>([]);
            }
            if (args![0] is YeniKasaFisDetayRequest detail)
            {
                Scopes.Add(detail.WarehouseNo);
                return Task.FromResult<YeniKasaFisDetayDto?>(null);
            }

            Scopes.Add(((YeniKasaAnalizRequest)args[0]!).WarehouseNo);
            if (targetMethod!.Name == nameof(IYeniKasaAnalizleriService.GetDashboardOzetiAsync))
            {
                return Task.FromResult<YeniKasaDashboardOzetDto>(null!);
            }
            return Task.FromResult<IReadOnlyCollection<YeniKasaPaymentMethodItemDto>>([]);
        }
    }
}
