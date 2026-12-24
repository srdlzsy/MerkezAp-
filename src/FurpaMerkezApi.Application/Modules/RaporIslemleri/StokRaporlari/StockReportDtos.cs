namespace FurpaMerkezApi.Application.Modules.RaporIslemleri.StokRaporlari;

public sealed record StockOnHandReportRequest(
    int WarehouseNo,
    DateTime ReportDate,
    string? Search,
    string? SupplierCode,
    string? CategoryCode,
    string? ProducerCode,
    string? ProductManagerCode,
    string? ModelCode,
    bool OnlyWithStock,
    int Take);

public sealed record ProductWarehouseStockRequest(
    int? WarehouseNo,
    DateTime ReportDate,
    string StockCodeOrBarcode,
    bool OnlyWithStock,
    int Take);

public sealed record StockCardDetailRequest(
    int? WarehouseNo,
    string? Barcode,
    string? StockCode,
    string? StockName,
    string? SupplierCode,
    string? ProductManagerCode,
    int Take);

public sealed record StockCategoryOptionRequest(
    string? Search,
    bool OnlyActive,
    int Take);

public sealed record WarehouseMissingStockRequest(
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    DateTime ReportDate,
    string? Search,
    string? ModelCode,
    int Take);

public sealed record WarehouseZeroStockRequest(
    int WarehouseNo,
    DateTime ReportDate,
    string? ModelCode,
    int Take);

public sealed record StockMovementReportRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? StockCode,
    int Take);

public sealed record MovementInOutComparisonRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? FilterType,
    string? FilterValue,
    int Take);

public sealed record BranchSalesReportRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? FilterType,
    string? FilterValue,
    int Take);

public sealed record YearSalesComparisonRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? FilterType,
    string? FilterValue,
    int Take,
    DateTime? PreviousStartDate = null,
    DateTime? PreviousEndDate = null,
    string? GroupBy = null,
    string? Search = null,
    string? ModelCode = null);

public sealed record ReturnBranchReportRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string StockCode,
    int Take);

public sealed record NotSoldProductReportRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? ProductManagerCode,
    bool IncludeDls,
    int Take);

public sealed record ProfitabilityReportRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? Scope,
    string? FilterValue,
    int Take);

public sealed record CategorySalesAnalysisRequest(
    int? WarehouseNo,
    DateTime StartDate,
    DateTime EndDate,
    string? CategoryCode,
    int Take,
    string? Search = null,
    string? ModelCode = null);

public sealed record BranchPriceDifferenceRequest(
    int? WarehouseNo,
    string? Search,
    int Take);

public sealed record ManufacturerSeasonalSalesRequest(
    int? WarehouseNo,
    int PastYear,
    int PresentYear,
    string? ManufacturerCode,
    int Take);

public sealed record CountingComparisonReportRequest(
    int WarehouseNo,
    DateTime CountDate,
    int? DocumentNo,
    string? PackageCode,
    int Take);

public sealed record StockOnHandReportDto(
    int WarehouseNo,
    string WarehouseName,
    DateTime ReportDate,
    int ReturnedCount,
    double TotalQuantity,
    double TotalSalesValue,
    IReadOnlyCollection<StockOnHandReportItemDto> Items);

public sealed record StockOnHandReportItemDto(
    int WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    string UnitName,
    double Quantity,
    double SalesPrice,
    double SalesValue,
    string SupplierCode,
    string SupplierName,
    string ProductManagerCode,
    string ProductManagerName,
    string CategoryCode,
    string RayonCode,
    string ProducerCode,
    string ModelCode,
    int? SalesBlockCode,
    int? OrderBlockCode,
    int? GoodsAcceptanceBlockCode,
    bool IsPassive);

public sealed record ProductWarehouseStockDto(
    int WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    string UnitName,
    double Quantity,
    double SalesPrice,
    double SalesValue,
    int? SalesBlockCode,
    int? OrderBlockCode,
    int? GoodsAcceptanceBlockCode,
    bool IsPassive);

public sealed record StockCardDetailDto(
    int? WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    string Unit1Name,
    double Unit1Multiplier,
    string Unit2Name,
    double Unit2Multiplier,
    string SupplierCode,
    string SupplierName,
    string ProductManagerCode,
    string ProductManagerName,
    string CategoryCode,
    string RayonCode,
    string ProducerCode,
    string ModelCode,
    string BrandCode,
    double SalesPrice,
    int? SalesBlockCode,
    int? OrderBlockCode,
    int? GoodsAcceptanceBlockCode,
    bool IsPassive,
    bool IsDeleted);

public sealed record StockCategoryOptionDto(
    string CategoryCode,
    string CategoryName,
    int ProductCount);

public sealed record WarehouseMissingStockDto(
    int SourceWarehouseNo,
    string SourceWarehouseName,
    int TargetWarehouseNo,
    string TargetWarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    string UnitName,
    double SourceQuantity,
    double TargetQuantity,
    double SalesPrice,
    string SupplierCode,
    string SupplierName,
    string ProductManagerCode,
    string ProductManagerName,
    string ModelCode);

public sealed record WarehouseZeroStockDto(
    int WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    string UnitName,
    double Quantity,
    double SalesPrice,
    string SupplierCode,
    string SupplierName,
    string ProductManagerCode,
    string ProductManagerName,
    string ModelCode);

