using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal interface ITrendyolGoDirectPosWriter
{
    Task WriteDirectAsync(int warehouseNo, DateTime submittedAtUtc, BranchPosPriceItem[] items, CancellationToken token);
}

// Scoped to the HTTP request. Only one store is submitted at a time in a scope.
internal sealed class TrendyolGoDirectDelivery(
    AuthDbContext db, ITrendyolGoIntegrationService api, ITrendyolGoDirectPosWriter pos,
    IOptionsMonitor<TrendyolGoOptions> settings, IClock clock, ILogger<TrendyolGoDirectDelivery> logger)
{
    private sealed record Package(Guid Id, string BatchId, TrendyolGoBatchFollowUpKind Kind, TrendyolGoBatchFollowUpPayload Payload);
    private readonly Dictionary<string, Package> packages = new(StringComparer.Ordinal);
    private long storeId;
    private int warehouseNo;
    private DateTime submittedAt;
    private bool checkedQueues;

    internal async Task<TrendyolGoBatchProcessingLock.Lease> BeginAsync(long store, int warehouse, CancellationToken token)
    {
        if (packages.Count != 0) throw new InvalidOperationException("Önceki şube aktarımı tamamlanmadı.");
        if (!checkedQueues)
        {
            await EnsureDrainedAsync(db, token);
            checkedQueues = true;
        }
        token.ThrowIfCancellationRequested();
        // A browser disconnect must not cancel verification of a package already accepted by Trendyol.
        var lease = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, warehouse, CancellationToken.None)
            ?? throw new InvalidOperationException("Bu şube için başka bir aktarım sürüyor.");
        storeId = store;
        warehouseNo = warehouse;
        submittedAt = clock.UtcNow;
        return lease;
    }

    internal static async Task EnsureDrainedAsync(AuthDbContext db, CancellationToken token)
    {
        // Both optional tables may be absent. Never treat a database error as an empty queue.
        var tables = db.Database.IsRelational()
            ? await db.Database.SqlQueryRaw<string>(db.Database.IsSqlServer()
                ? "SELECT name AS [Value] FROM sys.tables WHERE schema_id = SCHEMA_ID('dbo') AND name IN ('trendyol_go_batch_follow_up_tasks','trendyol_go_branch_pos_price_sync_tasks')"
                : "SELECT table_name FROM information_schema.tables WHERE table_schema = current_schema() AND table_name IN ('trendyol_go_batch_follow_up_tasks','trendyol_go_branch_pos_price_sync_tasks')")
                .ToListAsync(token)
            : null;
        var batch = tables is null || tables.Contains("trendyol_go_batch_follow_up_tasks");
        var branch = tables is null || tables.Contains("trendyol_go_branch_pos_price_sync_tasks");
        if ((batch && await db.TrendyolGoBatchFollowUpTasks.AnyAsync(x =>
                x.Status == TrendyolGoBatchFollowUpStatus.Pending || x.Status == TrendyolGoBatchFollowUpStatus.Processing, token)) ||
            (branch && await db.TrendyolGoBranchPosPriceSyncTasks.AnyAsync(x =>
                x.Status != TrendyolGoBranchPosPriceSyncStatus.Succeeded && x.Status != TrendyolGoBranchPosPriceSyncStatus.Superseded, token)))
            throw new InvalidOperationException("Bekleyen Trendyol veya teslim edilmemiş kasa işi var. Kalıcı kuyruk moduna dönüp işleri tamamlayın.");
    }

    internal Guid Track(TrendyolGoBatchFollowUpKind kind, string id, long store, int warehouse, TrendyolGoBatchFollowUpPayload payload)
    {
        if (store != storeId || warehouse != warehouseNo || kind is not (TrendyolGoBatchFollowUpKind.PriceStock
            or TrendyolGoBatchFollowUpKind.SaleStatus or TrendyolGoBatchFollowUpKind.StockOnly))
            throw new InvalidOperationException("Doğrudan aktarım paket türü veya şube bilgisi geçersiz.");
        var package = new Package(Guid.NewGuid(), id, kind, payload);
        if (!packages.TryAdd(id, package)) throw new InvalidOperationException("Trendyol aynı paket numarasını tekrar döndürdü.");
        return package.Id;
    }

    internal async Task<TrendyolGoDirectOutcome> FinishAsync(CancellationToken leaseToken)
    {
        var results = new List<TrendyolGoDirectPackageResult>();
        var confirmed = new Dictionary<string, BranchPosPriceItem[]>(StringComparer.Ordinal);
        var submitted = packages.Values.ToArray();
        var pending = submitted.ToList();
        packages.Clear();
        using var poll = CancellationTokenSource.CreateLinkedTokenSource(leaseToken);
        poll.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            while (pending.Count > 0)
            {
                foreach (var package in pending.ToArray())
                {
                    poll.Token.ThrowIfCancellationRequested();
                    var id = package.BatchId;
                    var count = package.Payload.Items.Count;
                    try
                    {
                        var parsed = TrendyolGoBatchResultParser.Parse(await api.GetProductBatchResultAsync(id, poll.Token));
                        if (parsed.IsFailed)
                        {
                            results.Add(new(id, package.Kind.ToString(), 0, count, 0, TrendyolGoBatchFollowUpProcessor.BuildFailureMessage(parsed)));
                        }
                        else
                        {
                            if (!TrendyolGoBatchFollowUpProcessor.MatchesSubmission(package.Payload, parsed)) continue;
                            var accepted = TrendyolGoBatchFollowUpProcessor.SelectSuccessfulItems(package.Payload.Items, parsed);
                            results.Add(new(id, package.Kind.ToString(), accepted.Length, count - accepted.Length, 0,
                                accepted.Length == count ? null : TrendyolGoBatchFollowUpProcessor.BuildFailureMessage(parsed)));
                            if (package.Kind != TrendyolGoBatchFollowUpKind.StockOnly)
                                confirmed[id] = accepted.Select(x => x.ToBranchPosItem()).ToArray();
                        }
                    }
                    catch (OperationCanceledException) when (poll.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Trendyol direct verification failed. BatchId={BatchId}", id);
                        results.Add(Unknown(package));
                    }
                    pending.Remove(package);
                }
                if (pending.Count > 0) await Task.Delay(TimeSpan.FromSeconds(2), poll.Token);
            }
        }
        catch (OperationCanceledException) when (poll.IsCancellationRequested)
        {
            results.AddRange(pending.Select(Unknown));
        }

        // A slower package must not override a later submission for the same POS key.
        var rows = submitted.Where(x => confirmed.ContainsKey(x.BatchId))
            .SelectMany(x => confirmed[x.BatchId])
            .GroupBy(x => (x.StockCode, x.PriceListNo))
            .Select(group => group.Last()).ToArray();
        string? error = null;
        if (rows.Length > 0)
        {
            if (!settings.CurrentValue.BranchPosPriceSync.Enabled)
                error = "Kasa aktarımı sunucu ayarlarında kapalı. Kasaya yazılmadı.";
            else
            {
                using var write = CancellationTokenSource.CreateLinkedTokenSource(leaseToken);
                write.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    await pos.WriteDirectAsync(warehouseNo, submittedAt, rows, write.Token);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Trendyol direct POS write not confirmed. WarehouseNo={WarehouseNo}", warehouseNo);
                    error = "Kasa yazımı doğrulanamadı. Otomatik tekrar yok. Şube kasasını kontrol edin.";
                }
            }
        }
        var outcome = new TrendyolGoDirectOutcome(results.Sum(x => x.ConfirmedCount), results.Sum(x => x.RejectedCount),
            results.Sum(x => x.UnconfirmedCount), rows.Length, error is null ? rows.Length : 0, error, results);
        if (!outcome.Success)
            logger.LogWarning("Trendyol direct delivery requires review. StoreId={StoreId}, Rejected={Rejected}, Unknown={Unknown}, PosError={PosError}, BatchIds={Ids}",
                storeId, outcome.RejectedCount, outcome.UnconfirmedCount, error, string.Join(",", results.Select(x => x.BatchRequestId)));
        return outcome;
    }

    private static TrendyolGoDirectPackageResult Unknown(Package package) =>
        new(package.BatchId, package.Kind.ToString(), 0, 0, package.Payload.Items.Count,
            "Paket sonucu doğrulanamadı. Tekrar göndermeden önce Trendyol'dan kontrol edin.");
}
