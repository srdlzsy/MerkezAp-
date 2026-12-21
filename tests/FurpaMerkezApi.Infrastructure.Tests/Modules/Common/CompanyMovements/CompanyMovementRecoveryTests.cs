using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Common.CompanyMovements;

public sealed class CompanyMovementRecoveryTests
{
    [Theory]
    [InlineData(CompanyMovementKind.PurchaseReturn)]
    [InlineData(CompanyMovementKind.OutgoingShipment)]
    public async Task Status_VerifiesExistingMovement_AfterEDespatchChangesDateAndDocumentMetadata(CompanyMovementKind kind)
    {
        await using var auth = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await using var mikro = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var userId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var originalDate = new DateTime(2026, 12, 20);
        var sentDate = originalDate.AddDays(1);
        var isReturn = kind == CompanyMovementKind.PurchaseReturn;
        var unitPrice = isReturn ? 0 : 10;
        var request = new CreateCompanyMovementRequest(116, "32003207", originalDate, originalDate, null, null,
            [new CreateCompanyMovementLineRequest("000219", 2, unitPrice)], ClientRequestId: requestId, RequestedByUserId: userId);
        var operation = isReturn ? "iade-islemleri.firma-iadeleri.create" : "sevk-islemleri.giden-firma-sevkleri.create";
        var record = new MobileOfflineSyncRequest(Guid.NewGuid(), operation, userId, 116, requestId.ToString(), "test",
            JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)), new Clock().UtcNow);
        record.MarkCompleted("{}", new Clock().UtcNow);
        auth.Add(record);
        await auth.SaveChangesAsync();
        mikro.Add(new STOK_HAREKETLERI
        {
            sth_Guid = Guid.NewGuid(), sth_evraktip = 1, sth_tip = 1, sth_cins = (byte)(isReturn ? 0 : 1),
            sth_normal_iade = (byte)(isReturn ? 1 : 0), sth_cikis_depo_no = 116, sth_cari_kodu = "32003207",
            sth_stok_kod = "000219", sth_satirno = 0, sth_miktar = 2, sth_tutar = unitPrice * 2, sth_birim_pntr = 1,
            sth_evrakno_seri = "F116", sth_evrakno_sira = 15, sth_tarih = sentDate, sth_belge_tarih = sentDate,
            sth_belge_no = "FRM2026600000001", sth_aciklama = Guid.NewGuid().ToString(), sth_kilitli = true,
            sth_eticaret_kanal_kodu = MobileOfflineSyncService.ToTraceKey(requestId)
        });
        await mikro.SaveChangesAsync();
        var service = new CompanyMovementWriteService(mikro, Options.Create(new MikroWriteOptions("unused", "Test", "0032")),
            null!, null!, null!, new MobileOfflineSyncService(auth, new Clock()), NullLogger<CompanyMovementWriteService>.Instance);

        var status = await service.GetOfflineSyncStatusAsync(kind, userId, requestId, CancellationToken.None);

        Assert.Equal("Completed", status.Status);
        Assert.Equal(sentDate, status.Result!.MovementDate);
        Assert.Equal("FRM2026600000001", status.Result.DocumentNo);
        Assert.Equal(1, await mikro.STOK_HAREKETLERIs.CountAsync());
    }

    private sealed class Clock : IClock { public DateTime UtcNow => new(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc); }
}
