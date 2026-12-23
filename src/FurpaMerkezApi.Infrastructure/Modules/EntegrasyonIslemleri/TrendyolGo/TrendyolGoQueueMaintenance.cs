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
        var token = lease.Token;
        var size = Math.Clamp(settings.BatchSize, 10, 500);
        var cutoff = clock.UtcNow.AddDays(-Math.Clamp(settings.HistoryRetentionDays, 1, 365));

        // Delete only immutable successful history, never the recoverable delivery backlog.
        var batchHistory = BatchHistory(db.TrendyolGoBatchFollowUpTasks, cutoff);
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

        var posTasks = await db.TrendyolGoBranchPosPriceSyncTasks
            .Where(item => item.Status == TrendyolGoBranchPosPriceSyncStatus.Succeeded && item.PayloadJson.TrimStart().StartsWith("["))
            .OrderBy(item => item.CompletedAtUtc).ThenBy(item => item.Id).Take(size).ToArrayAsync(token);
        var compactedPos = 0;
        foreach (var task in posTasks)
        {
            if (!TryReadPosCounts(task.PayloadJson, out var count, out var blocked)) continue;
            task.CompactSucceededPayload(count, blocked);
            compactedPos++;
        }
        await db.SaveChangesAsync(token);
        return new(batches.Length, compactedPos, deletedBatches, deletedPos);
    }

    internal static IQueryable<TrendyolGoBatchFollowUpTask> BatchHistory(
        IQueryable<TrendyolGoBatchFollowUpTask> query, DateTime cutoff) =>
        query.Where(item => item.Status == TrendyolGoBatchFollowUpStatus.Succeeded && item.CompletedAtUtc < cutoff);

    internal static IQueryable<TrendyolGoBranchPosPriceSyncTask> PosHistory(
        IQueryable<TrendyolGoBranchPosPriceSyncTask> query, DateTime cutoff) =>
        query.Where(item => item.Status == TrendyolGoBranchPosPriceSyncStatus.Succeeded && item.CompletedAtUtc < cutoff);

    internal static bool TryReadPosCounts(string json, out int count, out int blocked)
    {
        count = blocked = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) return false;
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

internal sealed record TrendyolGoQueueMaintenanceResult(int CompactedBatches, int CompactedPosTasks, int DeletedBatches, int DeletedPosTasks);
