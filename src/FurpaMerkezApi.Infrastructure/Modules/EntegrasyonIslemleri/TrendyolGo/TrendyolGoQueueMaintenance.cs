using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoQueueMaintenance(
    AuthDbContext db, IClock clock, IOptionsMonitor<TrendyolGoOptions> options)
{
    public async Task<TrendyolGoQueueMaintenanceResult> RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue.QueueMaintenance;
        if (!settings.Enabled) return new(0, 0, 0, 0);
        await using var lease = await TrendyolGoBatchProcessingLock.TryAcquireMaintenanceAsync(db, cancellationToken);
        if (lease is null) return new(0, 0, 0, 0);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(lease.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeBudgetSeconds, 5, 120)));
        var token = budget.Token;
        var size = Math.Clamp(settings.BatchSize, 10, 500);
        var cutoff = clock.UtcNow.AddDays(-Math.Clamp(settings.HistoryRetentionDays, 1, 365));

        var failureCutoff = clock.UtcNow.AddDays(-Math.Clamp(settings.FailureRetentionDays, 1, 365));
        var detailCutoff = clock.UtcNow.AddHours(-Math.Clamp(settings.FailureDetailHours, 1, 365 * 24));
        var batchHistory = BatchHistory(db.TrendyolGoBatchFollowUpTasks, cutoff, failureCutoff);
        var batchIds = await batchHistory.OrderBy(item => item.CompletedAtUtc).ThenBy(item => item.Id)
            .Select(item => item.Id).Take(size).ToArrayAsync(token);
        var posHistory = PosHistory(db.TrendyolGoBranchPosPriceSyncTasks, cutoff);
        var posIds = await posHistory.OrderBy(item => item.CompletedAtUtc).ThenBy(item => item.Id)
            .Select(item => item.Id).Take(size).ToArrayAsync(token);
        var deletedBatches = await DeleteBatchHistoryAsync(batchHistory.Where(item => batchIds.Contains(item.Id)), token);
        var deletedPos = await DeletePosHistoryAsync(posHistory.Where(item => posIds.Contains(item.Id)), token);

        var batches = await db.TrendyolGoBatchFollowUpTasks
            .Where(item => item.Status == TrendyolGoBatchFollowUpStatus.Succeeded && item.PayloadJson != "{}")
            .OrderBy(item => item.CompletedAtUtc).ThenBy(item => item.Id).Take(size).ToArrayAsync(token);
        foreach (var task in batches) task.DiscardSucceededPayload();

        var errors = await db.TrendyolGoBatchFollowUpTasks
            .Where(item => (item.Status == TrendyolGoBatchFollowUpStatus.Failed ||
                            item.Status == TrendyolGoBatchFollowUpStatus.PartiallySucceeded) &&
                           item.CompletedAtUtc < detailCutoff && item.CompletedAtUtc >= failureCutoff &&
                           !item.PayloadJson.StartsWith("{\"History\":"))
            .OrderBy(item => item.CompletedAtUtc).ThenBy(item => item.Id).Take(size).ToArrayAsync(token);
        foreach (var task in errors) task.SetFailureDetails(CompactFailure(task.PayloadJson));

        var posTasks = await db.TrendyolGoBranchPosPriceSyncTasks
            .Where(item => item.Status == TrendyolGoBranchPosPriceSyncStatus.Succeeded && item.PayloadJson.TrimStart().StartsWith("["))
            .OrderBy(item => item.CompletedAtUtc).ThenBy(item => item.Id).Take(size).ToArrayAsync(token);
        var compactedPos = 0;
        foreach (var task in posTasks)
        {
            if (!TryReadPosCounts(task.PayloadJson, out var count, out var blocked, out var written)) continue;
            task.CompactSucceededPayload(count, blocked, written);
            compactedPos++;
        }
        await db.SaveChangesAsync(token);
        var replaced = await ConsolidateWaitingAsync(size, token);
        return new(batches.Length + errors.Length, compactedPos, deletedBatches, deletedPos, replaced);
    }

    // A legacy payload identifies submitted products only. Do not label them all as rejected.
    internal static string CompactFailure(string json)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<TrendyolGoBatchFollowUpPayload>(json);
            if (payload?.Items != null && payload.Items.All(x => x != null))
                return JsonSerializer.Serialize(new
                {
                    History = payload.FailedOnly ? "Rejected" : "Submitted",
                    Products = payload.Items.Select(x => new { x.Barcode, x.StockCode, x.UnitPointer }),
                    payload.IssueCodes
                });
        }
        catch (JsonException) { }
        return """{"History":"Unavailable"}""";
    }

    internal static IQueryable<TrendyolGoBatchFollowUpTask> BatchHistory(
        IQueryable<TrendyolGoBatchFollowUpTask> query, DateTime cutoff, DateTime? failureCutoff = null) =>
        query.Where(item => (item.Status == TrendyolGoBatchFollowUpStatus.Succeeded && item.CompletedAtUtc < cutoff) ||
            ((item.Status == TrendyolGoBatchFollowUpStatus.Failed || item.Status == TrendyolGoBatchFollowUpStatus.PartiallySucceeded) &&
                item.CompletedAtUtc < failureCutoff));

    internal static IQueryable<TrendyolGoBranchPosPriceSyncTask> PosHistory(
        IQueryable<TrendyolGoBranchPosPriceSyncTask> query, DateTime cutoff) =>
        query.Where(item => (item.Status == TrendyolGoBranchPosPriceSyncStatus.Succeeded ||
            item.Status == TrendyolGoBranchPosPriceSyncStatus.Superseded) && item.CompletedAtUtc < cutoff);

    private async Task<int> ConsolidateWaitingAsync(int limit, CancellationToken token)
    {
        var pending = db.TrendyolGoBranchPosPriceSyncTasks
            .Where(x => x.Status == TrendyolGoBranchPosPriceSyncStatus.Pending);
        var branches = await pending.GroupBy(x => x.WarehouseNo)
            .Where(g => g.Count() > 1 && g.Any(x => x.NextAttemptAtUtc > clock.UtcNow))
            .OrderByDescending(g => g.Count()).Select(g => g.Key).Take(10).ToArrayAsync(token);
        var replaced = 0;
        foreach (var warehouse in branches)
        {
            if (limit < 2) break;
            await using var lease = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, warehouse, token);
            if (lease is null) continue;
            var tasks = await pending.Where(x => x.WarehouseNo == warehouse)
                .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id)
                .Take(Math.Min(limit, 20)).ToArrayAsync(lease.Token);
            limit -= tasks.Length;
            var changed = Consolidate(tasks, clock.UtcNow);
            if (changed == 0) continue;
            await db.SaveChangesAsync(lease.Token);
            replaced += changed;
        }
        return replaced;
    }

    internal static int Consolidate(IEnumerable<TrendyolGoBranchPosPriceSyncTask> newestFirst, DateTime now)
    {
        var newer = new List<(TrendyolGoBranchPosPriceSyncTask Task, Dictionary<(string, int), BranchPosPriceItem> Items)>();
        var count = 0;
        foreach (var task in newestFirst)
        {
            // Keep the original connection failure until its branch cooldown expires.
            if (task.Status != TrendyolGoBranchPosPriceSyncStatus.Pending ||
                (task.LastError != null && task.NextAttemptAtUtc > now)) continue;
            BranchPosPriceItem[]? rows;
            try { rows = JsonSerializer.Deserialize<BranchPosPriceItem[]>(task.PayloadJson); }
            catch (JsonException) { continue; }
            if (rows is not { Length: > 0 } || rows.Any(x => x == null || string.IsNullOrWhiteSpace(x.StockCode) ||
                x.UnitPointer != 1 || x.PriceUpdatedAtUtc == null || x.WarehouseUpdatedAtUtc == null) ||
                rows.DistinctBy(x => (x.StockCode, x.PriceListNo)).Count() != rows.Length) continue;
            var replacement = newer.Find(candidate => candidate.Task.StoreId == task.StoreId &&
                candidate.Task.WarehouseNo == task.WarehouseNo && candidate.Task.CreatedAtUtc > task.CreatedAtUtc &&
                rows.All(old => candidate.Items.TryGetValue((old.StockCode, old.PriceListNo), out var next) &&
                    (next.PriceUpdatedAtUtc > old.PriceUpdatedAtUtc ||
                     (next.PriceUpdatedAtUtc == old.PriceUpdatedAtUtc && next.Price == old.Price && next.UnitName == old.UnitName)) &&
                    (next.WarehouseUpdatedAtUtc > old.WarehouseUpdatedAtUtc ||
                     (next.WarehouseUpdatedAtUtc == old.WarehouseUpdatedAtUtc && next.SalesBlocked == old.SalesBlocked &&
                      next.OrderBlocked == old.OrderBlocked && next.GoodsAcceptanceBlocked == old.GoodsAcceptanceBlocked))));
            if (replacement.Task == null)
                newer.Add((task, rows.ToDictionary(x => (x.StockCode, x.PriceListNo))));
            else
            {
                task.Supersede(replacement.Task.Id, now, rows.Length, rows.Count(x => x.SalesBlocked != 0));
                count++;
            }
        }
        return count;
    }

    internal static bool TryReadPosCounts(string json, out int count, out int blocked, out int? written)
    {
        written = null;
        count = blocked = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return false;
                if (count == 0 && item.TryGetProperty("WrittenItemCount", out var measured) &&
                    measured.ValueKind == JsonValueKind.Number && measured.TryGetInt32(out var n))
                    written = n;
                count++;
                if (item.TryGetProperty("SalesBlocked", out var value) && value.ValueKind == JsonValueKind.Number &&
                    value.TryGetInt32(out var salesBlocked) && salesBlocked != 0)
                    blocked++;
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    private async Task<int> DeleteBatchHistoryAsync(IQueryable<TrendyolGoBatchFollowUpTask> query, CancellationToken token)
    {
        if (db.Database.IsRelational()) return await query.ExecuteDeleteAsync(token);
        var rows = await query.ToArrayAsync(token);
        db.TrendyolGoBatchFollowUpTasks.RemoveRange(rows);
        await db.SaveChangesAsync(token);
        return rows.Length;
    }

    private async Task<int> DeletePosHistoryAsync(IQueryable<TrendyolGoBranchPosPriceSyncTask> query, CancellationToken token)
    {
        if (db.Database.IsRelational()) return await query.ExecuteDeleteAsync(token);
        var rows = await query.ToArrayAsync(token);
        db.TrendyolGoBranchPosPriceSyncTasks.RemoveRange(rows);
        await db.SaveChangesAsync(token);
        return rows.Length;
    }
}

internal sealed record TrendyolGoQueueMaintenanceResult(int CompactedBatches, int CompactedPosTasks, int DeletedBatches, int DeletedPosTasks,
    int SupersededPosTasks = 0)
{
    public int Total => CompactedBatches + CompactedPosTasks + DeletedBatches + DeletedPosTasks + SupersededPosTasks;
}
