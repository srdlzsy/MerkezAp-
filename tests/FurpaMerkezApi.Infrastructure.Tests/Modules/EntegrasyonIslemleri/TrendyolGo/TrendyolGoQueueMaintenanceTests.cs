using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoQueueMaintenanceTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private const string PosPayload = """[{"StockCode":"A","SalesBlocked":0},{"StockCode":"B","SalesBlocked":1}]""";

    [Fact]
    public async Task Maintenance_OnlyDeletesOldSuccessfulHistory_AndPreservesAllUnfinishedOrFailedPayloads()
    {
        await using var db = Database();
        var old = Now.AddDays(-40);
        var successful = Batch("old-success", old); successful.MarkSucceeded("Basarili=2, Hatali=0", old);
        var pending = Batch("pending", old);
        var processing = Batch("processing", old); processing.ScheduleRetry("in progress", Now);
        db.Entry(processing).Property(item => item.Status).CurrentValue = TrendyolGoBatchFollowUpStatus.Processing;
        var failed = Batch("failed", old); failed.MarkFailed("needs inspection", old);
        var partial = Batch("partial", old); partial.MarkPartiallySucceeded("Basarili=1", "Hatali=1", old);
        db.TrendyolGoBatchFollowUpTasks.AddRange(successful, pending, processing, failed, partial);
        var posSuccess = Pos(old); posSuccess.MarkSucceeded(old);
        var posFailed = Pos(old); posFailed.MarkFailed("network", old);
        var posPending = Pos(old);
        var posProcessing = Pos(old); posProcessing.MarkProcessing(Now.AddMinutes(1));
        db.TrendyolGoBranchPosPriceSyncTasks.AddRange(posSuccess, posFailed, posPending, posProcessing);
        await db.SaveChangesAsync();
        var result = await new TrendyolGoQueueMaintenance(db, new Clock(), new Settings()).RunAsync(CancellationToken.None);
        Assert.Equal(1, result.DeletedBatches);
        Assert.Equal(1, result.DeletedPosTasks);
        Assert.Equal(4, await db.TrendyolGoBatchFollowUpTasks.CountAsync());
        Assert.Equal(3, await db.TrendyolGoBranchPosPriceSyncTasks.CountAsync());
        Assert.All(await db.TrendyolGoBatchFollowUpTasks.ToArrayAsync(), item => Assert.Contains("Items", item.PayloadJson));
        Assert.All(await db.TrendyolGoBranchPosPriceSyncTasks.ToArrayAsync(), item => Assert.Equal(PosPayload, item.PayloadJson));
    }

    [Fact]
    public async Task Maintenance_CompactsSuccessfulPayloads_PreservingSummaryCountsAndIdempotence()
    {
        await using var db = Database();
        var batch = Batch("recent", Now.AddDays(-1)); batch.MarkSucceeded("Basarili=2, Hatali=0", Now.AddDays(-1));
        var pos = Pos(Now.AddDays(-1)); pos.MarkSucceeded(Now.AddDays(-1));
        db.AddRange(batch, pos); await db.SaveChangesAsync();
        var options = new Settings();
        var maintenance = new TrendyolGoQueueMaintenance(db, new Clock(), options);
        var result = await maintenance.RunAsync(CancellationToken.None);
        Assert.Equal(1, result.CompactedBatches);
        Assert.Equal(1, result.CompactedPosTasks);
        Assert.Equal("{}", batch.PayloadJson);
        using var payload = JsonDocument.Parse(pos.PayloadJson);
        Assert.Equal(2, payload.RootElement.GetProperty("ItemCount").GetInt32());
        Assert.Equal(1, payload.RootElement.GetProperty("BlockedItemCount").GetInt32());
        Assert.DoesNotContain("StockCode", pos.PayloadJson);
        var runtime = new TrendyolGoRuntimeSettingsProvider(db, options);
        var admin = new TrendyolGoAdministrationService(db, null!, runtime, options, new Clock());
        var row = Assert.Single(await admin.ListBranchPosSyncTasksAsync(100, CancellationToken.None));
        Assert.Equal(2, row.ItemCount); Assert.Equal(1, row.BlockedItemCount);
        Assert.Equal(new TrendyolGoQueueMaintenanceResult(0, 0, 0, 0), await maintenance.RunAsync(CancellationToken.None));
        Assert.Equal("Basarili=2, Hatali=0", Assert.Single(await new TrendyolGoBatchFollowUpQueue(db, new Clock()).ListAsync(100, CancellationToken.None)).ResultSummary);
    }

    [Fact]
    public async Task Maintenance_DeletesInBoundedBatches_AndIgnoresManagementStorageMode()
    {
        await using var db = Database();
        foreach (var index in Enumerable.Range(0, 25))
        {
            var task = Batch(index.ToString(), Now.AddDays(-40)); task.MarkSucceeded("ok", Now.AddDays(-40));
            db.Add(task);
        }
        await db.SaveChangesAsync();
        var maintenance = new TrendyolGoQueueMaintenance(db, new Clock(), new Settings());
        Assert.Equal(10, (await maintenance.RunAsync(CancellationToken.None)).DeletedBatches);
        Assert.Equal(15, await db.TrendyolGoBatchFollowUpTasks.CountAsync());
    }

    [Fact]
    public async Task Maintenance_Disabled_DoesNotAccessDatabase()
    {
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().Options);
        var result = await new TrendyolGoQueueMaintenance(db, new Clock(), new Settings(false)).RunAsync(CancellationToken.None);
        Assert.Equal(new TrendyolGoQueueMaintenanceResult(0, 0, 0, 0), result);
    }

    [Fact]
    public void PayloadCompaction_RejectsPendingOrFailedTasks()
    {
        var batch = Batch("pending", Now);
        Assert.Throws<InvalidOperationException>(batch.DiscardSucceededPayload);
        batch.MarkFailed("failed", Now);
        Assert.Throws<InvalidOperationException>(batch.DiscardSucceededPayload);
        var pos = Pos(Now);
        Assert.Throws<InvalidOperationException>(() => pos.CompactSucceededPayload(2, 1));
        pos.MarkFailed("failed", Now);
        Assert.Throws<InvalidOperationException>(() => pos.CompactSucceededPayload(2, 1));
        Assert.Equal(PosPayload, pos.PayloadJson);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("{}")]
    [InlineData("[null]")]
    public void PayloadCompaction_LeavesMalformedHistoryUnchanged(string json) =>
        Assert.False(TrendyolGoQueueMaintenance.TryReadPosCounts(json, out _, out _));

    [Fact]
    public void HistoryPredicates_AreSqlTranslatable_AndOnlySelectSucceededBeforeCutoff()
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=(local);Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options);
        var sql = TrendyolGoQueueMaintenance.BatchHistory(db.TrendyolGoBatchFollowUpTasks, Now)
            .Select(item => item.Id).Take(10).ToQueryString();
        Assert.Contains("[status] = 3", sql);
        Assert.Contains("[completed_at_utc] <", sql);
        Assert.Contains("TOP", sql);
    }

    private static AuthDbContext Database() => new(new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static TrendyolGoBatchFollowUpTask Batch(string id, DateTime date) => new(Guid.NewGuid(), TrendyolGoBatchFollowUpKind.PriceStock, id, 426716, 116, """{"Items":[{"StockCode":"A"}]}""", date);
    private static TrendyolGoBranchPosPriceSyncTask Pos(DateTime date) => new(Guid.NewGuid(), 426716, 116, PosPayload, date);
    private sealed class Clock : IClock { public DateTime UtcNow => Now; }
    private sealed class Settings(bool enabled = true) : IOptionsMonitor<TrendyolGoOptions>
    {
        public TrendyolGoOptions CurrentValue { get; } = new() { ManagementStorageEnabled = false, QueueMaintenance = new() { Enabled = enabled, BatchSize = 10, HistoryRetentionDays = 30 } };
        public TrendyolGoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TrendyolGoOptions, string?> listener) => null;
    }
}
