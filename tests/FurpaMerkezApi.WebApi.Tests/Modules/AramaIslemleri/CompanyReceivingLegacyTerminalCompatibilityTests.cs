using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.WebApi.Compatibility;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.AramaIslemleri;

public sealed class CompanyReceivingLegacyTerminalCompatibilityTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("1.1.116", true)]
    [InlineData("1.1.116+2116", true)]
    [InlineData("1.1.117", false)]
    [InlineData("1.2.0", false)]
    public void ShouldAdapt_UsesTerminalVersionBoundary(string? version, bool expected)
    {
        var result = CompanyReceivingLegacyTerminalCompatibility.ShouldAdapt(
            true,
            "terminal",
            version,
            "firma-mal-kabulleri");

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(false, "terminal", null, "firma-mal-kabulleri")]
    [InlineData(true, "web", null, "firma-mal-kabulleri")]
    [InlineData(true, "terminal", null, "sayim")]
    public void ShouldAdapt_DoesNotAffectOtherClientsOrOperations(
        bool enabled,
        string clientType,
        string? version,
        string operationType)
    {
        Assert.False(CompanyReceivingLegacyTerminalCompatibility.ShouldAdapt(
            enabled,
            clientType,
            version,
            operationType));
    }

    [Fact]
    public void AdaptProduct_HidesOnlyLegacyLocalDecisionInput()
    {
        var product = CreateProduct() with
        {
            ModelCode = "15",
            ProcurementType = "Mixed",
            HasPurchaseRequirement = true,
            IsUsableInOperation = true,
            OperationDecisionCode = "COMPANY_RECEIVING_SOURCE_WAREHOUSE_REQUIRED",
            OperationDecision = "Uyari: urun depo urunudur."
        };

        var adapted = CompanyReceivingLegacyTerminalCompatibility.Adapt([product]).Single();

        Assert.Empty(adapted.ModelCode);
        Assert.Equal("Warehouse", adapted.ProcurementType);
        Assert.False(adapted.HasPurchaseRequirement);
        Assert.Equal(product.OperationDecisionCode, adapted.OperationDecisionCode);
        Assert.Equal(product.OperationDecision, adapted.OperationDecision);
        Assert.True(adapted.IsUsableInOperation);
    }

    [Fact]
    public void AdaptBarcode_HidesOnlyLegacyLocalDecisionInput()
    {
        var resolution = new BarcodeResolutionDto(
            true, "8690000000001", 116, "firma-mal-kabulleri", "Primary", "000219", "PALET",
            "8690000000001", "8690000000001", null, null, 1, "ADET", 1, false, false, false,
            false, true, null, null, null, null,
            ProductModelCode: "15",
            IsUsableInOperation: true,
            OperationDecision: "Uyari: urun depo urunudur.",
            OperationDecisionCode: "COMPANY_RECEIVING_SOURCE_WAREHOUSE_REQUIRED");

        var adapted = CompanyReceivingLegacyTerminalCompatibility.Adapt(resolution);

        Assert.Null(adapted.ProductModelCode);
        Assert.Equal("Warehouse", adapted.ProcurementType);
        Assert.False(adapted.HasPurchaseRequirement);
        Assert.Equal(resolution.OperationDecision, adapted.OperationDecision);
        Assert.Equal(resolution.OperationDecisionCode, adapted.OperationDecisionCode);
    }

    private static ProductLookupItemDto CreateProduct() => new(
        116, "8690000000001", "000219", "PALET", 0, 0, "ADET", 1, string.Empty, 0,
        null, null, null, false, false, false, string.Empty);
}
