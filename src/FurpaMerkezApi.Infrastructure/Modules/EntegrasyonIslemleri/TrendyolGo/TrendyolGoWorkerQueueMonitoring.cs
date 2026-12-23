using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal static class TrendyolGoWorkerQueueMonitoring
{
    // Sample in the existing worker, not per browser poll; never load product payloads.
    internal static async Task SampleAsync(IServiceScopeFactory scopes, WorkerRuntimeMonitor monitor,
        string code, bool isPos, CancellationToken cancellationToken)
    {
        if (!monitor.ShouldSampleQueue(code)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        cancellationToken = timeout.Token;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var query = BuildQueueQuery(db, isPos);
        var counts = await BuildCountsQuery(query).SingleOrDefaultAsync(cancellationToken);
        var failure = counts?.Failed > 0
            ? await query.Where(x => x.Failed).OrderByDescending(x => x.CompletedAtUtc ?? x.CreatedAtUtc)
                .FirstOrDefaultAsync(cancellationToken)
            : null;
        monitor.ReportBacklog(code, new WorkerBacklogSnapshot(
            counts?.Queued ?? 0, counts?.Running ?? 0, counts?.Oldest,
            UnresolvedFailureCount: counts?.Failed ?? 0,
            LastFailedJob: failure is null ? null : new WorkerJobRuntimeSnapshot(
                failure.Id, code, isPos ? "Sube kasasina fiyat aktarimi" : "Trendyol paket takibi",
                "Failed", "Live", "Queue", failure.WarehouseNo, failure.CreatedAtUtc,
                null, failure.CompletedAtUtc, 0, null, failure.LastError)));
        if (isPos)
            monitor.ReportConfiguredEnabled(code, await scope.ServiceProvider.GetRequiredService<TrendyolGoRuntimeSettingsProvider>()
                .GetBranchPosPriceSyncEnabledAsync(cancellationToken));
    }

    internal static IQueryable<QueueItem> BuildQueueQuery(AuthDbContext db, bool isPos) => isPos
            ? db.TrendyolGoBranchPosPriceSyncTasks.AsNoTracking()
                .Where(x => x.Status != TrendyolGoBranchPosPriceSyncStatus.Succeeded)
                .Select(x => new QueueItem
                {
                    Id = x.Id,
                    WarehouseNo = x.WarehouseNo,
                    CreatedAtUtc = x.CreatedAtUtc,
                    CompletedAtUtc = x.CompletedAtUtc,
                    LastError = x.LastError,
                    Queued = x.Status == TrendyolGoBranchPosPriceSyncStatus.Pending,
                    Running = x.Status == TrendyolGoBranchPosPriceSyncStatus.Processing,
                    Failed = x.Status == TrendyolGoBranchPosPriceSyncStatus.Failed || x.LastError != null
                })
            : db.TrendyolGoBatchFollowUpTasks.AsNoTracking()
                .Where(x => x.Status != TrendyolGoBatchFollowUpStatus.Succeeded)
                .Select(x => new QueueItem
                {
                    Id = x.Id,
                    WarehouseNo = x.WarehouseNo,
                    CreatedAtUtc = x.CreatedAtUtc,
                    CompletedAtUtc = x.CompletedAtUtc,
                    LastError = x.LastError,
                    Queued = x.Status == TrendyolGoBatchFollowUpStatus.Pending,
                    Running = x.Status == TrendyolGoBatchFollowUpStatus.Processing,
                    Failed = x.Status == TrendyolGoBatchFollowUpStatus.Failed ||
                        x.Status == TrendyolGoBatchFollowUpStatus.PartiallySucceeded || x.LastError != null
                });

    internal static IQueryable<QueueCounts> BuildCountsQuery(IQueryable<QueueItem> query) =>
        query.GroupBy(_ => 1).Select(group => new QueueCounts
        {
            Queued = group.Count(x => x.Queued),
            Running = group.Count(x => x.Running),
            Failed = group.Count(x => x.Failed),
            Oldest = group.Min(x => x.Queued ? (DateTime?)x.CreatedAtUtc : null)
        });

    internal sealed class QueueItem
    {
        public Guid Id { get; init; }
        public int WarehouseNo { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime? CompletedAtUtc { get; init; }
        public string? LastError { get; init; }
        public bool Queued { get; init; }
        public bool Running { get; init; }
        public bool Failed { get; init; }
    }

    internal sealed class QueueCounts
    {
        public int Queued { get; init; }
        public int Running { get; init; }
        public int Failed { get; init; }
        public DateTime? Oldest { get; init; }
    }
}
