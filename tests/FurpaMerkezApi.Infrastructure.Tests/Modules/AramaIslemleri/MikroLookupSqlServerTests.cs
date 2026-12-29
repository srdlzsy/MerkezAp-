using FurpaMerkezApi.Infrastructure.Modules.AramaIslemleri.ResolveBarcode;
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
