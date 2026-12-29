using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCirolari;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.KasaCirolari;

public sealed class CashTurnoverQueryTests
{
    [SqlServerFact]
    public async Task Overview_SeparatesProvidersAndCountsEachReceiptOnce()
    {
        await using var db = await TemporarySqlServerDatabase.CreateAsync();
        await using var shop = new ShopigoCiroDbContext(new DbContextOptionsBuilder<ShopigoCiroDbContext>()
            .UseSqlServer(db.ConnectionString).Options);
        await using var mikro = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(db.ConnectionString).Options);
        await shop.Database.EnsureCreatedAsync();
        await shop.Database.ExecuteSqlRawAsync("""
            CREATE TABLE groups_data (code nvarchar(30), type nvarchar(20));
            INSERT groups_data VALUES ('card1','customer'),('card1','customer'),('card2','inventory');
            CREATE TABLE DEPOLAR (dep_no int,dep_adi nvarchar(30),dep_bolge_kodu nvarchar(30),dep_iptal bit,dep_hidden bit);
            INSERT DEPOLAR VALUES (101,'A','R',0,0),(102,'B','R',0,0),(103,'C','R',0,1);
            SET IDENTITY_INSERT payment_methods ON;
            INSERT payment_methods (id,name,pavo_type,pavo_mediator,status)
            VALUES (7,'Online',22,14,1),(33,'Trendyol',22,14,1),(3,'BKM',2,2,1),
                   (17,'Furpa Birlik Kart',0,0,1),(9,'Havale',9,28,1),(8,'Ödemesiz',14,27,1);
            SET IDENTITY_INSERT payment_methods OFF;
            """);
        var date = new DateTime(2026, 12, 24);
        foreach (var branch in new[] {101,102,103})
            shop.Branches.Add(new ShopigoBranch { DepoId = branch });
        void Sale(string uuid, string customer, int hour, double total)
        {
            shop.ReceivedSales.Add(new ShopigoReceivedSale { Subeno = "101", Kasano = "1", Customer = customer,
                ReceivedAt = date.AddHours(hour), TotalPrice = total, Status = "4", Uuid = uuid, ReceiptNumber = uuid });
        }
        Sale("a", "card1", 9, 100);
        Sale("b", "2012000000000000", 10, 25);
        Sale("c", "card2", 10, 40);
        Sale("d", "other", 24, 500);
        void Pay(string sale, int? id, string mediator, double amount) =>
            shop.Payments.Add(new ShopigoPayment { SaleUuid = sale, PaymentMethodId = id, PaymentMethod = mediator, Amount = amount });
        Pay("a",33,"14",25);
        Pay("a",33,"14",55);
        Pay("a",3,"2",20);
        Pay("b",17,"0",25);
        Pay("c",null,"999",20);
        Pay("c",9,"28",10);
        Pay("c",8,"27",10);
        shop.SaleRefunds.Add(new ShopigoSaleRefund { Uuid = "r", ReceivedAt = date, MarketId = "101", TotalRefundAmount = 5 });
        await shop.SaveChangesAsync();
        var executor = new CashTurnoverQueryExecutor(shop, mikro);
        var result = await executor.GetOverviewAsync(new(null,date,date,CashTurnoverSource.New), default);
        Assert.Equal(102, Assert.Single(result.MissingBranches).BranchNo);
        Assert.Equal(20, result.DailyCreditCardPayment);
        Assert.Equal(80, result.DailyFuturesSalesTotal);
        Assert.Equal(1, result.DailyFuturesSalesCount);
        Assert.Equal(1, result.DailyDiscountCardCustomerCount);
        Assert.Equal(1, result.DailyFurparaCardCustomerCount);
        Assert.Equal(5, result.DailyExpenseNoteTotal);
        Assert.Equal(1, result.DailyExpenseNoteCount);
        Assert.Equal(155, result.DailyCollectionTotal);
        Assert.Equal(165, result.DailyGrossSalesTotal);
        Assert.Equal(2, result.HourlyTotals.Count);
        Assert.Equal(1, result.PaymentMethods.Single(m => m.PaymentMethodName == "Trendyol").ReceiptCount);
        Assert.Contains(result.PaymentMethods,m => m.Category == "StoreCard");
        Assert.Contains(result.PaymentMethods,m => m.Category == "Unknown");
        Assert.Contains(result.PaymentMethods,m => m.Category == "Other");
        var scoped = await executor.GetOverviewAsync(new(101,date,date.AddDays(1),CashTurnoverSource.New), default);
        Assert.Empty(scoped.MissingBranches);
        Assert.Equal(2, scoped.DailyTotals.Count);
        Assert.Empty(scoped.HourlyTotals);
        var list = await executor.ListAsync(new(101, date, date, CashTurnoverSource.New), default);
        Assert.Equal(155, Assert.Single(list).TotalCollectionAmount);
        Assert.Equal(80, Assert.Single(list).FuturesSalesTotal);

