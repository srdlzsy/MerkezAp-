using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.EntegrasyonIslemleri.TrendyolGo;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoPermissionTests
{
    public static TheoryData<string, string> ActionPolicies => new()
    {
        { nameof(TrendyolGoController.GetStatus), "entegrasyon-islemleri.trendyol-go.page" },
        { nameof(TrendyolGoController.ListStores), "entegrasyon-islemleri.trendyol-go.page" },
        { nameof(TrendyolGoController.ListBulkDispatchStores), "entegrasyon-islemleri.trendyol-go.page" },
        { nameof(TrendyolGoController.ListOrders), "entegrasyon-islemleri.trendyol-go.orders-view" },
        { nameof(TrendyolGoController.AcceptOrder), "entegrasyon-islemleri.trendyol-go.orders-manage" },
        { nameof(TrendyolGoController.ListClaims), "entegrasyon-islemleri.trendyol-go.claims-view" },
        { nameof(TrendyolGoController.DispatchPriceStock), "entegrasyon-islemleri.trendyol-go.price-stock-manage" },
        { nameof(TrendyolGoController.ListProducts), "entegrasyon-islemleri.trendyol-go.store-products-view" },
        { nameof(TrendyolGoController.PreviewCatalog), "entegrasyon-islemleri.trendyol-go.catalog-view" },
        { nameof(TrendyolGoController.ReviewIssues), "entegrasyon-islemleri.trendyol-go.workflows-view" },
        { nameof(TrendyolGoController.ReviewIssues), "entegrasyon-islemleri.trendyol-go.all-warehouses" },
        { nameof(TrendyolGoController.ReviewIssues), "entegrasyon-islemleri.trendyol-go.catalog-view" },
        { nameof(TrendyolGoController.ReviewIssues), "entegrasyon-islemleri.trendyol-go.price-stock-view" },
        { nameof(TrendyolGoController.ListBatchWorkflows), "entegrasyon-islemleri.trendyol-go.workflows-view" },
        { nameof(TrendyolGoController.GetManagementOverview), "entegrasyon-islemleri.trendyol-go.management-view" },
        { nameof(TrendyolGoController.GetBranchPosDailyTotals), "entegrasyon-islemleri.trendyol-go.management-view" },
        { nameof(TrendyolGoController.CheckBranchConnections), "entegrasyon-islemleri.trendyol-go.management-view" },
        { nameof(TrendyolGoController.GetOrdersByPackageIds), "entegrasyon-islemleri.trendyol-go.advanced-view" }
    };

    [Fact]
    public void PermissionCatalog_ContainsGranularActionsAndNoLegacyActions()
    {
        var actions = PermissionCatalog.Definitions
            .Where(item => item.ModuleCode == "entegrasyon-islemleri" && item.MenuCode == "trendyol-go")
            .Select(item => item.ActionCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("orders-view", actions);
        Assert.Contains("management-manage", actions);
        Assert.Contains("all-warehouses", actions);
        Assert.DoesNotContain("list", actions);
        Assert.DoesNotContain("detail", actions);
        Assert.DoesNotContain("update", actions);
    }

    [Theory]
    [MemberData(nameof(ActionPolicies))]
    public void ControllerAction_RequiresItsSectionPermission(string methodName, string policy)
    {
        var method = typeof(TrendyolGoController).GetMethod(methodName);

        Assert.NotNull(method);
        Assert.Contains(policy, GetPolicies(method!));
    }

    [Theory]
    [InlineData(nameof(TrendyolGoController.GetManagementOverview))]
    [InlineData(nameof(TrendyolGoController.GetBranchPosDailyTotals))]
    [InlineData(nameof(TrendyolGoController.CheckBranchConnections))]
    [InlineData(nameof(TrendyolGoController.DispatchPriceStock))]
    [InlineData(nameof(TrendyolGoController.ListClaims))]
    public void CentralAction_AlsoRequiresAllWarehousesPermission(string methodName)
    {
        var method = typeof(TrendyolGoController).GetMethod(methodName);

        Assert.NotNull(method);
        Assert.Contains("entegrasyon-islemleri.trendyol-go.all-warehouses", GetPolicies(method!));
    }

    private static string?[] GetPolicies(System.Reflection.MethodInfo method) =>
        method.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>()
            .Select(attribute => attribute.Policy)
            .ToArray();
}
