using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;
using Microsoft.EntityFrameworkCore;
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
    private readonly YeniKasaAnalizleriService service;

    public YeniKasaAnalizleriTests()
    {
        service = new(db, mikro);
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

    public void Dispose()
    {
        db.Dispose();
        mikro.Dispose();
    }
}
