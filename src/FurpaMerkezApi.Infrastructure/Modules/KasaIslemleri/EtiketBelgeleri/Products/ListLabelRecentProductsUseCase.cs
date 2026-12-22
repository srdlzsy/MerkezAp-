using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri.Products;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri.Products;

public sealed class ListLabelRecentProductsUseCase(
    MikroDbContext dbContext,
    LabelProductQueryExecutor productQueryExecutor) : IListLabelRecentProductsUseCase
{
    public async Task<IReadOnlyCollection<LabelDocumentProductDto>> ExecuteAsync(
        LabelRecentProductRequest request,
        CancellationToken cancellationToken)
    {
        if (request.WarehouseNo <= 0)
            throw new ArgumentException("Depo numarasi sifirdan buyuk olmalidir.", nameof(request));
        if (request.Take is < 1 or > LabelRecentProductRequest.MaximumTake)
            throw new ArgumentException("Urun sayisi 1 ile 1000 arasinda olmalidir.", nameof(request));

        var codes = await BuildProductCodesQuery(dbContext, request).ToArrayAsync(cancellationToken);
        if (codes.Length == 0) return [];

        var products = await productQueryExecutor.ExecuteAsync(
            request.WarehouseNo, codes, 0, cancellationToken);
        return codes.Select(code => products[code]).ToArray();
    }

    internal static IQueryable<string> BuildProductCodesQuery(
        MikroDbContext dbContext,
        LabelRecentProductRequest request)
    {
        // A transfer is received only after acceptance moves it out of the transit warehouse.
        var receipts =
            from movement in dbContext.STOK_HAREKETLERIs.AsNoTracking()
            where movement.sth_giris_depo_no == request.WarehouseNo &&
                  movement.sth_iptal != true && movement.sth_normal_iade == 0 &&
                  movement.sth_miktar > 0 &&
                  // Explicit receipt types let SQL Server use the narrow filtered label index.
                  (movement.sth_tip == 0 || movement.sth_tip == 2) &&
                  (movement.sth_evraktip == 3 || movement.sth_evraktip == 13 || movement.sth_evraktip == 17) &&
                  ((movement.sth_tip == 0 && movement.sth_cari_cinsi == 0 &&
                    (movement.sth_cins == 0 || movement.sth_cins == 16) &&
                    (movement.sth_evraktip == 3 || movement.sth_evraktip == 13)) ||
                   (movement.sth_tip == 2 && movement.sth_cins == 6 &&
                    movement.sth_evraktip == 17 && movement.sth_nakliyedurumu == 1 &&
                    movement.sth_FormulMiktar > 0))
            join stock in dbContext.STOKLARs.AsNoTracking()
                on movement.sth_stok_kod equals stock.sto_kod
            where stock.sto_iptal != true
            select new
            {
                StockCode = stock.sto_kod,
                ReceivedAt = movement.sth_tip == 2
                    ? movement.sth_lastup_date ?? movement.sth_create_date
                    : movement.sth_create_date
            };

        return receipts.GroupBy(item => item.StockCode)
            .Select(group => new { StockCode = group.Key, ReceivedAt = group.Max(item => item.ReceivedAt) })
            .OrderByDescending(item => item.ReceivedAt)
            .ThenBy(item => item.StockCode)
            .Take(request.Take)
            .Select(item => item.StockCode);
    }
}
