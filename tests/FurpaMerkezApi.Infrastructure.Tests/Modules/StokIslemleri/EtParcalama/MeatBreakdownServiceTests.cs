using FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.EtParcalama;

public sealed class MeatBreakdownServiceTests
{
    [Fact]
    public async Task Preview_UsesSelectedWarehousePrimaryUnitCashRetailPriceWithGlobalFallback()
    {
        await using var fixture = new Fixture();
        fixture.Stock("SOURCE"); fixture.Stock("CUT"); fixture.Stock("OTHER");
        fixture.Price("CUT", 0, 80, -10);
        fixture.Price("CUT", 120, 100, -20);
        fixture.Price("CUT", 121, 999, 10);
        fixture.Price("CUT", 120, 1000, 10, unit: 2);
        fixture.Price("CUT", 120, 2000, 10, plan: 1);
        fixture.Price("CUT", 120, 3000, 10, list: 3);
        fixture.Price("CUT", 120, 4000, 10, cancelled: true);
        fixture.Price("OTHER", 0, 20, -10);
        fixture.Price("OTHER", 121, 888, 10);
        await fixture.Mikro.SaveChangesAsync();
        var preview = await fixture.Service.PreviewAsync(new(120, "SOURCE", 100, 10,
            [new("CUT", 50), new("OTHER", 50)]), default);
        Assert.Equal(100, preview.Lines.Single(line => line.OutputStockCode == "CUT").SalesUnitPrice);
        Assert.Equal(20, preview.Lines.Single(line => line.OutputStockCode == "OTHER").SalesUnitPrice);
        Assert.Equal(1000, preview.SourceTotalCost);
        Assert.Equal(1000, preview.Lines.Sum(line => line.AllocatedTotalCost));
    }

    [Fact]
    public async Task Preview_LastPurchaseCostDeductsAllSixDiscountsAndIgnoresCancelledAndReturnMovements()
    {
        await using var fixture = new Fixture();
        fixture.Stock("SOURCE"); fixture.Stock("CUT");
        fixture.Mikro.STOK_HAREKETLERIs.AddRange(
            new STOK_HAREKETLERI {
                sth_Guid = Guid.NewGuid(), sth_stok_kod = "SOURCE", sth_tarih = DateTime.Today,
                sth_create_date = DateTime.Today, sth_evraktip = 3, sth_tip = 0, sth_normal_iade = 0,
                sth_miktar = 10, sth_tutar = 1000, sth_iskonto1 = 10, sth_iskonto2 = 20,
                sth_iskonto3 = 30, sth_iskonto4 = 40, sth_iskonto5 = 50, sth_iskonto6 = 60
            },
            new STOK_HAREKETLERI {
                sth_Guid = Guid.NewGuid(), sth_stok_kod = "SOURCE", sth_tarih = DateTime.Today,
                sth_create_date = DateTime.Today.AddHours(1), sth_evraktip = 3, sth_tip = 0,
                sth_normal_iade = 1, sth_miktar = 10, sth_tutar = 9999
            },
            new STOK_HAREKETLERI {
                sth_Guid = Guid.NewGuid(), sth_stok_kod = "SOURCE", sth_tarih = DateTime.Today,
                sth_create_date = DateTime.Today.AddHours(2), sth_evraktip = 3, sth_tip = 0,
                sth_iptal = true, sth_miktar = 10, sth_tutar = 9999
            });
        await fixture.Mikro.SaveChangesAsync();
        var preview = await fixture.Service.PreviewAsync(new(120, "SOURCE", 10, null, [new("CUT", 10)]), default);
        Assert.Equal(79, preview.SourceUnitCost);
        Assert.Equal(790, preview.SourceTotalCost);
        Assert.Equal(MeatBreakdownConstants.CostSourceLastPurchase, preview.CostSource);
    }

