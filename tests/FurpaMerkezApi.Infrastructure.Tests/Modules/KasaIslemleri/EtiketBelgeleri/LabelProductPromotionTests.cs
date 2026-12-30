using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Detail;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data;
using System.Data.Common;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class LabelProductPromotionTests
{
    [SqlServerFact]
    public async Task SingleProduct_SeeksLatestPriceAndChange()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var capture = new LabelSqlCapture();
        await using var context = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).AddInterceptors(capture).Options);
        var executor = new LabelProductQueryExecutor(context, new RecordingPromotionLookup());

        await executor.ExecuteAsync(149, ["006600", " 006600 "], 0, default);

        Assert.DoesNotContain("ROW_NUMBER", capture.Sql);
        Assert.Contains("TOP(1)", capture.Sql);
        Assert.Matches(@"\[sfiyat_stokkod\]\s*=\s*@", capture.Sql);
        Assert.Matches(@"\[fid_stok_kod\]\s*=\s*@", capture.Sql);
    }

    [SqlServerFact]
    public async Task MultipleProducts_SeekLatestPriceAndChange()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var capture = new LabelSqlCapture();
        await using var context = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).AddInterceptors(capture).Options);
        var executor = new LabelProductQueryExecutor(context, new RecordingPromotionLookup());

        await executor.ExecuteAsync(149, ["006600", " 006600 ", "000001"], 0, default);

        Assert.DoesNotContain("ROW_NUMBER", capture.Sql);
        Assert.Contains("TOP(1)", capture.Sql);
        Assert.Matches(@"\[sfiyat_stokkod\]\s+IN\s*\(", capture.Sql);
        Assert.Matches(@"\[fid_stok_kod\]\s+IN\s*\(", capture.Sql);
    }

    // Inspect the SQL Server translation without creating the full Mikro schema.
    private sealed class LabelSqlCapture : DbCommandInterceptor
    {
        public string Sql { get; private set; } = "";

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Sql = command.CommandText;
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(
                new DataTable().CreateDataReader()));
        }
    }

    [Fact]
    public async Task SingleProduct_UsesSamePriceAndHistoryAsBulkForNormalizedCode()
    {
        await using var db = CreateDbContext();
        var day = new DateTime(2026, 12, 30);
        AddProduct(db, "STK001", 101, 100d, day);
        AddProduct(db, "STK002", 102, 60d, day.AddHours(1));
        await db.SaveChangesAsync();
        var executor = new LabelProductQueryExecutor(db, new RecordingPromotionLookup());
        var single = await executor.ExecuteAsync(149, [" STK001 ", "STK001"], 0, default);
        var bulk = await executor.ExecuteAsync(149, ["STK001", "STK002"], 0, default);
        Assert.Single(single);
        Assert.Equal(2, bulk.Count);
        Assert.Equivalent(bulk["STK001"], single["STK001"], strict: true);
        var missing = await executor.ExecuteAsync(149, ["MISSING"], 0, default);
        var bulkMissing = await executor.ExecuteAsync(149, ["STK001", "MISSING"], 0, default);
        Assert.Equivalent(bulkMissing["MISSING"], missing["MISSING"], strict: true);
    }

    [Fact]
    public async Task PriceChangedProducts_LoadPromotionsOnceForAllStockCodes()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 10, 6, 10, 0, 0);
        AddProduct(dbContext, "STK001", 101, 100d, now);
        AddProduct(dbContext, "STK002", 102, 50d, now);
        await dbContext.SaveChangesAsync();

        var promotionLookup = new RecordingPromotionLookup();
        var executor = new LabelProductQueryExecutor(dbContext, promotionLookup);

        var result = await executor.ListPriceChangedProductsAsync(
            149,
            now.AddMinutes(-1),
            CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Equal(1, promotionLookup.CallCount);
        Assert.Equal(100d, promotionLookup.LastPricesByStockCode["STK001"]);
        Assert.Equal(50d, promotionLookup.LastPricesByStockCode["STK002"]);
        Assert.All(result, item => Assert.NotNull(item.Promotion));
    }

    [Fact]
    public async Task LabelDocumentProducts_IncludeBulkResolvedPromotion()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 10, 6, 10, 0, 0);
        AddProduct(dbContext, "STK001", 101, 100d, now);
        await dbContext.SaveChangesAsync();

        var promotionLookup = new RecordingPromotionLookup();
        var executor = new LabelProductQueryExecutor(dbContext, promotionLookup);

        var result = await executor.ExecuteAsync(
            149,
            ["STK001"],
            42,
            CancellationToken.None);

        var product = Assert.Single(result).Value;
        Assert.Equal(1, promotionLookup.CallCount);
        Assert.NotNull(product.Promotion);
        Assert.Equal(80d, product.Promotion.PromotionPrice);
    }

    [Fact]
    public async Task ActivePromotionProducts_IncludeProductWithoutRecentPriceChangeRequirement()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 10, 6, 10, 0, 0);
        AddProduct(dbContext, "STK001", 101, 100d, now);
        await dbContext.SaveChangesAsync();

        var promotionLookup = new RecordingPromotionLookup();
        var executor = new LabelProductQueryExecutor(dbContext, promotionLookup);

        var result = await executor.ListActivePromotionProductsAsync(
            149,
            CancellationToken.None);

        var product = Assert.Single(result);
        Assert.Equal("STK001", product.ProductCode);
        Assert.Equal(100d, product.Price);
        Assert.Equal("Shopigo", product.Promotion.Source);
        Assert.Equal(80d, product.Promotion.PromotionPrice);
    }

    [Fact]
    public async Task ManualLabelProduct_ResolvesPriceChangeAndPromotionFromLabelSource()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 10, 27, 10, 0, 0);
        AddProduct(dbContext, "STK001", 101, 100d, now);
        await dbContext.SaveChangesAsync();

        var promotionLookup = new RecordingPromotionLookup();
        var useCase = new GetLabelProductUseCase(
            new LabelProductQueryExecutor(dbContext, promotionLookup));

        var product = await useCase.ExecuteAsync(
            new LabelProductDetailRequest(149, " STK001 "),
            CancellationToken.None);

        Assert.NotNull(product);
        Assert.Equal(110d, product.OldPrice);
        Assert.Equal(100d, product.Price);
        Assert.Equal(80d, product.Promotion?.EffectiveUnitPrice);
    }

    [Fact]
    public async Task PriceChangedProducts_ExcludesTrendyolAndNonRetailPriceListChanges()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 12, 25, 9, 0, 0);

        // STK001: List 1 changed (should be returned with List 1 prices, even though List 3 changed later).
        AddProduct(dbContext, "STK001", 101, 100d, now);
        dbContext.STOK_FIYAT_DEGISIKLIKLERIs.Add(new STOK_FIYAT_DEGISIKLIKLERI
        {
            fid_Guid = Guid.NewGuid(),
            fid_create_date = now.AddMinutes(5),
            fid_lastup_date = now.AddMinutes(5),
            fid_stok_kod = "STK001",
            fid_depo_no = 149,
            fid_fiyat_no = 3,
            fid_yapildi_fl = 1,
            fid_eskifiy_tutar = 135d,
            fid_yenifiy_tutar = 145d
        });

        // STK002: Only List 3 (Trendyol) changed (must NOT appear in store shelf label list).
        dbContext.STOKLARs.Add(new STOKLAR
        {
            sto_Guid = Guid.NewGuid(),
            sto_create_date = now.AddYears(-1),
            sto_kod = "STK002",
            sto_isim = "Trendyol Only Changed",
            sto_plu_no = 102,
            sto_satis_dursun = 0,
            sto_birim1_ad = "ADET"
        });
        dbContext.STOK_FIYAT_DEGISIKLIKLERIs.Add(new STOK_FIYAT_DEGISIKLIKLERI
        {
            fid_Guid = Guid.NewGuid(),
            fid_create_date = now.AddMinutes(2),
            fid_lastup_date = now.AddMinutes(2),
            fid_stok_kod = "STK002",
            fid_depo_no = 149,
            fid_fiyat_no = 3,
            fid_yapildi_fl = 1,
            fid_eskifiy_tutar = 80d,
            fid_yenifiy_tutar = 95d
        });
        dbContext.STOK_SATIS_FIYAT_LISTELERIs.Add(new STOK_SATIS_FIYAT_LISTELERI
        {
            sfiyat_Guid = Guid.NewGuid(),
            sfiyat_create_date = now,
            sfiyat_stokkod = "STK002",
            sfiyat_deposirano = 149,
            sfiyat_birim_pntr = 1,
            sfiyat_listesirano = 3,
            sfiyat_fiyati = 95d
        });
        await dbContext.SaveChangesAsync();

        var executor = new LabelProductQueryExecutor(dbContext, new RecordingPromotionLookup());
        var result = await executor.ListPriceChangedProductsAsync(149, now.AddMinutes(-1), CancellationToken.None);

        var onlyItem = Assert.Single(result);
        Assert.Equal("STK001", onlyItem.ProductCode);
        Assert.Equal(110d, onlyItem.OldPrice);
        Assert.Equal(100d, onlyItem.Price);
    }

    [Fact]
    public async Task LabelDocumentProducts_IgnoresNonRetailPriceListsWhenList1IsMissing()
    {
        await using var dbContext = CreateDbContext();
        var now = new DateTime(2026, 12, 25, 9, 0, 0);

        dbContext.STOKLARs.Add(new STOKLAR
        {
            sto_Guid = Guid.NewGuid(),
            sto_create_date = now.AddYears(-1),
            sto_kod = "STK003",
            sto_isim = "Only Trendyol Priced",
            sto_plu_no = 103,
            sto_satis_dursun = 0,
            sto_birim1_ad = "ADET"
        });
        dbContext.STOK_SATIS_FIYAT_LISTELERIs.Add(new STOK_SATIS_FIYAT_LISTELERI
        {
            sfiyat_Guid = Guid.NewGuid(),
            sfiyat_create_date = now,
            sfiyat_stokkod = "STK003",
            sfiyat_deposirano = 149,
            sfiyat_birim_pntr = 1,
            sfiyat_listesirano = 3,
            sfiyat_fiyati = 250d
        });
        dbContext.STOK_FIYAT_DEGISIKLIKLERIs.Add(new STOK_FIYAT_DEGISIKLIKLERI
        {
            fid_Guid = Guid.NewGuid(),
            fid_create_date = now,
            fid_lastup_date = now,
            fid_stok_kod = "STK003",
            fid_depo_no = 149,
            fid_fiyat_no = 3,
            fid_yapildi_fl = 1,
            fid_eskifiy_tutar = 200d,
            fid_yenifiy_tutar = 250d
        });
        await dbContext.SaveChangesAsync();

        var executor = new LabelProductQueryExecutor(dbContext, new RecordingPromotionLookup());
        var result = await executor.ExecuteAsync(149, ["STK003"], 99, CancellationToken.None);

        var product = Assert.Single(result).Value;
        Assert.Equal(0d, product.Price);
        Assert.Equal(0d, product.OldPrice);
    }

    private static void AddProduct(
        MikroDbContext dbContext,
        string stockCode,
        int pluNo,
        double price,
        DateTime now)
    {
        dbContext.STOKLARs.Add(new STOKLAR
        {
            sto_Guid = Guid.NewGuid(),
            sto_create_date = now.AddYears(-1),
            sto_kod = stockCode,
            sto_isim = $"Product {stockCode}",
            sto_plu_no = pluNo,
            sto_satis_dursun = 0,
            sto_birim1_ad = "ADET"
        });
        dbContext.STOK_FIYAT_DEGISIKLIKLERIs.Add(new STOK_FIYAT_DEGISIKLIKLERI
        {
            fid_Guid = Guid.NewGuid(),
            fid_create_date = now,
            fid_lastup_date = now,
            fid_stok_kod = stockCode,
            fid_depo_no = 149,
            fid_fiyat_no = 1,
            fid_yapildi_fl = 1,
            fid_eskifiy_tutar = price + 10,
            fid_yenifiy_tutar = price
        });
        dbContext.STOK_SATIS_FIYAT_LISTELERIs.Add(new STOK_SATIS_FIYAT_LISTELERI
        {
            sfiyat_Guid = Guid.NewGuid(),
            sfiyat_create_date = now,
            sfiyat_stokkod = stockCode,
            sfiyat_deposirano = 149,
            sfiyat_birim_pntr = 1,
            sfiyat_listesirano = 1,
            sfiyat_fiyati = price
        });
    }

    private static MikroDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<MikroDbContext>()
            .UseInMemoryDatabase($"label-product-promotion-{Guid.NewGuid():N}")
            .Options;

        return new MikroDbContext(options);
    }

    private sealed class RecordingPromotionLookup : ILabelPromotionLookup
    {
        public int CallCount { get; private set; }

        public IReadOnlyDictionary<string, double> LastPricesByStockCode { get; private set; } =
            new Dictionary<string, double>();

        public Task<IReadOnlyDictionary<string, LabelPromotionDto>> GetActiveProductPromotionsAsync(
            int warehouseNo,
            IReadOnlyDictionary<string, double> pricesByStockCode,
            CancellationToken cancellationToken)
        {
            CallCount++;
            LastPricesByStockCode = pricesByStockCode;

            return Task.FromResult<IReadOnlyDictionary<string, LabelPromotionDto>>(
                pricesByStockCode.ToDictionary(
                    item => item.Key,
                    item => CreatePromotion(item.Key, item.Value),
                    StringComparer.OrdinalIgnoreCase));
        }

        public Task<IReadOnlyCollection<string>> GetActiveProductCodesAsync(
            int warehouseNo,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>>(["STK001"]);

        private static LabelPromotionDto CreatePromotion(string stockCode, double price) =>
            new()
            {
                Source = "Shopigo",
                IsActive = true,
                PromotionCode = $"P-{stockCode}",
                PromotionType = "PUF1",
                NormalPrice = price,
                PromotionPrice = price * 0.8,
                EffectiveUnitPrice = price * 0.8,
                RequiredProductCode = stockCode,
                RequiredQuantity = 1,
                DiscountedProductCode = stockCode,
                DiscountedQuantity = 1,
                DiscountType = "PERCENTAGE",
                DiscountValue = 20,
                DiscountRate = 20
            };
    }
}
