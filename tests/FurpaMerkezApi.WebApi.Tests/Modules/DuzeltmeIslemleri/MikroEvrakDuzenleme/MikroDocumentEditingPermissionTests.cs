using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed class MikroDocumentEditingPermissionTests
{
    public static TheoryData<string, string> ActionPolicies => new()
    {
        { nameof(MikroEvrakDuzenlemeController.SearchStockCards), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-card-view" },
        { nameof(MikroEvrakDuzenlemeController.UpdateStockCard), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-card-manage" },
        { nameof(MikroEvrakDuzenlemeController.GetWarehouseCard), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-card-view" },
        { nameof(MikroEvrakDuzenlemeController.GetCustomerCard), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-card-view" },
        { nameof(MikroEvrakDuzenlemeController.GetStockMovementDocument), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-view" },
        { nameof(MikroEvrakDuzenlemeController.DeleteStockMovementDocument), "duzeltme-islemleri.mikro-evrak-duzenleme.stock-movement-delete" },
        { nameof(MikroEvrakDuzenlemeController.GetInventoryCountDocument), "duzeltme-islemleri.mikro-evrak-duzenleme.inventory-count-view" },
        { nameof(MikroEvrakDuzenlemeController.GetCustomerMovementDocument), "duzeltme-islemleri.mikro-evrak-duzenleme.customer-movement-view" },
        { nameof(MikroEvrakDuzenlemeController.GetCompanyOrderDocument), "duzeltme-islemleri.mikro-evrak-duzenleme.company-order-view" },
        { nameof(MikroEvrakDuzenlemeController.GetWarehouseOrderDocument), "duzeltme-islemleri.mikro-evrak-duzenleme.warehouse-order-view" },
        { nameof(MikroEvrakDuzenlemeController.GetBanknoteTrack), "duzeltme-islemleri.mikro-evrak-duzenleme.banknote-track-view" }
    };

    [Fact]
    public void PermissionCatalog_ContainsTabActionsAndNoLegacyActions()
    {
        var actions = PermissionCatalog.Definitions
            .Where(item => item.ModuleCode == "duzeltme-islemleri" && item.MenuCode == "mikro-evrak-duzenleme")
            .Select(item => item.ActionCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("stock-card-view", actions);
        foreach (var permission in new[] { "price-view", "price-manage", "price-history-view", "price-bulk-manage",
                     "price-delete", "price-general-manage", "price-all-warehouses" })
            Assert.Contains(permission, actions);
        Assert.Contains("stock-movement-delete", actions);
        Assert.Contains("banknote-track-manage", actions);
        Assert.DoesNotContain("list", actions);
        Assert.DoesNotContain("detail", actions);
        Assert.DoesNotContain("update", actions);
        Assert.DoesNotContain("delete", actions);
    }

    [Theory]
    [MemberData(nameof(ActionPolicies))]
    public void ControllerAction_RequiresItsTabPermission(string methodName, string policy)
    {
        var method = typeof(MikroEvrakDuzenlemeController).GetMethod(methodName);

        Assert.NotNull(method);
        var policies = method!
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>()
            .Select(attribute => attribute.Policy)
            .ToArray();

        Assert.Contains(policy, policies);
    }
}
