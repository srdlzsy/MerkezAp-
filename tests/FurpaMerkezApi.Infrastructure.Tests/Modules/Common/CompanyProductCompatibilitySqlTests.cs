using FurpaMerkezApi.Infrastructure.Modules.Common;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Common;

public sealed class CompanyProductCompatibilitySqlTests
{
    [Theory]
    [InlineData("return", "32000001", true)]
    [InlineData("firma-iadeleri", "32000001", true)]
    [InlineData("giden-depo-iadeleri", "32000001", true)]
    [InlineData("return", null, false)]
    [InlineData("return", " ", false)]
    [InlineData("order", "32000001", false)]
    [InlineData(null, "32000001", false)]
    public void ShouldIncludePurchaseHistory_PreservesLegacyReturnAndSupplierRule(
        string? operationType,
        string? supplierCode,
        bool expected)
    {
        var result = CompanyProductCompatibilitySql.ShouldIncludePurchaseHistory(
            operationType,
            supplierCode);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void BuildMatchPredicate_AddsOnlyVerifiedPurchaseMovements_WhenEnabled()
    {
        var sql = CompanyProductCompatibilitySql.BuildMatchPredicate(
            "stock",
            "@customerCode",
            "@warehouseNo",
            includePurchaseHistory: true,
            useNoLock: false);

        Assert.Contains("purchaseMovement.sth_stok_kod = stock.sto_kod", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_cari_kodu = @customerCode", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_cari_cinsi = 0", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_tip = 0", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_cins IN (0, 16)", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_evraktip IN (3, 13)", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_normal_iade = 0", sql, StringComparison.Ordinal);
        Assert.Contains("purchaseMovement.sth_miktar > 0", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("NOLOCK", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildMatchPredicate_DoesNotAddPurchaseHistory_WhenDisabled()
    {
        var sql = CompanyProductCompatibilitySql.BuildMatchPredicate(
            "stock",
            "@supplierCode",
            "@warehouseNo",
            includePurchaseHistory: false,
            useNoLock: true);

        Assert.DoesNotContain("STOK_HAREKETLERI", sql, StringComparison.Ordinal);
        Assert.Contains("SATINALMA_SARTLARI", sql, StringComparison.Ordinal);
        Assert.Contains("WITH (NOLOCK)", sql, StringComparison.Ordinal);
    }
}
