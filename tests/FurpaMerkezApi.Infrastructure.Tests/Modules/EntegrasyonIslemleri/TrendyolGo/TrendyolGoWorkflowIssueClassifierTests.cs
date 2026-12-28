using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoWorkflowIssueClassifierTests
{
    [Fact]
    public void Classify_SeparatesCatalogMappingReasonsAndPreservesActions()
    {
        var result = TrendyolGoWorkflowIssueClassifier.Classify(
            "Barkodlu Ürün bulunamadı (20 urun) | Otomatik katalog: FURPA2700996: Trendyol marka ve kategori eslemesi gerekli; 8690506571269: kategori eslemesi gerekli");

        Assert.Collection(
            result,
            issue =>
            {
                Assert.Equal("CATALOG_PRODUCT_NOT_FOUND", issue.Code);
                Assert.Equal(20, issue.AffectedItemCount);
            },
            issue => Assert.Equal("BRAND_MAPPING_REQUIRED", issue.Code),
            issue => Assert.Equal("CATEGORY_MAPPING_REQUIRED", issue.Code));
    }

    [Fact]
    public void DistinguishesStoreRejectionFromMissingLocalMappingOnTheSameProduct()
    {
        var issues = TrendyolGoWorkflowIssueClassifier.Classify(
            "Trendyol Go batch basarisiz. Basarili=0, Hatali=1. Bekleyen=0. [CATALOG_PRODUCT_NOT_FOUND] Ürün yok (1 urun): | Otomatik katalog: Kriterleri karsilayan urun bulunamadi: 8697646490955 (YOĞURT): Trendyol marka eslemesi gerekli.");
        Assert.Equal(2, issues.Count);
        var catalog = Assert.Single(issues, x => x.Source == "trendyol");
        Assert.True(catalog.CountIsExact);
        Assert.Equal(1, catalog.AffectedItemCount);
        var local = Assert.Single(issues, x => x.Source == "furpa");
        Assert.Equal("BRAND_MAPPING_REQUIRED", local.Code);
        Assert.Equal("8697646490955 (YOĞURT)", local.ProductHint);
        Assert.False(local.CountIsExact);
    }

    [Theory]
    [InlineData("Trendyol paket sonucu takip süresi içinde doğrulanamadı.", "unknown")]
    [InlineData("Beklenmeyen takip hatası", "unknown")]
    [InlineData("Connection timeout", "connection")]
    [InlineData("Trendyol Go batch basarisiz. Hatali=1. [DAILY_STOCK_LOCK] Kilit (1 urun):", "trendyol")]
    [InlineData("Trendyol Go batch basarisiz. Hatali=1. [UPSTREAM_REJECTED] Ret (1 urun):", "trendyol")]
    [InlineData("Mikro fiyatı bulunamadı", "furpa")]
    public void Classify_DoesNotAssumeEveryErrorIsTrendyol(string message, string source) =>
        Assert.Equal(source, Assert.Single(TrendyolGoWorkflowIssueClassifier.Classify(message)).Source);

    [Theory]
    [InlineData("0012345006789", "0012345006789")]
    [InlineData("FURPA01234", "FURPA01234")]
    [InlineData("123 | [DAILY_STOCK_LOCK]", null)]
    public void NewHistory_OnlyAddsSafeBarcodeForOneRejectedRow(string barcode, string? expected)
    {
        var parsed = TrendyolGoBatchResultParser.Parse(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            status = "COMPLETED",
            items = new[] { new { status = "FAILED", barcode, failureReasons = new[] { "Barkodlu ürün bulunamadı" } } }
        }));
        var message = TrendyolGoBatchFollowUpProcessor.BuildFailureMessage(parsed);
        var issue = Assert.Single(TrendyolGoWorkflowIssueClassifier.Classify(message));
        Assert.Equal("CATALOG_PRODUCT_NOT_FOUND", issue.Code);
        Assert.Equal(expected, issue.ProductHint);
        Assert.Null(issue.RawMessage);
    }

    [Fact]
    public void Classify_ReturnsEmptyCollectionWhenThereIsNoError()
    {
        Assert.Empty(TrendyolGoWorkflowIssueClassifier.Classify(null));
    }
}

