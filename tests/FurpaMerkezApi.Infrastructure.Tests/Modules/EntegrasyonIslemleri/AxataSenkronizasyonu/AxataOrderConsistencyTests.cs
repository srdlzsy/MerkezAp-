using System.Data;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

public sealed class AxataOrderConsistencyTests
{
    [SqlServerFact]
    public async Task C01_DirtySessionCannotDispatch84Of161_AndStaleSnapshotsCannotMarkTheOrder()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        var options = new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString, sql => sql.EnableRetryOnFailure()).Options;
        await using var writer = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await writer.Database.EnsureCreatedAsync();
        await using var marker = new MikroWriteDbContext(options);
        var flags = new AxataOrderSentFlagService(marker, new Routing(), null!,
            NullLogger<AxataOrderSentFlagService>.Instance);
        var rows = Enumerable.Range(0, 161).Select(i => new DEPOLAR_ARASI_SIPARISLER
        {
            ssip_Guid = Guid.NewGuid(), ssip_evrakno_seri = "F140", ssip_evrakno_sira = 6050,
            ssip_girdepo = 140, ssip_cikdepo = 50, ssip_satirno = i, ssip_tarih = DateTime.Today,
            ssip_stok_kod = $"SKU{i}", ssip_miktar = 2, ssip_teslim_miktar = 0, ssip_special1 = "0"
        }).ToArray();
        const WarehouseOrderListDirection direction = WarehouseOrderListDirection.Received;
        var request = new WarehouseOrderListRequest(50, DateTime.Today, DateTime.Today, true);
        var detailRequest = new WarehouseOrderDetailRequest(50, "F140", 6050);
        await using var reader = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        var list = new WarehouseOrderListQueryExecutor(reader);
        var detail = new WarehouseOrderDetailQueryExecutor(reader, null!,
            NullLogger<WarehouseOrderDetailQueryExecutor>.Instance);
        await reader.Database.OpenConnectionAsync();
        await using (var tx = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            writer.AddRange(rows.Take(84));
            await writer.SaveChangesAsync();
            await reader.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED");
            Assert.Equal(84, await reader.DEPOLAR_ARASI_SIPARISLERs.CountAsync());
            await using var detailReader = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
                .UseSqlServer(database.ConnectionString).Options);
            await detailReader.Database.OpenConnectionAsync();
            await detailReader.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED");
            var pendingDetail = new WarehouseOrderDetailQueryExecutor(detailReader, null!,
                NullLogger<WarehouseOrderDetailQueryExecutor>.Instance).ExecuteAsync(detailRequest, direction, default);
            var pending = list.ExecuteAsync(request, direction, default);
            await Task.WhenAny(pending, Task.Delay(150));
            writer.AddRange(rows.Skip(84));
            await writer.SaveChangesAsync();
            await tx.CommitAsync();
            var firstRead = await pending;
            Assert.Equal(161, (await pendingDetail).Items.Count);
            Assert.All(firstRead, doc => Assert.Equal(161, doc.LineCount));
        }

        Assert.Equal(161, Assert.Single(await list.ExecuteAsync(request, direction, default)).LineCount);
        var document = await detail.ExecuteAsync(detailRequest, direction, default);
        Assert.Equal(161, document.Items.Count);
        var complete = AxataOrderSnapshot.From(document, direction);
        var partial = AxataOrderSnapshot.From(document with { Items = document.Items.Take(84).ToArray() }, direction);
        await Assert.ThrowsAsync<AxataOutboundOrderValidationException>(() => flags.ValidateBeforeSendAsync(partial, default));
        await Assert.ThrowsAsync<AxataOutboundOrderValidationException>(() => flags.MarkAsync(partial, default));

        await flags.ValidateBeforeSendAsync(complete, default);
        rows[0].ssip_miktar = 3;
        await writer.SaveChangesAsync();
        await Assert.ThrowsAsync<AxataOutboundOrderValidationException>(() => flags.MarkAsync(complete, default));
        Assert.False(await reader.DEPOLAR_ARASI_SIPARISLERs.AnyAsync(o => o.ssip_special1 == "1"));

        var refreshed = AxataOrderSnapshot.From(await detail.ExecuteAsync(detailRequest, direction, default), direction);
        Assert.Equal(161, (await flags.MarkAsync(refreshed, default)).LineCount);
        Assert.Equal(161, await reader.DEPOLAR_ARASI_SIPARISLERs.CountAsync(o => o.ssip_special1 == "1"));
        Assert.Empty(await list.ExecuteAsync(request, direction, default));
        await Assert.ThrowsAsync<AxataOutboundOrderValidationException>(() => flags.ValidateBeforeSendAsync(refreshed, default));
        Assert.Equal(161, (await flags.MarkAsync(refreshed, default)).LineCount);
    }

    [SqlServerFact]
    public async Task C02_FullyDeliveredLineIsNotInPayloadAndNotMarked()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
        var rows = Enumerable.Range(0, 2).Select(i => new SIPARISLER
        {
            sip_Guid = Guid.NewGuid(), sip_evrakno_seri = "C", sip_evrakno_sira = 9,
            sip_cins = 0, sip_tip = 0, sip_depono = 50, sip_satirno = i, sip_tarih = DateTime.Today,
            sip_musteri_kod = "F", sip_stok_kod = $"SKU{i}", sip_miktar = 1, sip_teslim_miktar = i,
            sip_special1 = "0"
        }).ToArray();
        db.AddRange(rows);
        await db.SaveChangesAsync();
        var flags = new AxataOrderSentFlagService(db, new Routing(), null!,
            NullLogger<AxataOrderSentFlagService>.Instance);
        var detail = await new CompanyOrderDetailQueryExecutor(db).ExecuteAsync(
            new CompanyOrderDetailRequest(50, "C", 9), CompanyOrderListDirection.Received, default);
        var snapshot = AxataOrderSnapshot.From(detail, CompanyOrderListDirection.Received);
        await flags.ValidateBeforeSendAsync(snapshot, default);
        Assert.Equal(rows[0].sip_Guid, Assert.Single(snapshot.SentIds));
        Assert.Equal(1, (await flags.MarkAsync(snapshot, default)).LineCount);
        Assert.Equal(rows[0].sip_Guid, await db.SIPARISLERs.Where(o => o.sip_special1 == "1")
            .Select(o => o.sip_Guid).SingleAsync());
    }

    [SqlServerFact]
    public async Task ReportsRestoreIsolationOnSuccessAndFailure()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await db.Database.OpenConnectionAsync();
        async Task<int> Level()
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "SELECT transaction_isolation_level FROM sys.dm_exec_sessions WHERE session_id = @@SPID";
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }

        Assert.Equal(1, await db.WithIsolationAsync(IsolationLevel.ReadUncommitted, Level, default));
        Assert.Equal(2, await Level());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.WithIsolationAsync<int>(
            IsolationLevel.ReadUncommitted, () => throw new InvalidOperationException(), default));
        Assert.Equal(2, await Level());
    }

    private sealed class Routing : IOptionsMonitor<MikroWriteRoutingOptions>
    {
        public MikroWriteRoutingOptions CurrentValue { get; } = new();
        public MikroWriteRoutingOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<MikroWriteRoutingOptions, string?> listener) => null;
    }
}