public sealed record StockMovementReportItemDto(
    Guid MovementGuid,
    DateTime MovementDate,
    int? InputWarehouseNo,
    string InputWarehouseName,
    int? OutputWarehouseNo,
    string OutputWarehouseName,
    string StockCode,
    string StockName,
    string DocumentSerie,
    int DocumentOrderNo,
    string DocumentNo,
    int MovementType,
    int MovementKind,
    int DocumentType,
    int NormalReturn,
    double Quantity,
    double Amount,
    string CustomerCode,
    string Description);

public sealed record MovementInOutComparisonDto(
    string StockCode,
    string StockName,
    string Barcode,
    string SupplierCode,
    string SupplierName,
    string CategoryCode,
    string ProducerCode,
    string ProductManagerCode,
    string ProductManagerName,
    double PurchaseQuantity,
    double PurchaseAmount,
    double SalesQuantity,
    double SalesAmount,
    double ReturnQuantity,
    double ReturnAmount,
    double NetQuantity);

public sealed record BranchSalesReportItemDto(
    int WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    double Quantity,
    double Amount,
    double TaxAmount,
    double CurrentStock);

public sealed record YearSalesComparisonItemDto(
    string StockCode,
    string StockName,
    string Barcode,
    double CurrentQuantity,
    double CurrentAmount,
    double PreviousQuantity,
    double PreviousAmount,
    double QuantityDifference,
    double AmountDifference,
    double QuantityChangePercent,
    double AmountChangePercent);

public sealed record ReturnBranchReportItemDto(
    int WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    DateTime ReturnDate,
    string DocumentSerie,
    int DocumentOrderNo,
    string DocumentNo,
    double Quantity,
    double Amount,
    string CustomerCode);

public sealed record NotSoldProductReportItemDto(
    int? WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    string Barcode,
    string SupplierCode,
    string SupplierName,
    string ProductManagerCode,
    string ProductManagerName,
    double CurrentStock,
    DateTime? LastSaleDate);

public sealed record ProfitabilityReportItemDto(
    string GroupCode,
    string GroupName,
    double SalesQuantity,
    double SalesAmount,
    double CostAmount,
    double ProfitAmount,
    double ProfitPercent);

public sealed record CategorySalesAnalysisItemDto(
    string StockCode,
    string StockName,
    string CategoryCode,
    string CategoryName,
    string SupplierCode,
    string ManufacturerCode,
    string ManufacturerName,
    double Quantity,
    double TotalAmount);

public sealed record BranchPriceDifferenceItemDto(
    int WarehouseNo,
    string WarehouseName,
    string StockCode,
    string StockName,
    double BranchPrice,
    double MainWarehousePrice,
    double DifferenceAmount,
    double DifferencePercent,
    int PriceListNo = 1,
    int UnitPointer = 1,
    int PaymentPlanNo = 0,
    int CurrencyNo = 0);

public sealed record ManufacturerSeasonalSalesItemDto(
    string StockCode,
    string StockName,
    string ManufacturerCode,
    string ManufacturerName,
    int Month,
    string MonthName,
    double PastAmount,
    double PresentAmount,
    double DifferenceAmount,
    double ChangePercent);

public sealed record CountingComparisonReportItemDto(
    int WarehouseNo,
    string WarehouseName,
    DateTime CountDate,
    int DocumentNo,
    string StockCode,
    string StockName,
    string Barcode,
    string UnitName,
    double CountQuantity,
    double SystemQuantity,
    double DifferenceQuantity,
    double SalesPrice,
    double DifferenceSalesValue);

public sealed record ProductShipmentDistributionRequest(
    DateTime ShipmentDate,
    int WarehouseNo,
    string StockCodeOrBarcode,
    int Take);

public sealed record ProductShipmentDistributionDto(
    int SourceWarehouseNo,
    string SourceWarehouseName,
    int TargetWarehouseNo,
    string TargetWarehouseName,
    DateTime ShipmentDate,
    string StockCode,
    string StockName,
    string UnitName,
    double TotalQuantity,
    double TotalAmount,
    int LineCount,
    int DocumentCount);

public sealed record SupplierBranchStockMatrixRequest(
    string CustomerCode,
    int? WarehouseNo);

public sealed record SupplierStockMatrixBranchColumnDto(
    int WarehouseNo,
    string WarehouseName);

public sealed record SupplierStockMatrixProductItemDto(
    string StockCode,
    string StockName,
    string Barcode,
    IReadOnlyDictionary<int, double> BranchQuantities,
    double TotalQuantity);

public sealed record SupplierBranchStockMatrixDto(
    string CustomerCode,
    string CustomerName,
    IReadOnlyCollection<SupplierStockMatrixProductItemDto> Products,
    IReadOnlyCollection<SupplierStockMatrixBranchColumnDto> Branches);

public sealed record BranchOutageAnalysisRequest(
    DateOnly StartDate,
    DateOnly EndDate,
    int? WarehouseNo = null);

public sealed record BranchOutageAnalysisItemDto(
    string RegionCode,
    string BranchName,
    decimal OutageTotal,
    decimal GiroTotal,
    decimal RatioPercent,
    decimal GreenGrocerSaleGiro,
    decimal GreenGrocerRatioPercent);

public sealed record LiveStockAndPriceRequest(
    string Barcode,
    int? WarehouseNo);

public sealed record LiveStockAndPriceBranchItemDto(
    int WarehouseNo,
    string BranchName,
    double CurrentQuantity,
    decimal SalesPrice,
    decimal LatestPurchasePrice);

public sealed record LiveStockAndPriceDto(
    string Barcode,
    string StockCode,
    string ProductName,
    IReadOnlyCollection<LiveStockAndPriceBranchItemDto> Branches);
