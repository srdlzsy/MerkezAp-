using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.DepolarArasiSevkler.Create;

internal static class GreenGrocerShipmentLineNormalizer
{
    private const int DefaultGreenGrocerSourceWarehouseNo = 56;
    private static readonly string[] GreenGrocerModelCodes = ["10", "11", "12", "23"];

    public static bool IsGreenGrocerSourceWarehouse(
        int sourceWarehouseNo,
        int configuredSourceWarehouseNo = DefaultGreenGrocerSourceWarehouseNo) =>
        sourceWarehouseNo == ResolveSourceWarehouseNo(configuredSourceWarehouseNo);

    public static bool IsGreenGrocerModelCode(string? modelCode) =>
        !string.IsNullOrWhiteSpace(modelCode) &&
        GreenGrocerModelCodes.Contains(modelCode.Trim(), StringComparer.OrdinalIgnoreCase);

    public static bool IsCaseRequestUnit(string? unitName) =>
        string.Equals(unitName?.Trim(), "KG", StringComparison.OrdinalIgnoreCase);

    public static async Task<CreateInterWarehouseShipmentLineRequest[]> DetachWarehouseOrderLinksAsync(
        MikroWriteDbContext mikroWriteDbContext,
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        bool workflowEnabled,
        bool orderLinkingEnabled,
        CancellationToken cancellationToken,
        int greenGrocerSourceWarehouseNo = DefaultGreenGrocerSourceWarehouseNo)
    {
        if (orderLinkingEnabled)
        {
            return lines.ToArray();
        }

        if (!IsGreenGrocerSourceWarehouse(request.SourceWarehouseNo, greenGrocerSourceWarehouseNo) ||
            lines.All(line => !ShouldDetachOrderLink(line, workflowEnabled)))
        {
            return lines.ToArray();
        }

        var linkedStockCodes = lines
            .Where(line => ShouldDetachOrderLink(line, workflowEnabled))
            .Select(line => NormalizeStockCode(line.StockCode))
            .Where(stockCode => stockCode.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (linkedStockCodes.Length == 0)
        {
            return lines.ToArray();
        }

        var greenGrocerStockCodes = await mikroWriteDbContext.STOKLARs
            .AsNoTracking()
            .Where(stock =>
                linkedStockCodes.Contains(stock.sto_kod.Trim().ToUpper()) &&
                stock.sto_model_kodu != null &&
                GreenGrocerModelCodes.Contains(stock.sto_model_kodu.Trim()) &&
                stock.sto_birim1_ad != null &&
                stock.sto_birim1_ad.Trim().ToUpper() == "KG")
            .Select(stock => stock.sto_kod.Trim().ToUpper())
            .ToListAsync(cancellationToken);

        if (greenGrocerStockCodes.Count == 0)
        {
            return lines.ToArray();
        }

        var greenGrocerStockCodeSet = greenGrocerStockCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return lines
            .Select(line => ShouldDetachOrderLink(line, workflowEnabled) &&
                            greenGrocerStockCodeSet.Contains(NormalizeStockCode(line.StockCode))
                ? line with { WarehouseOrderLineGuid = null }
                : line)
            .ToArray();
    }

    private static bool ShouldDetachOrderLink(
        CreateInterWarehouseShipmentLineRequest line,
        bool workflowEnabled) =>
        workflowEnabled && line.WarehouseOrderLineGuid.HasValue;

    private static string NormalizeStockCode(string stockCode) =>
        string.IsNullOrWhiteSpace(stockCode) ? string.Empty : stockCode.Trim().ToUpperInvariant();

    private static int ResolveSourceWarehouseNo(int configuredSourceWarehouseNo) =>
        configuredSourceWarehouseNo > 0
            ? configuredSourceWarehouseNo
            : DefaultGreenGrocerSourceWarehouseNo;
}
