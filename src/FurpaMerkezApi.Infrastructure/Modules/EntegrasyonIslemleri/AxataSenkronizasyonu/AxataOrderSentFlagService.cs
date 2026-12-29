using System.Data;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

internal sealed class AxataOrderSentFlagService(
    MikroWriteDbContext mikroWriteDbContext,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    MikroApiClient mikroApiClient,
    ILogger<AxataOrderSentFlagService> logger)
{
    private const short MikroUserNo = 39;
    private const string CompletedStatus = "1";
    private const string DepolarArasiSiparisDuzeltPath = "/Api/apiMethods/DepolarArasiSiparisDuzeltV2";
    private const string SiparisDuzeltPath = "/Api/apiMethods/SiparisDuzeltV2";
    private const int MikroApiRecoveryAttemptCount = 5;
    private const int MikroApiRecoveryDelayMilliseconds = 250;

    public async Task ValidateBeforeSendAsync(AxataOrderSnapshot snapshot, CancellationToken cancellationToken)
    {
        await ReadVerifiedAsync(snapshot, true, cancellationToken);
    }

    private Task<AxataOrderSnapshot.CurrentLine[]> ReadVerifiedAsync(
        AxataOrderSnapshot snapshot, bool beforeSend, CancellationToken cancellationToken) =>
        mikroWriteDbContext.WithIsolationAsync(IsolationLevel.ReadCommitted,
            () => VerifyAsync(snapshot, beforeSend, cancellationToken), cancellationToken);

    private async Task<AxataOrderSnapshot.CurrentLine[]> VerifyAsync(
        AxataOrderSnapshot snapshot, bool beforeSend, CancellationToken cancellationToken)
    {
        var orderType = snapshot.IsIssued ? (byte)1 : (byte)0;
        var rows = snapshot.IsWarehouse
            ? await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs.AsNoTracking()
                .Where(o => o.ssip_iptal != true && o.ssip_evrakno_seri == snapshot.Serie &&
                    o.ssip_evrakno_sira == snapshot.Number &&
                    (snapshot.IsIssued ? o.ssip_girdepo : o.ssip_cikdepo) == snapshot.WarehouseNo)
                .Select(o => new AxataOrderSnapshot.CurrentLine(
                    new AxataOrderSnapshot.Line(o.ssip_Guid, o.ssip_satirno ?? 0, o.ssip_stok_kod ?? "",
                        o.ssip_miktar ?? 0, o.ssip_teslim_miktar ?? 0, o.ssip_cikdepo ?? 0, o.ssip_girdepo ?? 0, "",
                        o.ssip_kapat_fl == true || (o.ssip_teslim_miktar ?? 0) + 0.000001d >= (o.ssip_miktar ?? 0)),
                    o.ssip_special1 == CompletedStatus, o.ssip_lastup_date))
                .ToArrayAsync(cancellationToken)
            : await mikroWriteDbContext.SIPARISLERs.AsNoTracking()
                .Where(o => o.sip_iptal != true && o.sip_tip == orderType && o.sip_cins == 0 &&
                    o.sip_depono == snapshot.WarehouseNo && o.sip_evrakno_seri == snapshot.Serie &&
                    o.sip_evrakno_sira == snapshot.Number)
                .Select(o => new AxataOrderSnapshot.CurrentLine(
                    new AxataOrderSnapshot.Line(o.sip_Guid, o.sip_satirno ?? 0, o.sip_stok_kod ?? "",
                        o.sip_miktar ?? 0, o.sip_teslim_miktar ?? 0, 0, 0, o.sip_musteri_kod ?? "",
                        o.sip_kapat_fl == true || (o.sip_teslim_miktar ?? 0) + 0.000001d >= (o.sip_miktar ?? 0)),
                    o.sip_special1 == CompletedStatus, o.sip_lastup_date))
                .ToArrayAsync(cancellationToken);

        return snapshot.Validate(rows, beforeSend);
    }

    public async Task<AxataOrderSentFlagMarkResult> MarkAsync(
        AxataOrderSnapshot snapshot, CancellationToken cancellationToken)
    {
        var options = mikroWriteRoutingOptions.CurrentValue;
        var mode = snapshot.IsWarehouse ? options.WarehouseOrderSentFlag : options.CompanyOrderSentFlag;
        if (mode == MikroWriteMode.MikroApi)
        {
            return await MarkWithMikroApiAsync(snapshot, cancellationToken);
        }

        if (mode is not (MikroWriteMode.Database or MikroWriteMode.DualShadow))
        {
            throw new InvalidOperationException($"Unsupported AXATA order sent flag mode '{mode}'.");
        }

        // Recheck after AXATA, then guard the short local read/update against concurrent edits.
        var count = await mikroWriteDbContext.WithIsolationAsync(IsolationLevel.Serializable, async () =>
        {
            var lines = await VerifyAsync(snapshot, false, cancellationToken);
            var ids = lines.Where(line => !line.Sent).Select(line => line.Value.Id).ToArray();
            if (ids.Length == 0)
            {
                return lines.Length;
            }

            var now = DateTime.Now;
            var affected = snapshot.IsWarehouse
                ? await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
                    .Where(o => ids.Contains(o.ssip_Guid))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(o => o.ssip_special1, CompletedStatus)
                        .SetProperty(o => o.ssip_lastup_user, MikroUserNo)
                        .SetProperty(o => o.ssip_lastup_date, now), cancellationToken)
                : await mikroWriteDbContext.SIPARISLERs
                    .Where(o => ids.Contains(o.sip_Guid))
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(o => o.sip_special1, CompletedStatus)
                        .SetProperty(o => o.sip_lastup_user, MikroUserNo)
                        .SetProperty(o => o.sip_lastup_date, now), cancellationToken);

            if (affected != ids.Length)
            {
                throw new AxataOutboundOrderValidationException(
                    $"Mikro gönderim işareti geri alındı. Belge={snapshot.Serie}.{snapshot.Number}, Beklenen={ids.Length}, Güncellenen={affected}");
            }

            return lines.Length;
        }, cancellationToken);

        return new(count, mode == MikroWriteMode.Database ? "Database" : "Database:DualShadowFallback");
    }

    private async Task<AxataOrderSentFlagMarkResult> MarkWithMikroApiAsync(
        AxataOrderSnapshot snapshot, CancellationToken cancellationToken)
    {
        var path = snapshot.IsWarehouse ? DepolarArasiSiparisDuzeltPath : SiparisDuzeltPath;
        var document = $"{snapshot.Serie.Trim()}/{snapshot.Number}";
        var lines = await ReadVerifiedAsync(snapshot, false, cancellationToken);
        var pending = lines.Where(line => !line.Sent).ToArray();
        var success = new AxataOrderSentFlagMarkResult(lines.Length, $"MikroApi:{path.Split('/')[^1]}");
        if (pending.Length == 0)
        {
            return success;
        }

        object payload = snapshot.IsWarehouse
            ? AxataWarehouseOrderSentFlagMikroApiPayloadFactory.Create(
                pending.Select(i => new AxataWarehouseOrderSentFlagSource(i.Value.Id, i.LastUpdate)).ToArray(), CompletedStatus)
            : AxataCompanyOrderSentFlagMikroApiPayloadFactory.Create(
                pending.Select(i => new AxataCompanyOrderSentFlagSource(i.Value.Id, i.LastUpdate)).ToArray(), CompletedStatus);

        logger.LogInformation("AXATA sent flag via Mikro API {Path}. Document={Document}, LineCount={LineCount}",
            path, document, pending.Length);
        var result = await mikroApiClient.PostWithMikroPayloadAsync<System.Text.Json.JsonElement>(
            path, payload, cancellationToken);
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorMessage ?? "Mikro API gönderim işaretini güncelleyemedi.");
        }

        for (var attempt = 1; attempt <= MikroApiRecoveryAttemptCount; attempt++)
        {
            if ((await ReadVerifiedAsync(snapshot, false, cancellationToken)).All(i => i.Sent))
            {
                await mikroApiClient.MarkRecoveredAsync(result, document, cancellationToken: cancellationToken);
                return success;
            }

            if (attempt < MikroApiRecoveryAttemptCount)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(MikroApiRecoveryDelayMilliseconds * attempt), cancellationToken);
            }
        }

        throw new InvalidOperationException($"Mikro API gönderim işaretleri doğrulanamadı. Belge={document}");
    }
}

internal sealed record AxataOrderSentFlagMarkResult(int LineCount, string WriteChannel);
