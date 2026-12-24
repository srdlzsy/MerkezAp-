using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoQueueOptimizationTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task BranchLock_ExcludesSameBranch_ButAllowsAnotherBranch()
    {
        await using var db = CreateDb();
        var owner = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, 103, CancellationToken.None);
        Assert.NotNull(owner);
        Assert.Null(await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, 103, CancellationToken.None));
        await using var other = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, 116, CancellationToken.None);
        Assert.NotNull(other);
        await owner.DisposeAsync();
        await using var next = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, 103, CancellationToken.None);
        Assert.NotNull(next);
    }

    [Theory]
    [InlineData("28000: no pg_hba.conf entry for host", true)]
    [InlineData("28P01: password authentication failed", true)]
    [InlineData("Failed to connect to 192.168.3.2:5432", true)]
    [InlineData("Timeout during connection attempt", true)]
    [InlineData("42P01: relation stoksatisfiyat does not exist", false)]
    [InlineData("Branch POS price task payload is invalid.", false)]
    public void Cooldown_OnlyClassifiesConnectionFailures(string error, bool connectionError)
    {
        var task = PosTask();
        task.ScheduleRetry(error, Now.AddMinutes(5));
        Assert.Equal(connectionError, TrendyolGoBranchPosFailure.IsConnectionError(error));
        Assert.Equal(connectionError, TrendyolGoBranchPosFailure.ConnectionCooldowns(new[] { task }.AsQueryable(), Now).Any());
    }

    [Fact]
    public void Cooldown_PreservesHistoryAndExpiresWithoutReopeningFailedTask()
    {
        var task = PosTask();
        task.MarkFailed("Failed to connect to 192.168.3.2:5432", Now);
        task.PostponeUntil(Now.AddMinutes(5));
        Assert.Single(TrendyolGoBranchPosFailure.ConnectionCooldowns(new[] { task }.AsQueryable(), Now));
        Assert.Empty(TrendyolGoBranchPosFailure.ConnectionCooldowns(new[] { task }.AsQueryable(), Now.AddMinutes(5)));
        Assert.Equal(TrendyolGoBranchPosPriceSyncStatus.Failed, task.Status);
        Assert.Equal(1, task.AttemptCount);
        Assert.Equal(Now, task.CompletedAtUtc);
        Assert.Equal("[]", task.PayloadJson);
    }

    [Fact]
    public void PostponingNewTask_DoesNotCountAsFailedAttempt_OrChangeCreationTime()
    {
        var task = PosTask();
        task.PostponeUntil(Now.AddMinutes(5));
        task.PostponeUntil(Now.AddMinutes(1));
        Assert.Equal(Now.AddMinutes(5), task.NextAttemptAtUtc);
        Assert.Equal(Now.AddDays(-1), task.CreatedAtUtc);
        Assert.Equal(0, task.AttemptCount);
        Assert.Null(task.LastError);
    }

    [Fact]
    public async Task BatchList_KeepsOldActiveTasksAndPagesHistory_WithoutReadingPayload()
    {
        await using var db = CreateDb();
        var oldActive = BatchTask("old", Now.AddDays(-10));
        db.TrendyolGoBatchFollowUpTasks.Add(oldActive);
        var history = Enumerable.Range(0, 4).Select(i => BatchTask($"history-{i}", Now.AddMinutes(i))).ToArray();
        foreach (var task in history) task.MarkSucceeded("Basarili=2, Hatali=0", Now);
        db.TrendyolGoBatchFollowUpTasks.AddRange(history);
        await db.SaveChangesAsync();
        var queue = new TrendyolGoBatchFollowUpQueue(db, new FixedClock());
        var first = await queue.ListAsync(2, CancellationToken.None);
        var second = await queue.ListAsync(2, CancellationToken.None, historySkip: 2);
        Assert.Equal(3, first.Count);
        Assert.Equal(3, second.Count);
        Assert.Contains(first, task => task.Id == oldActive.Id);
        Assert.Contains(second, task => task.Id == oldActive.Id);
        Assert.Equal(4, first.Concat(second).Where(task => task.Status == "Succeeded").Select(task => task.Id).Distinct().Count());
        Assert.All(first.Where(task => task.Status == "Succeeded"), task => Assert.Equal(2, task.SucceededItemCount));
    }

    [Fact]
    public async Task BatchList_ExposesStoredReportingWithoutPayloadReadsOrUpstreamFetches()
    {
        await using var db = CreateDb();
        var completed = BatchTask("complete", Now);
        completed.MarkPartiallySucceeded("Basarili=3, Hatali=435. Bekleyen=2.",
            "Trendyol Go batch basarisiz. Basarili=3, Hatali=435. Bekleyen=2. [DAILY_STOCK_LOCK] Gunluk stok kilidi (435 urun):", Now);
        var pending = BatchTask("pending", Now);
        pending.ScheduleRetry("connection timed out", Now.AddMinutes(5));
        var historical = BatchTask("legacy", Now);
        historical.MarkFailed("Trendyol Go batch basarisiz. Hatali=486. Barkodlu Ürün bulunamadı (1 urun)", Now);
        db.TrendyolGoBatchFollowUpTasks.AddRange(completed, pending, historical);
        await db.SaveChangesAsync();

        var result = await new TrendyolGoBatchFollowUpQueue(db, new FixedClock()).ListAsync(10, CancellationToken.None);

        var report = result.Single(item => item.Id == completed.Id).Reporting!;
        Assert.Equal("stored_summary", report.Source);
        Assert.Equal(440, report.ItemCount);
        Assert.Equal(3, report.SucceededItemCount);
        Assert.Equal(435, report.FailedItemCount);
        Assert.Equal(2, report.PendingItemCount);
        Assert.Equal(435, Assert.Single(report.Groups).AffectedItemCount);
        Assert.True(Assert.Single(report.Groups).CountIsExact);
        var activeReport = result.Single(item => item.Id == pending.Id).Reporting!;
        Assert.Null(activeReport.ItemCount);
        Assert.Null(activeReport.SucceededItemCount);
        Assert.Null(activeReport.PendingItemCount);
        Assert.Equal("CONNECTION_ERROR", Assert.Single(activeReport.Groups).Code);
        Assert.False(Assert.Single(activeReport.Groups).CountIsExact);
        var legacyReport = result.Single(item => item.Id == historical.Id).Reporting!;
        Assert.Equal(486, legacyReport.FailedItemCount);
        Assert.False(Assert.Single(legacyReport.Groups).CountIsExact);
    }

    [Fact]
    public async Task BranchList_KeepsOldActiveTasksAndPagesHistory_WithCorrectProductCounts()
    {
        await using var db = CreateDb();
        var oldActive = PosTask();
        db.TrendyolGoBranchPosPriceSyncTasks.Add(oldActive);
        var payload = """[{"StockCode":"A","SalesBlocked":0},{"StockCode":"B","SalesBlocked":1}]""";
        var history = Enumerable.Range(0, 4).Select(i => new TrendyolGoBranchPosPriceSyncTask(
            Guid.NewGuid(), 426716, 116, payload, Now.AddMinutes(i))).ToArray();
        foreach (var task in history) task.MarkSucceeded(Now);
        db.TrendyolGoBranchPosPriceSyncTasks.AddRange(history);
        await db.SaveChangesAsync();
        var options = new StaticOptions();
        var service = new TrendyolGoAdministrationService(db, null!, new TrendyolGoRuntimeSettingsProvider(db, options), options, new FixedClock());
        var first = await service.ListBranchPosSyncTasksAsync(2, CancellationToken.None);
        var second = await service.ListBranchPosSyncTasksAsync(2, CancellationToken.None, historySkip: 2);
        Assert.Equal(3, first.Count);
        Assert.Equal(3, second.Count);
        Assert.Contains(first, task => task.Id == oldActive.Id);
        Assert.Contains(second, task => task.Id == oldActive.Id);
        Assert.Equal(4, first.Concat(second).Where(task => task.Status == "Succeeded").Select(task => task.Id).Distinct().Count());
        Assert.All(first.Where(task => task.Status == "Succeeded"), task =>
        {
            Assert.Equal(2, task.ItemCount);
            Assert.Equal(1, task.BlockedItemCount);
        });
    }

    [Fact]
    public void BranchSummary_IsComposableSql_AndDoesNotReturnProductJson()
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=(local);Database=FurpaTest;Integrated Security=true;TrustServerCertificate=true").Options);
        var sql = db.Database.SqlQueryRaw<TrendyolGoBranchPosTaskSummary>(TrendyolGoBranchPosTaskSummary.Query)
            .Where(item => item.Status == TrendyolGoBranchPosPriceSyncStatus.Pending)
            .OrderBy(item => item.CreatedAtUtc).Take(2).ToQueryString();
        Assert.Contains("OPENJSON", sql);
        Assert.Contains("CAST(NULL AS nvarchar(max)) AS PayloadJson", sql);
        Assert.Contains("TOP", sql);
    }

    [Fact]
    public void BulkFilter_IntersectsOnlineBranches_ExcludesTestStore_AndDeduplicates()
    {
        TrendyolGoStoreMappingDto[] stores = [new(1, 50, "Test"), new(2, 103, "Online"),
            new(2, 103, "Online"), new(3, 113, "Offline"), new(4, 142, "No register")];
        var result = TrendyolGoBulkDispatchStores.Filter(stores, new HashSet<int> { 50, 103, 170 }, [50]);
        Assert.Equal(103, Assert.Single(result).WarehouseNo);
        Assert.Equal(3, TrendyolGoBulkDispatchStores.Filter(stores, null, [50]).Count);
    }

    [Fact]
    public async Task BulkRequest_RejectsIneligibleStoreBeforeAnyUpstreamCall_WithoutAffectingManualTargetResolution()
    {
        await using var db = CreateDb();
        var options = new StaticOptions();
        var runtime = new TrendyolGoRuntimeSettingsProvider(db, options);
        var workbench = new TrendyolGoPriceStockWorkbench(null!, null!, null!, null!, null!, null!, options, runtime, new EmptyBulkStores());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workbench.DirectDispatchAsync(
            new TrendyolGoDirectPriceStockDispatchRequest(StoreIds: [1], EnforceBulkStoreEligibility: true), CancellationToken.None));
        Assert.Contains("online sube", error.Message);
        Assert.Single(TrendyolGoPriceStockWorkbench.ResolveDirectTargetStores(options.CurrentValue.Stores,
            new TrendyolGoDirectPriceStockDispatchRequest(StoreIds: [1])));
    }

    private static AuthDbContext CreateDb() => new(new DbContextOptionsBuilder<AuthDbContext>()
        .UseInMemoryDatabase($"trendyol-queue-{Guid.NewGuid():N}").Options);
    private static TrendyolGoBranchPosPriceSyncTask PosTask() => new(Guid.NewGuid(), 402529, 103, "[]", Now.AddDays(-1));
    private static TrendyolGoBatchFollowUpTask BatchTask(string batchId, DateTime created) =>
        new(Guid.NewGuid(), TrendyolGoBatchFollowUpKind.PriceStock, batchId, 426716, 116, "Not read by list", created);
    private sealed class FixedClock : IClock { public DateTime UtcNow => Now; }
    private sealed class StaticOptions : IOptionsMonitor<TrendyolGoOptions>
    {
        public TrendyolGoOptions CurrentValue { get; } = new()
        {
            Stores = [new() { StoreId = 1, WarehouseNo = 103, StoreName = "Online" }]
        };
        public TrendyolGoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TrendyolGoOptions, string?> listener) => null;
    }
    private sealed class EmptyBulkStores : ITrendyolGoBulkDispatchStores
    {
        public Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<TrendyolGoStoreMappingDto>>([]);
    }
}
