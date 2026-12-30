using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.YeniKasaAnalizleri;

public sealed class YeniKasaAnalizleriTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 12, 20);
    private static readonly YeniKasaAnalizRequest Request = new(101, Day, Day, null, null, 500, false);
    private static readonly YeniKasaFisDetayRequest Detail = new("a", null, 101, null, null);
    private readonly ShopigoCiroDbContext db = new(new DbContextOptionsBuilder<ShopigoCiroDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly MikroDbContext mikro = new(new DbContextOptionsBuilder<MikroDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FurpaDbContext furpa = new(new DbContextOptionsBuilder<FurpaDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly YeniKasaAnalizleriService service;

    [Fact]
    public async Task Subeler_UsesActiveShopigoBranchesAndIsolatesScopedCache()
    {
        db.Branches.AddRange(
            new ShopigoBranch { DepoId = 102, Name = " Test 2 " },
            new ShopigoBranch { DepoId = 102, Name = "Duplicate" },
            new ShopigoBranch { DepoId = 103, DeletedAt = Day },
            new ShopigoBranch { DepoId = 0 });
        await db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var sut = new YeniKasaAnalizleriService(db, mikro, furpa, cache);
        var all = await sut.GetSubelerAsync(null, default);
        Assert.Equal(new[] { 101, 102 }, all.Select(b => b.BranchNo));
        Assert.Equal("Test 2", Assert.Single(await sut.GetSubelerAsync(102, default)).BranchName);
        Assert.Empty(await sut.GetSubelerAsync(103, default));
        Assert.Equal(101, Assert.Single(await sut.GetSubelerAsync(101, default)).BranchNo);
    }

    public YeniKasaAnalizleriTests()
    {
        service = new(db, mikro, furpa);
        db.Branches.Add(new ShopigoBranch { DepoId = 101, Name = "Test" });
        db.PaymentMethods.AddRange(
            new ShopigoPaymentMethod { Id = 2, PavoMediator = 1, PavoType = 1, Name = "Nakit" },
            new ShopigoPaymentMethod { Id = 17, PavoMediator = 0, Name = "Furpa Birlik Kart" },
            new ShopigoPaymentMethod { Id = 32, PavoMediator = 14, PavoType = 22, Name = "Getir" },
            new ShopigoPaymentMethod { Id = 33, PavoMediator = 14, PavoType = 22, Name = "Trendyol" },
            new ShopigoPaymentMethod { Id = 50, PavoMediator = 27, PavoType = 14, Name = "Ödemesiz" });
        db.ReceivedSales.Add(Sale("a"));
        db.SaleItems.Add(new ShopigoSaleItem {
            SaleUuid = "a", Quantity = 1.125m, TotalPrice = 100, InventoryName = "Elma", Barcode = "001"
        });
    }

    private static ShopigoReceivedSale Sale(string uuid) => new()
    {
        Uuid = uuid, Status = "4", Subeno = "101", Kasano = "1", InitiatedBy = "5",
        ReceiptNumber = "0010", ReceivedAt = Day.AddHours(15), TotalPrice = 100
    };

    private static ShopigoPayment Pay(int? method, string code, double amount) => new()
    {
        SaleUuid = "a", PaymentMethodId = method, PaymentMethod = code, Amount = amount
    };

    [Fact]
    public async Task SameMediatorAndZeroCode_PreserveChannelsAndReconcileAcrossTabs()
    {
        db.Payments.AddRange(Pay(32, "14", 30), Pay(33, "14", 30), Pay(17, "0", 40), Pay(50, "27", 12));
        db.SaleRefunds.Add(new ShopigoSaleRefund { Uuid = "r", SaleUuid = "a", ReceivedAt = Day.AddDays(2), TotalRefundAmount = 10 });
        await db.SaveChangesAsync();
        var methods = await service.GetOdemeTipleriAsync(Request, default);
        Assert.Equal(4, methods.Count);
        Assert.All(methods, row => Assert.True(row.IsKnown));
        Assert.Equal(100, methods.Sum(row => row.CollectionAmount));
        Assert.Equal("Trendyol", methods.Single(row => row.PaymentMethodId == 33).PaymentMethodName);
        var summary = Assert.Single(await service.GetKasaOzetiAsync(Request, default));
        Assert.Equal(60, summary.OnlineTotal);
        Assert.Equal(40, summary.StoreCardTotal);
        Assert.Equal(12, summary.NonCollectionPaymentTotal);
        var receipt = Assert.Single(await service.GetFisMutabakatiAsync(Request, default));
        Assert.Empty(receipt.Issues);
        Assert.Contains("Trendyol", receipt.PaymentSummary);
        var detail = await service.GetFisDetayiAsync(Detail, default);
        Assert.NotNull(detail);
        Assert.Equal(100, detail.PaymentTotal);
        Assert.Equal(summary.PaymentTotal, detail.PaymentTotal);
        Assert.Equal(10, Assert.Single(detail.Refunds).Amount);
        Assert.Equal("001", Assert.Single(detail.ProductLines).Barcode);
        Assert.Single(detail.Payments, row => !row.IsIncludedInTotals);
        Assert.Equal(1.125, Assert.Single(await service.GetCiroOzetiAsync(Request, default)).ProductQuantity);
    }

    [Theory]
    [InlineData(50, 100, "OK")]
    [InlineData(100, 200, "Problem")]
    [InlineData(50.005, 100.01, "Problem")]
    public async Task EqualPayments_AreNeverDiscardedToBalance(double value, double expected, string status)
    {
        var deleted = Pay(2, "1", 30);
        deleted.DeletedAt = Day;
        var refunded = Pay(2, "1", 20);
        refunded.Refunded = 1;
        db.Payments.AddRange(Pay(null, "1", value), Pay(null, "1", value), deleted, refunded);
        await db.SaveChangesAsync();
        var row = Assert.Single(await service.GetFisMutabakatiAsync(Request, default));
        Assert.Equal(2, row.PaymentLineCount);
        Assert.Equal(expected, row.PaymentTotal);
        Assert.Equal(status, row.Status);
    }

    [Fact]
    public async Task ZeroMediator_DoesNotIdentifyStoreCardWithoutMethodOrVoucher()
    {
        db.Payments.AddRange(Pay(null, "0", 40), Pay(17, "0", 20), Pay(17, "0", 20), Pay(17, "0", 20));
        await db.SaveChangesAsync();

        var register = Assert.Single(await service.GetKasaOzetiAsync(Request, default));
        Assert.Equal(60, register.StoreCardTotal);
        Assert.Equal(40, register.UnknownPaymentTotal);
        Assert.Equal(100, register.PaymentTotal);
        var methods = await service.GetOdemeTipleriAsync(Request, default);
        var store = Assert.Single(methods, item => item.Category == "StoreCard");
        Assert.Equal(1, store.ReceiptCount);
        Assert.Equal(3, store.PaymentLineCount);
        Assert.Equal(40, Assert.Single(methods, item => !item.IsKnown).CollectionAmount);
        var receipt = Assert.Single(await service.GetFisMutabakatiAsync(Request, default));
        Assert.Contains("UnknownPaymentMethod", receipt.Issues);
        Assert.Equal(0, receipt.SalePaymentDifference);
    }

    [Fact]
    public async Task AmbiguousMediator_FlagsSpecificReceiptInsteadOfPickingFirst()
    {
        db.Payments.Add(Pay(null, "14", 100));
        await db.SaveChangesAsync();
        var anomaly = Assert.Single(await service.GetAnomalilerAsync(Request, default));
        Assert.Equal("a", anomaly.Uuid);
        Assert.Equal("UnknownPaymentMethod", anomaly.Type);
        Assert.Equal(1, Assert.Single(await service.GetSaglikOzetiAsync(Request, default)).ProblemReceiptCount);
        Assert.Equal(100, Assert.Single(await service.GetKasaOzetiAsync(Request, default)).UnknownPaymentTotal);
    }

    [Fact]
    public async Task CheckVoucherPayment_WithMethodZeroAndCekNo_IsClassifiedAsKnownGiftCard()
    {
        var payment = Pay(null, "0", 100);
        payment.CekNo = "2475451605000579";
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        Assert.Empty(await service.GetAnomalilerAsync(Request, default));
        var kasa = Assert.Single(await service.GetKasaOzetiAsync(Request, default));
        Assert.Equal(100, kasa.GiftCardTotal);
        Assert.Equal(0, kasa.UnknownPaymentTotal);

        var method = Assert.Single(await service.GetOdemeTipleriAsync(Request, default));
        Assert.Equal("CEK", method.PaymentMethodCode);
        Assert.Equal("Hediye / Alışveriş Çeki", method.PaymentMethodName);
        Assert.Equal("GiftCard", method.Category);
        Assert.True(method.IsKnown);
    }

    [Fact]
    public async Task UuidLookup_EnforcesWarehouseAndReceiptSearchPrecedesLimit()
    {
        db.ReceivedSales.Add(Sale("b"));
        await db.SaveChangesAsync();
        Assert.Null(await service.GetFisDetayiAsync(Detail with { WarehouseNo = 102 }, default));
        Assert.Empty(await service.GetCiroOzetiAsync(Request with { WarehouseNo = 102 }, default));
        var result = await service.GetFisMutabakatiAsync(Request with { ReceiptNumber = " b ", Take = 1 }, default);
        Assert.Equal("b", Assert.Single(result).Uuid);
        var detail = await service.GetFisDetayiAsync(Detail, default);
        Assert.NotNull(detail);
        Assert.Contains("DuplicateReceiptNumber", detail.Issues);
        var both = await service.GetFisMutabakatiAsync(Request with { ReceiptNumber = "0010" }, default);
        Assert.Equal(2, both.Count);
        Assert.All(both, row => Assert.Contains("DuplicateReceiptNumber", row.Issues));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetFisDetayiAsync(new(null, Day, 101, "1", "0010"), default));
    }

    [Theory]
    [InlineData(120, 20, 0)]
    [InlineData(100, 20, 0)]
    [InlineData(120, 15, -5)]
    [InlineData(130, 20, -30)]
    public async Task Promotion_ReconcilesOnlyVerifiedGrossLines(double lines, double discount, double expected)
    {
        var sale = db.ReceivedSales.Local.Single();
        sale.OriginalPrice = 120;
        sale.PromotionId = 83;
        sale.Discount = discount;
        db.SaleItems.Local.Single().TotalPrice = lines;
        db.Payments.Add(Pay(2,"1",100));
        await db.SaveChangesAsync();
        var row = Assert.Single(await service.GetFisMutabakatiAsync(Request with { PromotionId = 83 }, default));
        Assert.Equal(expected, row.SaleLineDifference);
        Assert.Equal(expected != 0, row.Issues.Contains("SaleLineTotalMismatch"));
        Assert.Equal(expected, (await service.GetFisDetayiAsync(Detail, default))!.SaleLineDifference);
        Assert.Empty(await service.GetFisMutabakatiAsync(Request with { PromotionId = 84 },default));
    }

    [Fact]
    public async Task RefundsFollowOriginalSaleAcrossTabsWithoutChangingRevenue()
    {
        db.Payments.AddRange(Pay(2, "1", 40), Pay(2, "1", 60));
        db.SaleRefunds.AddRange(
            new ShopigoSaleRefund { Uuid = "r1", SaleUuid = "a", ReceivedAt = Day.AddDays(1), TotalRefundAmount = 10.25 },
            new ShopigoSaleRefund { Uuid = "r2", SaleUuid = "a", TotalRefundAmount = 5 },
            new ShopigoSaleRefund { Uuid = "r3", SaleUuid = "a", TotalRefundAmount = 40, DeletedAt = Day },
            new ShopigoSaleRefund { Uuid = "r4", SaleUuid = "unrelated", TotalRefundAmount = 70 });
        await db.SaveChangesAsync();
        var dashboard = await service.GetDashboardOzetiAsync(Request, default);
        var register = Assert.Single(await service.GetKasaOzetiAsync(Request, default));
        var cashier = Assert.Single(await service.GetCiroOzetiAsync(Request, default));
        var health = Assert.Single(await service.GetSaglikOzetiAsync(Request, default));
        Assert.Equal((2, 15.25), (dashboard.RefundCount, dashboard.RefundTotal));
        Assert.Equal((2, 15.25), (register.RefundCount, register.RefundTotal));
        Assert.Equal((2, 15.25), (cashier.RefundCount, cashier.RefundTotal));
        Assert.Equal((2, 15.25), (health.RefundCount, health.RefundTotal));
        Assert.Equal(100, dashboard.SaleTotal);
        Assert.Equal(100, dashboard.PaymentTotal);
        Assert.Equal(1, dashboard.HealthyRegisterCount);
        Assert.Equal(0, dashboard.ProblemReceiptCount);
        Assert.Equal(0, (await service.GetDashboardOzetiAsync(Request with { CashierCode = "9" }, default)).RefundCount);
    }

    [Fact]
    public async Task DashboardCountsAllIssuesBeforeTakeAndUsesWorstDailyRiskPerRegister()
    {
        db.Payments.Add(Pay(2, "1", 90));
        var second = Sale("b");
        second.ReceivedAt = Day.AddDays(1).AddHours(15);
        db.ReceivedSales.Add(second);
        var payment = Pay(null, "999", 110);
        payment.SaleUuid = "b";
        db.Payments.Add(payment);
        await db.SaveChangesAsync();
        var scope = Request with { EndDate = Day.AddDays(1), Take = 1 };
        var dashboard = await service.GetDashboardOzetiAsync(scope, default);
        var anomalies = await service.GetAnomalilerAsync(scope with { Take = 100 }, default);
        Assert.Equal(2, dashboard.ReceiptCount);
        Assert.Equal(2, dashboard.ProblemReceiptCount);
        Assert.Equal(2, dashboard.RegisterHealth.Count);
        Assert.Equal(1, dashboard.CriticalRegisterCount);
        Assert.Equal(1, dashboard.RegisterCount);
        Assert.Equal(20, dashboard.DifferenceTotal);
        Assert.Equal(0, dashboard.NetDifference);
        Assert.Equal(1, dashboard.UnknownPaymentMethodCount);
        Assert.Equal(1, dashboard.UnknownPaymentReceiptCount);
        Assert.Equal(110, dashboard.UnknownPaymentTotal);
        Assert.Equal(anomalies.Count, dashboard.AnomalyCount);
        Assert.Equal(anomalies.Count, dashboard.TopIssues.Sum(x => x.Count));
        Assert.Equal(24, dashboard.HourlyTotals.Count);
        var hour = Assert.Single(dashboard.HourlyTotals, h => h.ReceiptCount > 0);
        Assert.Equal((15, 2, 2, 200d), (hour.Hour, hour.ReceiptCount, hour.ProblemReceiptCount, hour.SaleTotal));
    }

    [Fact]
    public async Task SilentRegister_RequiresBothSourcesAndIgnoresReceiptLevelFilters()
    {
        db.Branches.Add(new ShopigoBranch { DepoId = 102, Name = "Other" });
        foreach (var no in new[] { 1, 2, 3, 4 })
        {
            furpa.CashRegistryDetails.Add(new CashRegistryDetailEntity { BranchNo = 101, CashRegisterNo = no });
        }
        foreach (var no in new[] { 1, 2, 4, 5 })
        {
            furpa.BranchRegisterDevices.Add(new BranchRegisterDevice
                { BranchNo = 101, CashRegisterNo = no, SerialNumber = no == 4 ? "UB" : $"PAV{no}" });
        }
        furpa.CashRegistryDetails.Add(new CashRegistryDetailEntity { BranchNo = 102, CashRegisterNo = 2 });
        furpa.BranchRegisterDevices.Add(new BranchRegisterDevice { BranchNo = 102, CashRegisterNo = 2, SerialNumber = "PAV6" });
        await db.SaveChangesAsync();
        await furpa.SaveChangesAsync();

        var empty = await service.GetDashboardOzetiAsync(Request with { ReceiptNumber = "none" }, default);
        Assert.Equal(0, empty.ReceiptCount);
        Assert.Null(empty.LastSaleAt);
        Assert.Equal(new YeniKasaSilentRegisterDto(101, "Test", "2"), Assert.Single(empty.SilentRegisters));
        Assert.Empty((await service.GetDashboardOzetiAsync(Request with { CashRegisterNo = "1" }, default)).SilentRegisters);
        Assert.Equal(2, (await service.GetDashboardOzetiAsync(Request with { WarehouseNo = null }, default)).SilentRegisterCount);
    }

    [Fact]
    public async Task HistoricalOverviewCache_DoesNotCrossScopesOrCacheToday()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var cached = new YeniKasaAnalizleriService(db, mikro, furpa, cache);
        var yesterday = DateTime.Today.AddDays(-1);
        db.ReceivedSales.Local.Single().ReceivedAt = yesterday.AddHours(8);
        await db.SaveChangesAsync();
        var scope = Request with { WarehouseNo = null, StartDate = yesterday, EndDate = DateTime.Today };
        Assert.Equal(1, (await cached.GetDashboardOzetiAsync(scope, default)).ReceiptCount);
        var other = Sale("b");
        other.ReceivedAt = yesterday.AddHours(12);
        var today = Sale("c");
        today.ReceivedAt = DateTime.Today;
        db.AddRange(other, today);
        await db.SaveChangesAsync();
        Assert.Equal(2, (await cached.GetDashboardOzetiAsync(scope, default)).ReceiptCount);
        Assert.Equal(3, (await cached.GetDashboardOzetiAsync(scope with { WarehouseNo = 101 }, default)).ReceiptCount);
        Assert.Equal(0, (await cached.GetDashboardOzetiAsync(scope with { WarehouseNo = 102 }, default)).ReceiptCount);
        Assert.Equal(1, (await cached.GetDashboardOzetiAsync(scope with { ReceiptNumber = "b" }, default)).ReceiptCount);
    }

    [SqlServerFact]
    public async Task DashboardSqlServer_LargeDayIncludesAllPaymentsLinesAndRefunds()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var shop = new ShopigoCiroDbContext(new DbContextOptionsBuilder<ShopigoCiroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await using var registry = new FurpaDbContext(new DbContextOptionsBuilder<FurpaDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await shop.Database.EnsureCreatedAsync();
        await shop.Database.ExecuteSqlRawAsync("""
            CREATE TABLE CashRegistryDetails (DetailId int, BranchNo int, CashRegisterNo int);
            CREATE TABLE Sube_Kasa_Tanimlari (Id bigint, Sube_No int, Kasa_No int, Cihaz_Seri_No nvarchar(40));
            INSERT CashRegistryDetails VALUES (1,101,1),(2,101,2);
            INSERT Sube_Kasa_Tanimlari VALUES (1,101,1,'PAV1'),(2,101,2,'PAV2');
            """);
        shop.Branches.Add(new ShopigoBranch { DepoId = 101, Name = "Test" });
        shop.PaymentMethods.Add(new ShopigoPaymentMethod { PavoMediator = 1, Name = "Nakit", PavoType = 1 });
        for (var i = 1; i <= 1001; i++)
        {
            var sale = Sale($"sale-{i}");
            sale.ReceiptNumber = $"R{i}";
            shop.ReceivedSales.Add(sale);
            shop.SaleItems.Add(new ShopigoSaleItem { SaleUuid = sale.Uuid, Quantity = 1, TotalPrice = 100 });
            shop.Payments.Add(new ShopigoPayment { SaleUuid = sale.Uuid, PaymentMethod = "1", Amount = 100 });
        }
        shop.SaleRefunds.Add(new ShopigoSaleRefund { Uuid = "r", SaleUuid = "sale-1001", TotalRefundAmount = 5 });
        await shop.SaveChangesAsync();
        var overview = await new YeniKasaAnalizleriService(shop, mikro, registry)
            .GetDashboardOzetiAsync(Request with { EndDate = Day.AddDays(1) }, default);
        Assert.Equal(1001, overview.ReceiptCount);
        Assert.Equal(100100, overview.PaymentTotal);
        Assert.Equal(0, overview.AnomalyCount);
        Assert.Equal(5, overview.RefundTotal);
        Assert.Equal("2", Assert.Single(overview.SilentRegisters).CashRegisterNo);
    }

    public void Dispose()
    {
        db.Dispose();
        mikro.Dispose();
        furpa.Dispose();
    }
}
