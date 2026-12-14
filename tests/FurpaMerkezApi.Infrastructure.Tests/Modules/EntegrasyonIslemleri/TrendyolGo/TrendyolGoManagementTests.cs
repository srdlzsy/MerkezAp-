using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoManagementTests
{
    [Fact]
    public async Task RuntimeSettings_DatabaseValuesOverrideConfigurationAndInactiveStoreIsHidden()
    {
        await using var db = CreateDbContext();
        var now = new DateTime(2026, 11, 12, 8, 0, 0, DateTimeKind.Utc);
        db.TrendyolGoRuntimeSettings.Add(new TrendyolGoRuntimeSetting(5, 7, 4, false, "tester", now, useStockSummaryTable: false));
        var inactiveStore = new TrendyolGoStoreSetting(1002, 102, "Inactive Store", null, "tester", now);
        inactiveStore.Update(102, "Inactive Store", null, false, "tester", now);
        db.TrendyolGoStoreSettings.AddRange(
            new TrendyolGoStoreSetting(1001, 150, "Database Store", 8, "tester", now),
            inactiveStore,
            new TrendyolGoStoreSetting(1003, 103, "New Store", null, "tester", now));
        await db.SaveChangesAsync();

        var provider = new TrendyolGoRuntimeSettingsProvider(
            db,
            new StaticOptionsMonitor<TrendyolGoOptions>(new TrendyolGoOptions
            {
                PriceListNo = 3,
                PaymentPlanNo = 0,
                StockReserveQuantity = 2,
                BranchPosPriceSync = new TrendyolGoBranchPosPriceSyncOptions { Enabled = true },
                Stores =
                [
                    new TrendyolGoStoreMappingOptions
                    {
                        StoreId = 1001, WarehouseNo = 101, StoreName = "Configured Store"
                    },
                    new TrendyolGoStoreMappingOptions
                    {
                        StoreId = 1002, WarehouseNo = 102, StoreName = "Configured Inactive Store"
                    }
                ]
            }));

        var result = await provider.GetAsync(CancellationToken.None);

        Assert.Equal(5, result.PriceListNo);
        Assert.Equal(7, result.PaymentPlanNo);
        Assert.Equal(4, result.StockReserveQuantity);
        Assert.False(result.BranchPosPriceSyncEnabled);
        Assert.False(result.UseStockSummaryTable);
        Assert.Equal("Database", result.Source);
        Assert.Collection(
            result.Stores.OrderBy(item => item.StoreId),
            store =>
            {
                Assert.Equal(1001, store.StoreId);
                Assert.Equal(150, store.WarehouseNo);
                Assert.Equal(8, store.StockReserveQuantity);
                Assert.Equal("Database", store.Source);
            },
            store =>
            {
                Assert.Equal(1003, store.StoreId);
                Assert.Equal(103, store.WarehouseNo);
                Assert.Null(store.StockReserveQuantity);
            });
    }

    [Fact]
    public void ParseCategories_ReadsNestedCategoryTreeAndBuildsFullPath()
    {
        using var json = JsonDocument.Parse("""
            {
              "categories": [
                {
                  "id": 1410,
                  "name": "Meyve & Sebze",
                  "leaf": false,
                  "subCategories": [
                    { "id": 1469, "name": "Meyve", "leaf": true },
                    { "id": 1470, "name": "Sebze", "leaf": true }
                  ]
                }
              ]
            }
            """);

        var result = TrendyolGoAdministrationService.ParseCategories(json.RootElement);

        Assert.Equal(3, result.Count);
        var vegetable = Assert.Single(result, item => item.CategoryId == 1470);
        Assert.Equal(1410, vegetable.ParentCategoryId);
        Assert.Equal("Meyve & Sebze > Sebze", vegetable.Path);
        Assert.True(vegetable.IsLeaf);
    }

    [Fact]
    public void ParseCategories_ReadsFlatCategoriesWithParentIdAndBuildsFullPath()
    {
        using var json = JsonDocument.Parse("""
            [
              { "id": 5632, "name": "Acı Sos", "parentId": 1441, "isActive": true, "leaf": true },
              { "id": 1441, "name": "Soslar", "parentId": 6121, "isActive": true, "leaf": false },
              { "id": 6121, "name": "Gıda", "parentId": null, "isActive": true, "leaf": false }
            ]
            """);

        var result = TrendyolGoAdministrationService.ParseCategories(json.RootElement);

        Assert.Equal(3, result.Count);
        var hotSauce = Assert.Single(result, item => item.CategoryId == 5632);
        Assert.Equal(1441, hotSauce.ParentCategoryId);
        Assert.Equal("Gıda > Soslar > Acı Sos", hotSauce.Path);
        Assert.True(hotSauce.IsLeaf);
    }

    [Fact]
    public void ParseCategories_AcceptsNumericIdsReturnedAsStrings()
    {
        using var json = JsonDocument.Parse("""
            [
              { "id": "5632", "name": "Acı Sos", "parentId": "1441", "leaf": true },
              { "id": "1441", "name": "Soslar", "parentId": null, "leaf": false }
            ]
            """);

        var result = TrendyolGoAdministrationService.ParseCategories(json.RootElement);

        var hotSauce = Assert.Single(result, item => item.CategoryId == 5632);
        Assert.Equal(1441, hotSauce.ParentCategoryId);
        Assert.Equal("Soslar > Acı Sos", hotSauce.Path);
    }

    [Fact]
    public async Task UpsertProductOverrides_WritesWholeGroupInOneOperationAndReactivatesExistingRows()
    {
        await using var db = CreateDbContext();
        var now = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        db.TrendyolGoCategories.Add(new TrendyolGoCategory(
            5632, "Acı Sos", 1441, "Gıda > Soslar > Acı Sos", true, true, now));
        var existing = new TrendyolGoProductCategoryOverride(
            Guid.NewGuid(), "STK001", 1111, "old-user", now.AddDays(-1));
        existing.Deactivate("old-user", now.AddHours(-1));
        db.TrendyolGoProductCategoryOverrides.Add(existing);
        await db.SaveChangesAsync();

        var options = new StaticOptionsMonitor<TrendyolGoOptions>(new TrendyolGoOptions());
        var service = new TrendyolGoAdministrationService(
            db,
            null!,
            new TrendyolGoRuntimeSettingsProvider(db, options),
            options,
            new FixedClock(now));

        var result = await service.UpsertProductOverridesAsync(
            new TrendyolGoProductCategoryOverridesUpdate([" STK001 ", "STK002", "stk002"], 5632),
            "tester",
            CancellationToken.None);

        Assert.Equal(2, result.Count);
        var rows = await db.TrendyolGoProductCategoryOverrides.OrderBy(item => item.StockCode).ToArrayAsync();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.True(row.IsActive);
            Assert.Equal(5632, row.CategoryId);
            Assert.Equal("tester", row.UpdatedBy);
        });
    }

    [Fact]
    public void BuildBrandSearchCandidates_FoldsTurkishCharactersAndAddsFallbacks()
    {
        var ulker = TrendyolGoIntegrationService.BuildBrandSearchCandidates("ÜLKER");
        Assert.Equal("ULKER", ulker[0]);
        Assert.Contains("ÜLKER", ulker);

        var bursaSu = TrendyolGoIntegrationService.BuildBrandSearchCandidates("BURSA SU");
        Assert.Equal("BURSA SU", bursaSu[0]);
        Assert.Contains("BURSA", bursaSu);

        var concatenated = TrendyolGoIntegrationService.BuildBrandSearchCandidates("LAVACHEQUİRİT");
        Assert.Equal("LAVACHEQUIRIT", concatenated[0]);
        Assert.Contains("LAVACH", concatenated);
    }

    [Fact]
    public async Task UpsertProductBrandOverridesAsync_SavesAndDeactivatesPerStockCode()
    {
        await using var db = CreateDbContext();
        var options = new StaticOptionsMonitor<TrendyolGoOptions>(new TrendyolGoOptions());
        var runtimeProvider = new TrendyolGoRuntimeSettingsProvider(db, options);
        var service = new TrendyolGoAdministrationService(
            db,
            null!,
            runtimeProvider,
            options,
            new FixedClock(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc)));

        var created = await service.UpsertProductBrandOverridesAsync(
            new TrendyolGoProductBrandOverridesUpdate(["012331", "012332", "012331"], 98765, "Emel"),
            "admin",
            CancellationToken.None);

        Assert.Equal(2, created.Count);
        Assert.All(created, item =>
        {
            Assert.Equal(98765, item.TrendyolBrandId);
            Assert.Equal("Emel", item.TrendyolBrandName);
            Assert.True(item.IsActive);
        });

        var overview = await service.GetOverviewAsync(null, CancellationToken.None);
        Assert.NotNull(overview.ProductBrandOverrides);
        Assert.Equal(2, overview.ProductBrandOverrides!.Count);

        var firstId = created.First().Id;
        await service.DeleteProductBrandOverrideAsync(firstId, "admin", CancellationToken.None);

        var afterDelete = await service.GetOverviewAsync(null, CancellationToken.None);
        Assert.Single(afterDelete.ProductBrandOverrides!);
    }

    [Fact]
    public void CatalogBuildRow_UsesProductBrandOverrideWhenMikroBrandCodeIsEmpty()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            StockCode: "012331",
            ProductName: "EMEL GRANIT TAVA 24CM*12",
            Barcode: "8680114196992",
            BrandCode: null,
            CategoryCode: "02.10.04.02",
            MainGroupCode: "02",
            VatRate: 20,
            Price: 299.90m,
            Blocked: false);

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase),
            approvedCategoryId: 4510,
            categoryMappingSource: "CategoryRule",
            approvedBrandId: 98765);

        Assert.Equal("Ready", row.Status);
        Assert.Equal(98765, row.TrendyolBrandId);
        Assert.Equal(4510, row.TrendyolCategoryId);
    }

    private static AuthDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"trendyol-go-management-{Guid.NewGuid():N}")
            .Options;
        return new AuthDbContext(options);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }
}
