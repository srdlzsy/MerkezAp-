using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoManagementStorageTests
{
    private static AuthDbContext NoDatabase() => new(new DbContextOptionsBuilder<AuthDbContext>().Options);
    private static MutableOptions Options(bool enabled = false) => new(new TrendyolGoOptions
    {
        ManagementStorageEnabled = enabled, PriceListNo = 7, StockReserveQuantity = 4,
        BranchPosPriceSync = new() { Enabled = true },
        Stores = [new() { StoreId = 426716, WarehouseNo = 116, StoreName = "Ozluce", StockReserveQuantity = 3 }]
    });

    [Fact]
    public async Task ConfigurationMode_DoesNotDisablePosOrReadManagementTables()
    {
        await using var db = NoDatabase();
        var options = Options();
        var runtime = new TrendyolGoRuntimeSettingsProvider(db, options, new(options));
        var snapshot = await runtime.GetAsync(CancellationToken.None);
        Assert.Equal(7, snapshot.PriceListNo);
        Assert.Equal(3, snapshot.ResolveStockReserveQuantity(snapshot.RequireStore(426716)));
        Assert.Equal("Configuration", snapshot.Source);
        Assert.True(snapshot.BranchPosPriceSyncEnabled);
        Assert.True(await runtime.GetBranchPosPriceSyncEnabledAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ConfigurationMode_OnlyAdministrativeWritesReject_BeforeAnyDatabaseAccess()
    {
        await using var db = NoDatabase();
        var options = Options();
        var admin = new TrendyolGoAdministrationService(db, null!, new(db, options, new(options)), options, new Clock());
        Func<Task>[] writes =
        [
            () => admin.UpdateRuntimeSettingsAsync(new(3, 0, 2, true), "test", CancellationToken.None),
            () => admin.UpsertStoreAsync(new(1, 116, "test", null), "test", CancellationToken.None),
            () => admin.DeleteStoreAsync(1, "test", CancellationToken.None),
            () => admin.RefreshCategoriesAsync(CancellationToken.None),
            () => admin.UpsertCategoryMappingAsync(new(null, "A", null, 1), "test", CancellationToken.None),
            () => admin.DeleteCategoryMappingAsync(Guid.NewGuid(), "test", CancellationToken.None),
            () => admin.UpsertBrandMappingAsync(new(null, "A", 1, "test"), "test", CancellationToken.None),
            () => admin.DeleteBrandMappingAsync(Guid.NewGuid(), "test", CancellationToken.None),
            () => admin.UpsertProductOverrideAsync(new(null, "A", 1), "test", CancellationToken.None),
            () => admin.UpsertProductOverridesAsync(new(["A"], 1), "test", CancellationToken.None),
            () => admin.DeleteProductOverrideAsync(Guid.NewGuid(), "test", CancellationToken.None),
            () => admin.UpsertProductBrandOverridesAsync(new(["A"], 1, "test"), "test", CancellationToken.None),
            () => admin.DeleteProductBrandOverrideAsync(Guid.NewGuid(), "test", CancellationToken.None)
        ];
        foreach (var write in writes)
            Assert.Equal("TRENDYOL_STORAGE_DISABLED", (await Assert.ThrowsAsync<OperationConflictException>(write)).ErrorCode);
    }

    [Fact]
    public async Task ConfigurationMode_StillPersistsBatchAndPosTasks_AndAllowsPosRetry()
    {
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var options = Options();
        var runtime = new TrendyolGoRuntimeSettingsProvider(db, options, new(options));
        var queue = new TrendyolGoBatchFollowUpQueue(db, new Clock());
        var batchId = await queue.EnqueuePriceStockAsync("batch", 426716, 116, [], CancellationToken.None);
        Assert.Equal(batchId, Assert.Single(await queue.ListAsync(100, CancellationToken.None)).Id);
        var pos = new TrendyolGoBranchPosPriceSyncService(db, null!, new Clock(), options, runtime, null!);
        Assert.True(await pos.EnqueueRequiredAsync(426716, 116, [new("A", 10, 1, "ADET", 0, 0, 0, null, null, 7)], CancellationToken.None));
        var task = await db.TrendyolGoBranchPosPriceSyncTasks.SingleAsync();
        task.MarkFailed("connection failed", new Clock().UtcNow);
        await db.SaveChangesAsync();
        var admin = new TrendyolGoAdministrationService(db, null!, runtime, options, new Clock());
        Assert.Equal("Pending", (await admin.RetryBranchPosSyncTaskAsync(task.Id, CancellationToken.None)).Status);
        var overview = await admin.GetOverviewAsync(null, CancellationToken.None);
        Assert.False(overview.ManagementStorageEnabled);
        Assert.True(overview.RuntimeSettings.BranchPosPriceSyncEnabled);
        Assert.Single(overview.BranchPosSyncTasks);
    }

    [Fact]
    public async Task ConfigurationMode_CatalogAndLearnedMappingsSkipOptionalTables()
    {
        await using var db = NoDatabase();
        var options = Options();
        var catalog = new TrendyolGoCatalogWorkbench(null!, null!, db, null!, options, new(db, options, new(options)));
        Assert.Empty((await catalog.LoadApprovedCategoryRulesAsync(CancellationToken.None)).CategoryMappings);
        Assert.Empty(await catalog.LoadProductBrandOverridesAsync(CancellationToken.None));
        Assert.Equal(123, (await catalog.LoadBrandMappingsAsync(new Dictionary<string, long> { ["A"] = 123 }, CancellationToken.None))["a"]);
        var mappings = new TrendyolGoProductBarcodeMappingService(db, new Clock(), new(options));
        await mappings.RememberAsync(1, [new("A", 1, "8690001", "other", "test")], CancellationToken.None);
    }

    [Fact]
    public async Task DatabaseMode_DoesNotSilentlyFallBack_WhenDatabaseUnavailable()
    {
        await using var db = NoDatabase();
        var options = Options(true);
        Assert.True(new TrendyolGoOptions().ManagementStorageEnabled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new TrendyolGoRuntimeSettingsProvider(db, options, new(options)).GetAsync(CancellationToken.None));
    }

    [Fact]
    public void Reload_OnlyChangesNewScopes_NotTheCurrentOperation()
    {
        var options = Options(true);
        var current = new TrendyolGoStorageMode(options);
        options.CurrentValue = Options(false).CurrentValue;
        Assert.True(current.Enabled);
        Assert.False(new TrendyolGoStorageMode(options).Enabled);
    }

    private sealed class Clock : IClock { public DateTime UtcNow => new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc); }
    private sealed class MutableOptions(TrendyolGoOptions value) : IOptionsMonitor<TrendyolGoOptions>
    {
        public TrendyolGoOptions CurrentValue { get; set; } = value;
        public TrendyolGoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TrendyolGoOptions, string?> listener) => null;
    }
}
