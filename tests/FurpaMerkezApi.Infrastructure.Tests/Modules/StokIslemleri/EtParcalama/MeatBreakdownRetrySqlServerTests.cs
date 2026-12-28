using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.EtParcalama;

public sealed class MeatBreakdownRetrySqlServerTests
{
    [SqlServerFact]
    public async Task Create_ReplaysOriginalFinancialPlanAfterPricesAndTemplatesChange_WithoutAnotherVirman()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var mikro = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await mikro.Database.EnsureCreatedAsync();
        await using var auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        foreach (var code in new[] { "SOURCE", "MEAT", "BONE" })
            mikro.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = code, sto_isim = code, sto_birim1_ad = "KG" });
        mikro.STOK_HAREKETLERIs.Add(new STOK_HAREKETLERI {
            sth_Guid = Guid.NewGuid(), sth_stok_kod = "SOURCE", sth_tip = 0, sth_evraktip = 3,
            sth_normal_iade = 0, sth_miktar = 100, sth_tutar = 1000, sth_iskonto1 = 100,
            sth_tarih = DateTime.Today, sth_create_date = DateTime.Today, sth_giris_depo_no = 120
        });
        var meatPrice = new STOK_SATIS_FIYAT_LISTELERI {
            sfiyat_Guid = Guid.NewGuid(), sfiyat_stokkod = "MEAT", sfiyat_deposirano = 120,
            sfiyat_birim_pntr = 1, sfiyat_listesirano = 1, sfiyat_odemeplan = 0, sfiyat_fiyati = 20,
            sfiyat_create_date = DateTime.Today
        };
        var bonePrice = new STOK_SATIS_FIYAT_LISTELERI {
            sfiyat_Guid = Guid.NewGuid(), sfiyat_stokkod = "BONE", sfiyat_deposirano = 0,
            sfiyat_birim_pntr = 1, sfiyat_listesirano = 1, sfiyat_odemeplan = 0, sfiyat_fiyati = 2,
            sfiyat_create_date = DateTime.Today
        };
        mikro.STOK_SATIS_FIYAT_LISTELERIs.AddRange(meatPrice, bonePrice);
        await mikro.SaveChangesAsync();
        mikro.ChangeTracker.Clear();
        var virman = new VirmanWriteService(mikro,
            Options.Create(new MikroWriteOptions(database.ConnectionString, "Test", "0032")),
            new TestOptionsMonitor<MikroWriteRoutingOptions>(new MikroWriteRoutingOptions()),
            new TestOptionsMonitor<MikroWriteBatchingOptions>(new MikroWriteBatchingOptions()), null!,
            new MobileOfflineSyncService(auth, new TestClock()), NullLogger<VirmanWriteService>.Instance);
        var service = new MeatBreakdownService(auth, mikro, virman);
        var request = new CreateMeatBreakdownRequest(120, null, null, "TEST", null, "SOURCE", 100, null,
            [new("MEAT", 70, MeatBreakdownConstants.CategoryMainMeat),
             new("BONE", 25, MeatBreakdownConstants.CategoryByProduct)], Guid.NewGuid(), Guid.NewGuid());

        var first = await service.CreateAsync(request, default);
        Assert.Equal(900, first.SourceTotalCost);
        Assert.Equal(900, first.Lines.Sum(line => line.AllocatedTotalCost));
        Assert.Equal(70, first.MainMeatOutputKg);
        Assert.Equal(25, first.ByProductOutputKg);
        Assert.Equal(3, await mikro.STOK_HAREKETLERIs.CountAsync(row => row.sth_evraktip == 6));
        var saved = MobileOfflineSyncService.DeserializeRequest<CreateVirmanRequest>(
            (await auth.MobileOfflineSyncRequests.SingleAsync()).RequestPayload!);
        Assert.NotNull(saved.CalculationContext);
        var rows = await mikro.STOK_HAREKETLERIs.Where(row => row.sth_evraktip == 6).ToArrayAsync();
        Assert.Equal(MeatBreakdownConstants.CategoryMainMeat, rows.Single(row => row.sth_stok_kod == "MEAT").sth_HareketGrupKodu1);
        Assert.Equal(MeatBreakdownConstants.CategoryByProduct, rows.Single(row => row.sth_stok_kod == "BONE").sth_HareketGrupKodu1);

        await mikro.STOK_SATIS_FIYAT_LISTELERIs.ExecuteUpdateAsync(update => update.SetProperty(row => row.sfiyat_fiyati, 999d));
        await mikro.STOK_HAREKETLERIs.Where(row => row.sth_evraktip == 3)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.sth_tutar, 5000d));
        await service.SaveTemplateAsync(new(null, "Changed", "SOURCE", 88, 100, true, null,
            [new("MEAT", MeatBreakdownConstants.CategoryByProduct, null, 10),
             new("BONE", MeatBreakdownConstants.CategoryMainMeat, null, 20)]), "test", default);
        mikro.ChangeTracker.Clear();

        var replay = await service.CreateAsync(request, default);
        AssertOriginal(first, replay);
        // The same intent under another request ID must join the original financial plan.
        var aliasRequest = request with { ClientRequestId = Guid.NewGuid() };
        var alias = await service.CreateAsync(aliasRequest with { Description = null }, default);
        AssertOriginal(first, alias);
        AssertOriginal(first, await service.CreateAsync(aliasRequest, default));
        Assert.Equal(2, await auth.MobileOfflineSyncRequests.CountAsync());
        Assert.Equal(3, await mikro.STOK_HAREKETLERIs.CountAsync(row => row.sth_evraktip == 6));

        var conflict = await Assert.ThrowsAsync<OperationConflictException>(() => service.CreateAsync(
            request with { OutputLines = [new("MEAT", 69), new("BONE", 25)] }, default));
        Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, conflict.ErrorCode);
        var overrideConflict = await Assert.ThrowsAsync<OperationConflictException>(() => service.CreateAsync(
            request with { SourceUnitCostOverride = 10 }, default));
        Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, overrideConflict.ErrorCode);
        var detail = await service.GetDetailAsync(120, first.DocumentSerie, first.DocumentOrderNo, default);
        Assert.Equal(70, detail.MainMeatOutputKg);
        Assert.Equal(25, detail.ByProductOutputKg);

        await service.SaveTemplateAsync(new(null, "Stricter", "SOURCE", 99, 100, true, null,
            [new("MEAT", MeatBreakdownConstants.CategoryByProduct, null, 10)]), "test", default);
        AssertOriginal(first, await service.CreateAsync(request, default));

        // A changed Mikro amount must not be treated as a verified completed request.
        await mikro.STOK_HAREKETLERIs.Where(row => row.sth_evraktip == 6 && row.sth_stok_kod == "MEAT")
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.sth_tutar, 1d));
        var mismatch = await Assert.ThrowsAsync<OperationConflictException>(() => service.CreateAsync(request, default));
        Assert.Equal(OperationConflictErrorCodes.MikroDocumentContentMismatch, mismatch.ErrorCode);
        Assert.Equal(3, await mikro.STOK_HAREKETLERIs.CountAsync(row => row.sth_evraktip == 6));

        var legacyId = Guid.NewGuid();
        var legacyRequest = new CreateVirmanRequest(120, DateTime.Today, DateTime.Today, "LEGACY", "Legacy",
            [new("SOURCE", 1, 100, ProjectCode: MeatBreakdownConstants.ProjectCodeMarker, Amount: 900),
             new("MEAT", 0, 70, ProjectCode: MeatBreakdownConstants.ProjectCodeMarker, Amount: 880),
             new("BONE", 0, 25, ProjectCode: MeatBreakdownConstants.ProjectCodeMarker, Amount: 20)],
            legacyId, request.RequestedByUserId);
        var legacyDocument = await virman.ExecuteAsync(legacyRequest, default);
        var legacyInput = request with {
            ClientRequestId = legacyId, MovementDate = DateTime.Today, DocumentDate = DateTime.Today,
            DocumentNo = "LEGACY", Description = "Legacy", SourceUnitCostOverride = 9
        };
        var legacyReplay = await service.CreateAsync(legacyInput, default);
        Assert.Equal(legacyDocument.DocumentOrderNo, legacyReplay.DocumentOrderNo);
        Assert.Equal(900, legacyReplay.SourceTotalCost);
        Assert.Equal(new[] { 880m, 20m }, legacyReplay.Lines.Select(line => line.AllocatedTotalCost));
        Assert.Equal(6, await mikro.STOK_HAREKETLERIs.CountAsync(row => row.sth_evraktip == 6));
        var missingPlan = await Assert.ThrowsAsync<OperationConflictException>(() => service.CreateAsync(
            legacyInput with { OutputLines = [new("MEAT", 70, SalesUnitPriceOverride: 20), new("BONE", 25)] }, default));
        Assert.Equal("MEAT_BREAKDOWN_PREPARED_PLAN_MISSING", missingPlan.ErrorCode);
        Assert.Equal(6, await mikro.STOK_HAREKETLERIs.CountAsync(row => row.sth_evraktip == 6));
    }

    private static void AssertOriginal(MeatBreakdownDocumentDetailDto expected, MeatBreakdownDocumentDetailDto actual)
    {
        Assert.Equal(expected.DocumentOrderNo, actual.DocumentOrderNo);
        Assert.Equal(expected.DocumentSerie, actual.DocumentSerie);
        Assert.Equal(expected.SourceUnitCost, actual.SourceUnitCost);
        Assert.Equal(expected.SourceTotalCost, actual.SourceTotalCost);
        Assert.Equal(expected.Lines.Select(line => (line.AllocatedUnitCost, line.AllocatedTotalCost, line.LineCategory)),
            actual.Lines.Select(line => (line.AllocatedUnitCost, line.AllocatedTotalCost, line.LineCategory)));
    }

    private sealed class TestClock : IClock { public DateTime UtcNow => DateTime.UtcNow; }
    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
