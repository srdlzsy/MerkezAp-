using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Common;

public sealed class InventoryCountListQueryExecutor(MikroDbContext mikroDbContext)
{
    internal async Task<IReadOnlyCollection<InventoryCountListItemDto>> ExecuteAsync(
        InventoryCountListRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;

        if (endDate < startDate)
        {
            throw new ArgumentException("End date can not be earlier than start date.");
        }

        var endDateExclusive = endDate.AddDays(1);

        var query = BuildQuery(request, startDate, endDateExclusive);

        return await query.ToListAsync(cancellationToken);
    }

    internal IQueryable<InventoryCountListItemDto> BuildQuery(
        InventoryCountListRequest request,
        DateTime startDate,
        DateTime endDateExclusive)
    {
        var results = mikroDbContext.SAYIM_SONUCLARIs
            .AsNoTracking()
            .TagWith("FurpaApi.InventoryCountList")
            .Where(result =>
                result.sym_tarihi.HasValue &&
                result.sym_tarihi.Value >= startDate &&
                result.sym_tarihi.Value < endDateExclusive);

        if (request.WarehouseNo.HasValue)
        {
            var warehouseNo = request.WarehouseNo.Value;
            results = results.Where(result => result.sym_depono == warehouseNo);
        }

        return
            from result in results
            join warehouse in mikroDbContext.DEPOLARs.AsNoTracking()
                on result.sym_depono equals warehouse.dep_no into warehouseGroup
            from warehouse in warehouseGroup.DefaultIfEmpty()
            group result
            by new
            {
                result.sym_tarihi,
                result.sym_evrakno,
                result.sym_depono,
                WarehouseName = warehouse.dep_adi
            }
            into grouped
            orderby grouped.Key.sym_tarihi, grouped.Key.sym_evrakno
            select new InventoryCountListItemDto(
                grouped.Key.sym_tarihi,
                grouped.Min(item => item.sym_create_date),
                grouped.Key.sym_evrakno ?? 0,
                grouped.Key.sym_depono ?? request.WarehouseNo ?? 0,
                grouped.Key.WarehouseName ?? string.Empty,
                grouped
                    .Where(item => item.sym_parti_kodu != null && item.sym_parti_kodu != string.Empty)
                    .Min(item => item.sym_parti_kodu) ?? string.Empty,
                grouped.Count(),
                grouped.Sum(item => item.sym_miktar1 ?? 0d));
    }
}
