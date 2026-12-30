using System.Reflection;
using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using FurpaMerkezApi.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

// Both suites use the same process-wide, non-blocking maintenance lease.
[Collection("TrendyolGo queue maintenance")]
public sealed class TrendyolGoQueueDeliveryTests
{
    private static readonly TrendyolGoDeferredPriceStockItem A = new("A", "001", 100, 20, 1, "ADET", 0, 0, 0, null, null, 3);
    private static readonly TrendyolGoDeferredPriceStockItem B = A with { Barcode = "B", StockCode = "002" };

    [Theory]
    [InlineData("""{"status":"COMPLETED","itemCount":2,"failedItemCount":0}""", true)]
    [InlineData("""{"status":"SUCCEEDED","itemCount":2,"successfulItemCount":2}""", true)]
    [InlineData("""{"status":"COMPLETED","itemCount":2,"failedItemCount":1}""", false)]
    [InlineData("""{"status":"COMPLETED","itemCount":1,"failedItemCount":0}""", false)]
    [InlineData("""{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCESS"},{"barcode":"B","status":"PENDING"}]}""", false)]
    [InlineData("""{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCESS"},{"barcode":"A","status":"FAILED"}]}""", false)]
    [InlineData("""{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCESS"},{"barcode":"C","status":"SUCCESS"}]}""", false)]
    [InlineData("""{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCEEDED"},{"barcode":"B","status":"COMPLETED"}]}""", true)]
    public void FinalResult_MustAccountForTheSubmittedRows(string json, bool expected)
    {
        var result = TrendyolGoBatchResultParser.Parse(JsonSerializer.Deserialize<JsonElement>(json));
        Assert.Equal(expected, TrendyolGoBatchFollowUpProcessor.MatchesSubmission(new([A, B], []), result));
    }

    [Fact]
    public void DeferredDispatch_UsesCurrentPriceReserveAndClosure_AndRejectsChangedIdentity()
    {
        var current = new TrendyolGoPriceStockWorkbench.MikroProduct("001", "Milk", 110, 3, false);
        var item = TrendyolGoPriceStockWorkbench.RefreshItem(A, current, 3, 7);
        Assert.Equal(110, item.SellingPrice);
        Assert.Equal(0, item.Quantity);
        Assert.Equal(7, item.PriceListNo);
        Assert.Equal(1, TrendyolGoPriceStockWorkbench.RefreshItem(A, current with { Blocked = true }, 0, 3).SalesBlocked);
        Assert.Throws<InvalidOperationException>(() => TrendyolGoPriceStockWorkbench.RefreshItem(B, current, 0, 3));
        Assert.Throws<InvalidOperationException>(() => TrendyolGoPriceStockWorkbench.RefreshItem(A, current with { UnitPointer = 2 }, 0, 3));
    }

    [SqlServerFact]
    public async Task Sql_WorkflowPoll_AlwaysIncludesActiveBatchesWithOnePageOfHistory()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var commands = new List<string>();
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer(database.ConnectionString)
            .LogTo(commands.Add, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options);
        await db.Database.EnsureCreatedAsync();
        var clock = new Clock();
        var queue = new TrendyolGoBatchFollowUpQueue(db, clock);
        var tasks = Enumerable.Range(0, 4).Select(i => new TrendyolGoBatchFollowUpTask(
            Guid.NewGuid(), TrendyolGoBatchFollowUpKind.PriceStock, $"batch-{i}", 100, 116, "{}",
            clock.UtcNow.AddMinutes(i - 4))).ToArray();
        tasks[2].MarkSucceeded("ok", clock.UtcNow);
        tasks[3].MarkSucceeded("ok", clock.UtcNow);
        db.AddRange(tasks);
        await db.SaveChangesAsync();
        commands.Clear();

        var page = await queue.ListAsync(1, default, historySkip: 1);

