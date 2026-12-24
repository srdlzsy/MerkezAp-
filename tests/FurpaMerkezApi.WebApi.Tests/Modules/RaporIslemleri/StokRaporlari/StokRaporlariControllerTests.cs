using System.Security.Claims;
using FurpaMerkezApi.Application.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.WebApi.Controllers.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.RaporIslemleri.StokRaporlari;

public sealed class StokRaporlariControllerTests
{
    [Fact]
    public async Task FireReport_UsesOwnWarehouseAndRejectsOtherWarehouses()
    {
        var useCase=new CapturingStockReportsUseCase();
        var controller=CreateController(useCase,116);
        var request=new BranchOutageAnalysisHttpRequest {StartDate=new(2026,12,24),EndDate=new(2026,12,24)};
        await controller.BranchOutageAnalysis(request,CancellationToken.None);
        Assert.Equal(116,useCase.LastOutageRequest!.WarehouseNo);
        await Assert.ThrowsAsync<ForbiddenAccessException>(()=>controller.BranchOutageAnalysis(
            new BranchOutageAnalysisHttpRequest {StartDate=request.StartDate,EndDate=request.EndDate,WarehouseNo=117},CancellationToken.None));
    }

    [Fact]
    public async Task FireReport_AllWarehousesPermissionAllowsUnrestrictedScope()
    {
        var useCase=new CapturingStockReportsUseCase();
        var controller=CreateController(useCase,116,permissions:["rapor-islemleri.stok-raporlari.all-warehouses"]);
        await controller.BranchOutageAnalysis(new BranchOutageAnalysisHttpRequest
            {StartDate=new(2026,12,24),EndDate=new(2026,12,24)},CancellationToken.None);
        Assert.Null(useCase.LastOutageRequest!.WarehouseNo);
    }

    [Fact]
    public async Task PeriodAndCategoryReports_ForwardAllFiltersAndPreserveWarehouseScope()
    {
        var useCase=new CapturingStockReportsUseCase();
        var controller=CreateController(useCase,116);
        await controller.YearSalesComparison(new PeriodComparisonHttpRequest {StartDate=new(2026,12,18),EndDate=new(2026,12,24),
            PreviousStartDate=new(2026,12,1),PreviousEndDate=new(2026,12,7),GroupBy="segment",FilterType="category",FilterValue="01.02"},CancellationToken.None);
        Assert.Equal(116,useCase.LastPeriodRequest!.WarehouseNo);
        Assert.Equal(new DateTime(2026,12,1),useCase.LastPeriodRequest.PreviousStartDate);
        Assert.Equal("segment",useCase.LastPeriodRequest.GroupBy);
        await controller.CategorySalesAnalysis(new CategorySalesAnalysisHttpRequest {StartDate=new(2026,12,18),EndDate=new(2026,12,24),
            CategoryCode="01.02",Search="ELMA",ModelCode="99"},CancellationToken.None);
        Assert.Equal("ELMA",useCase.LastCategoryRequest!.Search);
        Assert.Equal("99",useCase.LastCategoryRequest.ModelCode);
    }

    [Fact]
    public async Task StockOnHand_UsesCurrentWarehouseForRegularUser()
    {
        var useCase = new CapturingStockReportsUseCase();
        var controller = CreateController(useCase, warehouseNo: 110);

        await controller.StockOnHand(
            new StockOnHandReportHttpRequest
            {
                ReportDate = new DateTime(2026, 7, 27),
                Search = "ELMA"
            },
            CancellationToken.None);

        Assert.NotNull(useCase.LastStockOnHandRequest);
        Assert.Equal(110, useCase.LastStockOnHandRequest.WarehouseNo);
        Assert.Equal("ELMA", useCase.LastStockOnHandRequest.Search);
    }

    [Fact]
    public async Task ProductWarehouseStock_RejectsDifferentWarehouseForRegularUser()
    {
        var useCase = new CapturingStockReportsUseCase();
        var controller = CreateController(useCase, warehouseNo: 110);

        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            controller.ProductWarehouseStock(
                new ProductWarehouseStockHttpRequest
                {
                    WarehouseNo = 120,
                    StockCodeOrBarcode = "153.01.0001"
                },
                CancellationToken.None));

