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
    public void Classify_ReturnsEmptyCollectionWhenThereIsNoError()
    {
        Assert.Empty(TrendyolGoWorkflowIssueClassifier.Classify(null));
    }
}

