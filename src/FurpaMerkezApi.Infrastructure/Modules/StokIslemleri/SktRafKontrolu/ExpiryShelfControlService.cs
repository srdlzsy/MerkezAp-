using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SktRafKontrolu;

public sealed class ExpiryShelfControlService(
    AuthDbContext authDbContext,
    MikroDbContext mikroDbContext,
    IClock clock) : IExpiryShelfControlService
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
        var query = authDbContext.ExpiryShelfChecks
            .AsNoTracking()
            .AsQueryable();

        if (request.WarehouseNo.HasValue)
        {
            query = query.Where(item => item.WarehouseNo == request.WarehouseNo.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim();
            query = query.Where(item =>
                item.StockCode.Contains(search) ||
                item.StockName.Contains(search) ||
                (item.Barcode != null && item.Barcode.Contains(search)));
        }

        query = query.Where(item => !authDbContext.ExpiryShelfChecks.Any(other =>
            other.WarehouseNo == item.WarehouseNo &&
            other.StockCode == item.StockCode &&
            (other.CheckedAtUtc > item.CheckedAtUtc ||
             (other.CheckedAtUtc == item.CheckedAtUtc && other.CreatedAtUtc > item.CreatedAtUtc))));

        var latestChecks = await query
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .ToListAsync(cancellationToken);

        var today = TurkeyToday();
        var allRows = latestChecks
            .SelectMany(check => check.Batches.Select(batch => ToListItem(check, batch, today)))
            .Where(item => !request.ExpiryFrom.HasValue || item.ExpiryDate >= request.ExpiryFrom.Value)
            .Where(item => !request.ExpiryTo.HasValue || item.ExpiryDate <= request.ExpiryTo.Value)
            .Where(item => string.IsNullOrWhiteSpace(request.Status) ||
                string.Equals(item.Status, request.Status.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.ExpiryDate)
            .ThenBy(item => item.StockName, StringComparer.Create(new System.Globalization.CultureInfo("tr-TR"), true))
            .ToArray();

        var summary = new ExpiryShelfSummaryDto(
            allRows.Count(item => item.Status == "Expired"),
            allRows.Count(item => item.Status == "Critical"),
            allRows.Count(item => item.Status == "Approaching"),
            allRows.Count(item => item.Status == "RecheckDue"),
            allRows.Count(item => item.Status == "Tracked"),
            allRows.Count(item => item.Status == "Safe"));

        return new ExpiryShelfListResponse(allRows.Length, summary, allRows.Take(take).ToArray());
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
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .SingleOrDefaultAsync(item => item.ClientRequestId == request.ClientRequestId.Trim(), cancellationToken);
        if (existing is not null) return ToDto(existing);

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
                .Include(item => item.Batches)
                .Include(item => item.Actions)
                .SingleOrDefaultAsync(item => item.ClientRequestId == request.ClientRequestId.Trim(), cancellationToken);
            if (concurrent is null) throw;
            return ToDto(concurrent);
        }

        return ToDto(check);
    }

    public async Task<ExpiryShelfCheckDto> GetAsync(Guid id, int? allowedWarehouseNo, CancellationToken cancellationToken)
    {
        var query = authDbContext.ExpiryShelfChecks.AsNoTracking()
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
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .Where(item => item.WarehouseNo == warehouseNo && item.StockCode == stockCode)
            .OrderByDescending(item => item.CheckedAtUtc)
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
            .Include(item => item.Batches)
            .Include(item => item.Actions)
            .Where(item => item.Id == request.CheckId);
        if (request.AllowedWarehouseNo.HasValue) query = query.Where(item => item.WarehouseNo == request.AllowedWarehouseNo.Value);
        var check = await query.SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("SKT raf kontrol kaydi bulunamadi.");
        var user = await authDbContext.Users.AsNoTracking()
            .Where(item => item.Id == request.UserId && item.IsActive)
            .Select(item => new { item.FirstName, item.LastName, item.Username })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Aktif kullanici bulunamadi.");
        var name = $"{user.FirstName} {user.LastName}".Trim();
        if (name.Length == 0) name = user.Username;
        check.AddAction(Guid.NewGuid(), request.BatchId, request.Type, request.Quantity, request.Note, request.UserId, name, clock.UtcNow);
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
