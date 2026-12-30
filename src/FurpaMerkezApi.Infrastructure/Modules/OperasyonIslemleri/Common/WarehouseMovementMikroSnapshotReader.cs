using System.Data;
using System.Diagnostics;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Common;

public interface IWarehouseMovementMikroSnapshotReader
{
    Task<WarehouseMovementMikroSnapshot> ReadAsync(
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken cancellationToken);

    Task<WarehouseMovementMikroSnapshot> ReadFreshAsync(DateOnly startDate, DateOnly endDate, CancellationToken token)
        => ReadAsync(startDate, endDate, token);
}

public sealed class WarehouseMovementMikroSnapshotReader(
    MikroDbContext mikroDbContext,
    IMemoryCache cache,
    ILogger<WarehouseMovementMikroSnapshotReader> logger)
    : IWarehouseMovementMikroSnapshotReader
{
    private const byte InterWarehouseShippingDocumentType = 17;
    private const byte DeliveredToTargetWarehouseState = 1;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

    // Limit the number of gates, even with arbitrary custom ranges. Never share a scoped DbContext.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();

    public Task<WarehouseMovementMikroSnapshot> ReadAsync(DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken)
        => ReadCoreAsync(startDate, endDate, false, cancellationToken);

    public Task<WarehouseMovementMikroSnapshot> ReadFreshAsync(DateOnly startDate, DateOnly endDate, CancellationToken token)
        => ReadCoreAsync(startDate, endDate, true, token);

    private async Task<WarehouseMovementMikroSnapshot> ReadCoreAsync(
        DateOnly startDate, DateOnly endDate, bool refresh, CancellationToken cancellationToken)
    {
        var cacheKey = $"warehouse-operation-mikro:{startDate:yyyyMMdd}:{endDate:yyyyMMdd}";
        var requestedAt = DateTime.UtcNow;
        var gate = Gates[cacheKey.GetHashCode() & (Gates.Length - 1)];
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out WarehouseMovementMikroSnapshot? cached) && cached != null &&
                (!refresh || cached.ReadAtUtc >= requestedAt))
                return cached with { FromCache = true };

            if (refresh) cache.Remove(cacheKey);
            var queryResult = await ExecuteQueryAsync(startDate, endDate, cancellationToken);
            var snapshot = new WarehouseMovementMikroSnapshot(
                true,
                queryResult.WarehouseRows,
                queryResult.CompanyRows);
            cache.Set(cacheKey, snapshot, CacheDuration);
            return snapshot;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Mikro warehouse movement snapshot could not be loaded. StartDate={StartDate}, EndDate={EndDate}",
                startDate,
                endDate);
            return WarehouseMovementMikroSnapshot.Unavailable;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<MovementQueryResult> ExecuteQueryAsync(
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken cancellationToken)
    {
        var start = startDate.ToDateTime(TimeOnly.MinValue);
        var endExclusive = endDate.AddDays(1).ToDateTime(TimeOnly.MinValue);

        async Task<List<WarehouseMovementProjection>> QueryAsync()
        {
            return await mikroDbContext.STOK_HAREKETLERIs
                .AsNoTracking()
                .TagWith("WarehouseMovementSnapshot:Shipments")
                .Where(movement =>
                    movement.sth_evraktip == InterWarehouseShippingDocumentType &&
                    movement.sth_cikis_depo_no > 0 &&
                    movement.sth_iptal != true &&
                    movement.sth_tarih.HasValue &&
                    movement.sth_tarih.Value >= start &&
                    movement.sth_tarih.Value < endExclusive)
                .GroupBy(movement => new
                {
                    movement.sth_evrakno_seri,
                    movement.sth_evrakno_sira,
                    movement.sth_normal_iade,
                    movement.sth_cikis_depo_no
                })
                .Select(group => new WarehouseMovementProjection(
                    group.Key.sth_evrakno_seri ?? string.Empty,
                    group.Key.sth_evrakno_sira ?? 0,
                    group.Key.sth_normal_iade == 1,
                    group.Key.sth_cikis_depo_no ?? 0,
                    group.Min(movement => movement.sth_nakliyedeposu) ?? 0,
                    group.Min(movement => movement.sth_giris_depo_no) ?? 0,
                    group.Min(movement => movement.sth_nakliyedurumu) ?? 0,
                    group.Max(movement => movement.sth_nakliyedurumu) ?? 0,
                    group.Count(),
                    group.Min(movement => movement.sth_aciklama),
                    group.Max(movement => movement.sth_aciklama),
                    group.Count(movement =>
                        movement.sth_kilitli == true &&
                        movement.sth_belge_no != null &&
                        movement.sth_belge_no.StartsWith("FRM") &&
                        movement.sth_aciklama != null &&
                        movement.sth_aciklama.Length == 36),
                    group.Min(movement => movement.sth_tarih),
                    group.Min(movement => movement.sth_create_date),
                    group.Max(movement => movement.sth_lastup_date)))
                .ToListAsync(cancellationToken);
        }

        async Task<List<CompanyMovementProjection>> QueryCompanyMovementsAsync()
        {
            return await mikroDbContext.STOK_HAREKETLERIs
                .AsNoTracking()
                .TagWith("WarehouseMovementSnapshot:Company")
                .Where(movement =>
                    movement.sth_cikis_depo_no > 0 &&
                    movement.sth_iptal != true &&
                    movement.sth_belge_tarih.HasValue &&
                    movement.sth_belge_tarih.Value >= start &&
                    movement.sth_belge_tarih.Value < endExclusive &&
                    movement.sth_evraktip == 1 &&
                    movement.sth_tip == 1 &&
                    (movement.sth_normal_iade == 0 || movement.sth_normal_iade == 1) &&
                    (movement.sth_normal_iade == 1 ||
                     movement.sth_evrakno_seri == null ||
                     !movement.sth_evrakno_seri.StartsWith("PS")))
                .GroupBy(movement => new
                {
                    movement.sth_evrakno_seri,
                    movement.sth_evrakno_sira,
                    movement.sth_normal_iade,
                    movement.sth_cikis_depo_no
                })
                .Select(group => new CompanyMovementProjection(
                    group.Key.sth_evrakno_seri ?? string.Empty,
                    group.Key.sth_evrakno_sira ?? 0,
                    group.Key.sth_normal_iade == 1,
                    group.Key.sth_cikis_depo_no ?? 0,
                    group.Count(),
                    group.Min(movement => movement.sth_aciklama),
                    group.Max(movement => movement.sth_aciklama),
                    group.Count(movement =>
                        movement.sth_belge_no != null &&
                        movement.sth_belge_no.StartsWith("FRM") &&
                        movement.sth_aciklama != null &&
                        movement.sth_aciklama.Length == 36),
                    group.Count(movement =>
                        movement.sth_fat_uid.HasValue &&
                        movement.sth_fat_uid.Value != Guid.Empty),
                    group.Min(movement => movement.sth_belge_tarih),
                    group.Min(movement => movement.sth_create_date),
                    group.Max(movement => movement.sth_lastup_date)))
                .ToListAsync(cancellationToken);
        }

        var total = Stopwatch.StartNew();
        var attempts = 0;
        var rows = await mikroDbContext.WithIsolationAsync(
            IsolationLevel.ReadCommitted,
            async () =>
            {
                attempts++;
                var stage = Stopwatch.StartNew();
                var warehouse = await QueryAsync();
                var shipmentMs = stage.ElapsedMilliseconds;
                stage.Restart();
                var company = await QueryCompanyMovementsAsync();
                return (WarehouseRows: warehouse, CompanyRows: company,
                    ShipmentMs: shipmentMs, CompanyMs: stage.ElapsedMilliseconds);
            },
            cancellationToken);
        if (total.ElapsedMilliseconds >= 2000)
            logger.LogInformation(
                "Slow warehouse snapshot. Start={Start} End={End} TotalMs={TotalMs} Attempts={Attempts} ShipmentMs={ShipmentMs} CompanyMs={CompanyMs} ShipmentCount={ShipmentCount} CompanyCount={CompanyCount}",
                startDate, endDate, total.ElapsedMilliseconds, attempts, rows.ShipmentMs, rows.CompanyMs,
                rows.WarehouseRows.Count, rows.CompanyRows.Count);

        var warehouseRows = rows.WarehouseRows
            .Where(row => row.DocumentDate.HasValue)
            .Select(row =>
            {
                var isAccepted = row.MinimumTransportState == DeliveredToTargetWarehouseState &&
                                 row.MaximumTransportState == DeliveredToTargetWarehouseState;
                return new WarehouseMovementMikroRow(
                    row.DocumentSerie.Trim(),
                    row.DocumentOrderNo,
                    row.IsReturn,
                    row.SourceWarehouseNo,
                    isAccepted ? row.AcceptedTargetWarehouseNo : row.PendingTargetWarehouseNo,
                    DateOnly.FromDateTime(row.DocumentDate!.Value),
                    row.CreatedAt,
                    row.UpdatedAt,
                    isAccepted,
                    row.LineCount > 0 && row.SentEDespatchLineCount == row.LineCount && ValidUuid(row.FirstUuid, row.LastUuid))
                {
                    HasInconsistentDespatch = row.SentEDespatchLineCount > 0 &&
                        (row.SentEDespatchLineCount != row.LineCount || !ValidUuid(row.FirstUuid, row.LastUuid))
                };
            })
            .ToArray();
        var companyRows = rows.CompanyRows
            .Where(row => row.DocumentDate.HasValue)
            .Select(row => new CompanyMovementMikroRow(
                row.DocumentSerie.Trim(),
                row.DocumentOrderNo,
                row.IsReturn,
                row.SourceWarehouseNo,
                DateOnly.FromDateTime(row.DocumentDate!.Value),
                row.CreatedAt,
                row.UpdatedAt,
                row.IsReturn || row.InvoicedLineCount != row.LineCount,
                row.LineCount > 0 && row.SentEDespatchLineCount == row.LineCount && ValidUuid(row.FirstUuid, row.LastUuid))
            {
                HasInconsistentDespatch = row.SentEDespatchLineCount > 0 &&
                    (row.SentEDespatchLineCount != row.LineCount || !ValidUuid(row.FirstUuid, row.LastUuid))
            })
            .ToArray();

        return new MovementQueryResult(warehouseRows, companyRows);
    }


    private static bool ValidUuid(string? first, string? last) =>
        Guid.TryParseExact(first, "D", out var uuid) && uuid != Guid.Empty &&
        string.Equals(first, last, StringComparison.OrdinalIgnoreCase);

    private sealed record WarehouseMovementProjection(
        string DocumentSerie,
        int DocumentOrderNo,
        bool IsReturn,
        int SourceWarehouseNo,
        int PendingTargetWarehouseNo,
        int AcceptedTargetWarehouseNo,
        byte MinimumTransportState,
        byte MaximumTransportState,
        int LineCount,
        string? FirstUuid,
        string? LastUuid,
        int SentEDespatchLineCount,
        DateTime? DocumentDate,
        DateTime CreatedAt,
        DateTime? UpdatedAt);

    private sealed record CompanyMovementProjection(
        string DocumentSerie,
        int DocumentOrderNo,
        bool IsReturn,
        int SourceWarehouseNo,
        int LineCount,
        string? FirstUuid,
        string? LastUuid,
        int SentEDespatchLineCount,
        int InvoicedLineCount,
        DateTime? DocumentDate,
        DateTime CreatedAt,
        DateTime? UpdatedAt);

    private sealed record MovementQueryResult(
        IReadOnlyCollection<WarehouseMovementMikroRow> WarehouseRows,
        IReadOnlyCollection<CompanyMovementMikroRow> CompanyRows);
}

public sealed record WarehouseMovementMikroSnapshot(
    bool IsAvailable,
    IReadOnlyCollection<WarehouseMovementMikroRow> Rows,
    IReadOnlyCollection<CompanyMovementMikroRow>? CompanyRows = null)
{
    public DateTime ReadAtUtc { get; init; } = DateTime.UtcNow;
    public bool FromCache { get; init; }
    public static WarehouseMovementMikroSnapshot Unavailable { get; } = new(false, []);
}

public sealed record WarehouseMovementMikroRow(
    string DocumentSerie,
    int DocumentOrderNo,
    bool IsReturn,
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    DateOnly DocumentDate,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    bool IsAccepted,
    bool IsEDespatchSent)
{
    public bool HasInconsistentDespatch { get; init; }
}

public sealed record CompanyMovementMikroRow(
    string DocumentSerie,
    int DocumentOrderNo,
    bool IsReturn,
    int SourceWarehouseNo,
    DateOnly DocumentDate,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    bool IsEDespatchRequired,
    bool IsEDespatchSent)
{
    public bool HasInconsistentDespatch { get; init; }
}
