using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

// Both suites use the same process-wide, non-blocking maintenance lease.
[Collection("TrendyolGo queue maintenance")]
public sealed class TrendyolGoQueueMaintenanceTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private const string PosPayload = """[{"StockCode":"A","SalesBlocked":0},{"StockCode":"B","SalesBlocked":1}]""";

    [Fact]
    public async Task Maintenance_ExpiresFinalBatchErrors_ButPreservesAllUnfinishedJobsAndFailedPos()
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
        Assert.Equal(3, result.DeletedBatches);
        Assert.Equal(1, result.DeletedPosTasks);
        Assert.Equal(2, await db.TrendyolGoBatchFollowUpTasks.CountAsync());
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
        Assert.False(TrendyolGoQueueMaintenance.TryReadPosCounts(json, out _, out _, out _));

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

    [Fact]
    public async Task FailureHistory_CompactsAfterOneDayAndExpiresOnlyAfterSevenDays()
    {
        await using var db = Database();
        var settings = new Settings();
        Assert.Equal(7, new TrendyolGoQueueMaintenanceOptions().HistoryRetentionDays);
        Assert.Equal(7, settings.CurrentValue.QueueMaintenance.FailureRetentionDays);
        var fresh = Batch("fresh", Now); fresh.MarkFailed("err", Now.AddHours(-23));
        var partial = Batch("partial", Now.AddDays(-2));
        partial.MarkPartiallySucceeded("ok", "err", Now.AddHours(-25));
        var expired = Batch("expired", Now.AddDays(-8)); expired.MarkFailed("err", Now.AddDays(-8));
        db.AddRange(fresh, partial, expired);
        await db.SaveChangesAsync();
        var service = new TrendyolGoQueueMaintenance(db, new Clock(), settings);
        var first = await service.RunAsync(default);
        Assert.Equal(1, first.DeletedBatches);
        Assert.Equal(1, first.CompactedBatches);
        Assert.Contains("Items", fresh.PayloadJson);
        Assert.Contains("Submitted", partial.PayloadJson);
        Assert.Equal("err", partial.LastError);
        Assert.Equal(0, (await service.RunAsync(default)).Total);
    }

    [Fact]
    public void Consolidation_RequiresFullCoverageAndBothSourceVersions()
    {
        var item = new BranchPosPriceItem("A", 20, 1, "ADET", 0, 0, 0, Now, Now, 3);
        TrendyolGoBranchPosPriceSyncTask Make(DateTime created, params BranchPosPriceItem[] rows) =>
            new(Guid.NewGuid(), 426716, 116, TrendyolGoBranchPosPriceSyncService.SerializeItems(rows), created);
        var old = Now.AddHours(-1);
        var newer = Make(Now, item);
        var covered = Make(old, item with { Price = 10, PriceUpdatedAtUtc = old });
        var unsafeRows = new[]
        {
            Make(old, item, item with { StockCode = "B" }),
            Make(old, item with { PriceUpdatedAtUtc = Now.AddSeconds(1) }),
            Make(old, item with { WarehouseUpdatedAtUtc = Now.AddSeconds(1) }),
            Make(old, item with { SalesBlocked = 1 }),
            Make(old, item with { PriceListNo = 4 }),
            Make(old, item with { UnitPointer = 2 }),
            Make(old, item with { PriceUpdatedAtUtc = null })
        };
        Assert.Equal(1, TrendyolGoQueueMaintenance.Consolidate([newer, covered, .. unsafeRows], Now));
        Assert.Equal(TrendyolGoBranchPosPriceSyncStatus.Superseded, covered.Status);
        Assert.Contains(newer.Id.ToString(), covered.PayloadJson);
        Assert.All(unsafeRows.Append(newer), t => Assert.Equal(TrendyolGoBranchPosPriceSyncStatus.Pending, t.Status));
    }

    private static AuthDbContext Database() => new(new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    [Fact]
    public async Task DailyTotals_GroupAllSuccessfulTasksByTurkeyCompletionDay_AndPreserveUnknownCounts()
    {
        await using var db = Database();
        var start = Now.Date.AddHours(-3);
        for (var i = 0; i < 105; i++)
        {
            var task = Pos(start.AddDays(-1));
            task.MarkSucceeded(start.AddMinutes(i));
            task.CompactSucceededPayload(2, 1, 1);
            db.Add(task);
        }
        foreach (var time in new[] { start.AddTicks(-1), start.AddDays(1) })
        {
            var outside = Pos(start);
            outside.MarkSucceeded(time);
            db.Add(outside);
        }
        var replaced = Pos(start);
        replaced.Supersede(Guid.NewGuid(), start, 2, 1);
        var old = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 123, 117, PosPayload, start);
        old.MarkSucceeded(start.AddDays(1).AddTicks(-1));
        var noChange = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 124, 118, PosPayload, start);
        noChange.MarkSucceeded(start);
        noChange.CompactSucceededPayload(2, 1, 0);
        db.AddRange(replaced, Pos(start), old, noChange);
        await db.SaveChangesAsync();
        var options = new Settings();
        var admin = new TrendyolGoAdministrationService(db, null!, new(db, options), options, new Clock());
        var rows = (await admin.GetBranchPosDailyTotalsAsync(DateOnly.FromDateTime(Now), default)).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.Equal(105, rows[0].TaskCount);
        Assert.Equal(210L, rows[0].ItemCount);
        Assert.Equal(105L, rows[0].WrittenItemCount);
        Assert.Equal(105L, rows[0].BlockedItemCount);
        Assert.Equal(start.AddMinutes(104), rows[0].LastCompletedAtUtc);
        Assert.Equal(2L, rows[1].ItemCount);
        Assert.Null(rows[1].WrittenItemCount);
        Assert.Equal(1, rows[1].UnmeasuredTaskCount);
        Assert.Equal(0L, rows[2].WrittenItemCount);
    }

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
