using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.SearchProducts;

namespace FurpaMerkezApi.WebApi.Compatibility;

internal static class CompanyReceivingLegacyTerminalCompatibility
{
    internal const string ClientVersionHeader = "X-Furpa-Client-Version";
    private static readonly Version ApiDecisionTerminalVersion = new(1, 1, 117);

    internal static bool ShouldAdapt(
        bool enabled,
        string? clientType,
        string? clientVersion,
        string? operationType,
        string? screenCode = null) =>
        enabled &&
        string.Equals(clientType?.Trim(), "terminal", StringComparison.OrdinalIgnoreCase) &&
        IsCompanyReceivingContext(operationType, screenCode) &&
        IsOlderThanApiDecisionVersion(clientVersion);

    internal static IReadOnlyCollection<ProductLookupItemDto> Adapt(
        IReadOnlyCollection<ProductLookupItemDto> products) =>
        products.Select(product => product with
        {
            ModelCode = string.Empty,
            ProcurementType = ResolveOperationalSourceType(
                product.ProcurementType,
                product.SourceWarehouses,
                product.OperationDecisionCode),
            HasPurchaseRequirement = false
        }).ToArray();

    internal static BarcodeResolutionDto Adapt(BarcodeResolutionDto resolution) =>
        resolution with
        {
            ProductModelCode = null,
            ProcurementType = ResolveOperationalSourceType(
                resolution.ProcurementType,
                resolution.SourceWarehouses,
                resolution.OperationDecisionCode),
            HasPurchaseRequirement = false
        };

    private static bool IsCompanyReceivingContext(string? operationType, string? screenCode) =>
        IsCompanyReceivingCode(operationType) || IsCompanyReceivingCode(screenCode);

    private static bool IsCompanyReceivingCode(string? value)
    {
        var normalized = value?.Trim().Replace('_', '-').ToLowerInvariant();
        return normalized is "firma-mal-kabulleri" or "company-receiving" or "company-receivings";
    }

    private static bool IsOlderThanApiDecisionVersion(string? clientVersion)
    {
        var normalized = clientVersion?.Trim().Split('+', '-', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return !Version.TryParse(normalized, out var parsed) || parsed < ApiDecisionTerminalVersion;
    }

    private static string ResolveOperationalSourceType(
        string? procurementType,
        IReadOnlyCollection<ProductSourceWarehouseDto>? sourceWarehouses,
        string? operationDecisionCode)
    {
        var normalizedType = procurementType?.Trim();
        var normalizedDecision = operationDecisionCode?.Trim();
        var isWarehouseProduct =
            sourceWarehouses?.Count > 0 ||
            string.Equals(normalizedType, "Warehouse", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedType, "Mixed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedDecision, "COMPANY_RECEIVING_SOURCE_WAREHOUSE_REQUIRED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedDecision, "COMPANY_RECEIVING_ZERO_ACCEPTANCE_REQUIRED", StringComparison.OrdinalIgnoreCase);
        return isWarehouseProduct ? "Warehouse" : "Company";
    }
}
