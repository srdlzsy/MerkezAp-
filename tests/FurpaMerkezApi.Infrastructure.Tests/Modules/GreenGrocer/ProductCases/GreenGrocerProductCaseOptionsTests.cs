using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.GreenGrocer.ProductCases;

public sealed class GreenGrocerProductCaseOptionsTests
{
    [Theory]
    [InlineData(false, GreenGrocerWorkflowModes.Disabled, false, false, false)]
    [InlineData(true, GreenGrocerWorkflowModes.Disabled, false, false, false)]
    [InlineData(true, GreenGrocerWorkflowModes.CaseRequestReference, true, false, false)]
    [InlineData(true, GreenGrocerWorkflowModes.CaseToEstimatedQuantity, true, true, false)]
    [InlineData(true, GreenGrocerWorkflowModes.LinkedQuantity, true, true, true)]
    [InlineData(true, "Unknown", false, false, false)]
    public void WorkflowModes_ExposeOnlyTheirOwnEffectiveCapabilities(
        bool enabled,
        string workflowMode,
        bool expectedWorkflowEnabled,
        bool expectedQuantityConversionEnabled,
        bool expectedOrderLinkingEnabled)
    {
        var options = new GreenGrocerProductCaseOptions
        {
            Enabled = enabled,
            WorkflowMode = workflowMode,
            OrderLinkingEnabled = true
        };

        Assert.Equal(expectedWorkflowEnabled, options.IsWorkflowEnabled());
        Assert.Equal(expectedQuantityConversionEnabled, options.IsQuantityConversionEnabled());
        Assert.Equal(expectedOrderLinkingEnabled, options.IsOrderLinkingEnabled());
    }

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
        Assert.True(options.IsWorkflowEnabled());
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
