using System.Globalization;
using System.ServiceModel;
using System.Data;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using Microsoft.Extensions.Options;
using FurpaMerkezApi.Infrastructure.Persistence.Axata;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AxataInbound = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu.ServiceReferences.Main.WMSServiceCore.Models.Inbounds;
using AxataMain = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu.ServiceReferences.Main;
using AxataModels = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu.ServiceReferences.Main.WMSServiceCore.Models;
using AxataOutbound = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu.ServiceReferences.Main.WMSServiceCore.Models.Outbound;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

internal sealed class AxataSynchronizationLiveTransportService(
    IOptionsMonitor<AxataSynchronizationOptions> options,
    AxataDbContext axataDbContext,
    AxataOrderSentFlagService sentFlagService,
    ILogger<AxataSynchronizationLiveTransportService> logger)
{
    private const string DefaultBranchCode = "01";
    private const string DefaultExternalChannel = "01";
    private const string DefaultActionCode = "01";
    private const string DefaultFormType = "0";
    private const string DefaultAddressCode = "01";
    private const string DefaultOutboundOperationName = "addOutboundOrder";
    private const string DefaultInboundOperationName = "addInboundOrder";
    private const string DefaultOutboundMovementCode = "C01";
    private const string DefaultCustomerOutboundMovementCode = "C02";
    private const string DefaultInboundMovementCode = "G01";
    private const string DefaultWarehouseInboundMovementCode = "G02";
    private const string DefaultFirmMasterOperationName = "addFirmMaster";
    private const string DefaultFirmAddressOperationName = "addFirmAddress";
    private const double MaximumOutboundLineQuantity = 10_000_000d;
    private const double MaximumInboundLineQuantity = 50_000_000d;
    private const int OutboundOrderLockTimeoutMilliseconds = 30000;

    public async Task<AxataLiveDispatchResult> DispatchFirmMasterAsync(
        AxataSynchronizationTaskExecutionContext context,
        FirmMasterPayloadItem item,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration();
        var (masterOperationName, addressOperationName) = ResolveFirmOperationNames(context.Definition.Code);
        var payload = BuildFirmMasterPayload(item);
        var addressPayload = BuildFirmAddressPayload(item);
        var masterResponse = await AddFirmMasterAsync(
            configuration,
            masterOperationName,
            payload,
            cancellationToken);
        var masterServiceResponse = ToServiceResponse(masterResponse.State, masterResponse.Message, masterOperationName);

        if (!masterServiceResponse.IsSuccess)
        {
            return new AxataLiveDispatchResult(
                masterOperationName,
                configuration.MainEndpointUrl,
                false,
                masterServiceResponse.State,
                masterServiceResponse.Message,
                AxataSynchronizationPayloadFactory.Serialize(payload),
                AxataSynchronizationPayloadFactory.Serialize(payload),
                SerializeResponsePayload(masterOperationName, masterResponse.State, masterResponse.Message, masterResponse.ProcessResults),
                [$"Firma master kaydi `{masterOperationName}` ile gonderildi ancak AXATA basarisiz dondu."]);
        }

        var addressResponse = await AddFirmAddressAsync(
            configuration,
            addressOperationName,
            addressPayload,
            cancellationToken);
        var addressServiceResponse = ToServiceResponse(addressResponse.State, addressResponse.Message, addressOperationName);
        var isSuccess = masterServiceResponse.IsSuccess && addressServiceResponse.IsSuccess;

        return new AxataLiveDispatchResult(
            $"{masterOperationName}+{addressOperationName}",
            configuration.MainEndpointUrl,
            isSuccess,
            isSuccess ? addressServiceResponse.State : addressServiceResponse.State,
            isSuccess
                ? $"{masterServiceResponse.Message} / {addressServiceResponse.Message}"
                : addressServiceResponse.Message,
            AxataSynchronizationPayloadFactory.Serialize(new { master = payload, address = addressPayload }),
            AxataSynchronizationPayloadFactory.Serialize(new { master = payload, address = addressPayload }),
            AxataSynchronizationPayloadFactory.Serialize(new
            {
                master = new
                {
                    operationName = masterOperationName,
                    masterResponse.State,
                    masterResponse.Message,
                    masterResponse.ProcessResults
                },
                address = new
                {
                    operationName = addressOperationName,
                    addressResponse.State,
                    addressResponse.Message,
                    addressResponse.ProcessResults
                }
            }),
            [
                $"Firma master `{masterOperationName}` ve adres `{addressOperationName}` WCF client ile gonderildi.",
                $"Cari kodu {item.CustomerCode} kullanildi."
            ]);
    }

    public async Task<AxataLiveDispatchResult> DispatchWarehouseOrderAsync(
        AxataSynchronizationTaskExecutionContext context,
        WarehouseOrderDetailDto detail,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration();
        var operationName = ResolveOperationName(context.Definition.Code, DefaultOutboundOperationName);
        var payload = BuildOutboundOrderPayload(detail);

        return await ExecuteWithOutboundOrderLockAsync(
            payload.MovementCode,
            payload.DocumentNumber,
            async () =>
            {
                var existingOrder = await GetAxataOutboundOrderPresenceAsync(payload, cancellationToken);
                if (existingOrder.MatchesPayload)
                {
                    logger.LogInformation(
                        "AXATA C01 order {DocumentNumber} already exists. Duplicate dispatch was skipped and Mikro sent flag will be reconciled.",
                        payload.DocumentNumber);
                    return BuildExistingOutboundOrderResult(configuration, payload);
                }

                EnsureNoOutboundOrderConflict(payload, existingOrder);

                ValidateOutboundOrderPayload(payload);
                await sentFlagService.ValidateBeforeSendAsync(
                    AxataOrderSnapshot.From(detail, WarehouseOrderListDirection.Received), cancellationToken);

                try
                {
                    var response = await AddOutboundOrderAsync(
                        configuration,
                        operationName,
                        payload,
                        cancellationToken);
                    var serviceResponse = ToServiceResponse(response.State, response.Message, operationName);

                    var persisted = await RecoverExistingOutboundOrderAsync(payload, cancellationToken);
                    if (!serviceResponse.IsSuccess && persisted)
                    {
                        logger.LogWarning(
                            "AXATA C01 dispatch for {DocumentNumber} returned State={State}, but the order was found in AXATA. Mikro sent flag will be reconciled.",
                            payload.DocumentNumber,
                            response.State);
                        return BuildExistingOutboundOrderResult(configuration, payload);
                    }

                    if (serviceResponse.IsSuccess && !persisted)
                    {
                        throw new AxataOutboundOrderValidationException(
                            BuildPersistenceVerificationFailureMessage(payload));
                    }

                    return new AxataLiveDispatchResult(
                        operationName,
                        configuration.MainEndpointUrl,
                        serviceResponse.IsSuccess,
                        serviceResponse.State,
                        serviceResponse.Message,
                        AxataSynchronizationPayloadFactory.Serialize(payload),
                        AxataSynchronizationPayloadFactory.Serialize(payload),
                        SerializeResponsePayload(operationName, response.State, response.Message, response.ProcessResults),
                        [
                            $"Task icin yapilandirilmis AXATA operasyonu `{operationName}` WCF client ile gonderildi.",
                            $"Hareket kodu {payload.MovementCode} ve belge {payload.DocumentNumber} kullanildi.",
                        ]);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not AxataOutboundOrderValidationException)
                {
                    if (await RecoverExistingOutboundOrderAsync(payload, cancellationToken))
                    {
                        logger.LogWarning(
                            exception,
                            "AXATA C01 dispatch for {DocumentNumber} returned an uncertain result, but the order was found in AXATA. Mikro sent flag will be reconciled.",
                            payload.DocumentNumber);
                        return BuildExistingOutboundOrderResult(configuration, payload);
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    internal static void ValidateOutboundOrderPayload(AxataLegacyOutboundOrderPayload payload)
    {
        if (payload.Lines.Count == 0)
        {
            throw new AxataOutboundOrderValidationException(
                $"AXATA {payload.MovementCode} belgesi satirsiz gonderilemez. Belge={payload.DocumentNumber}");
        }

        var invalidLine = payload.Lines.FirstOrDefault(line =>
            string.IsNullOrWhiteSpace(line.S01SKU) ||
            !double.IsFinite(line.S01MIKT) ||
            line.S01MIKT <= 0d ||
            line.S01MIKT > MaximumOutboundLineQuantity);
        if (invalidLine is not null)
        {
            throw new AxataOutboundOrderValidationException(
                $"AXATA {payload.MovementCode} satiri gecersiz. Belge={payload.DocumentNumber}, Satir={invalidLine.S01KALN}, Stok={invalidLine.S01SKU}, Miktar={invalidLine.S01MIKT:0.###}. Miktar 0'dan buyuk ve {MaximumOutboundLineQuantity:0} veya daha az olmalidir.");
        }
    }

    private async Task<AxataOutboundOrderPresence> GetAxataOutboundOrderPresenceAsync(
        AxataLegacyOutboundOrderPayload payload,
        CancellationToken cancellationToken)
    {
        var headers = await axataDbContext.ENT000s
            .AsNoTracking()
            .Where(header =>
                header.S00TESN != null &&
                header.S00TESN.Trim() == payload.DocumentNumber &&
                ((header.S00HTP1 != null && header.S00HTP1.Trim() == payload.MovementCode) ||
                 (header.S00HTP2 != null && header.S00HTP2.Trim() == payload.MovementCode)))
            .Select(header => new AxataExistingOutboundOrderHeader(
                header.S00SKOD,
                header.S00SMUS,
                header.S00TMUS))
            .ToListAsync(cancellationToken);
        var lines = await axataDbContext.ENT001s
            .AsNoTracking()
            .Where(line =>
                line.S01TESL != null &&
                line.S01TESL.Trim() == payload.DocumentNumber)
            .Select(line => new AxataExistingOutboundOrderLine(
                line.S01KALN,
                line.S01SKU,
                line.S01MIKT,
                line.S01DEPO))
            .ToListAsync(cancellationToken);

        return new AxataOutboundOrderPresence(
            headers.Count > 0,
            lines.Count,
            MatchesExistingOutboundOrder(payload, headers, lines),
            headers.Select(header => NormalizeAxataValue(header.SourceCustomerCode))
                .FirstOrDefault(value => value.Length > 0));
    }

    private async Task<bool> RecoverExistingOutboundOrderAsync(
        AxataLegacyOutboundOrderPayload payload,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var presence = await GetAxataOutboundOrderPresenceAsync(payload, cancellationToken);
            if (presence.MatchesPayload)
            {
                return true;
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }

        return false;
    }

    internal static bool MatchesExistingOutboundOrder(
        AxataLegacyOutboundOrderPayload payload,
        IReadOnlyCollection<AxataExistingOutboundOrderHeader> headers,
        IReadOnlyCollection<AxataExistingOutboundOrderLine> lines)
    {
        var headerMatches = headers.Any(header =>
            ValuesEqual(header.BranchCode, payload.Master.S00SKOD) &&
            ValuesEqual(header.SourceCustomerCode, payload.Master.S00SMUS) &&
            ValuesEqual(header.TargetCustomerCode, payload.Master.S00TMUS));
        if (!headerMatches || lines.Count < payload.Lines.Count)
        {
            return false;
        }

        // AXATA legacy tables do not expose a header-line foreign key. When the same
        // document number has multiple headers, lines from every header are returned
        // together; verify the expected payload as a multiset within that shared pool.
        // A normal single-header document must still match line-for-line.
        var hasMultipleHeaders = headers.Count > 1;
        if (!hasMultipleHeaders && lines.Count != payload.Lines.Count)
        {
            return false;
        }

        var remainingLines = lines.ToList();
        foreach (var expected in payload.Lines)
        {
            var matchIndex = remainingLines.FindIndex(existing =>
                ValuesEqual(existing.LineNo, expected.S01KALN.ToString(CultureInfo.InvariantCulture)) &&
                ValuesEqual(existing.StockCode, expected.S01SKU) &&
                ValuesEqual(existing.WarehouseCode, expected.S01DEPO) &&
                existing.Quantity.HasValue && Math.Abs(existing.Quantity.Value - Convert.ToDecimal(expected.S01MIKT, CultureInfo.InvariantCulture)) <= 0.000001m);
            if (matchIndex < 0)
            {
                return false;
            }

            remainingLines.RemoveAt(matchIndex);
        }

        return hasMultipleHeaders || remainingLines.Count == 0;
    }

    private static string BuildOutboundOrderConflictMessage(
        AxataLegacyOutboundOrderPayload payload,
        AxataOutboundOrderPresence presence) =>
        $"AXATA {payload.MovementCode} belge numarasi baska bir icerikle zaten kullaniliyor. " +
        $"Belge={payload.DocumentNumber}, BeklenenCari={payload.Master.S00SMUS}, " +
        $"AXATACari={presence.ExistingCustomerCode ?? "-"}, BeklenenSatir={payload.Lines.Count}, " +
        $"AXATASatir={presence.LineCount}. Mikro gonderim bayragi kapatilmadi; evrak numarasi/cari/kalemler incelenmelidir.";

    internal static void EnsureNoOutboundOrderConflict(
        AxataLegacyOutboundOrderPayload payload,
        AxataOutboundOrderPresence presence)
    {
        if (!presence.HeaderExists && presence.LineCount == 0)
        {
            return;
        }

        throw new AxataOutboundOrderValidationException(
            BuildOutboundOrderConflictMessage(payload, presence) +
            " AXATA yazimi durduruldu; mevcut kayit duzeltilmeden ayni belge numarasi tekrar kullanilamaz.");
    }

    private static bool ValuesEqual(string? left, string? right) =>
        string.Equals(
            NormalizeAxataValue(left),
            NormalizeAxataValue(right),
            StringComparison.OrdinalIgnoreCase);

    private static string NormalizeAxataValue(string? value) => value?.Trim() ?? string.Empty;

    private static AxataLiveDispatchResult BuildExistingOutboundOrderResult(
        AxataSynchronizationLiveTransportConfiguration configuration,
        AxataLegacyOutboundOrderPayload payload) =>
        new(
            "reconcileExistingOutboundOrder",
            configuration.MainEndpointUrl,
            true,
            1,
            "Belge AXATA'da zaten bulundu; tekrar gonderilmedi.",
            AxataSynchronizationPayloadFactory.Serialize(payload),
            AxataSynchronizationPayloadFactory.Serialize(payload),
            AxataSynchronizationPayloadFactory.Serialize(new
            {
                state = 1,
                message = $"Existing AXATA {payload.MovementCode} order was reconciled without another dispatch."
            }),
            [
                $"{payload.DocumentNumber} AXATA ENT000 tarafinda zaten bulundugu icin ikinci kez gonderilmedi.",
                "Mikro gonderim bayragi cagiran servis tarafindan yeniden uzlastirilacak."
            ]);

    private static string BuildPersistenceVerificationFailureMessage(
        AxataLegacyOutboundOrderPayload payload) =>
        $"AXATA {payload.MovementCode} servisi basarili yanit verdi ancak {payload.DocumentNumber} belgesi ENT000/ENT001 tablolarinda ayni cari ve kalemlerle dogrulanamadi. Mikro gonderim bayragi kapatilmadi.";

    private async Task<T> ExecuteWithOutboundOrderLockAsync<T>(
        string movementCode,
        string documentNumber,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        var connection = axataDbContext.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await axataDbContext.Database.OpenConnectionAsync(cancellationToken);
        }

        var resource = $"FurpaMerkezApi:AXATA:{movementCode}:{documentNumber}";
        try
        {
            await using var acquireCommand = connection.CreateCommand();
            acquireCommand.CommandText = "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @timeout; SELECT @result;";
            var resourceParameter = acquireCommand.CreateParameter();
            resourceParameter.ParameterName = "@resource";
            resourceParameter.Value = resource;
            acquireCommand.Parameters.Add(resourceParameter);
            var timeoutParameter = acquireCommand.CreateParameter();
            timeoutParameter.ParameterName = "@timeout";
            timeoutParameter.Value = OutboundOrderLockTimeoutMilliseconds;
            acquireCommand.Parameters.Add(timeoutParameter);
            var lockResult = Convert.ToInt32(
                await acquireCommand.ExecuteScalarAsync(cancellationToken),
                CultureInfo.InvariantCulture);
            if (lockResult < 0)
            {
                throw new TimeoutException(
                    $"AXATA {movementCode} belge kilidi alinamadi. Belge={documentNumber}, Sonuc={lockResult}");
            }

            try
            {
                return await action();
            }
            finally
            {
                await using var releaseCommand = connection.CreateCommand();
                releaseCommand.CommandText = "EXEC sys.sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';";
                var releaseResourceParameter = releaseCommand.CreateParameter();
                releaseResourceParameter.ParameterName = "@resource";
                releaseResourceParameter.Value = resource;
                releaseCommand.Parameters.Add(releaseResourceParameter);
                await releaseCommand.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
        finally
        {
            if (openedHere)
            {
                await axataDbContext.Database.CloseConnectionAsync();
            }
        }
    }

    public async Task<AxataLiveDispatchResult> DispatchCustomerOutboundOrderAsync(
        AxataSynchronizationTaskExecutionContext context,
        CompanyOrderDetailDto detail,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration();
        var operationName = ResolveOperationName(context.Definition.Code, DefaultOutboundOperationName);
        var payload = BuildCustomerOutboundOrderPayload(detail);

        return await ExecuteWithOutboundOrderLockAsync(
            payload.MovementCode,
            payload.DocumentNumber,
            async () =>
            {
                var existingOrder = await GetAxataOutboundOrderPresenceAsync(payload, cancellationToken);
                if (existingOrder.MatchesPayload)
                {
                    logger.LogInformation(
                        "AXATA C02 order {DocumentNumber} already exists. Duplicate dispatch was skipped and Mikro sent flag will be reconciled.",
                        payload.DocumentNumber);
                    return BuildExistingOutboundOrderResult(configuration, payload);
                }

                EnsureNoOutboundOrderConflict(payload, existingOrder);

                ValidateOutboundOrderPayload(payload);
                await sentFlagService.ValidateBeforeSendAsync(
                    AxataOrderSnapshot.From(detail, CompanyOrderListDirection.Received), cancellationToken);

                try
                {
                    var response = await AddOutboundOrderAsync(
                        configuration,
                        operationName,
                        payload,
                        cancellationToken);
                    var serviceResponse = ToServiceResponse(response.State, response.Message, operationName);

                    var persisted = await RecoverExistingOutboundOrderAsync(payload, cancellationToken);
                    if (!serviceResponse.IsSuccess && persisted)
                    {
                        logger.LogWarning(
                            "AXATA C02 dispatch for {DocumentNumber} returned State={State}, but the order was found in AXATA. Mikro sent flag will be reconciled.",
                            payload.DocumentNumber,
                            response.State);
                        return BuildExistingOutboundOrderResult(configuration, payload);
                    }

                    if (serviceResponse.IsSuccess && !persisted)
                    {
                        throw new AxataOutboundOrderValidationException(
                            BuildPersistenceVerificationFailureMessage(payload));
                    }

                    return new AxataLiveDispatchResult(
                        operationName,
                        configuration.MainEndpointUrl,
                        serviceResponse.IsSuccess,
                        serviceResponse.State,
                        serviceResponse.Message,
                        AxataSynchronizationPayloadFactory.Serialize(payload),
                        AxataSynchronizationPayloadFactory.Serialize(payload),
                        SerializeResponsePayload(operationName, response.State, response.Message, response.ProcessResults),
                        [
                            $"Task icin yapilandirilmis AXATA operasyonu `{operationName}` WCF client ile gonderildi.",
                            $"Hareket kodu {payload.MovementCode} ve belge {payload.DocumentNumber} kullanildi.",
                            $"C02 alici/musteri kodu {detail.Header.CustomerCode} olarak gonderildi.",
                        ]);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not AxataOutboundOrderValidationException)
                {
                    if (await RecoverExistingOutboundOrderAsync(payload, cancellationToken))
                    {
                        logger.LogWarning(
                            exception,
                            "AXATA C02 dispatch for {DocumentNumber} returned an uncertain result, but the order was found in AXATA. Mikro sent flag will be reconciled.",
                            payload.DocumentNumber);
                        return BuildExistingOutboundOrderResult(configuration, payload);
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    public async Task<AxataLiveDispatchResult> DispatchCompanyReceivingAsync(
        AxataSynchronizationTaskExecutionContext context,
        CompanyOrderDetailDto detail,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration();
        var operationName = ResolveOperationName(context.Definition.Code, DefaultInboundOperationName);
        var payload = BuildInboundOrderPayload(detail);

        return await DispatchInboundOrderAsync(
            configuration,
            operationName,
            payload,
            AxataOrderSnapshot.From(detail, CompanyOrderListDirection.Issued),
            $"G01 satici/tedarikci kodu {detail.Header.CustomerCode} olarak gonderildi.",
            cancellationToken);
    }

    public async Task<AxataLiveDispatchResult> DispatchWarehouseInboundOrderAsync(
        AxataSynchronizationTaskExecutionContext context,
        WarehouseOrderDetailDto detail,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration();
        var operationName = ResolveOperationName(context.Definition.Code, DefaultInboundOperationName);
        var payload = BuildWarehouseInboundOrderPayload(detail);

        return await DispatchInboundOrderAsync(
            configuration,
            operationName,
            payload,
            AxataOrderSnapshot.From(detail, WarehouseOrderListDirection.Issued),
            $"G02 firma/depo kodu kaynak depo {detail.Header.OutWarehouseNo} olarak gonderildi.",
            cancellationToken);
    }

    private async Task<AxataLiveDispatchResult> DispatchInboundOrderAsync(
        AxataSynchronizationLiveTransportConfiguration configuration,
        string operationName,
        AxataLegacyInboundOrderPayload payload,
        AxataOrderSnapshot snapshot,
        string detailNote,
        CancellationToken cancellationToken) =>
        await ExecuteWithOutboundOrderLockAsync(
            payload.MovementCode,
            payload.DocumentNumber,
            async () =>
            {
                var existingOrder = await GetAxataInboundOrderPresenceAsync(payload, cancellationToken);
                if (existingOrder.MatchesPayload)
                {
                    logger.LogInformation(
                        "AXATA {MovementCode} inbound order {DocumentNumber} already exists. Duplicate dispatch was skipped and Mikro sent flag will be reconciled.",
                        payload.MovementCode,
                        payload.DocumentNumber);
                    return BuildExistingInboundOrderResult(configuration, payload);
                }

                if (existingOrder.HeaderExists || existingOrder.LineCount > 0)
                {
                    throw new AxataOutboundOrderValidationException(
                        $"AXATA {payload.MovementCode} belgesi eksik/eslesmeyen durumda. Belge={payload.DocumentNumber}, Baslik={existingOrder.HeaderExists}, Satir={existingOrder.LineCount}. Yeni gonderim yapilmadi; AXATA ENT013_MST/ENT013 kaydi incelenmelidir.");
                }

                ValidateInboundOrderPayload(payload);
                await sentFlagService.ValidateBeforeSendAsync(snapshot, cancellationToken);

                try
                {
                    var response = await AddInboundOrderAsync(
                        configuration,
                        operationName,
                        payload,
                        cancellationToken);
                    var serviceResponse = ToServiceResponse(response.State, response.Message, operationName);

                    var persisted = await RecoverExistingInboundOrderAsync(payload, cancellationToken);
                    if (serviceResponse.IsSuccess && !persisted)
                    {
                        throw new AxataOutboundOrderValidationException(
                            $"AXATA {payload.MovementCode} {payload.DocumentNumber} için {payload.Lines.Count} satır doğrulanamadı. Mikro işaretlenmedi.");
                    }

                    if (!serviceResponse.IsSuccess && persisted)
                    {
                        logger.LogWarning(
                            "AXATA {MovementCode} dispatch for {DocumentNumber} returned State={State}, but the inbound order was found in AXATA. Mikro sent flag will be reconciled.",
                            payload.MovementCode,
                            payload.DocumentNumber,
                            response.State);
                        return BuildExistingInboundOrderResult(configuration, payload);
                    }

                    return new AxataLiveDispatchResult(
                        operationName,
                        configuration.MainEndpointUrl,
                        serviceResponse.IsSuccess,
                        serviceResponse.State,
                        serviceResponse.Message,
                        AxataSynchronizationPayloadFactory.Serialize(payload),
                        AxataSynchronizationPayloadFactory.Serialize(payload),
                        SerializeResponsePayload(operationName, response.State, response.Message, response.ProcessResults),
                        [
                            $"Task icin yapilandirilmis AXATA operasyonu `{operationName}` WCF client ile gonderildi.",
                            $"Hareket kodu {payload.MovementCode} ve belge {payload.DocumentNumber} kullanildi.",
                            detailNote
                        ]);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not AxataOutboundOrderValidationException)
                {
                    if (await RecoverExistingInboundOrderAsync(payload, cancellationToken))
                    {
                        logger.LogWarning(
                            exception,
                            "AXATA {MovementCode} dispatch for {DocumentNumber} returned an uncertain result, but the inbound order was found in AXATA. Mikro sent flag will be reconciled.",
                            payload.MovementCode,
                            payload.DocumentNumber);
                        return BuildExistingInboundOrderResult(configuration, payload);
                    }

                    throw;
                }
            },
            cancellationToken);

    internal static void ValidateInboundOrderPayload(AxataLegacyInboundOrderPayload payload)
    {
        if (payload.Lines.Count == 0)
        {
            throw new AxataOutboundOrderValidationException(
                $"AXATA {payload.MovementCode} belgesi satirsiz gonderilemez. Belge={payload.DocumentNumber}");
        }

        var invalidLine = payload.Lines.FirstOrDefault(line =>
            string.IsNullOrWhiteSpace(line.S13SKU) ||
            !double.IsFinite(line.S13MIKT) ||
            line.S13MIKT <= 0d ||
            line.S13MIKT > MaximumInboundLineQuantity);
        if (invalidLine is not null)
        {
            throw new AxataOutboundOrderValidationException(
                $"AXATA {payload.MovementCode} satiri gecersiz. Belge={payload.DocumentNumber}, Satir={invalidLine.S13KALN}, Stok={invalidLine.S13SKU}, Miktar={invalidLine.S13MIKT:0.###}. Miktar 0'dan buyuk ve {MaximumInboundLineQuantity:0} veya daha az olmalidir.");
        }
    }

    private async Task<AxataOutboundOrderPresence> GetAxataInboundOrderPresenceAsync(
        AxataLegacyInboundOrderPayload payload, CancellationToken cancellationToken)
    {
        var firms = await axataDbContext.ENT013_MSTs.AsNoTracking()
            .Where(h => h.S13BNUM != null && h.S13BNUM.Trim() == payload.DocumentNumber &&
                        h.S13HKOD != null && h.S13HKOD.Trim() == payload.MovementCode)
            .Select(h => h.S13FIRM)
            .ToListAsync(cancellationToken);
        var lines = await axataDbContext.ENT013s.AsNoTracking()
            .Where(l => l.S13BNUM != null && l.S13BNUM.Trim() == payload.DocumentNumber &&
                        l.S13HKOD != null && l.S13HKOD.Trim() == payload.MovementCode)
            .Select(l => new AxataExistingInboundOrderLine(l.S13KALN, l.S13SKU, l.S13FIRM, l.S13MIKT))
            .ToListAsync(cancellationToken);

        return new(firms.Count > 0, lines.Count, MatchesExistingInboundOrder(payload, firms, lines));
    }

    internal static bool MatchesExistingInboundOrder(
        AxataLegacyInboundOrderPayload payload, IReadOnlyList<string?> firms,
        IReadOnlyCollection<AxataExistingInboundOrderLine> lines)
    {
        if (firms.Count != 1 || !ValuesEqual(firms[0], payload.Master.S13FIRM) ||
            lines.Count == 0 || lines.Count != payload.Lines.Count)
        {
            return false;
        }

        var expected = new Dictionary<string, AxataLegacyInboundOrderLine>();
        foreach (var line in payload.Lines)
        {
            if (!expected.TryAdd(line.S13KALN.ToString(CultureInfo.InvariantCulture), line))
            {
                return false;
            }
        }

        return lines.All(line =>
            expected.Remove(NormalizeAxataValue(line.LineNo), out var item) &&
            ValuesEqual(line.StockCode, item.S13SKU) && ValuesEqual(line.Firm, item.S13FIRM) &&
            line.Quantity == decimal.Round((decimal)item.S13MIKT, 3, MidpointRounding.AwayFromZero));
    }

    private async Task<bool> RecoverExistingInboundOrderAsync(
        AxataLegacyInboundOrderPayload payload, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var presence = await GetAxataInboundOrderPresenceAsync(payload, cancellationToken);
            if (presence.MatchesPayload)
            {
                return true;
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }

        return false;
    }

    private static AxataLiveDispatchResult BuildExistingInboundOrderResult(
        AxataSynchronizationLiveTransportConfiguration configuration,
        AxataLegacyInboundOrderPayload payload) =>
        new(
            "reconcileExistingInboundOrder",
            configuration.MainEndpointUrl,
            true,
            1,
            "Belge AXATA'da zaten bulundu; tekrar gonderilmedi.",
            AxataSynchronizationPayloadFactory.Serialize(payload),
            AxataSynchronizationPayloadFactory.Serialize(payload),
            AxataSynchronizationPayloadFactory.Serialize(new
            {
                state = 1,
                message = $"Existing AXATA {payload.MovementCode} inbound order was reconciled without another dispatch."
            }),
            [
                $"{payload.DocumentNumber} AXATA ENT013_MST tarafinda zaten bulundugu icin ikinci kez gonderilmedi.",
                "Mikro gonderim bayragi cagiran servis tarafindan yeniden uzlastirilacak."
            ]);

    private AxataSynchronizationLiveTransportConfiguration GetRequiredConfiguration()
    {
        var currentOptions = options.CurrentValue;

        if (string.IsNullOrWhiteSpace(currentOptions.MainEndpointUrl))
        {
            throw new InvalidOperationException("AXATA main endpoint url is not configured.");
        }

        if (string.IsNullOrWhiteSpace(currentOptions.Username))
        {
            throw new InvalidOperationException("AXATA username is not configured.");
        }

        if (string.IsNullOrWhiteSpace(currentOptions.Password))
        {
            throw new InvalidOperationException(
                "AXATA password is not configured. Live dispatch requires AxataSynchronization:Password.");
        }

        return new AxataSynchronizationLiveTransportConfiguration(
            currentOptions.MainEndpointUrl,
            currentOptions.Username,
            currentOptions.Password);
    }

    private static AxataLegacyOutboundOrderPayload BuildOutboundOrderPayload(WarehouseOrderDetailDto detail)
    {
        var documentNumber = BuildDocumentNumber(detail.Header.DocumentSerie, detail.Header.DocumentOrderNo);
        var movementCode = DefaultOutboundMovementCode;
        var depotCode = detail.Header.OutWarehouseNo.ToString(CultureInfo.InvariantCulture);

        return new AxataLegacyOutboundOrderPayload(
            documentNumber,
            movementCode,
            new AxataLegacyOutboundOrderMaster(
                DefaultBranchCode,
                documentNumber,
                DefaultExternalChannel,
                detail.Header.OutWarehouseNo.ToString(CultureInfo.InvariantCulture),
                detail.Header.InWarehouseNo.ToString(CultureInfo.InvariantCulture),
                DefaultAddressCode,
                DefaultFormType,
                depotCode,
                movementCode,
                movementCode),
            detail.Items
                .OrderBy(item => item.LineNo)
                .Select(item => new AxataLegacyOutboundOrderLine(
                    DefaultBranchCode,
                    documentNumber,
                    item.LineNo,
                    item.StockCode,
                    item.RemainingQuantity > 0d ? item.RemainingQuantity : item.Quantity,
                    depotCode))
                .ToArray());
    }

    private static AxataLegacyOutboundOrderPayload BuildCustomerOutboundOrderPayload(CompanyOrderDetailDto detail)
    {
        var documentNumber = BuildDocumentNumber(detail.Header.DocumentSerie, detail.Header.DocumentOrderNo);
        var movementCode = DefaultCustomerOutboundMovementCode;
        var depotCode = DefaultBranchCode;

        return new AxataLegacyOutboundOrderPayload(
            documentNumber,
            movementCode,
            new AxataLegacyOutboundOrderMaster(
                DefaultBranchCode,
                documentNumber,
                DefaultExternalChannel,
                detail.Header.CustomerCode,
                detail.Header.CustomerCode,
                DefaultAddressCode,
                DefaultFormType,
                string.Empty,
                movementCode,
                movementCode),
            detail.Items
                .OrderBy(item => item.LineNo)
                .Where(item => AxataOrderSnapshot.IncludeCompanyLine(item, CompanyOrderListDirection.Received))
                .Select(item => new AxataLegacyOutboundOrderLine(
                    DefaultBranchCode,
                    documentNumber,
                    item.LineNo,
                    item.StockCode,
                    item.RemainingQuantity,
                    depotCode))
                .ToArray());
    }

    private static AxataFirmMasterPayload BuildFirmMasterPayload(FirmMasterPayloadItem item) =>
        new(
            new AxataFirmMasterFields(
                DefaultBranchCode,
                item.CustomerCode,
                2m,
                Truncate(item.DisplayName, 20),
                Truncate(item.DisplayName, 100),
                Truncate(item.AddressLine1, 100),
                Truncate(item.AddressLine2, 100),
                string.Empty,
                Truncate(item.TaxOfficeNo, 25),
                Truncate(item.TaxNumber, 25),
                Truncate(item.Email, 100),
                Truncate(item.MobilePhone, 25)));

    private static AxataFirmAddressPayload BuildFirmAddressPayload(FirmMasterPayloadItem item) =>
        new(
            new AxataFirmAddressFields(
                DefaultBranchCode,
                DefaultAddressCode,
                item.CustomerCode,
                Truncate(item.AddressLine1, 100),
                Truncate(item.AddressLine2, 100),
                string.Empty));

    private static AxataLegacyInboundOrderPayload BuildInboundOrderPayload(CompanyOrderDetailDto detail)
    {
        var documentNumber = BuildDocumentNumber(detail.Header.DocumentSerie, detail.Header.DocumentOrderNo);
        var movementCode = DefaultInboundMovementCode;
        var orderDate = detail.Header.DocumentDate.Date;
        var deliveryDate = (detail.Header.DeliveryDate ?? detail.Header.DocumentDate).Date;

        return new AxataLegacyInboundOrderPayload(
            documentNumber,
            movementCode,
            new AxataLegacyInboundOrderMaster(
                DefaultBranchCode,
                movementCode,
                documentNumber,
                DefaultActionCode,
                detail.Header.CustomerCode,
                orderDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                deliveryDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
            detail.Items
                .OrderBy(item => item.LineNo)
                .Where(item => AxataOrderSnapshot.IncludeCompanyLine(item, CompanyOrderListDirection.Issued))
                .Select(item => new AxataLegacyInboundOrderLine(
                    DefaultBranchCode,
                    movementCode,
                    documentNumber,
                    DefaultActionCode,
                    item.LineNo,
                    item.StockCode,
                    detail.Header.CustomerCode,
                    item.RemainingQuantity > 0d ? item.RemainingQuantity : item.Quantity,
                    orderDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                    deliveryDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)))
                .ToArray());
    }

    private static AxataLegacyInboundOrderPayload BuildWarehouseInboundOrderPayload(WarehouseOrderDetailDto detail)
    {
        var documentNumber = BuildDocumentNumber(detail.Header.DocumentSerie, detail.Header.DocumentOrderNo);
        var movementCode = DefaultWarehouseInboundMovementCode;
        var firmCode = detail.Header.OutWarehouseNo.ToString(CultureInfo.InvariantCulture);
        var orderDate = detail.Header.DocumentDate.Date;
        var deliveryDate = (detail.Header.DeliveryDate ?? detail.Header.DocumentDate).Date;

        return new AxataLegacyInboundOrderPayload(
            documentNumber,
            movementCode,
            new AxataLegacyInboundOrderMaster(
                DefaultBranchCode,
                movementCode,
                documentNumber,
                DefaultActionCode,
                firmCode,
                orderDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                deliveryDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
            detail.Items
                .OrderBy(item => item.LineNo)
                .Select(item => new AxataLegacyInboundOrderLine(
                    DefaultBranchCode,
                    movementCode,
                    documentNumber,
                    DefaultActionCode,
                    item.LineNo,
                    item.StockCode,
                    firmCode,
                    item.RemainingQuantity > 0d ? item.RemainingQuantity : item.Quantity,
                    orderDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                    deliveryDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)))
                .ToArray());
    }

    private static async Task<AxataWcfDispatchResponse> AddOutboundOrderAsync(
        AxataSynchronizationLiveTransportConfiguration configuration,
        string operationName,
        AxataLegacyOutboundOrderPayload payload,
        CancellationToken cancellationToken)
    {
        var client = CreateMainClient(configuration.MainEndpointUrl);
        var order = ToWcfOutboundOrder(payload);

        try
        {
            if (operationName.Equals("addOutboundOrderV2", StringComparison.OrdinalIgnoreCase))
            {
                var response = await client
                    .addOutboundOrderV2Async(
                        new AxataMain.addOutboundOrder_Req1(
                            configuration.Username,
                            configuration.Password,
                            [order]))
                    .WaitAsync(cancellationToken);

                CloseWcfClient(client);
                return new AxataWcfDispatchResponse(response.state, response.message, response.processResult);
            }

            if (operationName.Equals(DefaultOutboundOperationName, StringComparison.OrdinalIgnoreCase))
            {
                var response = await client
                    .addOutboundOrderAsync(
                        new AxataMain.addOutboundOrder_Req(
                            configuration.Username,
                            configuration.Password,
                            [order]))
                    .WaitAsync(cancellationToken);

                CloseWcfClient(client);
                return new AxataWcfDispatchResponse(response.state, response.message, response.processResult);
            }

            throw new NotSupportedException(
                $"AXATA WCF outbound dispatch operation '{operationName}' is not supported.");
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }
    }

    private static async Task<AxataWcfDispatchResponse> AddFirmMasterAsync(
        AxataSynchronizationLiveTransportConfiguration configuration,
        string operationName,
        AxataFirmMasterPayload payload,
        CancellationToken cancellationToken)
    {
        if (!operationName.Equals(DefaultFirmMasterOperationName, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"AXATA WCF firm master dispatch operation '{operationName}' is not supported.");
        }

        var client = CreateMainClient(configuration.MainEndpointUrl);
        var firmMaster = ToWcfFirmMaster(payload);

        try
        {
            var response = await client
                .addFirmMasterAsync(
                    new AxataMain.addFirmMaster_Req(
                        configuration.Username,
                        configuration.Password,
                        [firmMaster]))
                .WaitAsync(cancellationToken);

            CloseWcfClient(client);
            return new AxataWcfDispatchResponse(response.state, response.message, response.processResult);
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }
    }

    private static async Task<AxataWcfDispatchResponse> AddFirmAddressAsync(
        AxataSynchronizationLiveTransportConfiguration configuration,
        string operationName,
        AxataFirmAddressPayload payload,
        CancellationToken cancellationToken)
    {
        if (!operationName.Equals(DefaultFirmAddressOperationName, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"AXATA WCF firm address dispatch operation '{operationName}' is not supported.");
        }

        var client = CreateMainClient(configuration.MainEndpointUrl);
        var firmAddress = ToWcfFirmAddress(payload);

        try
        {
            var response = await client
                .addFirmAddressAsync(
                    new AxataMain.addFirmAddress_Req(
                        configuration.Username,
                        configuration.Password,
                        [firmAddress]))
                .WaitAsync(cancellationToken);

            CloseWcfClient(client);
            return new AxataWcfDispatchResponse(response.state, response.message, response.processResult);
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }
    }

    private static async Task<AxataWcfDispatchResponse> AddInboundOrderAsync(
        AxataSynchronizationLiveTransportConfiguration configuration,
        string operationName,
        AxataLegacyInboundOrderPayload payload,
        CancellationToken cancellationToken)
    {
        var client = CreateMainClient(configuration.MainEndpointUrl);
        var order = ToWcfInboundOrder(payload);

        try
        {
            if (operationName.Equals("addInboundOrderV2", StringComparison.OrdinalIgnoreCase))
            {
                var response = await client
                    .addInboundOrderV2Async(
                        new AxataMain.addInboundOrder_Req1(
                            configuration.Username,
                            configuration.Password,
                            [order]))
                    .WaitAsync(cancellationToken);

                CloseWcfClient(client);
                return new AxataWcfDispatchResponse(response.state, response.message, response.processResultList);
            }

            if (operationName.Equals(DefaultInboundOperationName, StringComparison.OrdinalIgnoreCase))
            {
                var response = await client
                    .addInboundOrderAsync(
                        new AxataMain.addInboundOrder_Req(
                            configuration.Username,
                            configuration.Password,
                            [order]))
                    .WaitAsync(cancellationToken);

                CloseWcfClient(client);
                return new AxataWcfDispatchResponse(response.state, response.message, response.processResult);
            }

            throw new NotSupportedException(
                $"AXATA WCF inbound dispatch operation '{operationName}' is not supported.");
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }
    }

    private static AxataOutbound.OutboundOrderV1 ToWcfOutboundOrder(AxataLegacyOutboundOrderPayload payload) =>
        new()
        {
            ENT000 = new AxataMain.ENT000
            {
                S00SKOD = payload.Master.S00SKOD,
                S00TESN = payload.Master.S00TESN,
                S00DKAN = payload.Master.S00DKAN,
                S00SMUS = payload.Master.S00SMUS,
                S00TMUS = payload.Master.S00TMUS,
                S00TADR = payload.Master.S00TADR,
                S00FDRM = payload.Master.S00FDRM,
                S00FBLK = payload.Master.S00FBLK,
                S00HTP1 = payload.Master.S00HTP1,
                S00HTP2 = payload.Master.S00HTP2
            },
            ENT001_List = payload.Lines
                .Select(line => new AxataMain.ENT001
                {
                    S01SKOD = line.S01SKOD,
                    S01TESL = line.S01TESL,
                    S01KALN = line.S01KALN.ToString(CultureInfo.InvariantCulture),
                    S01SKU = line.S01SKU,
                    S01MIKT = (decimal)line.S01MIKT,
                    S01DEPO = line.S01DEPO
                })
                .ToArray()
        };

    private static AxataModels.FirmMaster ToWcfFirmMaster(AxataFirmMasterPayload payload) =>
        new()
        {
            ENT002 = new AxataMain.ENT002
            {
                S02SKOD = payload.Fields.S02SKOD,
                S02BAYK = payload.Fields.S02BAYK,
                S02BAYT = payload.Fields.S02BAYT,
                S02MUSK = payload.Fields.S02MUSK,
                S02MUSA = payload.Fields.S02MUSA,
                S02ADR1 = payload.Fields.S02ADR1,
                S02ADR2 = payload.Fields.S02ADR2,
                S02ADR3 = payload.Fields.S02ADR3,
                S02VERD = payload.Fields.S02VERD,
                S02VERN = payload.Fields.S02VERN,
                S02EMAIL = payload.Fields.S02EMAIL,
                S02TEL1 = payload.Fields.S02TEL1
            }
        };

    private static AxataModels.FirmAddress ToWcfFirmAddress(AxataFirmAddressPayload payload) =>
        new()
        {
            ENT002_ADR = new AxataMain.ENT002_ADR
            {
                S02SKOD = payload.Fields.S02SKOD,
                S02SIRA = payload.Fields.S02SIRA,
                S02BAYK = payload.Fields.S02BAYK,
                S02ADR1 = payload.Fields.S02ADR1,
                S02ADR2 = payload.Fields.S02ADR2,
                S02ADR3 = payload.Fields.S02ADR3
            }
        };

    private static AxataInbound.InboundOrderV1 ToWcfInboundOrder(AxataLegacyInboundOrderPayload payload) =>
        new()
        {
            ENT013_MST = new AxataMain.ENT013_MST
            {
                S13SKOD = payload.Master.S13SKOD,
                S13HKOD = payload.Master.S13HKOD,
                S13BNUM = payload.Master.S13BNUM,
                S13AKOD = payload.Master.S13AKOD,
                S13FIRM = payload.Master.S13FIRM,
                S13SIPT = ToAxataDateNumber(payload.Master.S13SIPT),
                S13TEST = ToAxataDateNumber(payload.Master.S13TEST)
            },
            ENT013_List = payload.Lines
                .Select(line => new AxataMain.ENT013
                {
                    S13SKOD = line.S13SKOD,
                    S13HKOD = line.S13HKOD,
                    S13BNUM = line.S13BNUM,
                    S13AKOD = line.S13AKOD,
                    S13KALN = line.S13KALN.ToString(CultureInfo.InvariantCulture),
                    S13SKU = line.S13SKU,
                    S13FIRM = line.S13FIRM,
                    S13MIKT = (decimal)line.S13MIKT,
                    S13SIPT = ToAxataDateNumber(line.S13SIPT),
                    S13TEST = ToAxataDateNumber(line.S13TEST)
                })
                .ToArray()
        };

    private static AxataMain.AxataServicePoolClient CreateMainClient(string endpointUrl) =>
        new(
            AxataMain.AxataServicePoolClient.EndpointConfiguration.BasicHttpBinding_IAxataServicePool,
            endpointUrl);

    private static void CloseWcfClient(ICommunicationObject client)
    {
        if (client.State == CommunicationState.Faulted)
        {
            client.Abort();
            return;
        }

        client.Close();
    }

    private static void AbortWcfClient(ICommunicationObject client)
    {
        if (client.State != CommunicationState.Closed)
        {
            client.Abort();
        }
    }

    private static AxataServiceResponse ToServiceResponse(int? state, string? message, string operationName)
    {
        var isSuccess = !state.HasValue || state.Value == 0;

        return new AxataServiceResponse(
            isSuccess,
            state,
            string.IsNullOrWhiteSpace(message)
                ? $"{operationName} response received."
                : message.Trim());
    }

    private static string SerializeResponsePayload(
        string operationName,
        int? state,
        string? message,
        IReadOnlyCollection<AxataMain.ProcessResult>? processResults) =>
        JsonSerializer.Serialize(
            new
            {
                operationName,
                state,
                message,
                processResults
            },
            AxataSynchronizationJson.Options);

    private static decimal? ToAxataDateNumber(string value) =>
        decimal.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static string BuildDocumentNumber(string documentSerie, int documentOrderNo) =>
        $"{documentSerie.Trim()}.{documentOrderNo.ToString(CultureInfo.InvariantCulture)}";

    private static string Truncate(string? value, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length <= maxLength
            ? normalized
            : normalized[..maxLength];
    }

    private string ResolveOperationName(string taskCode, string fallbackOperationName)
    {
        if (options.CurrentValue.Tasks.TryGetValue(taskCode, out var taskOptions) &&
            !string.IsNullOrWhiteSpace(taskOptions.LiveOperationName))
        {
            return taskOptions.LiveOperationName.Trim();
        }

        return fallbackOperationName;
    }

    private (string MasterOperationName, string AddressOperationName) ResolveFirmOperationNames(string taskCode)
    {
        var configured = ResolveOperationName(taskCode, DefaultFirmMasterOperationName);
        var operationNames = configured
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return operationNames.Length switch
        {
            1 when operationNames[0].Equals(DefaultFirmMasterOperationName, StringComparison.OrdinalIgnoreCase) =>
                (DefaultFirmMasterOperationName, DefaultFirmAddressOperationName),
            2 when operationNames[0].Equals(DefaultFirmMasterOperationName, StringComparison.OrdinalIgnoreCase) &&
                   operationNames[1].Equals(DefaultFirmAddressOperationName, StringComparison.OrdinalIgnoreCase) =>
                (DefaultFirmMasterOperationName, DefaultFirmAddressOperationName),
            _ => throw new NotSupportedException(
                $"AXATA WCF firm synchronization operation '{configured}' is not supported.")
        };
    }
}

internal sealed record AxataLiveDispatchResult(
    string OperationName,
    string EndpointUrl,
    bool IsSuccess,
    int? ServiceState,
    string ServiceMessage,
    string PayloadJson,
    string RequestPayloadJson,
    string ResponsePayloadJson,
    IReadOnlyCollection<string> Notes);

internal sealed record AxataSynchronizationLiveTransportConfiguration(
    string MainEndpointUrl,
    string Username,
    string Password);

internal sealed record AxataServiceResponse(
    bool IsSuccess,
    int? State,
    string Message);

internal sealed class AxataOutboundOrderValidationException(string message)
    : InvalidOperationException(message);

internal sealed record AxataOutboundOrderPresence(
    bool HeaderExists,
    int LineCount,
    bool MatchesPayload = false,
    string? ExistingCustomerCode = null);

internal sealed record AxataExistingInboundOrderLine(
    string? LineNo, string? StockCode, string? Firm, decimal? Quantity);

internal sealed record AxataExistingOutboundOrderHeader(
    string? BranchCode,
    string? SourceCustomerCode,
    string? TargetCustomerCode);

internal sealed record AxataExistingOutboundOrderLine(
    string? LineNo,
    string? StockCode,
    decimal? Quantity,
    string? WarehouseCode);

internal sealed record AxataWcfDispatchResponse(
    int State,
    string Message,
    IReadOnlyCollection<AxataMain.ProcessResult>? ProcessResults);

internal sealed record AxataLegacyOutboundOrderPayload(
    string DocumentNumber,
    string MovementCode,
    AxataLegacyOutboundOrderMaster Master,
    IReadOnlyCollection<AxataLegacyOutboundOrderLine> Lines);

internal sealed record AxataLegacyOutboundOrderMaster(
    string S00SKOD,
    string S00TESN,
    string S00DKAN,
    string S00SMUS,
    string S00TMUS,
    string S00TADR,
    string S00FDRM,
    string S00FBLK,
    string S00HTP1,
    string S00HTP2);

internal sealed record AxataLegacyOutboundOrderLine(
    string S01SKOD,
    string S01TESL,
    int S01KALN,
    string S01SKU,
    double S01MIKT,
    string S01DEPO);

internal sealed record AxataLegacyInboundOrderPayload(
    string DocumentNumber,
    string MovementCode,
    AxataLegacyInboundOrderMaster Master,
    IReadOnlyCollection<AxataLegacyInboundOrderLine> Lines);

internal sealed record AxataLegacyInboundOrderMaster(
    string S13SKOD,
    string S13HKOD,
    string S13BNUM,
    string S13AKOD,
    string S13FIRM,
    string S13SIPT,
    string S13TEST);

internal sealed record AxataLegacyInboundOrderLine(
    string S13SKOD,
    string S13HKOD,
    string S13BNUM,
    string S13AKOD,
    int S13KALN,
    string S13SKU,
    string S13FIRM,
    double S13MIKT,
    string S13SIPT,
    string S13TEST);

internal sealed record AxataFirmMasterPayload(
    AxataFirmMasterFields Fields);

internal sealed record AxataFirmMasterFields(
    string S02SKOD,
    string S02BAYK,
    decimal S02BAYT,
    string S02MUSK,
    string S02MUSA,
    string S02ADR1,
    string S02ADR2,
    string S02ADR3,
    string S02VERD,
    string S02VERN,
    string S02EMAIL,
    string S02TEL1);

internal sealed record AxataFirmAddressPayload(
    AxataFirmAddressFields Fields);

internal sealed record AxataFirmAddressFields(
    string S02SKOD,
    string S02SIRA,
    string S02BAYK,
    string S02ADR1,
    string S02ADR2,
    string S02ADR3);
