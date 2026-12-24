using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.Accept;

// The caller holds the receiving document lock across acceptance and settlement.
// The existing durable request table stores the prepared return before the first write.
public sealed class WarehouseReceivingDifferenceReturnService(
    AuthDbContext authDbContext,
    MikroWriteDbContext mikroWriteDbContext,
    ICreateWarehouseReturnUseCase createWarehouseReturnUseCase,
    ILogger<WarehouseReceivingDifferenceReturnService> logger,
    IOptions<AxataSynchronizationOptions> axataOptions)
{
    public const string OperationCode = "depo-mal-kabulleri.difference-return";
    private const double Tolerance = 0.000001d;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string PendingMessage = "Mal kabul kaydedildi; fark iadesi henuz tamamlanamadi. Miktarlari degistirmeden ayni islemi tekrar deneyin. Ayrica elle iade olusturmayin.";

    public async Task<AcceptWarehouseReceivingResponse> ExecuteAsync(
        AcceptWarehouseReceivingRequest request,
        Func<CancellationToken, Task<AcceptWarehouseReceivingResponse>> acceptAsync,
        CancellationToken cancellationToken)
    {
        if (request.RequestedByUserId is null || request.RequestedByUserId == Guid.Empty)
            throw new ArgumentException("Fark iadesi icin kullanici bilgisi gereklidir.");

        var id = GetSettlementId(request.WarehouseNo, request.DocumentSerie, request.DocumentOrderNo);
        var fingerprint = GetFingerprint(request);
        var record = await authDbContext.MobileOfflineSyncRequests.SingleOrDefaultAsync(
            item => item.Id == id, cancellationToken);
        PreparedReturn prepared;
        if (record is not null)
        {
            if (record.OperationCode != OperationCode || record.WarehouseNo != request.WarehouseNo ||
                record.Status == MobileOfflineSyncRequestStatus.Cancelled)
                throw new InvalidOperationException("Mal kabul fark islemi inceleme gerektiriyor.");
            if (!string.Equals(record.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                throw new OperationConflictException(OperationConflictErrorCodes.ClientRequestPayloadMismatch,
                    "Bu belge icin fark iadesi islemi daha once farkli miktarlarla baslatilmis. Kayitli miktarlari degistirmeden yeniden deneyin.", false);
            prepared = JsonSerializer.Deserialize<PreparedReturn>(record.RequestPayload!, JsonOptions)
                ?? throw new InvalidOperationException("Kayitli fark iadesi bilgisi okunamadi.");
        }
        else
        {
            var movements = await mikroWriteDbContext.STOK_HAREKETLERIs.AsNoTracking()
                .Where(item => item.sth_evraktip == 17 &&
                    item.sth_evrakno_seri == request.DocumentSerie.Trim() &&
                    item.sth_evrakno_sira == request.DocumentOrderNo &&
                    (item.sth_nakliyedeposu == request.WarehouseNo || item.sth_giris_depo_no == request.WarehouseNo))
                .OrderBy(item => item.sth_satirno).ThenBy(item => item.sth_Guid)
                .Select(item => new STOK_HAREKETLERI {
                    sth_Guid = item.sth_Guid, sth_satirno = item.sth_satirno,
                    sth_iptal = item.sth_iptal, sth_normal_iade = item.sth_normal_iade,
                    sth_cikis_depo_no = item.sth_cikis_depo_no, sth_giris_depo_no = item.sth_giris_depo_no,
                    sth_nakliyedeposu = item.sth_nakliyedeposu, sth_nakliyedurumu = item.sth_nakliyedurumu,
                    sth_stok_kod = item.sth_stok_kod, sth_miktar = item.sth_miktar, sth_tutar = item.sth_tutar,
                    sth_birim_pntr = item.sth_birim_pntr, sth_parti_kodu = item.sth_parti_kodu,
                    sth_lot_no = item.sth_lot_no, sth_proje_kodu = item.sth_proje_kodu,
                    sth_cari_srm_merkezi = item.sth_cari_srm_merkezi, sth_stok_srm_merkezi = item.sth_stok_srm_merkezi
                })
                .ToArrayAsync(cancellationToken);
            if (movements.Length == 0) throw new KeyNotFoundException("Depo mal kabul evraki bulunamadi.");
            prepared = Prepare(request, movements);
            if (prepared.ReturnRequest.Lines.Count == 0)
                return await acceptAsync(cancellationToken);
            if (AcceptWarehouseReceivingUseCase.IsAlreadyAccepted(request.WarehouseNo, movements))
                throw new OperationConflictException("WAREHOUSE_RECEIVING_LEGACY_DIFFERENCE",
                    "Bu evrak daha once kabul edilmis. Gecmiste elle duzeltilmis olabilecegi icin otomatik fark iadesi baslatilamaz.", false);

            EnsureOrderAutomation(prepared.ReturnRequest);

            record = new MobileOfflineSyncRequest(id, OperationCode, request.RequestedByUserId.Value,
                request.WarehouseNo, id.ToString("D"), fingerprint,
                JsonSerializer.Serialize(prepared, JsonOptions), DateTime.UtcNow);
            authDbContext.MobileOfflineSyncRequests.Add(record);
            await authDbContext.SaveChangesAsync(cancellationToken);
        }

        // The base use case also verifies exact quantities on an already accepted document.
        var accepted = await acceptAsync(cancellationToken);
        CreateWarehouseReturnResponse returned;
        try
        {
            EnsureOrderAutomation(prepared.ReturnRequest);
            returned = await createWarehouseReturnUseCase.ExecuteAsync(prepared.ReturnRequest, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Warehouse receiving accepted, difference return remains pending. SettlementId={SettlementId}, WarehouseNo={WarehouseNo}",
                id, request.WarehouseNo);
            if (record.Status == MobileOfflineSyncRequestStatus.Completed)
                record.MarkCompletedVerificationFailed(PendingMessage, DateTime.UtcNow, "WAREHOUSE_RECEIVING_RETURN_PENDING", true);
            else
                record.MarkFailed(PendingMessage, DateTime.UtcNow, "WAREHOUSE_RECEIVING_RETURN_PENDING", true);
            using var saveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await authDbContext.SaveChangesAsync(saveTimeout.Token);
            return accepted with {
                DifferenceResolutionStatus = "return-pending",
                DifferenceReturn = new("pending", Message: PendingMessage)
            };
        }

        var result = accepted with {
            DifferenceResolutionStatus = "return-created",
            DifferenceReturn = new("completed", returned.DocumentSerie, returned.DocumentOrderNo)
        };
        record.MarkCompleted(JsonSerializer.Serialize(result, JsonOptions), DateTime.UtcNow);
        await authDbContext.SaveChangesAsync(cancellationToken);
        return result;
    }

    internal static PreparedReturn Prepare(AcceptWarehouseReceivingRequest request, IReadOnlyList<STOK_HAREKETLERI> movements)
    {
        var quantities = request.Lines.ToDictionary(line => line.MovementGuid, line => line.ReceivedQuantity);
        var results = AcceptWarehouseReceivingUseCase.BuildLineResults(movements, quantities);
        if (movements.Any(item => item.sth_iptal == true || item.sth_normal_iade != 0))
            throw new ArgumentException("Otomatik fark iadesi sadece normal depo sevkinde kullanilabilir.");
        if (results.Any(line => line.DifferenceQuantity > Tolerance))
            throw new ArgumentException("Kabul miktari sevkten fazla olamaz. Fazla urun icin ayri sevk islemi gerekir.");
        if (results.Any(line => line.DifferenceQuantity < -Tolerance) && !request.AllowDiscrepancy)
            throw new ArgumentException("Fark iadesi olusturmak icin fark onayi gereklidir.");

        var first = movements[0];
        var sourceWarehouseNo = first.sth_cikis_depo_no ?? 0;
        var transitWarehouseNo = first.sth_nakliyedurumu == 1 ? first.sth_nakliyedeposu : first.sth_giris_depo_no;
        if (sourceWarehouseNo <= 0 || sourceWarehouseNo == request.WarehouseNo || transitWarehouseNo is null or <= 0 ||
            transitWarehouseNo == sourceWarehouseNo || transitWarehouseNo == request.WarehouseNo ||
            movements.Any(item => item.sth_cikis_depo_no != sourceWarehouseNo ||
                (item.sth_nakliyedurumu == 1 ? item.sth_nakliyedeposu : item.sth_giris_depo_no) != transitWarehouseNo))
            throw new ArgumentException("Sevkin kaynak veya transfer depo bilgisi tutarsiz.");
        var description = $"Mal kabul farki: {sourceWarehouseNo}:{request.DocumentSerie.Trim()}/{request.DocumentOrderNo}";
        var lines = new List<CreateWarehouseReturnLineRequest>();
        foreach (var movement in movements)
        {
            var missing = (movement.sth_miktar ?? 0d) - quantities[movement.sth_Guid];
            if (missing <= Tolerance) continue;
            if (movement.sth_birim_pntr is > 1)
                throw new ArgumentException("Ana birim disindaki sevk satiri icin otomatik fark iadesi yapilamaz; birim donusumu kontrol edilmelidir.");
            lines.Add(new(movement.sth_stok_kod ?? string.Empty, missing,
                Math.Max(0d, (movement.sth_tutar ?? 0d) / movement.sth_miktar!.Value), 1,
                description, movement.sth_parti_kodu, movement.sth_lot_no ?? 0, movement.sth_proje_kodu,
                movement.sth_cari_srm_merkezi, movement.sth_stok_srm_merkezi));
        }
        var id = GetSettlementId(request.WarehouseNo, request.DocumentSerie, request.DocumentOrderNo);
        return new(request, new CreateWarehouseReturnRequest(request.WarehouseNo, sourceWarehouseNo, transitWarehouseNo.Value,
            DateTime.Today, DateTime.Today, null, description, lines,
            DeriveId($"{id:D}:return"), request.RequestedByUserId));
    }

    public static Guid GetSettlementId(int warehouseNo, string serie, int orderNo) =>
        DeriveId($"{OperationCode}:{warehouseNo}:{serie.Trim().ToUpperInvariant()}:{orderNo}");

    private static Guid DeriveId(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

    private void EnsureOrderAutomation(CreateWarehouseReturnRequest request)
    {
        var automation = axataOptions.Value.WarehouseOrderAutomation;
        if (request.TargetWarehouseNo == 50 &&
            (!automation.Enabled || !automation.CreateForWarehouseReturns || !automation.WarehouseNos.Contains(50)))
            throw new InvalidOperationException("50 depoya fark iadesi icin otomatik depo siparisi ayari acik olmalidir.");
    }

    private static string GetFingerprint(AcceptWarehouseReceivingRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            request.WarehouseNo,
            DocumentSerie = request.DocumentSerie.Trim().ToUpperInvariant(),
            request.DocumentOrderNo,
            Lines = request.Lines.OrderBy(line => line.MovementGuid).ToArray()
        }, JsonOptions)));

    public async Task<AcceptWarehouseReceivingRequest> GetRetryRequestAsync(
        int warehouseNo, string serie, int orderNo, CancellationToken cancellationToken)
    {
        var id = GetSettlementId(warehouseNo, serie, orderNo);
        var record = await authDbContext.MobileOfflineSyncRequests.AsNoTracking().SingleOrDefaultAsync(
            item => item.Id == id && item.OperationCode == OperationCode && item.WarehouseNo == warehouseNo,
            cancellationToken) ?? throw new KeyNotFoundException("Bu evrak icin otomatik fark iadesi kaydi bulunamadi.");
        var prepared = JsonSerializer.Deserialize<PreparedReturn>(record.RequestPayload!, JsonOptions)
            ?? throw new InvalidOperationException("Kayitli fark iadesi bilgisi okunamadi.");
        return prepared.AcceptanceRequest;
    }

    internal sealed record PreparedReturn(AcceptWarehouseReceivingRequest AcceptanceRequest, CreateWarehouseReturnRequest ReturnRequest);
}

public sealed class RetryWarehouseReceivingDifferenceReturnUseCase(
    WarehouseReceivingDifferenceReturnService differenceReturnService,
    IAcceptWarehouseReceivingUseCase acceptWarehouseReceivingUseCase) : IRetryWarehouseReceivingDifferenceReturnUseCase
{
    public async Task<AcceptWarehouseReceivingResponse> ExecuteAsync(
        int warehouseNo, string documentSerie, int documentOrderNo, CancellationToken cancellationToken)
    {
        var request = await differenceReturnService.GetRetryRequestAsync(
            warehouseNo, documentSerie, documentOrderNo, cancellationToken);
        return await acceptWarehouseReceivingUseCase.ExecuteAsync(request, cancellationToken);
    }
}
