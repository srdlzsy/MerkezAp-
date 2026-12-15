using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoCatalogWorkbenchTests
{
    [Theory]
    [InlineData("Trendyol Go Product create failed: tekrarlı ürün oluşturma isteği atılamaz.")]
    [InlineData("Trendyol Go Product create failed: tekrarli urun olusturma istegi atilamaz.")]
    [InlineData("Duplicate product create request")]
    public void DuplicateCatalogCreateRejection_IsRecognized(string message)
    {
        Assert.True(TrendyolGoCatalogWorkbench.IsDuplicateCatalogCreateRejection(
            new HttpRequestException(message)));
        Assert.False(TrendyolGoCatalogWorkbench.IsDuplicateCatalogCreateRejection(
            new HttpRequestException("Trendyol Go request timed out.")));
    }

    [Fact]
    public void BuildRow_DoesNotRecreateProductWhenStockCodeAlreadyExistsWithDifferentBarcode()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "007921", "OMO MATIK", "8690793020075", "BRAND", "CATEGORY", 20, 199.50m, false);

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["BRAND"] = 1 },
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["CATEGORY"] = 2 },
            existingStockCodes: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["007921"] = "2700581"
            });

        Assert.Equal("ExistingStockCode", row.Status);
        Assert.Contains("2700581", row.Reason, StringComparison.Ordinal);
        Assert.Contains("yeni urun olusturulmadi", row.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InferMappings_UsesUnambiguousSiblingProductMapping()
    {
        var trendyolProducts = new[]
        {
            new TrendyolGoPriceStockWorkbench.TrendyolProduct("sibling-1", "Erikli Su", 20m, 10, 35246, 1420),
            new TrendyolGoPriceStockWorkbench.TrendyolProduct("sibling-2", "Erikli Su", 25m, 10, 35246, 1420)
        };
        var mikroProducts = new Dictionary<string, TrendyolGoCatalogWorkbench.MikroCatalogProduct>
        {
            ["sibling-1"] = new("001", "ERIKLI SU", "sibling-1", "0327", "01.03.02.01", 1, 20m, false),
            ["sibling-2"] = new("002", "ERIKLI SU", "sibling-2", "0327", "01.03.02.01", 1, 25m, false)
        };

        var mappings = TrendyolGoCatalogWorkbench.InferMappings(
            trendyolProducts,
            mikroProducts,
            product => product.BrandCode,
            product => product.BrandId,
            new Dictionary<string, long>());

        Assert.Equal(35246, mappings["0327"]);
    }

    [Fact]
    public void InferMappings_DoesNotGuessWhenSiblingMappingsConflict()
    {
        var trendyolProducts = new[]
        {
            new TrendyolGoPriceStockWorkbench.TrendyolProduct("sibling-1", "Product 1", 20m, 10, 35246, 1420),
            new TrendyolGoPriceStockWorkbench.TrendyolProduct("sibling-2", "Product 2", 25m, 10, 99999, 1420)
        };
        var mikroProducts = new Dictionary<string, TrendyolGoCatalogWorkbench.MikroCatalogProduct>
        {
            ["sibling-1"] = new("001", "PRODUCT 1", "sibling-1", "0327", "01.03.02.01", 1, 20m, false),
            ["sibling-2"] = new("002", "PRODUCT 2", "sibling-2", "0327", "01.03.02.01", 1, 25m, false)
        };

        var mappings = TrendyolGoCatalogWorkbench.InferMappings(
            trendyolProducts,
            mikroProducts,
            product => product.BrandCode,
            product => product.BrandId,
            new Dictionary<string, long>());

        Assert.DoesNotContain("0327", mappings);
    }

    [Fact]
    public void BuildRow_WhenBarcodeNotInExisting_AndMappingsPresent_ReturnsReady()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "000322",
            "ERİKLİ SU 0,75 LT CAM",
            "8690793020075",
            "0327",
            "01.03.02.01",
            1,
            115.00m,
            false);

        var existingBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var duplicateBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var brandMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["0327"] = 35246 };
        var categoryMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["01.03.02.01"] = 1420 };

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            existingBarcodes,
            duplicateBarcodes,
            brandMappings,
            categoryMappings);

        Assert.Equal("Ready", row.Status);
        Assert.Null(row.Reason);
        Assert.Equal(35246, row.TrendyolBrandId);
        Assert.Equal(1420, row.TrendyolCategoryId);
        Assert.Equal("8690793020075", row.Barcode);
    }

    [Fact]
    public void BuildRow_WhenMappingsMissing_ReturnsMappingRequired()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "000322",
            "ERİKLİ SU 0,75 LT CAM",
            "8690793020075",
            "0327",
            "01.03.02.01",
            1,
            115.00m,
            false);

        var existingBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var duplicateBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var brandMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var categoryMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            existingBarcodes,
            duplicateBarcodes,
            brandMappings,
            categoryMappings);

        Assert.Equal("MappingRequired", row.Status);
        Assert.Equal("Trendyol marka ve kategori eslemesi gerekli.", row.Reason);
    }

    [Fact]
    public void BuildRow_WhenBarcodeAlreadyExists_DoesNotCreateItAgain()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "000322",
            "ERIKLI SU 0,75 LT CAM",
            "8690793020075",
            "0327",
            "01.03.02.01",
            1,
            115.00m,
            false);

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            new HashSet<string>(StringComparer.Ordinal) { "8690793020075" },
            new HashSet<string>(StringComparer.Ordinal),
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));

        Assert.Equal("Existing", row.Status);
        Assert.Null(row.Reason);
    }

    [Fact]
    public void BuildRow_WhenUnsafeDefaultsAreConfigured_StillRequiresExplicitMappings()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "000322",
            "ERİKLİ SU 0,75 LT CAM",
            "8690793020075",
            "0327",
            "01.03.02.01",
            1,
            115.00m,
            false);

        var existingBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var duplicateBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var brandMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var categoryMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            existingBarcodes,
            duplicateBarcodes,
            brandMappings,
            categoryMappings,
            defaultBrandId: 1334359,
            defaultCategoryId: 1420);

        Assert.Equal("MappingRequired", row.Status);
        Assert.Null(row.TrendyolBrandId);
        Assert.Null(row.TrendyolCategoryId);
    }

    [Fact]
    public void BuildRow_WhenProductBlocked_ReturnsSkippedWithReason()
    {
        var product = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "000322",
            "ERİKLİ SU 0,75 LT CAM",
            "8690793020075",
            "0327",
            "01.03.02.01",
            1,
            115.00m,
            true);

        var existingBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var duplicateBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var brandMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var categoryMappings = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        var row = TrendyolGoCatalogWorkbench.BuildRow(
            product,
            existingBarcodes,
            duplicateBarcodes,
            brandMappings,
            categoryMappings);

        Assert.Equal("Skipped", row.Status);
        Assert.Equal("Urun Mikro'da pasif veya satisa kapali.", row.Reason);
    }

    [Theory]
    [InlineData("2700123", "FURPA2700123")]
    [InlineData(" 2900139 ", "FURPA2900139")]
    [InlineData("FURPA2900139", "FURPA2900139")]
    [InlineData("2968000009189", "2968000009189")]
    [InlineData("8690793020075", "8690793020075")]
    public void BarcodeRule_AppliesUppercaseFurpaPrefixOnlyForShortScaleBarcodesStartingWith27Or29(
        string rawBarcode,
        string expected)
    {
        var formatted = TrendyolGoBarcodeRule.FormatBarcode(rawBarcode);

        Assert.Equal(expected, formatted);
    }

    [Fact]
    public void BarcodeRule_ExpandLookupBarcodes_IncludesStrippedRawBarcodeForFurpaPrefix()
    {
        var expanded = TrendyolGoBarcodeRule.ExpandLookupBarcodes(["FURPA2700123", "8690793020075"]);

        Assert.Contains("FURPA2700123", expanded);
        Assert.Contains("2700123", expanded);
        Assert.Contains("8690793020075", expanded);
    }

    [Fact]
    public void BarcodeRule_SqlRankedBarcodesCte_PrioritizesPricedMasterAndUnitOneBarcodes()
    {
        var cte = TrendyolGoBarcodeRule.SqlRankedBarcodesCte();

        var pricedIdx = cte.IndexOf("STOK_SATIS_FIYAT_LISTELERI", StringComparison.Ordinal);
        var masterIdx = cte.IndexOf("barcode.bar_master", StringComparison.Ordinal);
        var unitOneIdx = cte.IndexOf("barcode.bar_birimpntr", masterIdx, StringComparison.Ordinal);
        var dateIdx = cte.IndexOf("bar_lastup_date", StringComparison.Ordinal);

        Assert.True(pricedIdx > 0);
        Assert.True(masterIdx > pricedIdx);
        Assert.True(unitOneIdx > masterIdx);
        Assert.True(dateIdx > unitOneIdx);
    }

    [Fact]
    public void CanPotentiallyAutoCreate_FiltersOutBlockedInvalidAndZeroPriceBeforeTrendyolLookups()
    {
        var duplicates = new HashSet<string>(StringComparer.Ordinal) { "8690000000099" };

        var valid = new TrendyolGoCatalogWorkbench.MikroCatalogProduct(
            "001", "ULKER BISKUVI", "8690000000001", "ULK", "CAT1", 10, 25m, false);
        var blocked = valid with { Blocked = true };
        var zeroPrice = valid with { Price = 0m };
        var badVat = valid with { VatRate = 8 };
        var duplicate = valid with { Barcode = "8690000000099" };
        var badBarcode = valid with { Barcode = "86900/001" };

        Assert.True(TrendyolGoCatalogWorkbench.CanPotentiallyAutoCreate(valid, duplicates));
        Assert.False(TrendyolGoCatalogWorkbench.CanPotentiallyAutoCreate(blocked, duplicates));
        Assert.False(TrendyolGoCatalogWorkbench.CanPotentiallyAutoCreate(zeroPrice, duplicates));
        Assert.False(TrendyolGoCatalogWorkbench.CanPotentiallyAutoCreate(badVat, duplicates));
        Assert.False(TrendyolGoCatalogWorkbench.CanPotentiallyAutoCreate(duplicate, duplicates));
        Assert.False(TrendyolGoCatalogWorkbench.CanPotentiallyAutoCreate(badBarcode, duplicates));
    }

    [Fact]
    public void SelectPeerLookupBarcodes_PicksLimitedDistinctPeersExcludingCandidateStockCodes()
    {
        var peers = new[]
        {
            new TrendyolGoCatalogWorkbench.MikroCatalogProduct("CAND1", "NEW", "8690000000000", "BR1", "CAT1", 1, 10m, false),
            new TrendyolGoCatalogWorkbench.MikroCatalogProduct("P1", "PEER 1", "8690000000001", "BR1", "CAT1", 1, 10m, false),
            new TrendyolGoCatalogWorkbench.MikroCatalogProduct("P2", "PEER 2", "8690000000002", "BR1", "CAT2", 1, 10m, false),
            new TrendyolGoCatalogWorkbench.MikroCatalogProduct("P3", "PEER 3", "8690000000003", "BR1", "CAT2", 1, 10m, false),
            new TrendyolGoCatalogWorkbench.MikroCatalogProduct("P4", "PEER 4", "8690000000004", "BR1", "CAT2", 1, 10m, false),
            new TrendyolGoCatalogWorkbench.MikroCatalogProduct("P5", "PEER 5", "8690000000005", "BR2", "CAT1", 1, 10m, false)
        };

        var selected = TrendyolGoCatalogWorkbench.SelectPeerLookupBarcodes(
            peers,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CAND1" },
            unresolvedBrandCodes: ["BR1"],
            unresolvedCategoryCodes: ["CAT1"],
            samplesPerCode: 2,
            maxTotalLookups: 10);

        Assert.DoesNotContain("8690000000000", selected);
        Assert.Contains("8690000000001", selected);
        Assert.Contains("8690000000002", selected);
        Assert.Contains("8690000000005", selected);
        Assert.Equal(3, selected.Length);
    }

    [Fact]
    public void SnapshotCoordinator_GetCachedProductsGeneratedSince_SharesOnlyFreshKnowledgeAcrossStores()
    {
        var coordinator = new TrendyolGoPriceStockSnapshotCoordinator();
        var now = new DateTime(2026, 12, 2, 9, 30, 0, DateTimeKind.Utc);
        var productStoreA = new TrendyolGoPriceStockWorkbench.TrendyolProduct("8691", "Erikli", 20m, 5, 35246, 1420);
        var productStoreB = new TrendyolGoPriceStockWorkbench.TrendyolProduct("8692", "Sutas", 40m, 5, 11223, 2500);
        var staleProduct = new TrendyolGoPriceStockWorkbench.TrendyolProduct("8693", "Eski", 10m, 1, 99999, 9999);

        coordinator.Publish(new TrendyolGoPriceStockSnapshot(100, 50, "Merkez", 2, 1, 1, "h1", now, [productStoreA], []));
        coordinator.Publish(new TrendyolGoPriceStockSnapshot(200, 116, "Ozluce", 2, 1, 1, "h2", now, [productStoreB], []));
        coordinator.Publish(new TrendyolGoPriceStockSnapshot(300, 117, "Karaman", 2, 1, 1, "h3", now.AddMinutes(-30), [staleProduct], []));

        var allProducts = coordinator.GetCachedProductsGeneratedSince(now.AddMinutes(-15));

        Assert.Equal(2, allProducts.Count);
        Assert.Contains(allProducts, p => p.BrandId == 35246 && p.CategoryId == 1420);
        Assert.Contains(allProducts, p => p.BrandId == 11223 && p.CategoryId == 2500);
        Assert.DoesNotContain(allProducts, p => p.BrandId == 99999);
    }
}
