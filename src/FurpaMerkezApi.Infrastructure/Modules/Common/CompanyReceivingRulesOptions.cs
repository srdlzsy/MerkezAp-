namespace FurpaMerkezApi.Infrastructure.Modules.Common;

public sealed class CompanyReceivingRulesOptions
{
    public const string SectionName = "CompanyReceivingRules";

    public string ModelWarehouseValidationMode { get; init; } = CompanyReceivingModelWarehouseValidationModes.Enforce;

    public string[] BranchAllowedModelCodes { get; init; } = ["99"];

    public bool AllowRoutedProductsWithZeroAcceptance { get; init; } = true;

    public bool LegacyTerminalDecisionCompatibilityEnabled { get; init; } = true;
}

public static class CompanyReceivingModelWarehouseValidationModes
{
    public const string Disabled = "Disabled";
    public const string Warn = "Warn";
    public const string Enforce = "Enforce";

    public static bool IsValid(string? value) =>
        string.Equals(value, Disabled, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, Warn, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, Enforce, StringComparison.OrdinalIgnoreCase);

    public static bool IsDisabled(string? value) =>
        string.Equals(value, Disabled, StringComparison.OrdinalIgnoreCase);

    public static bool IsWarn(string? value) =>
        string.Equals(value, Warn, StringComparison.OrdinalIgnoreCase);

    public static bool IsEnforced(string? value) =>
        !IsDisabled(value) && !IsWarn(value);
}
