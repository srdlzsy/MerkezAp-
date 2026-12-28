using FurpaMerkezApi.Application.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Infrastructure.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.DuzeltmeIslemleri.MikroEvrakDuzenleme;

public sealed class MikroPriceChangeSqlServerTests
{
    private sealed class Routing : IOptionsMonitor<MikroWriteRoutingOptions>
    {
        public MikroWriteRoutingOptions CurrentValue { get; } = new();
        public MikroWriteRoutingOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<MikroWriteRoutingOptions, string?> listener) => null;
    }

    [SqlServerFact]
    public async Task PriceDocument_IsAtomic_PreservesOldValues_AndRejectsStaleChanges()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
        var service = new MikroDocumentEditingService(db, db, new Routing(), null!);
        db.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = "006600", sto_isim = "Test", sto_birim1_ad = "ADET" });
        db.DEPOLARs.AddRange(new DEPOLAR { dep_Guid = Guid.NewGuid(), dep_no = 1, dep_adi = "A" },
            new DEPOLAR { dep_Guid = Guid.NewGuid(), dep_no = 101, dep_adi = "B" });
        db.STOK_SATIS_FIYAT_LISTE_TANIMLARIs.Add(new STOK_SATIS_FIYAT_LISTE_TANIMLARI {
            sfl_Guid = Guid.NewGuid(), sfl_sirano = 3, sfl_aciklama = "Online" });
        await db.SaveChangesAsync();
        var request = new PriceChangeRequest([new("006600", 435m)], [0, 1], 3);
        Task<PriceChangeResult> Preview(PriceChangeRequest input) => service.ChangePricesAsync(input, 1, true, default);
        Task<PriceChangeResult> Save(PriceChangeRequest input, PriceChangeResult preview) =>
            service.ChangePricesAsync(input with { PreviewVersion = preview.PreviewVersion }, 1, false, default);

        var preview = await Preview(request);
        Assert.Equal(2, preview.ChangedCount);
        Assert.Empty(await db.STOK_FIYAT_DEGISIKLIKLERIs.ToArrayAsync());
        var result = await Save(request, preview);
        Assert.Equal("ONL", result.Serie);
        Assert.Equal(1, result.OrderNo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(request, preview));
        var same = await Save(request, await Preview(request));
        Assert.Equal(0, same.ChangedCount);
        Assert.Null(same.OrderNo);
        Assert.Equal(2, await db.STOK_FIYAT_DEGISIKLIKLERIs.CountAsync());

        var next = request with { Products = [new("006600", 450m)], WarehouseNos = [1, 101] };
        var changed = await Preview(next);
        Assert.All(changed.Items, l => Assert.Equal(435d, l.PreviousPrice));
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.STOK_FIYAT_DEGISIKLIKLERI ADD CONSTRAINT TestFail CHECK (fid_yenifiy_tutar <> 450)");
        await Assert.ThrowsAsync<DbUpdateException>(() => Save(next, changed));
        Assert.Equal(2, await db.STOK_FIYAT_DEGISIKLIKLERIs.CountAsync());
        Assert.All(await db.STOK_SATIS_FIYAT_LISTELERIs.AsNoTracking().ToListAsync(), l => Assert.Equal(435d, l.sfiyat_fiyati));
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.STOK_FIYAT_DEGISIKLIKLERI DROP CONSTRAINT TestFail");
        var second = await Save(next, changed);
        Assert.Equal(2, second.OrderNo);
        var history = await service.GetPriceHistoryAsync("006600", null, 3, 150, default);
        Assert.Equal(4, history.Length);
        Assert.All(history.Where(x => x.OrderNo == 2), x =>
        {
            Assert.True(x.Applied);
            Assert.Equal(435d, x.OldPrice);
            Assert.Equal(450d, x.NewPrice);
        });
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.STOK_SATIS_FIYAT_LISTELERI SET sfiyat_kilitli = 1 WHERE sfiyat_deposirano = 101");
        var blocked = await Preview(next);
        Assert.NotNull(blocked.Items.Single(x => x.SalesPrice.WarehouseNo == 101).BlockedReason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(next, blocked));
        await Assert.ThrowsAsync<ArgumentException>(() => Preview(next with { Products = [new("006600", 1), new("006600", 5)] }));
        await Assert.ThrowsAsync<ArgumentException>(() => Preview(next with { WarehouseNos = [101, 101] }));

        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE dbo.STOK_SATIS_FIYAT_LISTELERI ADD
                sfiyat_VarBaglantiUId1 uniqueidentifier NULL, sfiyat_VarBaglantiUId2 uniqueidentifier NULL,
                sfiyat_VarBaglantiUId3 uniqueidentifier NULL, sfiyat_VarBaglantiUId4 uniqueidentifier NULL,
                sfiyat_VarBaglantiUId5 uniqueidentifier NULL;
            """);
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.STOK_SATIS_FIYAT_LISTELERI SET sfiyat_VarBaglantiUId5 = NEWID() WHERE sfiyat_deposirano = 1");
        var variant = await Preview(request);
        Assert.Contains("Varyant", variant.Items.Single(l => l.SalesPrice.WarehouseNo == 1).BlockedReason);
        var current = (await service.GetStockSalesPricesAsync("006600", 1, default)).Single();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DeleteStockSalesPriceAsync(new("006600", 1, 3, 0, 1, 1, current.PriceGuid, current.LastUpdatedAt), default));
        Assert.Single((await service.GetPriceOptionsAsync(1, default)).Warehouses);

        db.ChangeTracker.Clear();
        db.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = "000002", sto_isim = "Test 2", sto_birim1_ad = "ADET" });
        await db.SaveChangesAsync();
        var mixed = request with { Products = [new("006600", 435m), new("000002", 9.95m)], WarehouseNos = [0] };
        var mixedPreview = await Preview(mixed);
        Assert.Equal(1, mixedPreview.ChangedCount);
        var third = await Save(mixed, mixedPreview);
        Assert.Equal(3, third.OrderNo);
        Assert.Single(await db.STOK_FIYAT_DEGISIKLIKLERIs.Where(x => x.fid_evrak_sira_no == 3).ToListAsync());
        var price = third.Items.Single(x => x.Changed).SalesPrice;
        var delete = new DeleteStockSalesPriceRequest("000002", 0, 3, 0, 1, 1, price.PriceGuid,
            (await service.GetStockSalesPricesAsync("000002", 0, default)).Single().LastUpdatedAt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteStockSalesPriceAsync(
            delete with { ExpectedGuid = Guid.NewGuid() }, default));
        await service.DeleteStockSalesPriceAsync(delete, default);
        Assert.Empty(await service.GetStockSalesPricesAsync("000002", 0, default));
        Assert.NotNull((await Preview(mixed)).Items.Single(x => x.SalesPrice.StockCode == "000002").BlockedReason);
    }
}
