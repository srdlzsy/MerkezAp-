using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabulFarklari;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabulFarklari;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Data.SqlClient;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.MalKabulIslemleri.MalKabuller;

public sealed class WarehouseReceivingDifferenceReturnSqlServerTests
{
    [SqlServerFact]
    public async Task Acceptance_CreatesSingleLinkedReturnAndWarehouse50Order_AndRetryDoesNotDuplicate()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var blocker = new SqlConnection(database.ConnectionString);
        var observer = new ReleaseReaderOnRollback(blocker);
        await using var mikro = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).AddInterceptors(observer, new MikroStockMovementLockMonitor()).Options);
        await mikro.Database.EnsureCreatedAsync();
        await using var auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var uuid = Guid.NewGuid().ToString();
        var rows = Enumerable.Range(0, 3).Select(index => new STOK_HAREKETLERI {
            sth_Guid = Guid.NewGuid(), sth_evraktip = 17, sth_tip = 2, sth_cins = 6, sth_normal_iade = 0,
            sth_evrakno_seri = "F50", sth_evrakno_sira = 123, sth_satirno = index,
            sth_cikis_depo_no = 50, sth_giris_depo_no = 60, sth_nakliyedeposu = 120,
            sth_nakliyedurumu = 0, sth_miktar = 10, sth_tutar = 50, sth_birim_pntr = 1,
            sth_stok_kod = "000219", sth_parti_kodu = $"LOT{index}", sth_lot_no = index,
            sth_kilitli = true, sth_belge_no = "FRM2026000000001", sth_aciklama = uuid,
            sth_tarih = DateTime.Today, sth_belge_tarih = DateTime.Today
        }).ToArray();
        mikro.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = "000219", sto_isim = "Test", sto_birim1_ad = "ADET" });
        mikro.STOK_HAREKETLERIs.AddRange(rows);
        await mikro.SaveChangesAsync();
        mikro.ChangeTracker.Clear();

        var write = Options.Create(new MikroWriteOptions(database.ConnectionString, "Test", "0032"));
        var routing = new Monitor<MikroWriteRoutingOptions>(new());
        var batching = new Monitor<MikroWriteBatchingOptions>(new()
        {
            StockMovementWriteCoordinationEnabled = true,
            ReceivingFirstWriteTimeoutSeconds = 3
        });
        var automation = Options.Create(new AxataSynchronizationOptions {
            WarehouseOrderAutomation = new() { Enabled = true, WarehouseNos = [50], CreateForWarehouseReturns = true }
        });
        var returns = new CreateWarehouseReturnUseCase(mikro, write, automation, routing, batching, null!,
            new MobileOfflineSyncService(auth, new Clock()), NullLogger<CreateWarehouseReturnUseCase>.Instance);
        var settlement = new WarehouseReceivingDifferenceReturnService(auth, mikro, returns,
            NullLogger<WarehouseReceivingDifferenceReturnService>.Instance, automation);
        var accept = new AcceptWarehouseReceivingUseCase(auth, mikro, write, routing, null!,
            NullLogger<AcceptWarehouseReceivingUseCase>.Instance, batching, settlement);
        var request = new AcceptWarehouseReceivingRequest(120, "F50", 123, true,
            [new(rows[0].sth_Guid, 8), new(rows[1].sth_Guid, 0), new(rows[2].sth_Guid, 10)], true, Guid.NewGuid());

        await blocker.OpenAsync();
        await using var reader = blocker.CreateCommand();
        reader.CommandText = "BEGIN TRANSACTION; SELECT COUNT(*) FROM STOK_HAREKETLERI WITH (TABLOCK,HOLDLOCK)";
        await reader.ExecuteScalarAsync();
        var timeoutBefore = mikro.Database.GetCommandTimeout();
        var response = await accept.ExecuteAsync(request, default);
        Assert.Equal(1, observer.Rollbacks);
        Assert.Equal(timeoutBefore, mikro.Database.GetCommandTimeout());
        Assert.Equal("return-created", response.DifferenceResolutionStatus);
        Assert.Equal(12, response.TotalMissingQuantity);
        Assert.Equal("F120", response.DifferenceReturn!.DocumentSerie);
        var movements = await mikro.STOK_HAREKETLERIs.AsNoTracking().ToArrayAsync();
        Assert.Equal(5, movements.Length);
        var original = movements.Where(row => row.sth_normal_iade == 0).ToArray();
        var returned = movements.Where(row => row.sth_normal_iade == 1).ToArray();
        Assert.All(original, row => { Assert.Equal(10, row.sth_miktar); Assert.Equal(120, row.sth_giris_depo_no); });
        Assert.Equal(18, original.Sum(row => row.sth_miktar) - returned.Sum(row => row.sth_miktar));
        Assert.Equal(new[] { "LOT0", "LOT1" }, returned.OrderBy(row => row.sth_satirno).Select(row => row.sth_parti_kodu));
        var orders = await mikro.DEPOLAR_ARASI_SIPARISLERs.AsNoTracking().ToArrayAsync();
        Assert.Equal(2, orders.Length);
        Assert.All(orders, order => { Assert.Equal(50, order.ssip_girdepo); Assert.Equal(120, order.ssip_cikdepo); });
        Assert.Equal(12, orders.Sum(order => order.ssip_miktar));
        var links = await mikro.STOK_HAREKETLERI_EKs.AsNoTracking().ToArrayAsync();
        Assert.Equal(2, links.Length);
        Assert.All(links, link => Assert.Contains(orders, order => order.ssip_Guid == link.sth_subesip_uid));

        var report = new ListWarehouseReceivingDifferencesUseCase(mikro, auth);
        var differences = await report.ExecuteAsync(new(120, DateTime.Today, DateTime.Today, WarehouseReceivingDifferenceScope.AcceptedByWarehouse), default);
        Assert.Equal(2, differences.Count);
        Assert.All(differences, item => {
            Assert.Equal("return-created", item.DifferenceResolutionStatus);
            Assert.Equal(response.DifferenceReturn.DocumentOrderNo, item.ReturnDocumentOrderNo);
        });

        await accept.ExecuteAsync(request with { RequestedByUserId = Guid.NewGuid() }, default);
        Assert.Equal(5, await mikro.STOK_HAREKETLERIs.CountAsync());
        Assert.Equal(2, await mikro.DEPOLAR_ARASI_SIPARISLERs.CountAsync());
        Assert.Equal(2, await mikro.STOK_HAREKETLERI_EKs.CountAsync());
    }

    private sealed class ReleaseReaderOnRollback(SqlConnection blocker) : DbTransactionInterceptor
    {
        public int Rollbacks { get; private set; }
        public override async Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Rollbacks++;
            await blocker.CloseAsync();
        }
    }

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
    private sealed class Clock : IClock { public DateTime UtcNow => DateTime.UtcNow; }
}