        Assert.Equal(new[] { tasks[2].Id, tasks[1].Id, tasks[0].Id }, page.Select(row => row.Id));
        Assert.DoesNotContain("payload_json", Assert.Single(commands));
    }

    [SqlServerFact]
    public async Task Sql_PendingThenPartial_DeliversOnlyVerifiedItemsOnce_AndPreservesHistory()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(database.ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
        var settings = new Settings();
        var clock = new Clock();
        var runtime = new TrendyolGoRuntimeSettingsProvider(db, settings);
        var queue = new TrendyolGoBatchFollowUpQueue(db, clock);
        var pos = new TrendyolGoBranchPosPriceSyncService(db, null!, clock, settings, runtime, null!);
        var api = DispatchProxy.Create<ITrendyolGoIntegrationService, ResponseProxy>();
        var processor = new TrendyolGoBatchFollowUpProcessor(db, null!, api, null!, null!, null!, pos, queue,
            null!, clock, NullLogger<TrendyolGoBatchFollowUpProcessor>.Instance, settings, null!);
        var id = await queue.EnqueuePriceStockAsync("batch", 100, 116, [A,B], default);
        db.ChangeTracker.Clear();
        var staleRound = await processor.ReadRoundAsync(default);
        var round = await processor.ReadRoundAsync(default);
        Assert.Equal(id, Assert.Single(round).Id);
        Assert.Equal(1, await processor.ProcessPendingAsync(default, round));
        Assert.Equal(0, await processor.ProcessPendingAsync(default, round));
        Assert.Empty(await db.TrendyolGoBranchPosPriceSyncTasks.ToListAsync());
        var pending = await db.TrendyolGoBatchFollowUpTasks.AsNoTracking().SingleAsync();
        Assert.Null(pending.LastError);
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        Assert.Equal(0, await processor.ProcessPendingAsync(default, staleRound));
        Assert.Equal(1, await processor.ProcessPendingAsync(default));
        var source = await db.TrendyolGoBatchFollowUpTasks.AsNoTracking().SingleAsync();
        Assert.Equal(TrendyolGoBatchFollowUpStatus.PartiallySucceeded, source.Status);
        Assert.Equal("B", Assert.Single(JsonSerializer.Deserialize<TrendyolGoBatchFollowUpPayload>(source.PayloadJson)!.Items).Barcode);
        Assert.True(await pos.StageForBatchAsync(source, [A.ToBranchPosItem()], default));
        await db.SaveChangesAsync();
        var delivery = await db.TrendyolGoBranchPosPriceSyncTasks.SingleAsync();
        Assert.Equal(id, delivery.Id);
        Assert.Equal("001", Assert.Single(JsonSerializer.Deserialize<BranchPosPriceItem[]>(delivery.PayloadJson)!).StockCode);
        var admin = new TrendyolGoAdministrationService(db, null!, runtime, settings, clock);
        Assert.Equal(1, Assert.Single(await admin.ListBranchPosSyncTasksAsync(10, default)).ItemCount);
        var counts = await TrendyolGoWorkerQueueMonitoring.BuildCountsQuery(
            TrendyolGoWorkerQueueMonitoring.BuildQueueQuery(db, false, clock.UtcNow.AddDays(-1))).SingleAsync();
        Assert.Equal(1, counts.Rejected);
        Assert.Equal(0, counts.Failed);
        var legacy = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 100, 116,
            JsonSerializer.Serialize(new[] { A.ToBranchPosItem() }), clock.UtcNow);
        legacy.MarkFailed("connection refused", clock.UtcNow);
        db.Add(legacy);
        await db.SaveChangesAsync();
        Assert.All(await admin.ListBranchPosSyncTasksAsync(10, default), item => Assert.Equal(1, item.ItemCount));
        clock.UtcNow = clock.UtcNow.AddDays(2);
        var history = await TrendyolGoWorkerQueueMonitoring.BuildCountsQuery(
            TrendyolGoWorkerQueueMonitoring.BuildQueueQuery(db, false, clock.UtcNow.AddDays(-1))).SingleAsync();
        Assert.Equal(1, history.Historical);
        Assert.Equal(0, history.Rejected);
        var posCounts = await TrendyolGoWorkerQueueMonitoring.BuildCountsQuery(
            TrendyolGoWorkerQueueMonitoring.BuildQueueQuery(db, true, clock.UtcNow.AddDays(-1))).SingleAsync();
        Assert.Equal(1, posCounts.Failed);
        Assert.Equal(1, posCounts.Queued);
        var maintenance = new TrendyolGoQueueMaintenance(db, clock, settings);
        Assert.Equal(1, (await maintenance.RunAsync(default)).CompactedBatches);
        Assert.Equal(0, (await maintenance.RunAsync(default)).Total);
        clock.UtcNow = clock.UtcNow.AddDays(6);
        Assert.Equal(1, (await maintenance.RunAsync(default)).DeletedBatches);
        Assert.Equal(2, await db.TrendyolGoBranchPosPriceSyncTasks.CountAsync());
    }

    [SqlServerFact]
    public async Task Direct_WithoutTrendyolTables_ConfirmsPartialResultsAndReportsPosErrors()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(database.ConnectionString).Options);
        var settings = new Settings();
        settings.CurrentValue.ExecutionMode = TrendyolGoOptions.Direct;
        var api = DispatchProxy.Create<ITrendyolGoIntegrationService, ResponseProxy>();
        var writer = new TestPosWriter();
        var clock = new Clock();
        var direct = new TrendyolGoDirectDelivery(db, api, writer, settings, clock, NullLogger<TrendyolGoDirectDelivery>.Instance);
        var queue = new TrendyolGoBatchFollowUpQueue(db, clock, direct);
        var runtime = new TrendyolGoRuntimeSettingsProvider(db, settings);
        var admin = new TrendyolGoAdministrationService(db, api, runtime, settings, clock);
        Assert.Empty(await queue.ListAsync(100, default));
        Assert.Empty(await admin.ListBranchPosSyncTasksAsync(100, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.RetryBranchPosSyncTaskAsync(Guid.NewGuid(), default));
        await using var lease = await direct.BeginAsync(100, 116, default);
        await queue.EnqueuePriceStockAsync("partial", 100, 116, [A, B], default);
        await queue.EnqueueStockOnlyAsync("quantity", 100, 116, [A, B], default);
        var outcome = await direct.FinishAsync(lease.Token);
        Assert.False(outcome.Success);
        Assert.Equal(2, outcome.ConfirmedCount);
        Assert.Equal(2, outcome.RejectedCount);
        Assert.Equal(1, outcome.PosWrittenCount);
        Assert.Equal("001", Assert.Single(writer.Items).StockCode);
        await queue.EnqueuePriceStockAsync("success", 100, 116, [A], default);
        var success = await direct.FinishAsync(lease.Token);
        Assert.True(success.Success);
        Assert.Equal(1, success.PosWrittenCount);

        writer.Fail = true;
        await queue.EnqueueSaleStatusAsync("sale", 100, 116, [A, B], default);
        var failed = await direct.FinishAsync(lease.Token);
        Assert.Equal(1, failed.PosRequiredCount);
        Assert.Equal(0, failed.PosWrittenCount);
        Assert.NotNull(failed.PosError);
        await queue.EnqueuePriceStockAsync("unknown", 100, 116, [A, B], default);
        var unknown = await direct.FinishAsync(new CancellationToken(true));
        Assert.Equal(2, unknown.UnconfirmedCount);
        Assert.False(unknown.Success);
        Assert.Equal(0, unknown.PosRequiredCount);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [SqlServerFact]
    public async Task Direct_RefusesUndeliveredPosAndPendingBatch_WithoutChangingEither()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(database.ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
        var queue = new TrendyolGoBatchFollowUpQueue(db, new Clock());
        await queue.EnqueuePriceStockAsync("pending", 100, 116, [A], default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => TrendyolGoDirectDelivery.EnsureDrainedAsync(db, default));
        var task = await db.TrendyolGoBatchFollowUpTasks.SingleAsync();
        task.MarkSucceeded("completed", DateTime.UtcNow);
        await db.SaveChangesAsync();
        await TrendyolGoDirectDelivery.EnsureDrainedAsync(db, default);
        var pos = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 100, 116,
            TrendyolGoBranchPosPriceSyncService.SerializeItems([A.ToBranchPosItem()]), DateTime.UtcNow);
        pos.MarkFailed("POS", DateTime.UtcNow);
        db.TrendyolGoBranchPosPriceSyncTasks.Add(pos);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => TrendyolGoDirectDelivery.EnsureDrainedAsync(db, default));
        Assert.Equal(1, await db.TrendyolGoBranchPosPriceSyncTasks.CountAsync());
    }

    [Theory]
    [InlineData("Direct", 0)]
    [InlineData("DurableQueue", 4)]
    public async Task ExecutionMode_PinsWorkerRegistrationAndRequestModeUntilRestart(string mode, int expectedWorkers)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        foreach (var key in new[] { "AuthConnection", "MikroConnection", "testMikroConnection", "FurpaConnection" })
            config[$"ConnectionStrings:{key}"] = "Server=(localdb)\\MSSQLLocalDB;Database=ConfigurationOnly;Integrated Security=true";
        config["TrendyolGo:ExecutionMode"] = mode;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddInfrastructure(config);
        Assert.Equal(expectedWorkers, services.Count(x => x.ServiceType == typeof(IHostedService) &&
            x.ImplementationType?.Name.StartsWith("TrendyolGo", StringComparison.Ordinal) == true));

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var scoped = scope.ServiceProvider;
        var api = scoped.GetRequiredService<ITrendyolGoIntegrationService>();
        Assert.Equal(mode, (await api.GetStatusAsync(default)).ExecutionMode);
        Assert.Equal(mode == "Direct", scoped.GetRequiredService<TrendyolGoBatchFollowUpQueue>().Direct is not null);
        Assert.NotNull(scoped.GetRequiredService<ITrendyolGoPriceStockWorkbench>());
        config["TrendyolGo:ExecutionMode"] = mode == "Direct" ? "DurableQueue" : "Direct";
        config.Reload();
        Assert.Equal(mode, (await api.GetStatusAsync(default)).ExecutionMode);
    }

    [Fact]
    public void Direct_DisablesManagementStorageAndBackgroundPreview()
    {
        Assert.True(new TrendyolGoOptions().ManagementStorageEnabled);
        Assert.False(new TrendyolGoOptions { ExecutionMode = TrendyolGoOptions.Direct }.ManagementStorageEnabled);
        var coordinator = new TrendyolGoPriceStockSnapshotCoordinator(true);
        coordinator.Invalidate(100);
        Assert.False(coordinator.TryDequeue(out _));
    }

    private sealed class TestPosWriter : ITrendyolGoDirectPosWriter
    {
        public bool Fail { get; set; }
        public BranchPosPriceItem[] Items { get; private set; } = [];
        public Task WriteDirectAsync(int warehouseNo, DateTime timestamp, BranchPosPriceItem[] items, CancellationToken token)
        {
            if (Fail) throw new InvalidOperationException();
            Items = items;
            return Task.CompletedTask;
        }
    }

    public class ResponseProxy : DispatchProxy
    {
        private int calls;
        protected override object Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(ITrendyolGoIntegrationService.GetProductBatchResultAsync), method?.Name);
            if (args?[0] is "success")
                return Task.FromResult(JsonSerializer.Deserialize<JsonElement>(
                    """{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCESS"}]}"""));
            return Task.FromResult(JsonSerializer.Deserialize<JsonElement>(calls++ == 0
                ? """{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCESS"},{"barcode":"B","status":"PENDING"}]}"""
                : """{"status":"COMPLETED","items":[{"barcode":"A","status":"SUCCESS"},{"barcode":"B","status":"FAILED","failureReasons":["DAILY_STOCK_LOCK"]}]}"""));
        }
    }

    private sealed class Clock : IClock { public DateTime UtcNow { get; set; } = DateTime.UtcNow; }
    private sealed class Settings : IOptionsMonitor<TrendyolGoOptions>
    {
        public TrendyolGoOptions CurrentValue { get; } = new() { ManagementStorageEnabled = false, BranchPosPriceSync = new() { Enabled = true } };
        public TrendyolGoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TrendyolGoOptions, string?> listener) => null;
    }
}
