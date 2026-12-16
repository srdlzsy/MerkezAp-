using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchProducts;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AramaIslemleri;

public sealed class ProductSearchExecutionRulesTests
{
    [Fact]
    public void BuildProductSearchSql_AddsOnlyRequestedFilters()
    {
        var sql = SearchProductsUseCase.BuildProductSearchSql(
            barcode: "8690000000000",
            stockCode: null,
            stockName: "sut",
            supplierCode: "32000001");

        Assert.Contains("barcode.bar_kodu = @barcode", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("price.sfiyat_stokkod = @stockCode", sql, StringComparison.Ordinal);
        Assert.Contains("stock.sto_isim LIKE N'%' + @stockName + N'%'", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseTerm.sas_cari_kod = @supplierCode", sql, StringComparison.Ordinal);
        Assert.Contains("stock.sto_sat_cari_kod", sql, StringComparison.Ordinal);
        Assert.Contains("supplierWarehouse.sdp_sat_cari_kod", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("STOK_HAREKETLERI", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("__StokveFiyatArama_Gokhan", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildProductSearchSql_UsesExactStockCodePredicate()
    {
        var sql = SearchProductsUseCase.BuildProductSearchSql(
            barcode: null,
            stockCode: "000001",
            stockName: null,
            supplierCode: null);

        Assert.Contains("price.sfiyat_stokkod = @stockCode", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("barcode.bar_kodu = @barcode", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@supplierCode", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildProductSearchSql_AddsPurchaseHistory_OnlyForCompanyReturnContext()
    {
        var sql = SearchProductsUseCase.BuildProductSearchSql(
            barcode: null,
            stockCode: "000219",
            stockName: null,
            supplierCode: "32000001",
            includePurchaseHistory: true);

        Assert.Contains("STOK_HAREKETLERI", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_cari_kodu = @supplierCode", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_cins IN (0, 16)", sql, StringComparison.Ordinal);
    }
}
