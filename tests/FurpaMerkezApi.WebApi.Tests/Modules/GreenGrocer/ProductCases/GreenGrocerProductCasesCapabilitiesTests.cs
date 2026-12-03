using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.WebApi.Controllers.Modules.GreenGrocer.ProductCases;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.GreenGrocer.ProductCases;

public sealed class GreenGrocerProductCasesCapabilitiesTests
{
    [Theory]
    [InlineData(false, GreenGrocerWorkflowModes.LinkedQuantity, true, false, false, false, false)]
    [InlineData(true, GreenGrocerWorkflowModes.Disabled, false, false, false, false, false)]
    [InlineData(true, GreenGrocerWorkflowModes.CaseRequestReference, false, false, true, false, false)]
    [InlineData(true, GreenGrocerWorkflowModes.CaseToEstimatedQuantity, false, true, true, true, false)]
    [InlineData(true, GreenGrocerWorkflowModes.LinkedQuantity, false, true, true, true, false)]
    [InlineData(true, GreenGrocerWorkflowModes.LinkedQuantity, true, true, true, true, true)]
    [InlineData(true, "Unknown", true, false, false, false, false)]
    public void Capabilities_ReportsEffectiveWorkflowMode(
        bool enabled,
        string workflowMode,
        bool orderLinkingEnabled,
        bool expectedLegacyEnabled,
        bool expectedWorkflowEnabled,
        bool expectedQuantityConversionEnabled,
        bool expectedOrderLinkingEnabled)
    {
        var options = new GreenGrocerProductCaseOptions
        {
            Enabled = enabled,
            WorkflowMode = workflowMode,
            OrderLinkingEnabled = orderLinkingEnabled,
            RequireOrderUserManualApproval = true,
            AuthDbProfileStorageEnabled = true,
            AuthDbTrackingEnabled = true,
            SourceWarehouseNo = 60
        };
        var controller = new GreenGrocerProductCasesController(
            null!,
            new StaticOptionsMonitor<GreenGrocerProductCaseOptions>(options));

        var result = Assert.IsType<OkObjectResult>(controller.Capabilities().Result);
        var capabilities = Assert.IsType<GreenGrocerProductCaseCapabilitiesDto>(result.Value);

        Assert.Equal(expectedLegacyEnabled, capabilities.Enabled);
        Assert.Equal(expectedWorkflowEnabled, capabilities.WorkflowEnabled);
        Assert.Equal(expectedQuantityConversionEnabled, capabilities.QuantityConversionEnabled);
        Assert.Equal(expectedOrderLinkingEnabled, capabilities.OrderLinkingEnabled);
        Assert.Equal(expectedQuantityConversionEnabled, capabilities.RequireOrderUserManualApproval);
        Assert.Equal(expectedQuantityConversionEnabled, capabilities.AuthDbProfileStorageEnabled);
        Assert.Equal(expectedQuantityConversionEnabled, capabilities.AuthDbTrackingEnabled);
        Assert.Equal(60, capabilities.SourceWarehouseNo);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
