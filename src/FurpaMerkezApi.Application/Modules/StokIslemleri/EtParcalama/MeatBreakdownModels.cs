namespace FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;

public static class MeatBreakdownConstants
{
    public const string ProjectCodeMarker = "ET-PARCALAMA";
    public const string RuntimeSettingSectionName = "EtParcalama:Templates";
    public const string CategoryMainMeat = "MainMeat";
    public const string CategoryByProduct = "ByProduct";
    public const string CostSourceLastPurchase = "LastPurchase";
    public const string CostSourceManualOverride = "ManualOverride";
    public const string CostSourceZeroFallback = "ZeroFallback";
    public const string AllocationMethodNrv = "NRV";
    public const string AllocationMethodWeightFallback = "WeightFallback";
    public const string AllocationMethodZeroCost = "ZeroCost";

    public static string NormalizeCategory(string? category) =>
        string.Equals(category?.Trim(), CategoryByProduct, StringComparison.OrdinalIgnoreCase)
            ? CategoryByProduct
            : CategoryMainMeat;
}

public sealed record MeatBreakdownTemplateDto(
    string TemplateId,
    string Name,
    string SourceStockCode,
    string SourceStockName,
    decimal MinExpectedYieldPercent,
    decimal MaxExpectedYieldPercent,
    bool IsActive,
    string? Notes,
    decimal? SourceStockOnHandKg,
    decimal? LatestPurchaseUnitCost,
    DateTime? LatestPurchaseDate,
    IReadOnlyCollection<MeatBreakdownTemplateLineDto> Lines);

public sealed record MeatBreakdownTemplateLineDto(
    string OutputStockCode,
    string OutputStockName,
    string LineCategory,
    decimal? ExpectedRatioPercent,
    decimal CurrentSalesPrice,
    int SortOrder,
    bool IsActive);

public sealed record SaveMeatBreakdownTemplateRequest(
    string? TemplateId,
    string Name,
    string SourceStockCode,
    decimal MinExpectedYieldPercent,
    decimal MaxExpectedYieldPercent,
    bool IsActive,
    string? Notes,
    IReadOnlyCollection<SaveMeatBreakdownTemplateLineRequest> Lines);

public sealed record SaveMeatBreakdownTemplateLineRequest(
    string OutputStockCode,
    string LineCategory,
    decimal? ExpectedRatioPercent,
    int SortOrder,
    bool IsActive = true);

public sealed record MeatBreakdownSourceSummaryDto(
    int WarehouseNo,
    string WarehouseName,
    string SourceStockCode,
    string SourceStockName,
    decimal StockOnHandKg,
    decimal LatestPurchaseUnitCost,
    DateTime? LatestPurchaseDate,
    string CostSource,
    MeatBreakdownTemplateDto? Template);

public sealed record MeatBreakdownInputLine(
    string OutputStockCode,
    decimal QuantityKg,
    string? LineCategory = null,
    decimal? SalesUnitPriceOverride = null);

public sealed record MeatBreakdownPreviewRequest(
    int WarehouseNo,
    string SourceStockCode,
    decimal SourceQuantityKg,
    decimal? SourceUnitCostOverride,
    IReadOnlyCollection<MeatBreakdownInputLine> OutputLines);

public sealed record CreateMeatBreakdownRequest(
    int WarehouseNo,
    DateTime? MovementDate,
    DateTime? DocumentDate,
    string? DocumentNo,
    string? Description,
    string SourceStockCode,
    decimal SourceQuantityKg,
    decimal? SourceUnitCostOverride,
    IReadOnlyCollection<MeatBreakdownInputLine> OutputLines,
    Guid? ClientRequestId = null,
    Guid? RequestedByUserId = null,
    bool ForceCreateNew = false);

public sealed record MeatBreakdownPreviewLineDto(
    string OutputStockCode,
    string OutputStockName,
    string LineCategory,
    decimal QuantityKg,
    decimal RatioPercent,
    decimal SalesUnitPrice,
    decimal SalesTotalValue,
    decimal CostSharePercent,
    decimal AllocatedUnitCost,
    decimal AllocatedTotalCost);

