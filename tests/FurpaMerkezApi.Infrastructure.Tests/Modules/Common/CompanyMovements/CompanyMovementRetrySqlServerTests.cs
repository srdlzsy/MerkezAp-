using System.Data.Common;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Common.CompanyMovements;

public sealed class CompanyMovementRetrySqlServerTests
{
    [SqlServerFact]
    public async Task LostCommitAcknowledgment_RetryRecoversOriginalDocument_WithoutAnotherInsert()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var interceptor = new LostCommitAcknowledgment();
        var retried = 0;
        var options = new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString, sql => sql.ExecutionStrategy(dependencies =>
                new FaultInjectionStrategy(dependencies, () => retried++)))
            .AddInterceptors(interceptor).Options;
        await using var mikro = new MikroWriteDbContext(options);
        await mikro.Database.EnsureCreatedAsync();
        await mikro.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION dbo.fn_hs_vergi_oran_listesi()
            RETURNS TABLE AS RETURN (SELECT 0 AS DepartmentNo, CAST(0 AS decimal(18, 2)) AS Rate);
            """);
        mikro.CARI_HESAPLARs.Add(new CARI_HESAPLAR { cari_Guid = Guid.NewGuid(), cari_kod = "32003207", cari_fatura_adres_no = 1 });
        mikro.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = "000219" });
        await mikro.SaveChangesAsync();
        mikro.ChangeTracker.Clear();

        await using var auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var service = new CompanyMovementWriteService(mikro,
            Options.Create(new MikroWriteOptions(database.ConnectionString, "Test", "0032")),
            new OptionsMonitor<MikroWriteRoutingOptions>(new MikroWriteRoutingOptions()),
            new OptionsMonitor<MikroWriteBatchingOptions>(new MikroWriteBatchingOptions()), null!,
            new MobileOfflineSyncService(auth, new TestClock()), NullLogger<CompanyMovementWriteService>.Instance);
        var request = new CreateCompanyMovementRequest(116, "32003207", new DateTime(2026, 12, 21), null,
            "TEST", null, [new("000219", 2, 10)], ClientRequestId: Guid.NewGuid(), RequestedByUserId: Guid.NewGuid());

        interceptor.Enabled = true;
        var response = await service.ExecuteAsync(request, CompanyMovementKind.OutgoingShipment, CancellationToken.None);

        var row = await mikro.STOK_HAREKETLERIs.AsNoTracking().SingleAsync();
        Assert.Equal(1, retried);
        Assert.Equal(1, interceptor.CommittedTransactions);
        Assert.Equal(row.sth_evrakno_sira, response.DocumentOrderNo);
        Assert.Equal(2d, row.sth_miktar);
        Assert.Equal(MobileOfflineSyncRequestStatus.Completed, (await auth.MobileOfflineSyncRequests.SingleAsync()).Status);
    }

    [SqlServerFact]
    public Task Virman_LostCommitAcknowledgment_RecoversWithoutAnotherInsert() => VerifyStockMovementRetryAsync(true);

    [SqlServerFact]
    public Task WarehouseReturn_LostCommitAcknowledgment_RecoversWithoutAnotherInsert() => VerifyStockMovementRetryAsync(false);

    private static async Task VerifyStockMovementRetryAsync(bool virman)
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var interceptor = new LostCommitAcknowledgment();
        var retried = 0;
        var options = new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString, sql => sql.ExecutionStrategy(dependencies =>
                new FaultInjectionStrategy(dependencies, () => retried++)))
            .AddInterceptors(interceptor).Options;
        await using var mikro = new MikroWriteDbContext(options);
        await mikro.Database.EnsureCreatedAsync();
        mikro.STOKLARs.Add(new STOKLAR { sto_Guid = Guid.NewGuid(), sto_kod = "000219" });
        await mikro.SaveChangesAsync();
        mikro.ChangeTracker.Clear();

        await using var auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var writeOptions = Options.Create(new MikroWriteOptions(database.ConnectionString, "Test", "0032"));
        var routing = new OptionsMonitor<MikroWriteRoutingOptions>(new MikroWriteRoutingOptions());
        var batching = new OptionsMonitor<MikroWriteBatchingOptions>(new MikroWriteBatchingOptions());
        var offline = new MobileOfflineSyncService(auth, new TestClock());
        var requestId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        int documentOrderNo;
        interceptor.Enabled = true;

        if (virman)
        {
            var service = new VirmanWriteService(mikro, writeOptions, routing, batching, null!, offline,
                NullLogger<VirmanWriteService>.Instance);
            var response = await service.ExecuteAsync(new CreateVirmanRequest(116, new DateTime(2026, 12, 21),
                null, "TEST", null, [new("000219", 1, 2)], requestId, userId), CancellationToken.None);
            documentOrderNo = response.DocumentOrderNo;
        }
        else
        {
            var service = new CreateWarehouseReturnUseCase(mikro, writeOptions,
                Options.Create(new AxataSynchronizationOptions()), routing, batching, null!, offline,
                NullLogger<CreateWarehouseReturnUseCase>.Instance);
            var response = await service.ExecuteAsync(new CreateWarehouseReturnRequest(116, 51, 90,
                new DateTime(2026, 12, 21), null, "TEST", null, [new("000219", 2)], requestId, userId), CancellationToken.None);
            documentOrderNo = response.DocumentOrderNo;
        }

        var row = await mikro.STOK_HAREKETLERIs.AsNoTracking().SingleAsync();
        Assert.Equal(1, retried);
        Assert.Equal(1, interceptor.CommittedTransactions);
        Assert.Equal(row.sth_evrakno_sira, documentOrderNo);
        Assert.Equal(2d, row.sth_miktar);
        Assert.Equal(MobileOfflineSyncRequestStatus.Completed, (await auth.MobileOfflineSyncRequests.SingleAsync()).Status);
    }

    private sealed class LostCommitAcknowledgment : DbTransactionInterceptor
    {
        public bool Enabled { get; set; }
        public int CommittedTransactions { get; private set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!Enabled) return Task.CompletedTask;
            CommittedTransactions++;
            if (CommittedTransactions == 1) throw new CommitAcknowledgmentException();
            return Task.CompletedTask;
        }
    }

    private sealed class CommitAcknowledgmentException : Exception;

    private sealed class FaultInjectionStrategy(ExecutionStrategyDependencies dependencies, Action retry)
        : ExecutionStrategy(dependencies, 1, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception)
        {
            // Some providers replace the lost acknowledgment with a completed-transaction rollback error.
            if (exception is not (CommitAcknowledgmentException or InvalidOperationException)) return false;
            retry();
            return true;
        }
    }

    private sealed class OptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class TestClock : IClock { public DateTime UtcNow => DateTime.UtcNow; }
}
