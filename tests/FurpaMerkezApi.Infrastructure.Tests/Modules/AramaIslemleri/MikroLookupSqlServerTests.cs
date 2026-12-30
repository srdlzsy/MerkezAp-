using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.SearchProducts;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AramaIslemleri;

public sealed class MikroLookupSqlServerTests
{
    [SqlServerFact]
    public async Task ProductSearch_UsesThePriceUnit_SkipsEmptyAndInvalidUnits_AndLimitsOnlyWhenRequested()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE dbo.STOKLAR (sto_kod nvarchar(25), sto_isim nvarchar(50), sto_urun_sorkod nvarchar(20),
                sto_birim1_ad nvarchar(10), sto_birim1_katsayi float, sto_birim2_ad nvarchar(10), sto_birim2_katsayi float,
                sto_birim3_ad nvarchar(10), sto_birim3_katsayi float, sto_birim4_ad nvarchar(10), sto_birim4_katsayi float);
            INSERT INTO dbo.STOKLAR VALUES ('001','urun','a','Adet',1,'Koli',-12,'   ',0,'Paket',-6);
            CREATE TABLE dbo.STOK_DEPO_DETAYLARI(sdp_depo_no int, sdp_depo_kod nvarchar(25),
                sdp_satisdursun int, sdp_sipdursun int, sdp_malkabuldursun int);
            INSERT INTO dbo.STOK_DEPO_DETAYLARI VALUES (101,'001',0,0,0);
            SELECT '001' AS sfiyat_stokkod, 101 AS sfiyat_deposirano, 1 AS sfiyat_listesirano, 0 AS sfiyat_odemeplan,
                10 AS sfiyat_fiyati, n AS sfiyat_birim_pntr INTO dbo.STOK_SATIS_FIYAT_LISTELERI
                FROM (VALUES (1),(2),(3),(4),(5)) AS u(n);
            SELECT '001' AS bar_stokkodu, sfiyat_birim_pntr AS bar_birimpntr, CONVERT(varchar(5),sfiyat_birim_pntr) AS bar_kodu
                INTO dbo.BARKOD_TANIMLARI FROM dbo.STOK_SATIS_FIYAT_LISTELERI;
            """;
        await cmd.ExecuteNonQueryAsync();
        cmd.Parameters.AddWithValue("@warehouseNo", 101);
        cmd.Parameters.AddWithValue("@take", 2);
        foreach (var limit in new[] { false, true })
        {
            cmd.CommandText = SearchProductsUseCase.BuildProductSearchSql(null, null, null, null, limitInSql: limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            var units = new List<(string, double)>();
            while (await reader.ReadAsync())
                units.Add(((string)reader["BirimAd"], (double)reader["BirimKatsayisi"]));
            var expected = new[] { ("Adet", 1d), ("Koli", -12d), ("Paket", -6d) };
            Assert.Equal(expected.Take(limit ? 2 : 3), units);
        }
    }

    [SqlServerFact]
    public async Task ExactCodeUsesOneQuery_AndOrdinalMismatchStillChecksGtin()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var queries = new List<string>();
        await using var db = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString)
            .LogTo(queries.Add, [RelationalEventId.CommandExecuted]).Options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.STOKLAR (
                sto_kod nvarchar(25) COLLATE Turkish_CI_AS PRIMARY KEY,
                sto_kuresel_urun_numarasi nvarchar(50) NULL);
            INSERT INTO dbo.STOKLAR VALUES ('013573',NULL), ('OTHER','013573'),
                ('ABC',NULL), ('ALT','abc'), ('SECOND','1234567890123');
            """);
        var useCase = new ResolveBarcodeUseCase(db, new Settings<CompanyReceivingRulesOptions>(new()));
        queries.Clear();
        var code = await useCase.FindStockSeedAsync(["1234567890123", "013573"], default);
        Assert.Equal(new BarcodeStockReferenceMatch("013573", "stock-code", "013573"), code);
        Assert.DoesNotContain(" OR ", Assert.Single(queries));
        Assert.DoesNotContain("sto_kuresel_urun_numarasi", queries[0]);

        queries.Clear();
        var gtin = await useCase.FindStockSeedAsync(["abc"], default);
        Assert.Equal(new BarcodeStockReferenceMatch("ALT", "gtin", "abc"), gtin);
        Assert.Equal(2, queries.Count);
        Assert.Null(await useCase.FindStockSeedAsync(["missing"], default));
    }

    [SqlServerFact]
    public async Task WaitingLookup_LogsOneBlocker_ThenReturnsOriginalRow()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var blocker = new SqlConnection(database.ConnectionString);
        await blocker.OpenAsync();
        await using var command = blocker.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbo.STOKLAR (sto_kod nvarchar(25) PRIMARY KEY, sto_kuresel_urun_numarasi nvarchar(50));
            INSERT INTO dbo.STOKLAR VALUES ('PRIVATE_PRODUCT', NULL);
            BEGIN TRANSACTION;
            UPDATE dbo.STOKLAR WITH (TABLOCKX) SET sto_kuresel_urun_numarasi='UNCOMMITTED';
            """;
        await command.ExecuteNonQueryAsync();
        var log = new RecordingLogger();
        var settings = new Settings<DatabaseMonitoringOptions>(new() { Enabled = true });
        var monitor = new MikroWaitDiagnostics(database.ConnectionString, database.ConnectionString, settings, log);
        await using var db = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        var useCase = new ResolveBarcodeUseCase(db, new Settings<CompanyReceivingRulesOptions>(new()));
        using var observation = monitor.WatchRead(db, "test", 101);
        var pending = useCase.FindStockSeedAsync(["PRIVATE_PRODUCT"], default);
        string message;
        try
        {
            message = await log.First.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            command.CommandText = "ROLLBACK";
            await command.ExecuteNonQueryAsync();
        }
        Assert.Equal("PRIVATE_PRODUCT", (await pending)?.StockCode);
        Assert.Contains($"EngelleyenSQL={blocker.ServerProcessId}", message);
        Assert.Contains("LCK_M_", message);
        Assert.DoesNotContain("PRIVATE_PRODUCT", message);
        Assert.DoesNotContain("UNCOMMITTED", message);
        Assert.Equal(1, log.Count);
    }

    [Fact]
    public void DisabledMonitoringDoesNotAttachObserver()
    {
        var monitor = new MikroWaitDiagnostics("", "", new Settings<DatabaseMonitoringOptions>(new()), new RecordingLogger());
        using var connection = new SqlConnection();
        Assert.Null(monitor.Watch(connection, "test", null, true));
    }

    private sealed class RecordingLogger : ILogger<MikroWaitDiagnostics>
    {
        public TaskCompletionSource<string> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> formatter)
        {
            Interlocked.Increment(ref Count);
            First.TrySetResult(formatter(state, error));
        }
    }

    private sealed class Settings<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
