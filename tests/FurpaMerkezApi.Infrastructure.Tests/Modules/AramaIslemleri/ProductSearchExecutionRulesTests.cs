using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AramaIslemleri;

public sealed class ProductSearchExecutionRulesTests
{
    [SqlServerFact]
    public async Task SupplierBarcodeLookup_NarrowsOnlyWhenAllUnitsAgree()
    {
        await using var db = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbo.BARKOD_TANIMLARI(bar_kodu nvarchar(30), bar_stokkodu nvarchar(25));
            INSERT dbo.BARKOD_TANIMLARI VALUES ('A','006600'),('A','006600'),('B','006600'),('B','006601');
            """;
        await command.ExecuteNonQueryAsync();
        var single = await SearchProductsUseCase.ResolveBarcodeStockAsync(connection, "A", default);
        Assert.Equal("006600", single.StockCode);
        var ambiguous = await SearchProductsUseCase.ResolveBarcodeStockAsync(connection, "B", default);
        Assert.True(ambiguous.Found);
        Assert.Null(ambiguous.StockCode);
        Assert.False((await SearchProductsUseCase.ResolveBarcodeStockAsync(connection, "missing", default)).Found);
        var sql = SearchProductsUseCase.BuildProductSearchSql("A", single.StockCode, null, "32000001", true);
        Assert.Contains("price.sfiyat_stokkod = @stockCode", sql);
        Assert.Contains("barcode.bar_kodu = @barcode", sql);
        Assert.Contains("purchaseTerm.sas_cari_kod = @supplierCode", sql);
        Assert.Contains("STOK_HAREKETLERI", sql);
    }

    [Fact]
    public void WarehouseOrderSearch_ChoosesOneActiveBarcodePerUnit_OnlyForNonBarcodeSearch()
    {
        var byName = SearchProductsUseCase.BuildProductSearchSql(null, null, "cola", null, warehouseOrder: true);
        Assert.Contains("SELECT TOP (1) b.bar_kodu", byName);
        Assert.Contains("b.bar_birimpntr = price.sfiyat_birim_pntr", byName);
        Assert.Contains("ISNULL(b.bar_iptal, 0) = 0", byName);
        Assert.Contains("ORDER BY ISNULL(b.bar_master, 0) DESC, b.bar_kodu", byName);
        var byBarcode = SearchProductsUseCase.BuildProductSearchSql("5000112664911", null, null, null, warehouseOrder: true);
        Assert.DoesNotContain("CROSS APPLY", byBarcode);
        Assert.Contains("barcode.bar_kodu = @barcode", byBarcode);
        Assert.Contains("ISNULL(barcode.bar_iptal, 0) = 0", byBarcode);
        Assert.DoesNotContain("CROSS APPLY", SearchProductsUseCase.BuildProductSearchSql(null, null, "cola", null));
    }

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
