using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.GreenGrocer.ProductCases;

public sealed class GreenGrocerProductCaseOptionsTests
{
    [Fact]
    public void CaseRequestReference_EnablesReferenceWithoutQuantityConversionOrLinking()
    {
        var options = new GreenGrocerProductCaseOptions
        {
            Enabled = true,
            WorkflowMode = GreenGrocerWorkflowModes.CaseRequestReference,
            OrderLinkingEnabled = true
        };

        Assert.True(options.IsCaseRequestReferenceMode());
        Assert.False(options.IsQuantityConversionEnabled());
        Assert.False(options.IsOrderLinkingEnabled());
    }

    [Fact]
    public void LinkedQuantity_RequiresExplicitOrderLinkingFlag()
    {
        var disabled = new GreenGrocerProductCaseOptions
        {
            Enabled = true,
            WorkflowMode = GreenGrocerWorkflowModes.LinkedQuantity
        };
        var enabled = new GreenGrocerProductCaseOptions
        {
            Enabled = true,
            WorkflowMode = GreenGrocerWorkflowModes.LinkedQuantity,
            OrderLinkingEnabled = true
        };

        Assert.True(disabled.IsQuantityConversionEnabled());
        Assert.False(disabled.IsOrderLinkingEnabled());
        Assert.True(enabled.IsOrderLinkingEnabled());
    }
}
