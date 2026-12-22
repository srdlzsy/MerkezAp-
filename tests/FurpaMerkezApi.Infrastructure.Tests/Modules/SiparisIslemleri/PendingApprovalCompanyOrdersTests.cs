using System.Reflection;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Approval;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Approval;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.SiparisIslemleri;

public sealed class PendingApprovalCompanyOrdersTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Receiving_DoesNotRequirePurchasingApproval(bool approved)
    {
        var order = new SIPARISLER
        {
            sip_Guid = Guid.NewGuid(), sip_tip = 1, sip_cins = 0,
            sip_depono = 116, sip_musteri_kod = "32003207", sip_stok_kod = "000219",
            sip_cagrilabilir_fl = approved, sip_iptal = false, sip_kapat_fl = false
        };
        var validate = typeof(CreateCompanyReceivingUseCase).GetMethod(
            "ValidateOrderLine", BindingFlags.NonPublic | BindingFlags.Static)!;
        validate.Invoke(null, [116, "32003207", "000219", order]);
    }

    [Fact]
    public async Task InvalidDateRange_IsRejectedBeforeDatabaseAccess()
    {
        await using var read = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>().Options);
        await using var write = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>().Options);
        var service = new PendingApprovalCompanyOrdersUseCases(read, write);
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(
            new PendingApprovalCompanyOrdersRequest(null, null, 116,
                new DateOnly(2026, 12, 22), new DateOnly(2026, 12, 21), 100), CancellationToken.None));
    }

    [SqlServerFact]
    public async Task ListAndApprove_OnlyOpenIssuedNormalOrders_InRequestedWarehouse()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var read = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await using var write = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        await write.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.SIPARISLER (
                Id int PRIMARY KEY, sip_tip tinyint, sip_cins tinyint, sip_iptal bit,
                sip_kapat_fl bit, sip_cagrilabilir_fl bit, sip_evrakno_seri nvarchar(25),
                sip_evrakno_sira int, sip_depono int, sip_tarih datetime,
                sip_musteri_kod nvarchar(25), sip_stok_kod nvarchar(25), sip_lastup_date datetime,
                sip_tutar float DEFAULT 100, sip_vergi float DEFAULT 20,
                sip_iskonto1 float DEFAULT 0, sip_iskonto2 float DEFAULT 0, sip_iskonto3 float DEFAULT 0,
                sip_iskonto4 float DEFAULT 0, sip_iskonto5 float DEFAULT 0, sip_iskonto6 float DEFAULT 0);
            CREATE TABLE dbo.STOKLAR (sto_kod nvarchar(25), sto_urun_sorkod nvarchar(25));
            CREATE TABLE dbo.STOK_DEPO_DETAYLARI (
                sdp_depo_kod nvarchar(25), sdp_depo_no int, sdp_UrunSorumlusuKodu nvarchar(25),
                PRIMARY KEY (sdp_depo_kod, sdp_depo_no));
            CREATE TABLE dbo.DEPOLAR (dep_no int, dep_adi nvarchar(50));
            CREATE TABLE dbo.CARI_HESAPLAR (cari_kod nvarchar(25), cari_unvan1 nvarchar(50), cari_unvan2 nvarchar(50));
            CREATE TABLE dbo.CARI_PERSONEL_TANIMLARI (cari_per_kod nvarchar(25), cari_per_adi nvarchar(50), cari_per_soyadi nvarchar(50));
            INSERT INTO dbo.STOKLAR VALUES ('000219', 'P1'), ('OTHER', 'P2');
            INSERT INTO dbo.DEPOLAR VALUES (116, 'Test'), (117, 'Other');
            INSERT INTO dbo.CARI_HESAPLAR VALUES ('32003207', 'Test', '');
            INSERT INTO dbo.CARI_PERSONEL_TANIMLARI VALUES ('P1', 'Buyer', 'One'), ('P2', 'Buyer', 'Two');
            INSERT INTO dbo.SIPARISLER
                (Id, sip_tip, sip_cins, sip_iptal, sip_kapat_fl, sip_cagrilabilir_fl,
                 sip_evrakno_seri, sip_evrakno_sira, sip_depono, sip_tarih, sip_musteri_kod, sip_stok_kod)
            VALUES
                (1, 1, 0, 0, 0, 0, 'SP', 1, 116, '20261222', '32003207', '000219'),
                (2, 0, 0, 0, 0, 0, 'SP', 1, 116, '20261222', '32003207', '000219'),
                (3, 1, 1, 0, 0, 0, 'SP', 1, 116, '20261222', '32003207', '000219'),
                (4, 1, 0, 1, 0, 0, 'SP', 1, 116, '20261222', '32003207', 'OTHER'),
                (5, 1, 0, 0, 1, 0, 'SP', 1, 116, '20261222', '32003207', 'OTHER'),
                (6, 1, 0, 0, 0, 0, 'SP', 1, 117, '20261222', '32003207', '000219'),
                (7, 1, 0, 0, 0, 1, 'SP', 2, 116, '20261222', '32003207', '000219');
            """);
        var service = new PendingApprovalCompanyOrdersUseCases(read, write);
        var request = new PendingApprovalCompanyOrdersRequest("P1", "32003207", 116,
            new DateOnly(2026, 12, 22), DateOnly.MaxValue, 100);
        var row = Assert.Single(await service.ExecuteAsync(request, CancellationToken.None));
        Assert.Equal(1, row.LineCount);
        Assert.Equal(120, row.TotalAmount);
        Assert.Equal("P1", row.PurchasingPersonCode);
        Assert.Equal("Buyer One", row.PurchasingPersonName);
        Assert.Empty(await service.ExecuteAsync(request with { UserDefPerCode = "P2" }, CancellationToken.None));

        // No dates or person filter is the Angular default request; nullable SQL parameters must be typed.
        Assert.Equal(2, (await service.ExecuteAsync(
            new PendingApprovalCompanyOrdersRequest(null, null, null, null, null, 500), CancellationToken.None)).Count);
        await write.Database.ExecuteSqlRawAsync("""
            INSERT INTO dbo.STOK_DEPO_DETAYLARI VALUES ('000219', 116, ' P2 '), ('000219', 117, '   ');
            """);
        Assert.Empty(await service.ExecuteAsync(request, CancellationToken.None));
        var overridden = Assert.Single(await service.ExecuteAsync(request with { UserDefPerCode = " P2 " }, CancellationToken.None));
        Assert.Equal("P2", overridden.PurchasingPersonCode);
        Assert.Equal("Buyer Two", overridden.PurchasingPersonName);
        Assert.Equal("P1", Assert.Single(await service.ExecuteAsync(request with { WarehouseNo = 117 }, CancellationToken.None)).PurchasingPersonCode);

        await write.Database.ExecuteSqlRawAsync("""
            INSERT INTO dbo.SIPARISLER
                (Id, sip_tip, sip_cins, sip_iptal, sip_kapat_fl, sip_cagrilabilir_fl,
                 sip_evrakno_seri, sip_evrakno_sira, sip_depono, sip_tarih, sip_musteri_kod, sip_stok_kod)
            VALUES (8, 1, 0, 0, 0, 0, 'SP', 1, 116, '20261222', '32003207', 'MISSING-STOCK');
            """);
        var mixed = Assert.Single(await service.ExecuteAsync(request with { UserDefPerCode = "P2" }, CancellationToken.None));
        Assert.Equal("KARMA", mixed.PurchasingPersonCode);
        Assert.Equal(2, mixed.LineCount);
        Assert.Equal(240, mixed.TotalAmount);

        var result = await service.ExecuteAsync(new BatchApproveCompanyOrdersRequest([
            new("SP", 1, 116), new(" SP ", 1, 116), new("SP", 999, 116)
        ]), CancellationToken.None);
        Assert.Equal(2, result.TotalRequested);
        Assert.Equal(1, result.ApprovedCount);
        Assert.Single(result.FailedDocumentKeys);
        Assert.Empty(await service.ExecuteAsync(request, CancellationToken.None));
        var approvedIds = await write.Database.SqlQueryRaw<int>(
            "SELECT Id AS Value FROM dbo.SIPARISLER WHERE sip_cagrilabilir_fl = 1 ORDER BY Id").ToArrayAsync();
        Assert.Equal([1, 7, 8], approvedIds);
        var repeated = await service.ExecuteAsync(new BatchApproveCompanyOrdersRequest([new("SP", 1, 116)]), CancellationToken.None);
        Assert.Equal(0, repeated.ApprovedCount);
    }
}
