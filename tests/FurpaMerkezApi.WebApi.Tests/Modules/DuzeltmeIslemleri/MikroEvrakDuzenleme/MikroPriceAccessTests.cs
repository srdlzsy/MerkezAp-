using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.WebApi.Controllers.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed class MikroPriceAccessTests
{
    [Theory]
    [InlineData(nameof(MikroEvrakDuzenlemeController.GetPriceHistory), "price-history-view")]
    [InlineData(nameof(MikroEvrakDuzenlemeController.GetStockSalesPrices), "price-view")]
    [InlineData(nameof(MikroEvrakDuzenlemeController.PreviewPrices), "price-manage")]
    [InlineData(nameof(MikroEvrakDuzenlemeController.SavePrices), "price-manage")]
    [InlineData(nameof(MikroEvrakDuzenlemeController.UpsertStockSalesPrice), "price-manage")]
    [InlineData(nameof(MikroEvrakDuzenlemeController.BulkUpsertStockSalesPrice), "price-bulk-manage")]
    [InlineData(nameof(MikroEvrakDuzenlemeController.DeleteStockSalesPrice), "price-delete")]
    public void PriceEndpoints_RequireExplicitPolicy(string action, string policy)
    {
        var attributes = typeof(MikroEvrakDuzenlemeController).GetMethod(action)!
            .GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>();
        Assert.Contains(attributes, a => a.Policy == $"duzeltme-islemleri.mikro-evrak-duzenleme.{policy}");
    }

    [Fact]
    public async Task PriceScope_BlocksOtherStores_GeneralAndBulkBeforeDatabaseAccess()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("warehouse_no", "101")], "test"));
        var controller = new MikroEvrakDuzenlemeController(null!, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
        };
        foreach (var no in new[] { 0, 102 })
        {
            var body = new PriceChangeRequest([new("006600", 440)], [no], 3);
            Assert.IsType<ForbidResult>((await controller.PreviewPrices(body, default)).Result);
            Assert.IsType<ForbidResult>((await controller.SavePrices(body, default)).Result);
            Assert.IsType<ForbidResult>((await controller.GetStockSalesPrices("006600", no, default)).Result);
            Assert.IsType<ForbidResult>((await controller.GetPriceHistory("006600", no, 3, default)).Result);
        }
        var bulk = new PriceChangeRequest([new("006600", 440), new("001234", 50)], [101], 3);
        Assert.IsType<ForbidResult>((await controller.SavePrices(bulk, default)).Result);
    }
}