        await shop.Database.ExecuteSqlRawAsync("""
            CREATE TABLE TurnoverTotals (TurnoverId int, TurnoverDate datetime, BranchNo int, CustomerCount int,
                DiscountCardCustomerCount int, FurparaCardCustomerCount int, ExpenseNoteCount int,
                FuturesSalesCount int, TurnoverOverallTotal float);
            CREATE TABLE TurnoverDetails (TurnoverId int, CashTotal float, CreditTotal float, GiftCardTotal float,
                ExpenseNoteTotal float, FuturesSalesTotal float, LastBillTime time);
            INSERT TurnoverTotals VALUES (1,'20261224',101,3,0,0,0,1,90);
            INSERT TurnoverDetails VALUES (1,20,40,10,0,20,'12:10');
            """);
        var old = Assert.Single(await executor.ListAsync(new(101, date, date, CashTurnoverSource.Old), default));
        var detail = await executor.GetDetailAsync(new(101,date,old.ShiftNo,old.CashierCode,CashTurnoverSource.Old), default);
        Assert.Equal(70, detail.Payments.Sum(item => item.Amount));
        Assert.Equal(20, detail.Header.FuturesSalesTotal);
        Assert.Equal(old.TotalCollectionAmount, detail.Header.TotalCollectionAmount);
    }

    [SqlServerFact]
    public async Task Overview_ClassifiesCheckVoucherPaymentsWithMethodZeroAsGiftCard()
    {
        await using var db = await TemporarySqlServerDatabase.CreateAsync();
        await using var shop = new ShopigoCiroDbContext(new DbContextOptionsBuilder<ShopigoCiroDbContext>()
            .UseSqlServer(db.ConnectionString).Options);
        await using var mikro = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(db.ConnectionString).Options);
        await shop.Database.EnsureCreatedAsync();
        await shop.Database.ExecuteSqlRawAsync("""
            CREATE TABLE groups_data (code nvarchar(30), type nvarchar(20));
            CREATE TABLE DEPOLAR (dep_no int,dep_adi nvarchar(30),dep_bolge_kodu nvarchar(30),dep_iptal bit,dep_hidden bit);
            INSERT DEPOLAR VALUES (116,'OZLUCE','2',0,0);
            SET IDENTITY_INSERT payment_methods ON;
            INSERT payment_methods (id,name,pavo_type,pavo_mediator,status)
            VALUES (2,'Nakit',1,1,1),(17,'Furpa Birlik Kart',0,0,1);
            SET IDENTITY_INSERT payment_methods OFF;
            """);

        var date = new DateTime(2026, 11, 8);
        shop.Branches.Add(new ShopigoBranch { DepoId = 116, Name = "OZLUCE" });
        shop.ReceivedSales.AddRange(
            new ShopigoReceivedSale { Subeno = "116", Kasano = "1", ReceivedAt = date.AddHours(10), TotalPrice = 1500, Status = "4", Uuid = "s-cek", ReceiptNumber = "0001" },
            new ShopigoReceivedSale { Subeno = "116", Kasano = "1", ReceivedAt = date.AddHours(11), TotalPrice = 250, Status = "4", Uuid = "s-unk", ReceiptNumber = "0002" },
            new ShopigoReceivedSale { Subeno = "116", Kasano = "1", ReceivedAt = date.AddHours(12), TotalPrice = 100, Status = "4", Uuid = "s-store", ReceiptNumber = "0003" });
        shop.Payments.AddRange(
            new ShopigoPayment { SaleUuid = "s-cek", PaymentMethodId = null, PaymentMethod = "0", CekNo = "2475451605000579", Amount = 1500 },
            new ShopigoPayment { SaleUuid = "s-unk", PaymentMethodId = null, PaymentMethod = "0", CekNo = null, Amount = 250 },
            new ShopigoPayment { SaleUuid = "s-store", PaymentMethodId = 17, PaymentMethod = "0", CekNo = "3877201605001567", Amount = 100 });
        await shop.SaveChangesAsync();

        var executor = new CashTurnoverQueryExecutor(shop, mikro);
        var overview = await executor.GetOverviewAsync(new(116, date, date, CashTurnoverSource.New), default);

        Assert.Equal(1500, overview.DailyGiftCardPayment);
        Assert.Equal(1850, overview.DailyCollectionTotal);

        var checkMethod = Assert.Single(overview.PaymentMethods, m => m.PaymentMethodCode == "CEK");
        Assert.Equal("Hediye / Alışveriş Çeki", checkMethod.PaymentMethodName);
        Assert.Equal("GiftCard", checkMethod.Category);
        Assert.True(checkMethod.IsKnown);
        Assert.Equal(1500, checkMethod.Amount);

        var unknownMethod = Assert.Single(overview.PaymentMethods, m => m.PaymentMethodCode == "0" && m.PaymentMethodId == null);
        Assert.Equal("Unknown", unknownMethod.Category);
        Assert.False(unknownMethod.IsKnown);
        Assert.Equal(250, unknownMethod.Amount);

        var storeCardMethod = Assert.Single(overview.PaymentMethods, m => m.PaymentMethodId == 17);
        Assert.Equal("StoreCard", storeCardMethod.Category);
        Assert.Equal(100, storeCardMethod.Amount);
    }
}
