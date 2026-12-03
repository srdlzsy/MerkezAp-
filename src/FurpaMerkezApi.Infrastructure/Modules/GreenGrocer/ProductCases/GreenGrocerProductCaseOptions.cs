namespace FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;

using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;

public sealed class GreenGrocerProductCaseOptions
{
    public const string SectionName = "GreenGrocerProductCases";

    public bool Enabled { get; init; } = true;

    public string WorkflowMode { get; init; } = GreenGrocerWorkflowModes.Disabled;

    public bool OrderLinkingEnabled { get; init; }

    public bool RequireOrderUserManualApproval { get; init; }

    public bool AuthDbProfileStorageEnabled { get; init; }

    public bool AuthDbTrackingEnabled { get; init; }

    public int SourceWarehouseNo { get; init; } = 56;

    public double DefaultOverDeliveryTolerancePercent { get; init; } = 20d;

    public double SevereOverDeliveryMultiplier { get; init; } = 1.5d;

    public bool IsCaseRequestReferenceMode() =>
        Enabled && string.Equals(
            WorkflowMode,
            GreenGrocerWorkflowModes.CaseRequestReference,
            StringComparison.OrdinalIgnoreCase);

    public bool IsQuantityConversionEnabled() =>
        Enabled && (string.Equals(
                        WorkflowMode,
                        GreenGrocerWorkflowModes.CaseToEstimatedQuantity,
                        StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(
                        WorkflowMode,
                        GreenGrocerWorkflowModes.LinkedQuantity,
                        StringComparison.OrdinalIgnoreCase));

    public bool IsWorkflowEnabled() =>
        IsCaseRequestReferenceMode() || IsQuantityConversionEnabled();

    public bool IsOrderLinkingEnabled() =>
        IsQuantityConversionEnabled() &&
        string.Equals(WorkflowMode, GreenGrocerWorkflowModes.LinkedQuantity, StringComparison.OrdinalIgnoreCase) &&
        OrderLinkingEnabled;
}
