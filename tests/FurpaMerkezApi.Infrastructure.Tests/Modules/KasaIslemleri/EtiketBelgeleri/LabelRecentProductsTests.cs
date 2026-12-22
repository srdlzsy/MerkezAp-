using System.Text.RegularExpressions;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Products;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class LabelRecentProductsTests
{
    [Fact]
    public async Task RecentReceipts_AreDistinctOrderedAndEnrichedInBulkForTheWarehouse()
    {
        await using var db = CreateDatabase();
        var first = AddReceipt(db, "A", new DateTime(2026, 12, 20), transfer: false);
        var second = AddReceipt(db, "B", new DateTime(2026, 12, 19), transfer: true);
        second.sth_lastup_date = new DateTime(2026, 12, 22);
        var repeated = AddReceipt(db, "A", new DateTime(2026, 12, 21), transfer: false);
        AddReceipt(db, "C", new DateTime(2026, 12, 18), transfer: false);
        // Changes made to a company receipt later must not make it a new receiving.
        first.sth_lastup_date = new DateTime(2026, 12, 23);
        repeated.sth_lastup_date = new DateTime(2026, 12, 23);
        await db.SaveChangesAsync();
        var promotions = new RecordingPromotions();
        var service = new ListLabelRecentProductsUseCase(db, new LabelProductQueryExecutor(db, promotions));

        var products = (await service.ExecuteAsync(new(116, 2), CancellationToken.None)).ToArray();

        Assert.Equal(["B", "A"], products.Select(product => product.ProductCode));
        Assert.All(products, product =>
        {
            Assert.Equal(25, product.Price);
            Assert.Equal("ADET", product.UnitName);
            Assert.Equal($"BAR-{product.ProductCode}", product.Barcode);
            Assert.NotNull(product.Promotion);
        });
        Assert.Equal(1, promotions.CallCount);
        Assert.Equal(116, promotions.WarehouseNo);
        Assert.Equal(2, promotions.Prices.Count);
        Assert.Equal(3, (await service.ExecuteAsync(new(116), CancellationToken.None)).Count);
    }

    [Fact]
    public async Task ReceiptFilters_ExcludeOtherWarehousesPendingTransfersReturnsAndCancelledRows()
    {
        await using var db = CreateDatabase();
        var date = new DateTime(2026, 12, 22);
        AddReceipt(db, "VALID", date, false);
        AddReceipt(db, "OTHER", date, false).sth_giris_depo_no = 117;
        AddReceipt(db, "PENDING", date, true).sth_nakliyedurumu = 0;
        AddReceipt(db, "ZERO", date, true).sth_FormulMiktar = 0;
        AddReceipt(db, "RETURN", date, false).sth_normal_iade = 1;
        AddReceipt(db, "CANCELLED", date, false).sth_iptal = true;
        AddReceipt(db, "NOQUANTITY", date, false).sth_miktar = 0;
        AddReceipt(db, "OUTGOING", date, false).sth_tip = 1;
        AddReceipt(db, "COUNTING", date, false).sth_evraktip = 12;
        AddReceipt(db, "RETAIL", date, false).sth_cins = 1;
        AddReceipt(db, "NOTCOMPANY", date, false).sth_cari_cinsi = 1;
        AddReceipt(db, "DELETED", date, false);
        db.STOKLARs.Local.Single(stock => stock.sto_kod == "DELETED").sto_iptal = true;
        await db.SaveChangesAsync();

        var codes = await ListLabelRecentProductsUseCase.BuildProductCodesQuery(db, new(116)).ToArrayAsync();
        Assert.Equal(["VALID"], codes);
    }

    [Fact]
    public async Task EmptyWarehouse_DoesNotLoadPromotions()
    {
        await using var db = CreateDatabase();
        var promotions = new RecordingPromotions();
        var service = new ListLabelRecentProductsUseCase(db, new LabelProductQueryExecutor(db, promotions));
        Assert.Empty(await service.ExecuteAsync(new(116), CancellationToken.None));
        Assert.Equal(0, promotions.CallCount);
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(116, 0)]
    [InlineData(116, -1)]
    [InlineData(116, 1001)]
    public async Task InvalidRequest_IsRejectedBeforeDatabaseAccess(int warehouseNo, int take)
    {
        await using var db = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>().Options);
        var service = new ListLabelRecentProductsUseCase(db, new LabelProductQueryExecutor(db, new RecordingPromotions()));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(new(warehouseNo, take), CancellationToken.None));
    }

    [SqlServerFact]
    public async Task SqlServer_GroupsBeforeLimitingAndCombinesInvoiceAndAcceptedTransferRows()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.STOKLAR (sto_kod nvarchar(25), sto_iptal bit);
            CREATE TABLE dbo.STOK_HAREKETLERI (
                sth_stok_kod nvarchar(25), sth_giris_depo_no int, sth_iptal bit, sth_normal_iade tinyint,
                sth_miktar float, sth_tip tinyint, sth_cari_cinsi tinyint, sth_cins tinyint,
                sth_evraktip tinyint, sth_nakliyedurumu tinyint, sth_FormulMiktar float,
                sth_create_date datetime, sth_lastup_date datetime);
            INSERT INTO dbo.STOKLAR VALUES ('A', 0), ('B', 0), ('C', 0), ('D', 0), ('E', 0);
            INSERT INTO dbo.STOK_HAREKETLERI VALUES
                ('A',116,0,0,5,0,0,0,13,0,0,'20261220','20261223'),
                ('A',116,0,0,5,0,0,0,13,0,0,'20261221','20261223'),
                ('B',116,0,0,5,2,0,6,17,1,5,'20261219','20261222'),
                ('C',116,0,0,5,0,0,16,3,0,0,'20261218','20261218'),
                ('D',117,0,0,5,0,0,0,13,0,0,'20261223','20261223'),
                ('E',116,0,0,5,2,0,6,17,0,5,'20261223','20261223');
            """);
        var query = ListLabelRecentProductsUseCase.BuildProductCodesQuery(db, new(116, 2));
        var sql = query.ToQueryString();
        Assert.Contains("GROUP BY", sql);
        Assert.Contains("TOP(", sql);
        Assert.Equal(["B", "A"], await query.ToArrayAsync());
        Assert.Equal(["B", "A", "C"], await ListLabelRecentProductsUseCase
            .BuildProductCodesQuery(db, new(116)).ToArrayAsync());

        // Use the install script's real filter, without ONLINE options unsupported by LocalDB.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "docs", "UYGULAMA_INDEXLERI.sql")))
            root = root.Parent;
        Assert.NotNull(root);
        var script = await File.ReadAllTextAsync(Path.Combine(root.FullName, "docs", "UYGULAMA_INDEXLERI.sql"));
        var block = Regex.Match(script, @"(?s)-- BEGIN IX_FR_STH_EtiketSonGelen(.*?)-- END IX_FR_STH_EtiketSonGelen").Groups[1].Value;
        var definition = Regex.Match(block, @"(?s)CREATE NONCLUSTERED INDEX.*?(?=\s+WITH\s*\()").Value;
        Assert.NotEmpty(definition);
        await db.Database.ExecuteSqlRawAsync(definition + ";");

        // Forcing the index in this test makes SQL reject a query whose predicates cannot use its filter.
        var indexedSql = Regex.Replace(sql, @"\[STOK_HAREKETLERI\] AS \[\w+\]",
            "$0 WITH (INDEX(IX_FR_STH_EtiketSonGelen))");
        Assert.NotEqual(sql, indexedSql);
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = indexedSql;
        await using var reader = await command.ExecuteReaderAsync();
        var indexedCodes = new List<string>();
        while (await reader.ReadAsync()) indexedCodes.Add(reader.GetString(0));
        Assert.Equal(["B", "A"], indexedCodes);
    }

    private static MikroDbContext CreateDatabase() => new(new DbContextOptionsBuilder<MikroDbContext>()
        .UseInMemoryDatabase($"recent-label-products-{Guid.NewGuid():N}").Options);

    private static STOK_HAREKETLERI AddReceipt(MikroDbContext db, string code, DateTime date, bool transfer)
    {
        if (!db.STOKLARs.Local.Any(stock => stock.sto_kod == code))
        {
            db.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = code,
                sto_isim = $"Product {code}", sto_birim1_ad = "ADET" });
            db.STOK_SATIS_FIYAT_LISTELERIs.Add(new STOK_SATIS_FIYAT_LISTELERI {
                sfiyat_Guid = Guid.NewGuid(), sfiyat_stokkod = code, sfiyat_deposirano = 116,
                sfiyat_birim_pntr = 1, sfiyat_listesirano = 1, sfiyat_fiyati = 25 });
            db.BARKOD_TANIMLARIs.Add(new BARKOD_TANIMLARI {
                bar_Guid = Guid.NewGuid(), bar_stokkodu = code, bar_kodu = $"BAR-{code}", bar_master = true });
        }
        var movement = new STOK_HAREKETLERI {
            sth_Guid = Guid.NewGuid(), sth_stok_kod = code, sth_giris_depo_no = 116,
            sth_create_date = date, sth_normal_iade = 0, sth_miktar = 5, sth_cari_cinsi = 0,
            sth_tip = (byte)(transfer ? 2 : 0), sth_cins = (byte)(transfer ? 6 : 0),
            sth_evraktip = (byte)(transfer ? 17 : 13), sth_nakliyedurumu = (byte)(transfer ? 1 : 0),
            sth_FormulMiktar = transfer ? 5 : 0
        };
        db.STOK_HAREKETLERIs.Add(movement);
        return movement;
    }

    private sealed class RecordingPromotions : ILabelPromotionLookup
    {
        public int CallCount { get; private set; }
        public int WarehouseNo { get; private set; }
        public IReadOnlyDictionary<string, double> Prices { get; private set; } = new Dictionary<string, double>();
        public Task<IReadOnlyDictionary<string, LabelPromotionDto>> GetActiveProductPromotionsAsync(
            int warehouseNo, IReadOnlyDictionary<string, double> pricesByStockCode, CancellationToken cancellationToken)
        {
            CallCount++;
            WarehouseNo = warehouseNo;
            Prices = pricesByStockCode;
            return Task.FromResult<IReadOnlyDictionary<string, LabelPromotionDto>>(pricesByStockCode
                .ToDictionary(item => item.Key, item => new LabelPromotionDto { IsActive = true, NormalPrice = item.Value }));
        }
        public Task<IReadOnlyCollection<string>> GetActiveProductCodesAsync(int warehouseNo, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
