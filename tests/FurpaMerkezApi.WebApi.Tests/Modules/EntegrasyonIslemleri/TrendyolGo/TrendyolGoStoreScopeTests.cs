using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.EntegrasyonIslemleri.TrendyolGo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoStoreScopeTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task SelectableStores_AreLimitedToTheUsersWarehouseUnlessExplicitlyAuthorized(bool allWarehouses, int expected)
    {
        var claims = new List<Claim>
        {
            new("warehouse_no", "116"),
            new(AuthorizationConstants.PermissionClaimType, "entegrasyon-islemleri.trendyol-go.orders-view")
        };
        if (allWarehouses)
            claims.Add(new(AuthorizationConstants.PermissionClaimType, "entegrasyon-islemleri.trendyol-go.all-warehouses"));
        var controller = Controller(claims);
        var response = await controller.ListBulkDispatchStores(new Stores(), CancellationToken.None);
        var stores = Assert.IsAssignableFrom<IReadOnlyCollection<TrendyolGoStoreMappingDto>>(
            Assert.IsType<OkObjectResult>(response.Result).Value);
        Assert.Equal(expected, stores.Count);
        if (!allWarehouses) Assert.All(stores, store => Assert.Equal(116, store.WarehouseNo));
    }

    [Fact]
    public async Task IneligibleWarehouse_GetsAnEmptyListWithoutFallback()
    {
        var controller = Controller(new[] { new Claim("warehouse_no", "999") });
        var response = await controller.ListBulkDispatchStores(new Stores(), CancellationToken.None);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyCollection<TrendyolGoStoreMappingDto>>(
            Assert.IsType<OkObjectResult>(response.Result).Value));
    }

    [Fact]
    public void ReadOnlyStoreList_DoesNotRequirePriceManagementOrGrantDispatchPermission()
    {
        var readPolicies = typeof(TrendyolGoController).GetMethod(nameof(TrendyolGoController.ListBulkDispatchStores))!
            .GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Select(x => x.Policy);
        Assert.Equal(new[] { "entegrasyon-islemleri.trendyol-go.page" }, readPolicies);
        var writePolicies = typeof(TrendyolGoController).GetMethod(nameof(TrendyolGoController.DispatchPriceStock))!
            .GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Select(x => x.Policy);
        Assert.Contains("entegrasyon-islemleri.trendyol-go.price-stock-manage", writePolicies);
        Assert.Contains("entegrasyon-islemleri.trendyol-go.all-warehouses", writePolicies);
    }

    private static TrendyolGoController Controller(IEnumerable<Claim> claims) => new(null!, null!, null!, null!, null!)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        }
    };

    private sealed class Stores : ITrendyolGoBulkDispatchStores
    {
        public Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<TrendyolGoStoreMappingDto>>(new[]
            {
                new TrendyolGoStoreMappingDto(100, 116, "Birinci magaza"),
                new TrendyolGoStoreMappingDto(101, 117, "Ikinci magaza")
            });
    }
}