        Assert.Null(useCase.LastProductWarehouseStockRequest);
    }

    [Fact]
    public async Task ProductWarehouseStock_AllowsAllWarehousesPermissionToQueryAllWarehouses()
    {
        var useCase = new CapturingStockReportsUseCase();
        var controller = CreateController(
            useCase,
            warehouseNo: 0,
            permissions: ["rapor-islemleri.stok-raporlari.all-warehouses"]);

        await controller.ProductWarehouseStock(
            new ProductWarehouseStockHttpRequest
            {
                StockCodeOrBarcode = "153.01.0001",
                OnlyWithStock = false
            },
            CancellationToken.None);

        Assert.NotNull(useCase.LastProductWarehouseStockRequest);
        Assert.Null(useCase.LastProductWarehouseStockRequest.WarehouseNo);
        Assert.Equal("153.01.0001", useCase.LastProductWarehouseStockRequest.StockCodeOrBarcode);
        Assert.False(useCase.LastProductWarehouseStockRequest.OnlyWithStock);
    }

    [Fact]
    public async Task ProductWarehouseStockByPath_UsesPathStockCode()
    {
        var useCase = new CapturingStockReportsUseCase();
        var controller = CreateController(useCase, warehouseNo: 110);

        await controller.ProductWarehouseStockByPath(
            "8690000000000",
            new ProductWarehouseStockByPathHttpRequest(),
            CancellationToken.None);

        Assert.NotNull(useCase.LastProductWarehouseStockRequest);
        Assert.Equal(110, useCase.LastProductWarehouseStockRequest.WarehouseNo);
        Assert.Equal("8690000000000", useCase.LastProductWarehouseStockRequest.StockCodeOrBarcode);
    }

    [Fact]
    public async Task ProductShipmentDistribution_UsesCurrentWarehouseForRegularUser()
    {
        var useCase = new CapturingStockReportsUseCase();
        var controller = CreateController(useCase, warehouseNo: 56);

        await controller.ProductShipmentDistribution(
            new ProductShipmentDistributionHttpRequest
            {
                ShipmentDate = new DateTime(2026, 8, 28),
                StockCodeOrBarcode = "023740"
            },
            CancellationToken.None);

        Assert.NotNull(useCase.LastProductShipmentDistributionRequest);
        Assert.Equal(56, useCase.LastProductShipmentDistributionRequest.WarehouseNo);
        Assert.Equal("023740", useCase.LastProductShipmentDistributionRequest.StockCodeOrBarcode);
        Assert.Equal(new DateTime(2026, 8, 28), useCase.LastProductShipmentDistributionRequest.ShipmentDate);
    }

    [Fact]
    public async Task ProductShipmentDistribution_AllowsEmptyStockFilter()
    {
        var useCase = new CapturingStockReportsUseCase();
        var controller = CreateController(useCase, warehouseNo: 56);

        await controller.ProductShipmentDistribution(
            new ProductShipmentDistributionHttpRequest
            {
                ShipmentDate = new DateTime(2026, 8, 28)
            },
            CancellationToken.None);

        Assert.NotNull(useCase.LastProductShipmentDistributionRequest);
        Assert.Equal(56, useCase.LastProductShipmentDistributionRequest.WarehouseNo);
        Assert.Equal(string.Empty, useCase.LastProductShipmentDistributionRequest.StockCodeOrBarcode);
    }

    private static StokRaporlariController CreateController(
        IStockReportsUseCase useCase,
        int warehouseNo,
        IReadOnlyCollection<string>? roles = null,
        IReadOnlyCollection<string>? permissions = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "11111111-1111-1111-1111-111111111111"),
            new("warehouse_no", warehouseNo.ToString())
        };

        claims.AddRange((roles ?? []).Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange((permissions ?? []).Select(permission => new Claim("permission", permission)));

        return new StokRaporlariController(useCase)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"))
                }
            }
        };
    }

    private sealed class CapturingStockReportsUseCase : IStockReportsUseCase
    {
        public BranchOutageAnalysisRequest? LastOutageRequest { get; private set; }
        public YearSalesComparisonRequest? LastPeriodRequest { get; private set; }
        public CategorySalesAnalysisRequest? LastCategoryRequest { get; private set; }
        public StockOnHandReportRequest? LastStockOnHandRequest { get; private set; }
        public ProductWarehouseStockRequest? LastProductWarehouseStockRequest { get; private set; }
        public ProductShipmentDistributionRequest? LastProductShipmentDistributionRequest { get; private set; }

        public Task<StockOnHandReportDto> GetStockOnHandAsync(
            StockOnHandReportRequest request,
            CancellationToken cancellationToken)
        {
            LastStockOnHandRequest = request;

            return Task.FromResult(new StockOnHandReportDto(
                request.WarehouseNo,
                $"Depo {request.WarehouseNo}",
                request.ReportDate,
                0,
                0,
                0,
                []));
        }

        public Task<IReadOnlyCollection<ProductWarehouseStockDto>> GetProductWarehouseStockAsync(
            ProductWarehouseStockRequest request,
            CancellationToken cancellationToken)
        {
            LastProductWarehouseStockRequest = request;
            return Task.FromResult<IReadOnlyCollection<ProductWarehouseStockDto>>([]);
        }

        public Task<IReadOnlyCollection<ProductShipmentDistributionDto>> GetProductShipmentDistributionAsync(
            ProductShipmentDistributionRequest request,
            CancellationToken cancellationToken)
        {
            LastProductShipmentDistributionRequest = request;
            return Task.FromResult<IReadOnlyCollection<ProductShipmentDistributionDto>>([]);
        }

        public Task<IReadOnlyCollection<StockCardDetailDto>> GetStockCardDetailsAsync(
            StockCardDetailRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<StockCardDetailDto>>([]);

        public Task<IReadOnlyCollection<StockCategoryOptionDto>> GetCategoryOptionsAsync(
            StockCategoryOptionRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<StockCategoryOptionDto>>([]);

        public Task<IReadOnlyCollection<WarehouseMissingStockDto>> GetWarehouseHasBranchMissingAsync(
            WarehouseMissingStockRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<WarehouseMissingStockDto>>([]);

        public Task<IReadOnlyCollection<WarehouseZeroStockDto>> GetWarehouseZeroStocksAsync(
            WarehouseZeroStockRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<WarehouseZeroStockDto>>([]);

        public Task<IReadOnlyCollection<StockMovementReportItemDto>> GetStockMovementsAsync(
            StockMovementReportRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<StockMovementReportItemDto>>([]);

        public Task<IReadOnlyCollection<MovementInOutComparisonDto>> GetInOutComparisonAsync(
            MovementInOutComparisonRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<MovementInOutComparisonDto>>([]);

        public Task<IReadOnlyCollection<BranchSalesReportItemDto>> GetBranchSalesAsync(
            BranchSalesReportRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<BranchSalesReportItemDto>>([]);

        public Task<IReadOnlyCollection<YearSalesComparisonItemDto>> GetYearSalesComparisonAsync(
            YearSalesComparisonRequest request,
            CancellationToken cancellationToken)
        {
            LastPeriodRequest=request;
            return Task.FromResult<IReadOnlyCollection<YearSalesComparisonItemDto>>([]);
        }

        public Task<IReadOnlyCollection<ReturnBranchReportItemDto>> GetReturnBranchesAsync(
            ReturnBranchReportRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<ReturnBranchReportItemDto>>([]);

        public Task<IReadOnlyCollection<NotSoldProductReportItemDto>> GetNotSoldProductsAsync(
            NotSoldProductReportRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<NotSoldProductReportItemDto>>([]);

        public Task<IReadOnlyCollection<ProfitabilityReportItemDto>> GetProfitabilityAsync(
            ProfitabilityReportRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<ProfitabilityReportItemDto>>([]);

        public Task<IReadOnlyCollection<CategorySalesAnalysisItemDto>> GetCategorySalesAnalysisAsync(
            CategorySalesAnalysisRequest request,
            CancellationToken cancellationToken)
        {
            LastCategoryRequest=request;
            return Task.FromResult<IReadOnlyCollection<CategorySalesAnalysisItemDto>>([]);
        }

        public Task<IReadOnlyCollection<BranchPriceDifferenceItemDto>> GetBranchPriceDifferencesAsync(
            BranchPriceDifferenceRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<BranchPriceDifferenceItemDto>>([]);

        public Task<IReadOnlyCollection<ManufacturerSeasonalSalesItemDto>> GetManufacturerSeasonalSalesAsync(
            ManufacturerSeasonalSalesRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<ManufacturerSeasonalSalesItemDto>>([]);

        public Task<IReadOnlyCollection<CountingComparisonReportItemDto>> GetCountingComparisonAsync(
            CountingComparisonReportRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<CountingComparisonReportItemDto>>([]);

        public Task<SupplierBranchStockMatrixDto> GetSupplierBranchStockMatrixAsync(
            SupplierBranchStockMatrixRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SupplierBranchStockMatrixDto(request.CustomerCode, "Test", [], []));

        public Task<IReadOnlyCollection<BranchOutageAnalysisItemDto>> GetBranchOutageAnalysisAsync(
            BranchOutageAnalysisRequest request,
            CancellationToken cancellationToken)
        {
            LastOutageRequest=request;
            return Task.FromResult<IReadOnlyCollection<BranchOutageAnalysisItemDto>>([]);
        }

        public Task<LiveStockAndPriceDto> GetLiveStockAndPriceAsync(
            LiveStockAndPriceRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new LiveStockAndPriceDto(request.Barcode, "STO01", "Urun", []));
    }
}
