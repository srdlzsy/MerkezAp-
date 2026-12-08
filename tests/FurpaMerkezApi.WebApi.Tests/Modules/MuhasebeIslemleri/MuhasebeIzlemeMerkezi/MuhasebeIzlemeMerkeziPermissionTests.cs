using FurpaMerkezApi.Application.Security;
using FurpaMerkezApi.WebApi.Controllers.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public sealed class MuhasebeIzlemeMerkeziPermissionTests
{
    [Fact]
    public void PermissionCatalog_ContainsReadOnlyMonitoringActions()
    {
        var actions = PermissionCatalog.Definitions
            .Where(definition =>
                definition.ModuleCode == "muhasebe-islemleri" &&
                definition.MenuCode == "muhasebe-izleme-merkezi")
            .Select(definition => definition.ActionCode)
            .Order()
            .ToArray();

        Assert.Equal(["all-warehouses", "detail", "list", "page"], actions);
    }

    [Theory]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetDailyOverview), "muhasebe-islemleri.muhasebe-izleme-merkezi.list")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetPosReconciliation), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetZReportReconciliation), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetPeriodAnalysis), "muhasebe-islemleri.muhasebe-izleme-merkezi.list")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetCollectionBankReconciliation), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetVatCrossCheck), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetEDocumentIntegrity), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetJournalHealth), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetJournalDetail), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    [InlineData(nameof(MuhasebeIzlemeMerkeziController.GetInventoryLogisticsImpact), "muhasebe-islemleri.muhasebe-izleme-merkezi.detail")]
    public void ControllerActions_RequireExpectedPolicies(string methodName, string expectedPolicy)
    {
        var authorizeAttribute = typeof(MuhasebeIzlemeMerkeziController)
            .GetMethods()
            .Single(method => method.Name == methodName)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>()
            .Single();

        Assert.Equal(expectedPolicy, authorizeAttribute.Policy);
    }
}