public sealed record MeatBreakdownPreviewDto(
    int WarehouseNo,
    string WarehouseName,
    string SourceStockCode,
    string SourceStockName,
    decimal SourceStockOnHandKg,
    decimal SourceQuantityKg,
    decimal SourceUnitCost,
    string CostSource,
    string AllocationMethod,
    decimal SourceTotalCost,
    decimal TotalOutputKg,
    decimal MainMeatOutputKg,
    decimal ByProductOutputKg,
    decimal CuttingLossKg,
    decimal YieldPercent,
    decimal MainMeatYieldPercent,
    decimal ByProductYieldPercent,
    decimal CuttingLossPercent,
    decimal TotalSalesValue,
    decimal EstimatedGrossProfit,
    decimal EstimatedGrossMarginPercent,
    decimal MinExpectedYieldPercent,
    bool IsLowYieldWarning,
    bool RequiresDescriptionForLowYield,
    bool IsInsufficientStockWarning,
    IReadOnlyCollection<MeatBreakdownPreviewLineDto> Lines);

public sealed record MeatBreakdownDocumentDetailDto(
    string DocumentSerie,
    int DocumentOrderNo,
    int WarehouseNo,
    string WarehouseName,
    DateTime MovementDate,
    DateTime DocumentDate,
    string DocumentNo,
    string Description,
    string SourceStockCode,
    string SourceStockName,
    decimal SourceQuantityKg,
    decimal SourceUnitCost,
    decimal SourceTotalCost,
    decimal TotalOutputKg,
    decimal MainMeatOutputKg,
    decimal ByProductOutputKg,
    decimal CuttingLossKg,
    decimal YieldPercent,
    decimal MainMeatYieldPercent,
    decimal ByProductYieldPercent,
    decimal CuttingLossPercent,
    bool IsLowYieldWarning,
    string WriteConnectionName,
    IReadOnlyCollection<MeatBreakdownDocumentLineDto> Lines);

public sealed record MeatBreakdownDocumentLineDto(
    int LineNo,
    string OutputStockCode,
    string OutputStockName,
    string LineCategory,
    decimal QuantityKg,
    decimal RatioPercent,
    decimal AllocatedUnitCost,
    decimal AllocatedTotalCost,
    string Description);

public sealed record MeatBreakdownListRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? SourceStockCode = null);

public sealed record MeatBreakdownListItemDto(
    string DocumentSerie,
    int DocumentOrderNo,
    int WarehouseNo,
    string WarehouseName,
    DateTime MovementDate,
    string DocumentNo,
    string Description,
    string SourceStockCode,
    string SourceStockName,
    decimal SourceQuantityKg,
    decimal SourceUnitCost,
    decimal SourceTotalCost,
    decimal TotalOutputKg,
    decimal MainMeatOutputKg,
    decimal ByProductOutputKg,
    decimal CuttingLossKg,
    decimal YieldPercent,
    decimal MainMeatYieldPercent,
    decimal CuttingLossPercent,
    int OutputLineCount,
    bool IsLowYieldWarning);

public sealed record MeatBreakdownWarehouseYieldSummaryDto(
    int WarehouseNo,
    string WarehouseName,
    int DocumentCount,
    decimal TotalSourceKg,
    decimal TotalOutputKg,
    decimal MainMeatOutputKg,
    decimal ByProductOutputKg,
    decimal TotalCuttingLossKg,
    decimal AverageYieldPercent,
    decimal AverageMainMeatYieldPercent,
    decimal AverageCuttingLossPercent,
    decimal TotalSourceCost,
    int LowYieldCount);

public sealed record MeatBreakdownSourceYieldSummaryDto(
    string SourceStockCode,
    string SourceStockName,
    int DocumentCount,
    decimal TotalSourceKg,
    decimal TotalOutputKg,
    decimal TotalCuttingLossKg,
    decimal AverageYieldPercent,
    decimal AverageCuttingLossPercent,
    decimal TotalSourceCost);

public sealed record MeatBreakdownReportDto(
    DateTime StartDate,
    DateTime EndDate,
    int? WarehouseNo,
    int TotalDocumentCount,
    decimal TotalSourceKg,
    decimal TotalOutputKg,
    decimal TotalMainMeatOutputKg,
    decimal TotalByProductOutputKg,
    decimal TotalCuttingLossKg,
    decimal OverallYieldPercent,
    decimal OverallMainMeatYieldPercent,
    decimal OverallCuttingLossPercent,
    decimal TotalSourceCost,
    int LowYieldDocumentCount,
    IReadOnlyCollection<MeatBreakdownWarehouseYieldSummaryDto> ByWarehouse,
    IReadOnlyCollection<MeatBreakdownSourceYieldSummaryDto> BySourceStock,
    IReadOnlyCollection<MeatBreakdownListItemDto> Items);
