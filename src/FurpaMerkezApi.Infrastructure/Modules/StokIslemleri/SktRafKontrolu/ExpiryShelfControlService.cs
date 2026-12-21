using System.Data;
using System.Data.Common;
using System.Text;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SktRafKontrolu;

public sealed class ExpiryShelfControlService(
    AuthDbContext authDbContext,
    MikroDbContext mikroDbContext,
    IClock clock,
    ILogger<ExpiryShelfControlService>? logger = null) : IExpiryShelfControlService
{
    private static readonly TimeZoneInfo TurkeyTimeZone = ResolveTurkeyTimeZone();
    private const int CriticalDays = 3;
    private const int ApproachingDays = 7;
    private const int TrackedDays = 30;
    private const int RecheckAfterDays = 7;

    public Task<ExpiryShelfCapabilitiesDto> GetCapabilitiesAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ExpiryShelfCapabilitiesDto(
            true,
            CriticalDays,
            ApproachingDays,
            TrackedDays,
            RecheckAfterDays,
            Enum.GetNames<ExpiryShelfActionType>()));

    public async Task<ExpiryShelfListResponse> ListAsync(
        ExpiryShelfListRequest request,
        CancellationToken cancellationToken)
    {
        var take = Math.Clamp(request.Take, 1, 500);
        var today = TurkeyToday();
        var rows = BuildListRowsQuery(authDbContext, request, today);

        var summary = await rows.GroupBy(_ => 1).Select(group => new ExpiryShelfSummaryDto(
            group.Count(item => item.Status == "Expired"),
            group.Count(item => item.Status == "Critical"),
            group.Count(item => item.Status == "Approaching"),
            group.Count(item => item.Status == "RecheckDue"),
            group.Count(item => item.Status == "Tracked"),
            group.Count(item => item.Status == "Safe")))
            .SingleOrDefaultAsync(cancellationToken) ?? new ExpiryShelfSummaryDto(0, 0, 0, 0, 0, 0);

        var page = await rows.OrderBy(item => item.Batch.ExpiryDate)
            .ThenBy(item => item.Check.StockName).ThenBy(item => item.Batch.Id)
            .Take(take)
            .Select(item => new
            {
                CheckId = item.Check.Id,
                BatchId = item.Batch.Id,
                item.Check.WarehouseNo,
                item.Check.StockCode,
                item.Check.StockName,
                item.Check.UnitName,
                item.Check.RequiresIntegerQuantity,
                item.Check.Barcode,
                item.Batch.ExpiryDate,
                item.Batch.Quantity,
                item.Status,
                item.Check.CheckedByName,
                item.Check.CheckedAtUtc,
                item.Check.Note,
                LatestAction = authDbContext.ExpiryShelfActions
                    .Where(action => action.ExpiryShelfCheckId == item.Check.Id &&
                        (!action.ExpiryShelfBatchId.HasValue || action.ExpiryShelfBatchId == item.Batch.Id))
                    .OrderByDescending(action => action.PerformedAtUtc)
                    .Select(action => new { action.Type, action.PerformedAtUtc })
                    .FirstOrDefault()
            }).ToListAsync(cancellationToken);
        var items = page.Select(item => new ExpiryShelfListItemDto(
            item.CheckId, item.BatchId, item.WarehouseNo, item.StockCode, item.StockName,
            item.UnitName, item.Barcode, item.ExpiryDate, item.Quantity,
            item.ExpiryDate.DayNumber - today.DayNumber, item.Status, item.CheckedByName,
            item.CheckedAtUtc, item.Note, item.LatestAction?.Type.ToString(), item.LatestAction?.PerformedAtUtc,
            item.RequiresIntegerQuantity)).ToArray();
        var movementEstimates = request.IncludeMovementEstimates && items.Length > 0
            ? await GetMovementEstimatesAsync(request, items, today, cancellationToken)
            : null;
        return new ExpiryShelfListResponse(
            summary.Expired + summary.Critical + summary.Approaching + summary.RecheckDue + summary.Tracked + summary.Safe,
            summary,
            items,
            movementEstimates);
    }

    private async Task<IReadOnlyCollection<ExpiryShelfMovementEstimateDto>> GetMovementEstimatesAsync(
        ExpiryShelfListRequest request,
        IReadOnlyCollection<ExpiryShelfListItemDto> page,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var stockCodes = page.Select(item => item.StockCode).Distinct().ToArray();
        var warehouseNos = page.Select(item => item.WarehouseNo).Distinct().ToArray();
        var selectedKeys = page.Select(item => (item.WarehouseNo, item.StockCode)).ToHashSet();
        var active = await BuildListRowsQuery(authDbContext,
                new ExpiryShelfListRequest(request.WarehouseNo, null, null, null, null, 500), today)
            .Where(item => stockCodes.Contains(item.Check.StockCode) && warehouseNos.Contains(item.Check.WarehouseNo))
            .Select(item => new
            {
                item.Check.Id,
                item.Check.WarehouseNo,
                item.Check.StockCode,
                item.Check.CheckedAtUtc,
                item.Batch.Quantity
            })
            .ToListAsync(cancellationToken);

        var groups = active.GroupBy(item => (item.WarehouseNo, item.StockCode))
            .Where(group => selectedKeys.Contains(group.Key))
            .Select(group => new
            {
                group.Key.WarehouseNo,
                group.Key.StockCode,
                Observed = group.Sum(item => item.Quantity),
                CheckedAtUtc = group.Select(item => item.Id).Distinct().Count() == 1
                    ? (DateTime?)group.First().CheckedAtUtc : null
            }).ToArray();
        var comparable = groups.Where(item => item.CheckedAtUtc.HasValue).ToArray();
        Dictionary<(int WarehouseNo, string StockCode), (decimal Entered, decimal Exited)> movements;
        try
        {
            movements = await ReadMovementTotalsAsync(comparable.Select(item => (
                item.WarehouseNo, item.StockCode, item.CheckedAtUtc!.Value)).ToArray(), today, cancellationToken);
        }
        catch (DbException error)
        {
            logger?.LogWarning(error, "SKT hareket tahmini hesaplanamadi; raf kontrol kayitlari gosteriliyor.");
            return groups.Select(item => new ExpiryShelfMovementEstimateDto(
                item.WarehouseNo, item.StockCode, item.Observed, null, null, null,
                item.CheckedAtUtc, item.CheckedAtUtc.HasValue ? "Unavailable" : "DifferentCheckTimes")).ToArray();
        }

        return groups.Select(item =>
        {
            if (!item.CheckedAtUtc.HasValue)
                return new ExpiryShelfMovementEstimateDto(item.WarehouseNo, item.StockCode, item.Observed,
                    null, null, null, null, "DifferentCheckTimes");
            var movement = movements.GetValueOrDefault((item.WarehouseNo, item.StockCode));
            var balance = item.Observed + movement.Entered - movement.Exited;
            return new ExpiryShelfMovementEstimateDto(item.WarehouseNo, item.StockCode, item.Observed,
                movement.Entered, movement.Exited, Math.Max(0, balance), item.CheckedAtUtc,
                balance < 0 ? "RecheckRequired" : "Ready");
        }).ToArray();
    }

    private async Task<Dictionary<(int WarehouseNo, string StockCode), (decimal Entered, decimal Exited)>> ReadMovementTotalsAsync(
        IReadOnlyCollection<(int WarehouseNo, string StockCode, DateTime CheckedAtUtc)> keys,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<(int WarehouseNo, string StockCode), (decimal Entered, decimal Exited)>();
        if (keys.Count == 0) return result;

        var connection = mikroDbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        var values = new StringBuilder();
        var index = 0;
        foreach (var key in keys)
        {
            if (index > 0) values.Append(',');
            values.Append($"(@w{index}, @s{index}, @t{index})");
            AddParameter(command, $"@w{index}", DbType.Int32, key.WarehouseNo);
            AddParameter(command, $"@s{index}", DbType.String, key.StockCode);
            var localCheckedAt = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(key.CheckedAtUtc, DateTimeKind.Utc), TurkeyTimeZone);
            AddParameter(command, $"@t{index}", DbType.DateTime2, localCheckedAt);
            index++;
        }
        AddParameter(command, "@tomorrow", DbType.DateTime2, today.AddDays(1).ToDateTime(TimeOnly.MinValue));
        command.CommandText = $$"""
            SELECT k.WarehouseNo, k.StockCode,
                   COALESCE(m.Entered, 0), COALESCE(m.Exited, 0)
            FROM (VALUES {{values}}) AS k(WarehouseNo, StockCode, CheckedAtLocal)
            OUTER APPLY (
                SELECT SUM(CASE WHEN signed.Quantity > 0 THEN CAST(signed.Quantity AS decimal(19, 6)) ELSE 0 END) AS Entered,
                       SUM(CASE WHEN signed.Quantity < 0 THEN CAST(-signed.Quantity AS decimal(19, 6)) ELSE 0 END) AS Exited
                FROM dbo.STOK_HAREKETLERI AS movement
                CROSS APPLY (VALUES (CASE
                    WHEN movement.sth_tip = 0 AND movement.sth_giris_depo_no = k.WarehouseNo THEN COALESCE(movement.sth_miktar, 0)
                    WHEN movement.sth_tip = 1 AND movement.sth_cikis_depo_no = k.WarehouseNo THEN -COALESCE(movement.sth_miktar, 0)
                    WHEN movement.sth_tip = 2 AND movement.sth_giris_depo_no = k.WarehouseNo THEN COALESCE(movement.sth_miktar, 0)
                    WHEN movement.sth_tip = 2 AND movement.sth_cikis_depo_no = k.WarehouseNo THEN -COALESCE(movement.sth_miktar, 0)
                    ELSE 0 END)) AS signed(Quantity)
                WHERE movement.sth_stok_kod = k.StockCode
                  AND movement.sth_create_date > k.CheckedAtLocal
                  AND movement.sth_tarih < @tomorrow
                  AND COALESCE(movement.sth_iptal, 0) = 0
                  AND COALESCE(movement.sth_cins, 0) NOT IN (9, 15)
                  AND ((movement.sth_tip = 0 AND movement.sth_giris_depo_no = k.WarehouseNo)
                    OR (movement.sth_tip = 1 AND movement.sth_cikis_depo_no = k.WarehouseNo)
                    OR (movement.sth_tip = 2 AND movement.sth_giris_depo_no <> movement.sth_cikis_depo_no
                        AND (movement.sth_giris_depo_no = k.WarehouseNo OR movement.sth_cikis_depo_no = k.WarehouseNo)))
            ) AS m
            """;
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed) await connection.OpenAsync(cancellationToken);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                result[(reader.GetInt32(0), reader.GetString(1))] = (reader.GetDecimal(2), reader.GetDecimal(3));
        }
        finally
        {
            if (wasClosed) await connection.CloseAsync();
        }
        return result;
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    internal static IQueryable<ExpiryShelfQueryRow> BuildListRowsQuery(
        AuthDbContext db, ExpiryShelfListRequest request, DateOnly today)
    {
        var query = db.ExpiryShelfChecks.AsNoTracking();
        if (request.WarehouseNo.HasValue) query = query.Where(item => item.WarehouseNo == request.WarehouseNo.Value);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim();
            query = query.Where(item => item.StockCode.Contains(search) || item.StockName.Contains(search) ||
                (item.Barcode != null && item.Barcode.Contains(search)));
        }
        var criticalThrough = today.AddDays(CriticalDays);
        var approachingThrough = today.AddDays(ApproachingDays);
        var trackedThrough = today.AddDays(TrackedDays);
        var recheckBeforeUtc = TimeZoneInfo.ConvertTimeToUtc(
            today.AddDays(1 - RecheckAfterDays).ToDateTime(TimeOnly.MinValue), TurkeyTimeZone);
        var rows = query.SelectMany(check => check.Batches.Select(batch => new ExpiryShelfQueryRow
        {
            Check = check,
            Batch = batch,
            Status = batch.ExpiryDate < today ? "Expired"
                : batch.ExpiryDate <= criticalThrough ? "Critical"
                : check.CheckedAtUtc < recheckBeforeUtc ? "RecheckDue"
                : batch.ExpiryDate <= approachingThrough ? "Approaching"
                : batch.ExpiryDate <= trackedThrough ? "Tracked" : "Safe"
        }));
        // Each date is an independent observation. Select the latest before hiding
        // closed rows so that closing a row cannot resurrect an older quantity.
        rows = rows.Where(item => item.Check.Id == db.ExpiryShelfChecks
            .Where(other => other.WarehouseNo == item.Check.WarehouseNo && other.StockCode == item.Check.StockCode &&
                other.Batches.Any(batch => batch.ExpiryDate == item.Batch.ExpiryDate))
            .OrderByDescending(other => other.CheckedAtUtc)
            .ThenByDescending(other => other.CreatedAtUtc)
            .ThenByDescending(other => other.Id)
            .Select(other => other.Id).FirstOrDefault());
        rows = rows.Where(item => !db.ExpiryShelfActions.Any(action =>
            action.ExpiryShelfCheckId == item.Check.Id && action.ExpiryShelfBatchId == item.Batch.Id &&
            (action.Type == ExpiryShelfActionType.TrackingClosed || action.Type == ExpiryShelfActionType.RecordCancelled)));
        if (request.ExpiryFrom.HasValue) rows = rows.Where(item => item.Batch.ExpiryDate >= request.ExpiryFrom.Value);
        if (request.ExpiryTo.HasValue) rows = rows.Where(item => item.Batch.ExpiryDate <= request.ExpiryTo.Value);
        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var status = new[] { "Expired", "Critical", "Approaching", "RecheckDue", "Tracked", "Safe" }
                .FirstOrDefault(item => string.Equals(item, request.Status.Trim(), StringComparison.OrdinalIgnoreCase));
            rows = rows.Where(item => item.Status == (status ?? string.Empty));
        }
        return rows;
    }

    internal sealed class ExpiryShelfQueryRow
    {
        public required ExpiryShelfCheck Check { get; init; }
        public required ExpiryShelfBatch Batch { get; init; }
        public required string Status { get; init; }
    }

    public async Task<IReadOnlyCollection<ExpiryShelfSuggestionDto>> SearchSuggestionsAsync(
        ExpiryShelfSuggestionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo <= 0) throw new ArgumentException("Depo numarasi zorunludur.");
        var take = Math.Clamp(request.Take, 1, 100);
        var search = request.Search?.Trim();

        var stocks = mikroDbContext.STOKLARs.AsNoTracking().Where(item => item.sto_pasif_fl != true);
        if (request.OnlyExpiryFlagged) stocks = stocks.Where(item => item.sto_SKT_fl == true);
        if (!string.IsNullOrWhiteSpace(search))
        {
            stocks = stocks.Where(item =>
                item.sto_kod.Contains(search) ||
                (item.sto_isim ?? string.Empty).Contains(search) ||
                mikroDbContext.BARKOD_TANIMLARIs.Any(barcode =>
                    barcode.bar_stokkodu == item.sto_kod &&
                    barcode.bar_kodu != null &&
                    barcode.bar_kodu.Contains(search)));
        }

        var products = await stocks
            .OrderBy(item => item.sto_isim)
            .Take(take)
            .Select(item => new
            {
                item.sto_kod,
                item.sto_isim,
                item.sto_birim1_ad,
                item.sto_miktarondalikli_fl,
                item.sto_SKT_fl,
                item.sto_RafOmru
            })
            .ToListAsync(cancellationToken);

        var stockCodes = products.Select(item => item.sto_kod).ToArray();
        var barcodes = await mikroDbContext.BARKOD_TANIMLARIs.AsNoTracking()
            .Where(item => item.bar_stokkodu != null && stockCodes.Contains(item.bar_stokkodu) && item.bar_birimpntr == 1)
            .GroupBy(item => item.bar_stokkodu!)
            .Select(group => new { StockCode = group.Key, Barcode = group.Min(item => item.bar_kodu) })
            .ToDictionaryAsync(item => item.StockCode, item => item.Barcode, cancellationToken);

        var lastChecks = await authDbContext.ExpiryShelfChecks.AsNoTracking()
            .Where(item => item.WarehouseNo == request.WarehouseNo && stockCodes.Contains(item.StockCode))
            .GroupBy(item => item.StockCode)
            .Select(group => new { StockCode = group.Key, LastCheckedAtUtc = group.Max(item => item.CheckedAtUtc) })
            .ToDictionaryAsync(item => item.StockCode, item => item.LastCheckedAtUtc, cancellationToken);

        return products.Select(item => new ExpiryShelfSuggestionDto(
            item.sto_kod,
            item.sto_isim?.Trim() ?? item.sto_kod,
            NormalizeUnit(item.sto_birim1_ad),
            item.sto_miktarondalikli_fl != true,
            barcodes.GetValueOrDefault(item.sto_kod),
            item.sto_SKT_fl == true,
            item.sto_RafOmru,
            lastChecks.GetValueOrDefault(item.sto_kod))).ToArray();
    }

    public async Task<ExpiryShelfCheckDto> CreateAsync(
        ExpiryShelfCreateRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo <= 0) throw new ArgumentException("Depo numarasi zorunludur.");
        if (string.IsNullOrWhiteSpace(request.ClientRequestId)) throw new ArgumentException("Istek kimligi zorunludur.");
        if (request.Batches.Count == 0) throw new ArgumentException("En az bir SKT ve miktar satiri girilmelidir.");
        if (request.Batches.Select(item => item.ExpiryDate).Distinct().Count() != request.Batches.Count)
        {
            throw new ArgumentException("Ayni son kullanma tarihi bir kontrolde birden fazla kez girilemez.");
        }

        var existing = await authDbContext.ExpiryShelfChecks.AsNoTracking()
            .AsSplitQuery()
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .SingleOrDefaultAsync(item => item.ClientRequestId == request.ClientRequestId.Trim(), cancellationToken);
        if (existing is not null)
        {
            EnsureReplayMatches(existing, request);
            return ToDto(existing);
        }

        var stockCode = request.StockCode.Trim();
        var product = await mikroDbContext.STOKLARs.AsNoTracking()
            .Where(item => item.sto_kod == stockCode && item.sto_pasif_fl != true)
            .Select(item => new
            {
                item.sto_kod,
                item.sto_isim,
                item.sto_birim1_ad,
                item.sto_miktarondalikli_fl
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Aktif Mikro stok karti bulunamadi.");

        var user = await authDbContext.Users.AsNoTracking()
            .Where(item => item.Id == request.UserId && item.IsActive)
            .Select(item => new { item.FirstName, item.LastName, item.Username })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Aktif kullanici bulunamadi.");

        var checkedByName = $"{user.FirstName} {user.LastName}".Trim();
        if (checkedByName.Length == 0) checkedByName = user.Username;
        var now = clock.UtcNow;
        var check = new ExpiryShelfCheck(
            Guid.NewGuid(),
            request.ClientRequestId,
            request.WarehouseNo,
            product.sto_kod,
            product.sto_isim?.Trim() ?? product.sto_kod,
            NormalizeUnit(product.sto_birim1_ad),
            product.sto_miktarondalikli_fl != true,
            request.Barcode,
            request.Note,
            request.UserId,
            checkedByName,
            now,
            now);

        foreach (var batch in request.Batches.OrderBy(item => item.ExpiryDate))
        {
            check.AddBatch(Guid.NewGuid(), batch.ExpiryDate, batch.Quantity);
        }

        authDbContext.ExpiryShelfChecks.Add(check);
        try
        {
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            authDbContext.ChangeTracker.Clear();
            var concurrent = await authDbContext.ExpiryShelfChecks.AsNoTracking()
                .AsSplitQuery()
                .Include(item => item.Batches)
                .Include(item => item.Actions)
                .SingleOrDefaultAsync(item => item.ClientRequestId == request.ClientRequestId.Trim(), cancellationToken);
            if (concurrent is null) throw;
            EnsureReplayMatches(concurrent, request);
            return ToDto(concurrent);
        }

        return ToDto(check);
    }

    internal static void EnsureReplayMatches(ExpiryShelfCheck existing, ExpiryShelfCreateRequest request)
    {
        var quantities = request.Batches.ToDictionary(input => input.ExpiryDate,
            input => decimal.Round(input.Quantity, 3, MidpointRounding.AwayFromZero));
        if (existing.WarehouseNo != request.WarehouseNo || existing.CheckedByUserId != request.UserId ||
            !string.Equals(existing.StockCode, request.StockCode.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(existing.Barcode, NormalizeOptional(request.Barcode), StringComparison.Ordinal) ||
            !string.Equals(existing.Note, NormalizeOptional(request.Note), StringComparison.Ordinal) ||
            existing.Batches.Count != request.Batches.Count ||
            existing.Batches.Any(batch => !quantities.TryGetValue(batch.ExpiryDate, out var quantity) || quantity != batch.Quantity))
        {
            throw new OperationConflictException(
                OperationConflictErrorCodes.ClientRequestPayloadMismatch,
                "Ayni istek kimligi farkli bir SKT raf kontrol kaydi icin kullanilmis. Kaydi kontrol edip yeni islem icin yeni istek kimligi kullanin.",
                retryable: false);
        }
    }

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public async Task<ExpiryShelfCheckDto> GetAsync(Guid id, int? allowedWarehouseNo, CancellationToken cancellationToken)
    {
        var query = authDbContext.ExpiryShelfChecks.AsNoTracking()
            .AsSplitQuery()
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .Where(item => item.Id == id);
        if (allowedWarehouseNo.HasValue) query = query.Where(item => item.WarehouseNo == allowedWarehouseNo.Value);
        var check = await query.SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("SKT raf kontrol kaydi bulunamadi.");
        return ToDto(check);
    }

    public async Task<IReadOnlyCollection<ExpiryShelfCheckDto>> HistoryAsync(
        int warehouseNo,
        string stockCode,
        int take,
        CancellationToken cancellationToken)
    {
        return (await authDbContext.ExpiryShelfChecks.AsNoTracking()
            .AsSplitQuery()
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .Where(item => item.WarehouseNo == warehouseNo && item.StockCode == stockCode)
            .OrderByDescending(item => item.CheckedAtUtc)
            .ThenByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id)
            .Take(Math.Clamp(take, 1, 50))
            .ToListAsync(cancellationToken))
            .Select(ToDto)
            .ToArray();
    }

    public async Task<ExpiryShelfCheckDto> AddActionAsync(
        ExpiryShelfActionRequest request,
        CancellationToken cancellationToken)
    {
        var query = authDbContext.ExpiryShelfChecks
            .AsSplitQuery()
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .Where(item => item.Id == request.CheckId);
        if (request.AllowedWarehouseNo.HasValue) query = query.Where(item => item.WarehouseNo == request.AllowedWarehouseNo.Value);
        var check = await query.SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("SKT raf kontrol kaydi bulunamadi.");
        if (request.BatchId.HasValue)
        {
            var closing = request.Type is ExpiryShelfActionType.TrackingClosed or ExpiryShelfActionType.RecordCancelled;
            var previousClosure = check.Actions.FirstOrDefault(action => action.ExpiryShelfBatchId == request.BatchId &&
                action.Type is ExpiryShelfActionType.TrackingClosed or ExpiryShelfActionType.RecordCancelled);
            if (closing && previousClosure?.Type == request.Type)
                return ToDto(check);

            var current = await BuildListRowsQuery(authDbContext,
                    new ExpiryShelfListRequest(check.WarehouseNo, null, null, null, null, 1), TurkeyToday())
                .AnyAsync(row => row.Check.Id == check.Id && row.Batch.Id == request.BatchId.Value, cancellationToken);
            if (!current)
                throw new OperationConflictException(OperationConflictErrorCodes.ExpiryShelfBatchChanged,
                    "Bu SKT satiri yeniden kontrol edilmis veya kapatilmis. Listeyi yenileyip guncel satirdan islem yapin.", false);
        }
        var user = await authDbContext.Users.AsNoTracking()
            .Where(item => item.Id == request.UserId && item.IsActive)
            .Select(item => new { item.FirstName, item.LastName, item.Username })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Aktif kullanici bulunamadi.");
        var name = $"{user.FirstName} {user.LastName}".Trim();
        if (name.Length == 0) name = user.Username;
        var action = check.AddAction(Guid.NewGuid(), request.BatchId, request.Type, request.Quantity, request.Note, request.UserId, name, clock.UtcNow);
        authDbContext.ExpiryShelfActions.Add(action);
        await authDbContext.SaveChangesAsync(cancellationToken);
        return ToDto(check);
    }

    private static ExpiryShelfListItemDto ToListItem(ExpiryShelfCheck check, ExpiryShelfBatch batch, DateOnly today)
    {
        var status = ResolveStatus(batch.ExpiryDate, check.CheckedAtUtc, today);
        var latestAction = check.Actions
            .Where(item => !item.ExpiryShelfBatchId.HasValue || item.ExpiryShelfBatchId == batch.Id)
            .OrderByDescending(item => item.PerformedAtUtc)
            .FirstOrDefault();
        return new ExpiryShelfListItemDto(
            check.Id,
            batch.Id,
            check.WarehouseNo,
            check.StockCode,
            check.StockName,
            check.UnitName,
            check.Barcode,
            batch.ExpiryDate,
            batch.Quantity,
            batch.ExpiryDate.DayNumber - today.DayNumber,
            status,
            check.CheckedByName,
            check.CheckedAtUtc,
            check.Note,
            latestAction?.Type.ToString(),
            latestAction?.PerformedAtUtc);
    }

    private ExpiryShelfCheckDto ToDto(ExpiryShelfCheck check)
    {
        var today = TurkeyToday();
        return new ExpiryShelfCheckDto(
            check.Id,
            check.ClientRequestId,
            check.WarehouseNo,
            check.StockCode,
            check.StockName,
            check.UnitName,
            check.RequiresIntegerQuantity,
            check.Barcode,
            check.Note,
            check.CheckedByUserId,
            check.CheckedByName,
            check.CheckedAtUtc,
            check.Batches.OrderBy(item => item.ExpiryDate).Select(item => new ExpiryShelfBatchDto(
                item.Id,
                item.ExpiryDate,
                item.Quantity,
                item.ExpiryDate.DayNumber - today.DayNumber,
                ResolveStatus(item.ExpiryDate, check.CheckedAtUtc, today))).ToArray(),
            check.Actions.OrderByDescending(item => item.PerformedAtUtc).Select(item => new ExpiryShelfActionDto(
                item.Id,
                item.ExpiryShelfBatchId,
                item.Type.ToString(),
                item.Quantity,
                item.Note,
                item.PerformedByName,
                item.PerformedAtUtc)).ToArray());
    }

    private static string ResolveStatus(DateOnly expiryDate, DateTime checkedAtUtc, DateOnly today)
    {
        var days = expiryDate.DayNumber - today.DayNumber;
        var checkedAt = DateTime.SpecifyKind(checkedAtUtc, DateTimeKind.Utc);
        var checkedDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(checkedAt, TurkeyTimeZone));
        if (days < 0) return "Expired";
        if (days <= CriticalDays) return "Critical";
        if (checkedDate.DayNumber <= today.AddDays(-RecheckAfterDays).DayNumber) return "RecheckDue";
        if (days <= ApproachingDays) return "Approaching";
        if (days <= TrackedDays) return "Tracked";
        return "Safe";
    }

    private static string NormalizeUnit(string? unitName) =>
        string.IsNullOrWhiteSpace(unitName) ? "ADET" : unitName.Trim().ToUpperInvariant();

    private DateOnly TurkeyToday()
    {
        var utcNow = DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, TurkeyTimeZone));
    }

    private static TimeZoneInfo ResolveTurkeyTimeZone()
    {
        foreach (var id in new[] { "Turkey Standard Time", "Europe/Istanbul" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
        }

        return TimeZoneInfo.CreateCustomTimeZone("TRT", TimeSpan.FromHours(3), "TRT", "TRT");
    }
}