    [Fact]
    public async Task ReportAndDetail_PreserveStoredCategoriesAfterTemplateChanges()
    {
        await using var fixture = new Fixture();
        fixture.Stock("SOURCE"); fixture.Stock("BONE", "KEMIK KG"); fixture.Stock("MEAT", "MEAT KG");
        fixture.Movement(0, "SOURCE", 1, 100, 1000, null);
        fixture.Movement(1, "BONE", 0, 80, 800, MeatBreakdownConstants.CategoryMainMeat);
        fixture.Movement(2, "MEAT", 0, 15, 200, MeatBreakdownConstants.CategoryByProduct);
        await fixture.Mikro.SaveChangesAsync();
        await fixture.Service.SaveTemplateAsync(new(null, "Changed", "SOURCE", 88, 100, true, null,
            [new("BONE", MeatBreakdownConstants.CategoryByProduct, null, 10),
             new("MEAT", MeatBreakdownConstants.CategoryMainMeat, null, 20)]), "test", default);
        var detail = await fixture.Service.GetDetailAsync(120, "F120", 1, default);
        var report = await fixture.Service.GetReportAsync(new(120, DateTime.Today, DateTime.Today), default);
        Assert.Equal(80, detail.MainMeatOutputKg);
        Assert.Equal(15, detail.ByProductOutputKg);
        Assert.Equal(80, Assert.Single(report.Items).MainMeatYieldPercent);
        Assert.Equal(MeatBreakdownConstants.CategoryMainMeat, detail.Lines.Single(line => line.OutputStockCode == "BONE").LineCategory);
    }

    [Fact]
    public async Task Detail_LegacyMovementWithoutCategoryRetainsItsExistingFallback()
    {
        await using var fixture = new Fixture();
        fixture.Stock("SOURCE"); fixture.Stock("BONE", "KEMIK KG");
        fixture.Movement(0, "SOURCE", 1, 100, 1000, null);
        fixture.Movement(1, "BONE", 0, 90, 1000, null);
        await fixture.Mikro.SaveChangesAsync();
        var detail = await fixture.Service.GetDetailAsync(120, "F120", 1, default);
        Assert.Equal(90, detail.ByProductOutputKg);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public AuthDbContext Auth { get; } = new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public MikroDbContext Mikro { get; } = new(new DbContextOptionsBuilder<MikroDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public MeatBreakdownService Service => new(Auth, Mikro, null!);

        public void Stock(string code, string? name = null) => Mikro.STOKLARs.Add(new STOKLAR {
            sto_Guid = Guid.NewGuid(), sto_kod = code, sto_isim = name ?? code, sto_birim1_ad = "KG"
        });
        public void Price(string code, int warehouse, double price, int minutes, byte unit = 1, int plan = 0, int list = 1, bool cancelled = false) =>
            Mikro.STOK_SATIS_FIYAT_LISTELERIs.Add(new STOK_SATIS_FIYAT_LISTELERI {
                sfiyat_Guid = Guid.NewGuid(), sfiyat_stokkod = code, sfiyat_deposirano = warehouse,
                sfiyat_listesirano = list, sfiyat_odemeplan = plan, sfiyat_birim_pntr = unit, sfiyat_fiyati = price,
                sfiyat_create_date = DateTime.Today.AddMinutes(minutes), sfiyat_iptal = cancelled
            });
        public void Movement(int row, string code, byte type, double qty, double amount, string? category) =>
            Mikro.STOK_HAREKETLERIs.Add(new STOK_HAREKETLERI {
                sth_Guid = Guid.NewGuid(), sth_evraktip = 6, sth_cins = 3, sth_normal_iade = 0,
                sth_evrakno_seri = "F120", sth_evrakno_sira = 1, sth_satirno = row, sth_tip = type,
                sth_stok_kod = code, sth_miktar = qty, sth_tutar = amount, sth_cikis_depo_no = 120, sth_giris_depo_no = 120,
                sth_tarih = DateTime.Today, sth_proje_kodu = MeatBreakdownConstants.ProjectCodeMarker, sth_HareketGrupKodu1 = category
            });
        public async ValueTask DisposeAsync() { await Mikro.DisposeAsync(); await Auth.DisposeAsync(); }
    }
}
