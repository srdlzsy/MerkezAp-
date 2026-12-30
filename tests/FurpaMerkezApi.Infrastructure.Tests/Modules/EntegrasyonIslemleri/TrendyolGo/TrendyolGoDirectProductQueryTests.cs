using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoDirectProductQueryTests
{
    private static readonly DateTime Day = new(2026, 12, 24);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ChangedPreview_UsesOnlyTheSelectedPriceDay(bool hasDate, bool flaggedOnly)
    {
        var filter = TrendyolGoPriceStockWorkbench.BuildDirectChangedFilter(hasDate ? Day : null, flaggedOnly);
        Assert.Contains(hasDate ? "@sinceDate" : "CAST(GETDATE() AS date)", filter);
        Assert.Contains("< DATEADD(DAY, 1,", filter);
        Assert.DoesNotContain("stock.sto_lastup_date", filter);
        Assert.DoesNotContain("detail.sdp_lastup_date", filter);
        Assert.DoesNotContain(" OR ", filter);
        Assert.Equal(flaggedOnly, filter.Contains("sfiyat_degisti", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Query_SelectsLatestPriceBeforeFiltering_AndPreservesBothStockSources(bool useSummary)
    {
        var sql = TrendyolGoPriceStockWorkbench.BuildDirectProductQuery(
            [TrendyolGoPriceStockWorkbench.BuildDirectChangedFilter(Day, false)], 0, useSummary);
        Assert.Contains("SELECT TOP (1) candidate.*", sql);
        Assert.Contains("candidate.sfiyat_Guid DESC", sql);
        Assert.True(sql.IndexOf(">= @sinceDate", StringComparison.Ordinal) >
                    sql.IndexOf(") AS priceRow", StringComparison.Ordinal));
        Assert.DoesNotContain("SELECT TOP (0)", sql);
        Assert.Equal(useSummary, sql.Contains("LEFT JOIN StockSummary", StringComparison.Ordinal));
        Assert.Equal(!useSummary, sql.Contains("dbo.fn_DepodakiMiktar", StringComparison.Ordinal));
    }

    [SqlServerFact]
    public async Task ChangedTime_IncludesStartAndExcludesNextDay_ForPricesAndSaleOff()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await CreateSchemaAsync(connection);
        var start = Day.AddHours(14).AddMinutes(30);
        foreach (var (code, updated) in new[]
        {
            ("BEFORE", start.AddSeconds(-1)), ("START", start),
            ("LAST", Day.AddDays(1).AddSeconds(-1)), ("NEXT", Day.AddDays(1))
        })
        {
            await SeedProductAsync(connection, code, Day);
            await SeedPriceAsync(connection, code, updated, 10m);
            await SeedProductAsync(connection, "OFF_" + code, updated, blocked: true);
            await SeedPriceAsync(connection, "OFF_" + code, Day.AddDays(-1), 10m);
        }

        var preview = await QueryAsync(connection, changed: true, sinceDate: start);
        Assert.Equal(new[] { "LAST", "START" }, preview.Select(row => row.Code).Order().ToArray());
        var dispatch = await QueryAsync(connection, changed: true, includeSaleOff: true, sinceDate: start);
        Assert.Equal(new[] { "LAST", "OFF_LAST", "OFF_START", "START" },
            dispatch.Select(row => row.Code).Order().ToArray());
        var conflicting = await QueryAsync(connection, changed: true, sinceDate: start, syncWebProductPrices: true);
        Assert.Equal(preview, conflicting);
    }

    [SqlServerFact]
    public async Task ChangedPreview_ExcludesCardUpdatesAndOldFlags_AndDoesNotFallBackToAnOlderPrice()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await CreateSchemaAsync(connection);
        await SeedProductAsync(connection, "OLD", Day);
        await SeedPriceAsync(connection, "OLD", Day.AddDays(-1), 30m, flagged: true);
        await SeedProductAsync(connection, "START", Day);
        await SeedPriceAsync(connection, "START", Day, 10m);
        await SeedProductAsync(connection, "LAST", Day);
        await SeedPriceAsync(connection, "LAST", Day.AddDays(1).AddMilliseconds(-3), 11m);
        await SeedProductAsync(connection, "NEXT", Day);
        await SeedPriceAsync(connection, "NEXT", Day.AddDays(1), 12m);
        await SeedProductAsync(connection, "CREATED", Day);
        await SeedPriceAsync(connection, "CREATED", null, 13m, createdAt: Day.AddHours(12));
        await SeedProductAsync(connection, "DUP", Day);
        await SeedPriceAsync(connection, "DUP", new DateTime(2026, 12, 2), 30.45m);
        await SeedPriceAsync(connection, "DUP", Day.AddDays(-1), 16.45m);
        await SeedProductAsync(connection, "FUTURE", Day);
        await SeedPriceAsync(connection, "FUTURE", Day.AddHours(10), 20m);
        await SeedPriceAsync(connection, "FUTURE", Day.AddDays(1), 25m);

        var rows = await QueryAsync(connection, changed: true);
        Assert.Equal(new[] { "CREATED", "LAST", "START" }, rows.Select(row => row.Code).Order().ToArray());
        Assert.Empty(await QueryAsync(connection, changed: true, flaggedOnly: true));
        var allRows = await QueryAsync(connection, changed: false);
        Assert.Equal(7, allRows.Count);
        Assert.Equal(16.45m, Assert.Single(allRows, row => row.Code == "DUP").Price);
        Assert.Equal(25m, Assert.Single(allRows, row => row.Code == "FUTURE").Price);
        Assert.All(rows, row => Assert.Equal(18m, row.Quantity));
    }

    [SqlServerFact]
    public async Task LatestPrice_UsesAllPriceDimensionsAndDeterministicTieBreak_WithoutHidingClosures()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await CreateSchemaAsync(connection);
        await SeedProductAsync(connection, "MATCH", Day);
        await SeedPriceAsync(connection, "MATCH", Day, 10m);
        await SeedPriceAsync(connection, "MATCH", Day.AddHours(1), 999m, warehouse: 102);
        await SeedPriceAsync(connection, "MATCH", Day.AddHours(1), 999m, priceList: 1);
        await SeedPriceAsync(connection, "MATCH", Day.AddHours(1), 999m, paymentPlan: 1);
        await SeedPriceAsync(connection, "MATCH", Day.AddHours(1), 999m, unit: 2);
        await SeedProductAsync(connection, "TIE", Day);
        await SeedPriceAsync(connection, "TIE", Day, 21m, id: new Guid("00000000-0000-0000-0000-000000000001"));
        await SeedPriceAsync(connection, "TIE", Day, 22m, id: new Guid("00000000-0000-0000-0000-000000000002"));
        await SeedProductAsync(connection, "CANCELLED", Day);
        await SeedPriceAsync(connection, "CANCELLED", Day.AddDays(-1), 15m);
        await SeedPriceAsync(connection, "CANCELLED", Day, 16m, cancelled: true);
        await SeedProductAsync(connection, "ZERO", Day);
        await SeedPriceAsync(connection, "ZERO", Day.AddDays(-1), 15m);
        await SeedPriceAsync(connection, "ZERO", Day, 0m);

        var rows = await QueryAsync(connection, changed: true);
        Assert.Equal(4, rows.Count);
        Assert.Equal(10m, Assert.Single(rows, row => row.Code == "MATCH").Price);
        Assert.Equal(22m, Assert.Single(rows, row => row.Code == "TIE").Price);
        Assert.Equal(1, Assert.Single(rows, row => row.Code == "CANCELLED").Blocked);
        Assert.Equal(1, Assert.Single(rows, row => row.Code == "ZERO").Blocked);
        var fallbackStock = await QueryAsync(connection, changed: false, useSummary: false, take: 1);
        Assert.Equal(42m, Assert.Single(fallbackStock).Quantity);
    }

    [SqlServerFact]
    public async Task Dispatch_PreservesSelectedDaySaleOff_WhenOnlyTheCardOrWarehouseWasUpdated()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await CreateSchemaAsync(connection);
        await SeedProductAsync(connection, "CARD_CLOSED", Day, blocked: true);
        await SeedPriceAsync(connection, "CARD_CLOSED", Day.AddDays(-1), 10m);
        await SeedProductAsync(connection, "WAREHOUSE_CLOSED", Day.AddDays(-1), warehouseBlockedAt: Day);
        await SeedPriceAsync(connection, "WAREHOUSE_CLOSED", Day.AddDays(-1), 10m);
        await SeedProductAsync(connection, "ACTIVE", Day);
        await SeedPriceAsync(connection, "ACTIVE", Day.AddDays(-1), 10m);
        await SeedProductAsync(connection, "FUTURE_CLOSED", Day.AddDays(1), blocked: true);
        await SeedPriceAsync(connection, "FUTURE_CLOSED", Day.AddDays(-1), 10m);

        Assert.Empty(await QueryAsync(connection, changed: true));
        var dispatch = await QueryAsync(connection, changed: true, flaggedOnly: true, includeSaleOff: true);
        Assert.Equal(new[] { "CARD_CLOSED", "WAREHOUSE_CLOSED" }, dispatch.Select(row => row.Code).Order().ToArray());
        Assert.All(dispatch, row => Assert.Equal(1, row.Blocked));
        var selected = await QueryAsync(connection, changed: true, includeSaleOff: true,
            extraFilter: "stock.sto_kod IN (SELECT CONVERT(nvarchar(100), [value]) FROM OPENJSON(N'[\"CARD_CLOSED\"]'))");
        Assert.Equal("CARD_CLOSED", Assert.Single(selected).Code);
    }

    [SqlServerFact]
    public async Task FullWebPrices_ExpandsChangedDayOnce_AndKeepsSelectionAndSaleOffRules()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await CreateSchemaAsync(connection);
        foreach (var code in new[] { "ACTIVE", "CHANGED", "BLOCKED", "CLOSING", "ZERO_PRICE" })
        {
            await SeedProductAsync(connection, code, code == "CLOSING" ? Day : Day.AddDays(-4),
                blocked: code is "BLOCKED" or "CLOSING");
            await SeedPriceAsync(connection, code, code == "CHANGED" ? Day : Day.AddDays(-4),
                code == "ZERO_PRICE" ? 0m : 10m);
        }

        var normal = await QueryAsync(connection, changed: true, includeSaleOff: true);
        Assert.Equal(new[] { "CHANGED", "CLOSING" }, normal.Select(row => row.Code).Order());
        var full = await QueryAsync(connection, changed: true, includeSaleOff: true, syncWebProductPrices: true);
        Assert.Equal(new[] { "ACTIVE", "CHANGED", "CLOSING" }, full.Select(row => row.Code).Order());
        Assert.Equal("CLOSING", Assert.Single(full, row => row.Blocked == 1).Code);
        var selected = await QueryAsync(connection, changed: true, includeSaleOff: true, syncWebProductPrices: true,
            extraFilter: "stock.sto_kod = N'ACTIVE'");
        Assert.Equal("ACTIVE", Assert.Single(selected).Code);
    }

    private static async Task<List<Row>> QueryAsync(SqlConnection connection, bool changed,
        bool flaggedOnly = false, bool includeSaleOff = false, bool useSummary = true, int take = 0,
        string? extraFilter = null, bool syncWebProductPrices = false, DateTime? sinceDate = null)
    {
        var filters = new List<string>();
        if (changed)
            filters.Add(TrendyolGoPriceStockWorkbench.BuildDirectChangedFilter(sinceDate ?? Day, flaggedOnly, includeSaleOff, syncWebProductPrices));
        if (extraFilter is not null)
            filters.Add(extraFilter);
        await using var command = connection.CreateCommand();
        command.CommandText = TrendyolGoPriceStockWorkbench.BuildDirectProductQuery(filters, take, useSummary);
        command.Parameters.AddWithValue("@warehouseNo", 101);
        command.Parameters.AddWithValue("@priceListNo", 3);
        command.Parameters.AddWithValue("@paymentPlanNo", 0);
        command.Parameters.AddWithValue("@sinceDate", sinceDate ?? Day);
        var rows = new List<Row>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new Row((string)reader["StockCode"], Convert.ToDecimal(reader["SellingPrice"]),
                Convert.ToInt32(reader["SalesBlocked"]), Convert.ToDecimal(reader["Quantity"])));
        return rows;
    }

    private static async Task SeedProductAsync(SqlConnection connection, string code, DateTime updatedAt,
        bool blocked = false, DateTime? warehouseBlockedAt = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT dbo.STOKLAR(sto_kod,sto_isim,sto_lastup_date,sto_satis_dursun) VALUES(@code,@code,@updated,@blocked);
            INSERT dbo.BARKOD_TANIMLARI(bar_stokkodu,bar_kodu) VALUES(@code,@code);
            INSERT dbo.STOK_DEPO_DETAYLARI(sdp_depo_kod,sdp_depo_no,sdp_satisdursun,sdp_lastup_date)
                VALUES(@code,101,@warehouseBlocked,@warehouseUpdated);
            INSERT dbo.STOK_HAREKETLERI_OZET(sho_StokKodu,sho_Depo,sho_HareketCins,sho_GirisNormal,sho_CikisNormal)
                VALUES(@code,101,0,20,2),(@code,101,9,1000,0);
            """;
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@updated", updatedAt);
        command.Parameters.AddWithValue("@blocked", blocked);
        command.Parameters.AddWithValue("@warehouseBlocked", warehouseBlockedAt.HasValue);
        command.Parameters.AddWithValue("@warehouseUpdated", (object?)warehouseBlockedAt ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task SeedPriceAsync(SqlConnection connection, string code, DateTime? updatedAt,
        decimal price, bool flagged = false, bool cancelled = false, DateTime? createdAt = null,
        int warehouse = 101, int priceList = 3, int paymentPlan = 0, int unit = 1, Guid? id = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT dbo.STOK_SATIS_FIYAT_LISTELERI
                (sfiyat_Guid,sfiyat_stokkod,sfiyat_deposirano,sfiyat_listesirano,sfiyat_odemeplan,sfiyat_birim_pntr,
                 sfiyat_lastup_date,sfiyat_create_date,sfiyat_fiyati,sfiyat_degisti,sfiyat_iptal)
            VALUES(@id,@code,@warehouse,@list,@payment,@unit,@updated,@created,@price,@flagged,@cancelled);
            """;
        command.Parameters.AddWithValue("@id", id ?? Guid.NewGuid());
        command.Parameters.AddWithValue("@code", code);
        command.Parameters.AddWithValue("@warehouse", warehouse);
        command.Parameters.AddWithValue("@list", priceList);
        command.Parameters.AddWithValue("@payment", paymentPlan);
        command.Parameters.AddWithValue("@unit", unit);
        command.Parameters.AddWithValue("@updated", (object?)updatedAt ?? DBNull.Value);
        command.Parameters.AddWithValue("@created", createdAt ?? updatedAt ?? Day);
        command.Parameters.AddWithValue("@price", price);
        command.Parameters.AddWithValue("@flagged", flagged);
        command.Parameters.AddWithValue("@cancelled", cancelled);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task CreateSchemaAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbo.STOKLAR(sto_kod nvarchar(30) PRIMARY KEY,sto_isim nvarchar(100),sto_birim1_ad nvarchar(10) DEFAULT 'ADET',
                sto_iptal bit DEFAULT 0,sto_pasif_fl bit DEFAULT 0,sto_satis_dursun bit DEFAULT 0,
                sto_webe_gonderilecek_fl bit DEFAULT 1,sto_lastup_date datetime NULL);
            CREATE TABLE dbo.BARKOD_TANIMLARI(bar_stokkodu nvarchar(30),bar_kodu nvarchar(100),bar_birimpntr int DEFAULT 1,
                bar_master bit DEFAULT 1,bar_lastup_date datetime NULL,bar_create_date datetime NULL,bar_iptal bit DEFAULT 0);
            CREATE TABLE dbo.STOK_SATIS_FIYAT_LISTELERI(sfiyat_Guid uniqueidentifier PRIMARY KEY,sfiyat_stokkod nvarchar(30),
                sfiyat_deposirano int,sfiyat_listesirano int,sfiyat_odemeplan int,sfiyat_birim_pntr int,
                sfiyat_lastup_date datetime NULL,sfiyat_create_date datetime NULL,sfiyat_fiyati decimal(18,2),
                sfiyat_degisti bit DEFAULT 0,sfiyat_iptal bit DEFAULT 0);
            CREATE TABLE dbo.STOK_DEPO_DETAYLARI(sdp_depo_kod nvarchar(30),sdp_depo_no int,
                sdp_Pasif_fl bit DEFAULT 0,sdp_satisdursun bit DEFAULT 0,sdp_sipdursun bit DEFAULT 0,
                sdp_malkabuldursun bit DEFAULT 0,sdp_lastup_date datetime NULL);
            CREATE TABLE dbo.STOK_BIRIM_TANIMLARI_DIKEY(sto_kod nvarchar(30),sto_birimID int,sto_birim_ad nvarchar(10));
            CREATE TABLE dbo.STOK_HAREKETLERI_OZET(sho_StokKodu nvarchar(30),sho_Depo int,sho_HareketCins int,
                sho_GirisNormal decimal(18,8) DEFAULT 0,sho_GirisIade decimal(18,8) DEFAULT 0,
                sho_CikisNormal decimal(18,8) DEFAULT 0,sho_CikisIade decimal(18,8) DEFAULT 0);
            """;
        await command.ExecuteNonQueryAsync();
        command.CommandText = """
            CREATE FUNCTION dbo.fn_DepodakiMiktar(@stock nvarchar(30),@warehouse int,@date date)
            RETURNS decimal(18,8) AS BEGIN RETURN 42; END;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private sealed record Row(string Code, decimal Price, int Blocked, decimal Quantity);
}
