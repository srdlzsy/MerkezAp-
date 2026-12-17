using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Common;

public sealed class CompanyReceivingWarehouseRouteRulesTests
{
    [Fact]
    public void Evaluate_AllowsModel99AtBranch()
    {
        var decision = CompanyReceivingWarehouseRouteRules.Evaluate(
            116,
            Route("99", receivingWarehouseIsSource: false),
            ["99"]);

        Assert.True(decision.IsAllowed);
        Assert.Null(decision.Code);
    }

    [Fact]
    public void Evaluate_AllowsReceivingAtAssignedSourceWarehouse()
    {
        var decision = CompanyReceivingWarehouseRouteRules.Evaluate(
            50,
            Route("01", true, (50, "MERKEZ DEPO")),
            ["99"]);

        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void Evaluate_RejectsReceivingAtBranchForAssignedModel()
    {
        var decision = CompanyReceivingWarehouseRouteRules.Evaluate(
            116,
            Route("15", false, (53, "ET-SARKUTERI DEPO")),
            ["99"]);

        Assert.False(decision.IsAllowed);
        Assert.Equal(CompanyReceivingWarehouseRouteRules.RejectedDecisionCode, decision.Code);
        Assert.Contains("Depo 53 ET-SARKUTERI DEPO", decision.Reason);
        Assert.Contains("Depo 116", decision.Reason);
    }

    [Fact]
    public void Evaluate_RejectsModel98AtBranchEvenWithoutSourceAssignment()
    {
        var decision = CompanyReceivingWarehouseRouteRules.Evaluate(
            116,
            Route("98", receivingWarehouseIsSource: false),
            ["99"]);

        Assert.False(decision.IsAllowed);
        Assert.Contains("Model 98", decision.Reason);
        Assert.Contains("yalniz 99", decision.Reason);
    }

    [Theory]
    [InlineData(0, true, true, true)]
    [InlineData(0.0000001, true, true, true)]
    [InlineData(1, true, true, false)]
    [InlineData(0, false, true, false)]
    [InlineData(0, true, false, false)]
    public void CanUseZeroAcceptanceReturn_RequiresZeroQuantityAndBothSwitches(
        double acceptedQuantity,
        bool featureEnabled,
        bool autoReturnEnabled,
        bool expected)
    {
        var result = CompanyReceivingWarehouseRouteRules.CanUseZeroAcceptanceReturn(
            acceptedQuantity,
            featureEnabled,
            autoReturnEnabled);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void BuildZeroAcceptanceReason_ExplainsFullReturnFlow()
    {
        var decision = CompanyReceivingWarehouseRouteRules.Evaluate(
            116,
            Route("15", false, (53, "ET-SARKUTERI DEPO")),
            ["99"]);

        var reason = CompanyReceivingWarehouseRouteRules.BuildZeroAcceptanceReason(decision);

        Assert.Contains("fiili kabulu 0", reason);
        Assert.Contains("firma iadesi", reason);
        Assert.Contains("manuel gonderilir", reason);
    }

    [Theory]
    [InlineData("firma-mal-kabul")]
    [InlineData("firma-mal-kabulleri")]
    [InlineData("company-receiving")]
    public void IsCompanyReceivingContext_RecognizesOnlyCompanyReceivingCodes(string value)
    {
        Assert.True(CompanyReceivingWarehouseRouteRules.IsCompanyReceivingContext(value));
        Assert.False(CompanyReceivingWarehouseRouteRules.IsCompanyReceivingContext("depo-mal-kabulleri"));
        Assert.False(CompanyReceivingWarehouseRouteRules.IsCompanyReceivingContext("receiving"));
    }

    private static CompanyReceivingWarehouseRouteSnapshot Route(
        string modelCode,
        bool receivingWarehouseIsSource,
        params (int WarehouseNo, string WarehouseName)[] warehouses) =>
        new(
            "000219",
            "PALET",
            modelCode,
            receivingWarehouseIsSource,
            warehouses
                .Select(item => new ProductSourceWarehouseDto(item.WarehouseNo, item.WarehouseName))
                .ToArray());
}
