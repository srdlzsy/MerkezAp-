using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.SevkIslemleri.DepolarArasiSevkler.Create;

internal enum GreenGrocerShipmentSeverity
{
    Normal,
    ConfirmationRequired,
    Critical
}

public sealed class CreateInterWarehouseShipmentUseCase(
    MikroWriteDbContext mikroWriteDbContext,
    IOptions<MikroWriteOptions> mikroWriteOptions,
    IOptions<AxataSynchronizationOptions> axataOptions,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    IOptionsMonitor<MikroWriteBatchingOptions> mikroWriteBatchingOptions,
    IOptionsMonitor<GreenGrocerProductCaseOptions> greenGrocerProductCaseOptions,
    AuthDbContext authDbContext,
    MikroApiClient mikroApiClient,
    MobileOfflineSyncService mobileOfflineSyncService,
    ILogger<CreateInterWarehouseShipmentUseCase> logger)
    : ICreateInterWarehouseShipmentUseCase
{
    private const short MovementFileId = 16;
    private const short MikroUserNo = 39;
    private const byte MovementType = 2;
    private const byte MovementGenre = 6;
    private const byte NormalMovement = 0;
    private const byte InterWarehouseShipmentDocumentType = 17;
    private const byte WaitingShippingState = 0;
    private const int FirstDocumentOrderNo = 0;
    private const int ShipmentCreateLockTimeoutMilliseconds = 180_000;
    private const int RecentDuplicateLookupMinutes = 5;
    private const int DatabaseWriteRetryAttemptCount = 3;
    private const int DatabaseWriteRetryBaseDelayMilliseconds = 750;
    private const string DahiliStokHareketKaydetPath = "/Api/apiMethods/DahiliStokHareketKaydetV2";
    private const string DepolarArasiSiparisKaydetPath = "/Api/apiMethods/DepolarArasiSiparisKaydetV2";
    private const string OfflineOperationCode = "sevk-islemleri.giden-depolar-arasi-sevkler.create";
    private static readonly DateTime MikroEmptyDate = new(1899, 12, 30);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LocalShipmentCreateLocks = new(StringComparer.Ordinal);

    public async Task<CreateInterWarehouseShipmentResponse> ExecuteAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        request = request with
        {
            ClientRequestId = request.ClientRequestId ?? Guid.NewGuid(),
            Lines = (request.Lines ?? [])
                .Select(line => line with { UnitPointer = MikroUnitPointers.Primary })
                .ToArray()
        };
        Validate(request);
        request = await AttachGreenGrocerReferencesAsync(request, cancellationToken);

        var response = await OfflineCreateGuard.ExecuteAsync(
            mobileOfflineSyncService,
            OfflineOperationCode,
            request.RequestedByUserId,
            request.SourceWarehouseNo,
            request.ClientRequestId,
            request,
            (stored, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                stored is null ? request : MobileOfflineSyncService.DeserializeRequest<CreateInterWarehouseShipmentRequest>(stored),
                innerCancellationToken),
            innerCancellationToken => ExecuteRoutedAsync(request, innerCancellationToken),
            cancellationToken,
            preventReexecutionAfterUncertainOutcome: true,
            verifyCompletedWithRecovery: true,
            validateBeforeReservation: innerCancellationToken =>
                ValidateLinkedOrdersBeforeReservationAsync(request, innerCancellationToken));

        await TryTrackGreenGrocerShipmentAsync(request, response);
        return response;
    }

    public Task<OfflineSyncStatusDto<CreateInterWarehouseShipmentResponse>> GetOfflineSyncStatusAsync(
        Guid requestedByUserId,
        Guid clientRequestId,
        CancellationToken cancellationToken) =>
        mobileOfflineSyncService.GetStatusAsync<CreateInterWarehouseShipmentResponse>(
            OfflineOperationCode,
            requestedByUserId,
            clientRequestId,
            (storedRequestPayload, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                MobileOfflineSyncService.DeserializeRequest<CreateInterWarehouseShipmentRequest>(storedRequestPayload),
                innerCancellationToken),
            cancellationToken,
            verifyCompletedWithRecovery: true);

    private Task<CreateInterWarehouseShipmentResponse> ExecuteRoutedAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken) =>
        mikroWriteRoutingOptions.CurrentValue.InterWarehouseShipment switch
        {
            MikroWriteMode.Database => ExecuteDatabaseAsync(request, cancellationToken),
            MikroWriteMode.MikroApi => ExecuteMikroApiAsync(request, cancellationToken),
            MikroWriteMode.DualShadow => ExecuteDualShadowAsync(request, cancellationToken),
            var mode => throw new InvalidOperationException(
                $"Unsupported MikroWriteRouting:InterWarehouseShipment mode '{mode}'.")
        };

    private async Task<CreateInterWarehouseShipmentResponse> ExecuteDatabaseAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        var collidedDocumentOrderNos = new HashSet<int>();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var writeResult = await ExecuteDatabaseOnceAsync(
                    request,
                    collidedDocumentOrderNos,
                    cancellationToken);

                mikroWriteDbContext.ChangeTracker.Clear();
                var verified = await TryRecoverInterWarehouseShipmentResponseAsync(
                    writeResult.DocumentSerie,
                    writeResult.DocumentOrderNo,
                    request,
                    request.Lines.ToArray(),
                    writeResult.MovementDate,
                    writeResult.DocumentDate,
                    writeResult.DocumentNo,
                    CancellationToken.None);

                return verified is null
                    ? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed()
                    : new CreateInterWarehouseShipmentResponse(
                        verified.DocumentSerie,
                        verified.DocumentOrderNo,
                        verified.MovementDate,
                        verified.DocumentDate,
                        verified.DocumentNo,
                        verified.SourceWarehouseNo,
                        verified.TargetWarehouseNo,
                        verified.TransitWarehouseNo,
                        verified.LineCount,
                        writeResult.LinkedWarehouseOrderLineCount,
                        verified.TotalQuantity,
                        verified.TotalAmount,
                        writeResult.WriteConnectionName);
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                attempt < DatabaseWriteRetryAttemptCount &&
                (IsTransientSqlWriteException(exception) ||
                 exception is ShipmentDocumentSequenceCollisionException))
            {
                mikroWriteDbContext.ChangeTracker.Clear();

                if (exception is ShipmentDocumentSequenceCollisionException collisionException)
                {
                    collidedDocumentOrderNos.Add(collisionException.DocumentOrderNo);

                    logger.LogWarning(
                        exception,
                        "Inter warehouse shipment document sequence was occupied by another writer. Retrying with a new sequence. Attempt={Attempt}, MaxAttempt={MaxAttempt}, DocumentSerie={DocumentSerie}, CollidedDocumentOrderNo={CollidedDocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, LineCount={LineCount}",
                        attempt,
                        DatabaseWriteRetryAttemptCount,
                        collisionException.DocumentSerie,
                        collisionException.DocumentOrderNo,
                        request.SourceWarehouseNo,
                        request.TargetWarehouseNo,
                        request.Lines.Count);
                }
                else
                {
                    logger.LogWarning(
                        exception,
                        "Transient SQL error occurred while creating inter warehouse shipment. Retrying database write. Attempt={Attempt}, MaxAttempt={MaxAttempt}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, LineCount={LineCount}",
                        attempt,
                        DatabaseWriteRetryAttemptCount,
                        request.SourceWarehouseNo,
                        request.TargetWarehouseNo,
                        request.Lines.Count);
                }

                await Task.Delay(
                    TimeSpan.FromMilliseconds(DatabaseWriteRetryBaseDelayMilliseconds * attempt),
                    cancellationToken);
            }
        }
    }

    private async Task<CreateInterWarehouseShipmentResponse> ExecuteDatabaseOnceAsync(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlySet<int> excludedDocumentOrderNos,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var now = DateTime.Now;
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var documentSerie = $"F{request.SourceWarehouseNo}";
        var documentNo = NormalizeText(request.DocumentNo);
        var offlineTraceKey = ResolveOfflineTraceKey(request.ClientRequestId);
        var totalStopwatch = Stopwatch.StartNew();
        var phaseStartedAt = Stopwatch.GetTimestamp();
        void LogCreatePhase(string phase, int lineCount)
        {
            var elapsed = Stopwatch.GetElapsedTime(phaseStartedAt);
            if (elapsed.TotalMilliseconds >= 500d)
            {
                logger.LogInformation(
                    "Inter warehouse shipment create phase {Phase} completed in {ElapsedMs} ms. TotalMs={TotalMs}, DocumentSerie={DocumentSerie}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, TransitWarehouseNo={TransitWarehouseNo}, LineCount={LineCount}, Route=Database",
                    phase,
                    elapsed.TotalMilliseconds,
                    totalStopwatch.Elapsed.TotalMilliseconds,
                    documentSerie,
                    request.SourceWarehouseNo,
                    request.TargetWarehouseNo,
                    request.TransitWarehouseNo,
                    lineCount);
            }

            phaseStartedAt = Stopwatch.GetTimestamp();
        }

        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            mikroWriteDbContext,
            request,
            request.Lines.ToArray(),
            IsGreenGrocerWorkflowEnabled(),
            IsGreenGrocerOrderLinkingEnabled(),
            cancellationToken,
            ResolveGreenGrocerSourceWarehouseNo());
        LogCreatePhase("normalize-green-grocer-lines", lines.Length);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            await using var createLock = await AcquireShipmentCreateLockAsync(documentSerie, cancellationToken);
            LogCreatePhase("acquire-create-lock", lines.Length);
            mikroWriteDbContext.ChangeTracker.Clear();

            var duplicate = await TryFindRecentDuplicateAsync(
                request,
                lines,
                movementDate,
                documentDate,
                now,
                options.ConnectionStringName,
                excludedDocumentOrderNos,
                cancellationToken);
            LogCreatePhase("duplicate-lookup", lines.Length);

            if (duplicate is not null)
            {
                return duplicate;
            }

            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);
            await MikroStockMovementWriteCoordinator.AcquireAsync(
                mikroWriteDbContext,
                mikroWriteBatchingOptions.CurrentValue,
                cancellationToken);
            LogCreatePhase("begin-transaction", lines.Length);
            int? documentOrderNo = null;

            try
            {
                var linkedOrderLines = await GetAndValidateLinkedOrderLinesAsync(request, lines, cancellationToken);
                LogCreatePhase("linked-order-validation", lines.Length);
                documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);
                if (excludedDocumentOrderNos.Count > 0)
                {
                    documentOrderNo = Math.Max(
                        documentOrderNo.Value,
                        checked(excludedDocumentOrderNos.Max() + 1));
                }
                LogCreatePhase("next-document-order-no", lines.Length);
                var automaticOrderLines = await CreateAutomaticWarehouseOrderLinesAsync(
                    request,
                    lines,
                    movementDate,
                    now,
                    cancellationToken);
                LogCreatePhase("automatic-warehouse-order-lines", lines.Length);
                var movements = new List<STOK_HAREKETLERI>(lines.Length);
                var movementExtras = new List<STOK_HAREKETLERI_EK>();

                for (var rowNo = 0; rowNo < lines.Length; rowNo++)
                {
                    var line = lines[rowNo];
                    var movement = CreateMovement(
                        request,
                        line,
                        rowNo,
                        now,
                        movementDate,
                        documentDate,
                        documentNo,
                        documentSerie,
                        documentOrderNo.Value,
                        offlineTraceKey);

                    movements.Add(movement);

                    var warehouseOrderLineGuid = line.WarehouseOrderLineGuid;
                    if (!warehouseOrderLineGuid.HasValue &&
                        automaticOrderLines.TryGetValue(rowNo, out var automaticOrderLine))
                    {
                        warehouseOrderLineGuid = automaticOrderLine.ssip_Guid;
                    }

                    if (warehouseOrderLineGuid.HasValue)
                    {
                        movementExtras.Add(AutomaticWarehouseOrderFactory.CreateMovementExtra(
                            movement.sth_Guid,
                            warehouseOrderLineGuid.Value,
                            now));
                    }
                }
                LogCreatePhase("build-movement-rows", movements.Count);

                var batchingOptions = mikroWriteBatchingOptions.CurrentValue;
                var useBulkMovementWrite = batchingOptions.InterWarehouseShipmentEnabled;

                if (automaticOrderLines.Count > 0)
                {
                    await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs.AddRangeAsync(
                        automaticOrderLines.Values,
                        cancellationToken);

                    if (useBulkMovementWrite)
                    {
                        await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                        LogCreatePhase("save-automatic-warehouse-order-lines", movements.Count);
                    }
                }

                if (useBulkMovementWrite)
                {
                    var bulkStopwatch = Stopwatch.StartNew();
                    await MikroStockMovementBulkWriter.WriteAsync(
                        mikroWriteDbContext,
                        movements,
                        batchingOptions.BulkCopyTimeoutSeconds,
                        batchingOptions.LockWaitTimeoutSeconds,
                        cancellationToken);
                    logger.LogInformation(
                        "Inter warehouse shipment stock movements were inserted with single-row Mikro trigger batches. ElapsedMs={ElapsedMs}, BatchCount={BatchCount}, LineCount={LineCount}, DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}",
                        bulkStopwatch.Elapsed.TotalMilliseconds,
                        movements.Count,
                        movements.Count,
                        documentSerie,
                        documentOrderNo.Value,
                        request.SourceWarehouseNo,
                        request.TargetWarehouseNo);
                    LogCreatePhase("bulk-insert-stock-movements", movements.Count);
                }
                else
                {
                    await mikroWriteDbContext.STOK_HAREKETLERIs.AddRangeAsync(movements, cancellationToken);
                }

                var bulkExtras = MikroStockMovementBulkWriter.ShouldBulkWriteExtras(
                    batchingOptions, useBulkMovementWrite, movementExtras.Count);
                var extrasStarted = Stopwatch.GetTimestamp();
                if (bulkExtras)
                {
                    await MikroStockMovementBulkWriter.WriteExtrasAsync(
                        mikroWriteDbContext, movementExtras, batchingOptions, cancellationToken);
                }
                else if (movementExtras.Count > 0)
                {
                    await mikroWriteDbContext.STOK_HAREKETLERI_EKs.AddRangeAsync(movementExtras, cancellationToken);
                }
                var extrasElapsed = Stopwatch.GetElapsedTime(extrasStarted);

                if (ShouldUpdateLinkedOrderDeliveredQuantities(request, lines))
                {
                    ApplyLinkedOrderDeliveredQuantities(lines, linkedOrderLines, now);
                }
                LogCreatePhase(
                    bulkExtras ? "bulk-insert-movement-extras" : useBulkMovementWrite ? "track-related-entities" : "track-entities",
                    movements.Count);

                var saveStarted = Stopwatch.GetTimestamp();
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                if (bulkExtras)
                {
                    logger.LogInformation(
                        "Mikro EK toplu yazım. Seri={Serie} Sıra={OrderNo} Satır={Count} EkMs={ExtraMs} KalanEFMs={RemainingSaveMs}",
                        documentSerie, documentOrderNo, movementExtras.Count, extrasElapsed.TotalMilliseconds,
                        Stopwatch.GetElapsedTime(saveStarted).TotalMilliseconds);
                }
                LogCreatePhase(
                    bulkExtras ? "save-after-extras" : useBulkMovementWrite ? "save-related-entities" : "save-changes",
                    movements.Count);
                await transaction.CommitAsync(cancellationToken);
                LogCreatePhase("commit", movements.Count);

                return new CreateInterWarehouseShipmentResponse(
                    documentSerie,
                    documentOrderNo.Value,
                    movementDate,
                    documentDate,
                    documentNo,
                    request.SourceWarehouseNo,
                    request.TargetWarehouseNo,
                    request.TransitWarehouseNo,
                    movements.Count,
                    linkedOrderLines.Count + automaticOrderLines.Count,
                    movements.Sum(movement => movement.sth_miktar ?? 0d),
                    movements.Sum(movement => movement.sth_tutar ?? 0d),
                    options.ConnectionStringName);
            }
            catch (Exception exception) when (
                documentOrderNo.HasValue &&
                IsStockMovementDuplicateDocumentLineException(exception))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                mikroWriteDbContext.ChangeTracker.Clear();

                var recovered = await TryRecoverInterWarehouseShipmentResponseAsync(
                    documentSerie,
                    documentOrderNo.Value,
                    request,
                    lines,
                    movementDate,
                    documentDate,
                    documentNo,
                    CancellationToken.None);

                if (recovered is not null)
                {
                    logger.LogWarning(
                        exception,
                        "Inter warehouse shipment create hit duplicate STOK_HAREKETLERI document line and recovered existing document. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}",
                        documentSerie,
                        documentOrderNo.Value,
                        request.SourceWarehouseNo,
                        request.TargetWarehouseNo);

                    var totalLinkedWarehouseOrderLineCount =
                        lines.Count(line => line.WarehouseOrderLineGuid.HasValue) +
                        GetAutomaticWarehouseOrderRows(request, lines).Length;

                    return new CreateInterWarehouseShipmentResponse(
                        recovered.DocumentSerie,
                        recovered.DocumentOrderNo,
                        recovered.MovementDate,
                        recovered.DocumentDate,
                        recovered.DocumentNo,
                        recovered.SourceWarehouseNo,
                        recovered.TargetWarehouseNo,
                        recovered.TransitWarehouseNo,
                        recovered.LineCount,
                        totalLinkedWarehouseOrderLineCount,
                        recovered.TotalQuantity,
                        recovered.TotalAmount,
                        options.ConnectionStringName);
                }

                throw new ShipmentDocumentSequenceCollisionException(
                    documentSerie,
                    documentOrderNo.Value,
                    exception);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    private async Task<CreateInterWarehouseShipmentResponse> ExecuteMikroApiAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var now = DateTime.Now;
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var documentSerie = $"F{request.SourceWarehouseNo}";
        var documentNo = NormalizeText(request.DocumentNo);
        var description = NormalizeText(request.Description);
        var offlineTraceKey = ResolveOfflineTraceKey(request.ClientRequestId);
        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            mikroWriteDbContext,
            request,
            request.Lines.ToArray(),
            IsGreenGrocerWorkflowEnabled(),
            IsGreenGrocerOrderLinkingEnabled(),
            cancellationToken,
            ResolveGreenGrocerSourceWarehouseNo());

        await using var createLock = await AcquireShipmentCreateLockAsync(documentSerie, cancellationToken);
        mikroWriteDbContext.ChangeTracker.Clear();

        var duplicate = await TryFindRecentDuplicateAsync(
            request,
            lines,
            movementDate,
            documentDate,
            now,
            options.ConnectionStringName,
            new HashSet<int>(),
            cancellationToken);

        if (duplicate is not null)
        {
            return duplicate;
        }

        var linkedWarehouseOrderLines = await GetAndValidateLinkedOrderLinesAsync(
            request,
            lines,
            cancellationToken);
        mikroWriteDbContext.ChangeTracker.Clear();

        var automaticWarehouseOrderLineGuids = await CreateMikroApiAutomaticWarehouseOrderLineGuidsAsync(
            request,
            lines,
            movementDate,
            cancellationToken);
        var shipmentLines = ApplyAutomaticWarehouseOrderLineGuids(lines, automaticWarehouseOrderLineGuids);

        var documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);
        var payload = InterWarehouseShipmentMikroApiPayloadFactory.Create(
            request,
            shipmentLines,
            movementDate,
            documentDate,
            documentNo,
            documentSerie,
            documentOrderNo,
            description,
            offlineTraceKey);

        logger.LogInformation(
            "Inter warehouse shipment create is routed to Mikro API {Path}. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, TransitWarehouseNo={TransitWarehouseNo}, LineCount={LineCount}",
            DahiliStokHareketKaydetPath,
            documentSerie,
            documentOrderNo,
            request.SourceWarehouseNo,
            request.TargetWarehouseNo,
            request.TransitWarehouseNo,
            shipmentLines.Length);

        var result = await mikroApiClient.PostWithMikroPayloadAsync<JsonElement>(
            DahiliStokHareketKaydetPath,
            payload,
            cancellationToken);

        var recoverableCreateOutcome = MikroApiWriteAuditService.IsRecoverableCreateOutcome(result);
        if (result.IsError && !recoverableCreateOutcome)
        {
            throw new InvalidOperationException(
                result.ErrorMessage ?? "Mikro API inter warehouse shipment create failed.");
        }

        RecoveredInterWarehouseShipmentCreate recovered;
        try
        {
            recovered = await RecoverMikroApiCreateResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                shipmentLines,
                movementDate,
                documentDate,
                documentNo,
                result.RawResponse,
                recoverableCreateOutcome,
                cancellationToken);
        }
        catch (Exception exception) when (result.IsError && recoverableCreateOutcome)
        {
            throw MikroApiCreateConflictFactory.Create(result, exception);
        }
        var totalLinkedWarehouseOrderLineCount =
            linkedWarehouseOrderLines.Count + automaticWarehouseOrderLineGuids.Count;

        var recoveredGuid = recovered.MovementGuidByRowNo.Values.FirstOrDefault();
        await mikroApiClient.MarkRecoveredAsync(
            result,
            recovered.DocumentNo,
            recoveredGuid == Guid.Empty ? null : recoveredGuid,
            cancellationToken: cancellationToken);

        if (result.IsError)
        {
            logger.LogWarning(
                "Recovered inter warehouse shipment after an unknown Mikro API write outcome. Document={DocumentSerie}/{DocumentOrderNo}, AuditId={AuditId}, RequestId={RequestId}",
                recovered.DocumentSerie,
                recovered.DocumentOrderNo,
                result.AuditId,
                result.RequestId);
        }

        return new CreateInterWarehouseShipmentResponse(
            recovered.DocumentSerie,
            recovered.DocumentOrderNo,
            recovered.MovementDate,
            recovered.DocumentDate,
            recovered.DocumentNo,
            recovered.SourceWarehouseNo,
            recovered.TargetWarehouseNo,
            recovered.TransitWarehouseNo,
            recovered.LineCount,
            totalLinkedWarehouseOrderLineCount,
            recovered.TotalQuantity,
            recovered.TotalAmount,
            options.ConnectionStringName);
    }

    private async Task<CreateInterWarehouseShipmentResponse> ExecuteDualShadowAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "MikroWriteRouting:InterWarehouseShipment is DualShadow. DahiliStokHareketKaydetV2 has no dry-run contract, so only the database write path will run.");

        return await ExecuteDatabaseAsync(request, cancellationToken);
    }

    private async Task<CreateInterWarehouseShipmentResponse?> TryRecoverOfflineResponseAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.ClientRequestId.HasValue)
        {
            return null;
        }

        var traceKey = MobileOfflineSyncService.ToTraceKey(request.ClientRequestId.Value);
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var recoveryQuery = mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking();

        if (mikroWriteDbContext.Database.IsSqlServer())
        {
            recoveryQuery = mikroWriteDbContext.STOK_HAREKETLERIs
                .FromSqlInterpolated($@"
                    SELECT movements.*
                    FROM dbo.STOK_HAREKETLERI AS movements WITH
                        (INDEX(IX_FR_STH_DepoSevk_Trace), FORCESEEK)
                    WHERE movements.sth_evraktip = 17
                      AND movements.sth_tip = 2
                      AND movements.sth_cins = 6
                      AND movements.sth_normal_iade = 0
                      AND movements.sth_cikis_depo_no = {request.SourceWarehouseNo}
                      AND movements.sth_tarih IS NOT NULL
                      AND movements.sth_eticaret_kanal_kodu = {traceKey}")
                .AsNoTracking();
        }
        else
        {
            recoveryQuery = recoveryQuery.Where(movement =>
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == MovementType &&
                movement.sth_cins == MovementGenre &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_cikis_depo_no == request.SourceWarehouseNo &&
                movement.sth_tarih.HasValue &&
                movement.sth_eticaret_kanal_kodu == traceKey);
        }

        var rows = await recoveryQuery
            .Select(movement => new
            {
                movement.sth_tarih,
                movement.sth_belge_tarih,
                movement.sth_belge_no,
                movement.sth_evrakno_seri,
                movement.sth_evrakno_sira,
                movement.sth_satirno,
                movement.sth_cikis_depo_no,
                movement.sth_nakliyedeposu,
                movement.sth_giris_depo_no,
                movement.sth_miktar,
                movement.sth_tutar,
                movement.sth_stok_kod,
                movement.sth_birim_pntr,
                movement.sth_aciklama,
                movement.sth_parti_kodu,
                movement.sth_lot_no,
                movement.sth_proje_kodu,
                movement.sth_cari_srm_merkezi,
                movement.sth_stok_srm_merkezi,
                movement.sth_eticaret_kanal_kodu
            })
            .ToMeasuredListAsync(
                logger,
                "Recovery:InterWarehouseShipment:Trace",
                cancellationToken);

        var expectedLines = request.Lines.ToArray();
        var recoveredLines = rows.Select(row => new InterWarehouseShipmentRecoveryLine(
                    row.sth_satirno,
                    row.sth_stok_kod,
                    row.sth_miktar ?? 0d,
                    row.sth_birim_pntr ?? 0,
                    row.sth_tutar ?? 0d,
                    row.sth_aciklama,
                    row.sth_parti_kodu,
                    row.sth_lot_no ?? 0,
                    row.sth_proje_kodu,
                    row.sth_cari_srm_merkezi,
                    row.sth_stok_srm_merkezi,
                    row.sth_eticaret_kanal_kodu)).ToArray();
        var recoveryMatch = InterWarehouseShipmentRecoveryMatcher.Evaluate(
            request,
            expectedLines,
            recoveredLines);
        if (recoveryMatch == InterWarehouseShipmentRecoveryMatch.ContentMismatch)
        {
            var mismatchFields = InterWarehouseShipmentRecoveryMatcher.GetMismatchFields(
                request,
                expectedLines,
                recoveredLines);
            logger.LogError(
                "Inter warehouse shipment trace was found in Mikro but its core document content did not match the stored request. ClientRequestId={ClientRequestId}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, ExpectedLineCount={ExpectedLineCount}, ActualLineCount={ActualLineCount}, MismatchFields={MismatchFields}",
                request.ClientRequestId,
                request.SourceWarehouseNo,
                request.TargetWarehouseNo,
                expectedLines.Length,
                recoveredLines.Length,
                string.Join(",", mismatchFields));

            throw new OperationConflictException(
                OperationConflictErrorCodes.MikroDocumentContentMismatch,
                "Mikro'da bu istek iziyle bir evrak bulundu ancak stok, miktar, birim veya satir bilgileri gonderilen sevkle tam eslesmiyor. Yeni sevk olusturulmadi.",
                retryable: false);
        }

        if (recoveryMatch == InterWarehouseShipmentRecoveryMatch.NotFound)
        {
            return null;
        }

        var headerCount = rows
            .Select(row => new
            {
                row.sth_evrakno_seri,
                row.sth_evrakno_sira,
                row.sth_cikis_depo_no,
                row.sth_nakliyedeposu,
                row.sth_giris_depo_no
            })
            .Distinct()
            .Count();

        if (headerCount > 1)
        {
            throw new InvalidOperationException(
                "More than one inter warehouse shipment matched the same clientRequestId trace.");
        }

        var firstRow = rows[0];
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var linkedWarehouseOrderLineCount =
            request.Lines.Count(line => line.WarehouseOrderLineGuid.HasValue) +
            GetAutomaticWarehouseOrderRows(request, request.Lines.ToArray()).Length;

        return new CreateInterWarehouseShipmentResponse(
            firstRow.sth_evrakno_seri ?? $"F{request.SourceWarehouseNo}",
            firstRow.sth_evrakno_sira ?? FirstDocumentOrderNo,
            firstRow.sth_tarih?.Date ?? movementDate,
            firstRow.sth_belge_tarih?.Date ?? documentDate,
            firstRow.sth_belge_no ?? NormalizeText(request.DocumentNo),
            firstRow.sth_cikis_depo_no ?? request.SourceWarehouseNo,
            firstRow.sth_nakliyedeposu ?? request.TargetWarehouseNo,
            firstRow.sth_giris_depo_no ?? request.TransitWarehouseNo,
            rows.Count,
            linkedWarehouseOrderLineCount,
            rows.Sum(row => row.sth_miktar ?? 0d),
            rows.Sum(row => row.sth_tutar ?? 0d),
            mikroWriteOptions.Value.ConnectionStringName);
    }

    private async Task<CreateInterWarehouseShipmentResponse?> TryFindRecentDuplicateAsync(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        DateTime movementDate,
        DateTime documentDate,
        DateTime now,
        string connectionStringName,
        IReadOnlySet<int> excludedDocumentOrderNos,
        CancellationToken cancellationToken)
    {
        if (lines.Count > 0 && lines.All(line => line.WarehouseOrderLineGuid.HasValue))
        {
            return await TryFindLinkedOrderDuplicateAsync(
                request,
                lines,
                movementDate,
                documentDate,
                connectionStringName,
                excludedDocumentOrderNos,
                cancellationToken);
        }

        var duplicateThreshold = now.AddMinutes(-RecentDuplicateLookupMinutes);
        var documentSerie = $"F{request.SourceWarehouseNo}";
        var excludedOrderNos = excludedDocumentOrderNos.ToArray();
        var candidateQuery = mikroWriteDbContext.STOK_HAREKETLERIs.AsNoTracking();

        if (mikroWriteDbContext.Database.IsSqlServer())
        {
            candidateQuery = mikroWriteDbContext.STOK_HAREKETLERIs
                .FromSqlInterpolated($@"
                    SELECT movements.*
                    FROM dbo.STOK_HAREKETLERI AS movements WITH
                        (INDEX(IX_FR_STH_DepoSevk_Duplicate), FORCESEEK)
                    WHERE movements.sth_evraktip = 17
                      AND movements.sth_tip = 2
                      AND movements.sth_cins = 6
                      AND movements.sth_normal_iade = 0
                      AND movements.sth_cikis_depo_no = {request.SourceWarehouseNo}
                      AND movements.sth_nakliyedeposu = {request.TargetWarehouseNo}
                      AND movements.sth_giris_depo_no = {request.TransitWarehouseNo}
                      AND movements.sth_tarih = {movementDate}
                      AND movements.sth_belge_tarih = {documentDate}
                      AND movements.sth_evrakno_seri = {documentSerie}
                      AND movements.sth_create_date >= {duplicateThreshold}
                      AND movements.sth_evrakno_sira IS NOT NULL
                      AND movements.sth_satirno IS NOT NULL")
                .AsNoTracking();
        }
        else
        {
            candidateQuery = candidateQuery.Where(movement =>
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == MovementType &&
                movement.sth_cins == MovementGenre &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_evrakno_seri == documentSerie &&
                movement.sth_evrakno_sira.HasValue &&
                movement.sth_satirno.HasValue &&
                movement.sth_cikis_depo_no == request.SourceWarehouseNo &&
                movement.sth_giris_depo_no == request.TransitWarehouseNo &&
                movement.sth_nakliyedeposu == request.TargetWarehouseNo &&
                movement.sth_tarih == movementDate &&
                movement.sth_belge_tarih == documentDate &&
                movement.sth_create_date >= duplicateThreshold);
        }

        if (excludedOrderNos.Length > 0)
        {
            candidateQuery = candidateQuery.Where(movement =>
                !excludedOrderNos.Contains(movement.sth_evrakno_sira!.Value));
        }

        var candidateRows = await candidateQuery
            .TagWith("InterWarehouseShipment:RecentDuplicateRows")
            .Select(movement => new ShipmentDuplicateRow(
                movement.sth_evrakno_seri ?? string.Empty,
                movement.sth_evrakno_sira,
                movement.sth_tarih,
                movement.sth_belge_tarih,
                movement.sth_belge_no ?? string.Empty,
                movement.sth_cikis_depo_no ?? 0,
                movement.sth_nakliyedeposu ?? 0,
                movement.sth_giris_depo_no ?? 0,
                movement.sth_satirno,
                movement.sth_stok_kod,
                movement.sth_miktar ?? 0d,
                movement.sth_birim_pntr ?? 0,
                movement.sth_tutar ?? 0d,
                movement.sth_aciklama,
                movement.sth_parti_kodu,
                movement.sth_lot_no ?? 0,
                movement.sth_proje_kodu,
                movement.sth_cari_srm_merkezi,
                movement.sth_stok_srm_merkezi,
                movement.sth_eticaret_kanal_kodu))
            .ToMeasuredListAsync(
                logger,
                "Create:InterWarehouseShipment:RecentDuplicate",
                cancellationToken);

        foreach (var candidate in candidateRows.GroupBy(row => new
                 {
                     row.DocumentSerie,
                     row.DocumentOrderNo,
                     row.SourceWarehouseNo,
                     row.TargetWarehouseNo,
                     row.TransitWarehouseNo
                 }))
        {
            var rows = candidate.ToArray();
            if (rows.Length != lines.Count)
            {
                continue;
            }

            if (!InterWarehouseShipmentRecoveryMatcher.Matches(
                    request,
                    lines,
                    rows.Select(row => row.ToRecoveryLine()).ToArray()))
            {
                continue;
            }

            var firstRow = rows[0];
            var linkedWarehouseOrderLineCount =
                lines.Count(line => line.WarehouseOrderLineGuid.HasValue) +
                GetAutomaticWarehouseOrderRows(request, lines).Length;

            logger.LogWarning(
                "Recent duplicate inter warehouse shipment create request matched existing document. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, LineCount={LineCount}",
                firstRow.DocumentSerie,
                firstRow.DocumentOrderNo,
                request.SourceWarehouseNo,
                request.TargetWarehouseNo,
                rows.Length);

            return new CreateInterWarehouseShipmentResponse(
                firstRow.DocumentSerie,
                firstRow.DocumentOrderNo ?? FirstDocumentOrderNo,
                firstRow.MovementDate?.Date ?? movementDate,
                firstRow.DocumentDate?.Date ?? documentDate,
                firstRow.DocumentNo,
                firstRow.SourceWarehouseNo,
                firstRow.TargetWarehouseNo,
                firstRow.TransitWarehouseNo,
                rows.Length,
                linkedWarehouseOrderLineCount,
                rows.Sum(row => row.Quantity),
                rows.Sum(row => row.Amount),
                connectionStringName);
        }

        return null;
    }

    private async Task<CreateInterWarehouseShipmentResponse?> TryFindLinkedOrderDuplicateAsync(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        DateTime movementDate,
        DateTime documentDate,
        string connectionStringName,
        IReadOnlySet<int> excludedDocumentOrderNos,
        CancellationToken cancellationToken)
    {
        var linkedOrderLineGuids = lines
            .Select(line => line.WarehouseOrderLineGuid!.Value)
            .Distinct()
            .ToArray();
        var movementGuids = await mikroWriteDbContext.STOK_HAREKETLERI_EKs
            .AsNoTracking()
            .Where(extra =>
                extra.sth_subesip_uid.HasValue &&
                linkedOrderLineGuids.Contains(extra.sth_subesip_uid.Value))
            .Select(extra => extra.sthek_Guid)
            .Distinct()
            .ToMeasuredListAsync(
                logger,
                "Create:InterWarehouseShipment:LinkedDuplicateMovementGuids",
                cancellationToken);

        if (movementGuids.Count == 0)
        {
            return null;
        }

        var excludedOrderNos = excludedDocumentOrderNos.ToArray();
        var candidateQuery = mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movementGuids.Contains(movement.sth_Guid) &&
                movement.sth_iptal != true &&
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == MovementType &&
                movement.sth_cins == MovementGenre &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_cikis_depo_no == request.SourceWarehouseNo &&
                movement.sth_nakliyedeposu == request.TargetWarehouseNo &&
                movement.sth_giris_depo_no == request.TransitWarehouseNo &&
                movement.sth_evrakno_sira.HasValue &&
                movement.sth_satirno.HasValue);

        if (excludedOrderNos.Length > 0)
        {
            candidateQuery = candidateQuery.Where(movement =>
                !excludedOrderNos.Contains(movement.sth_evrakno_sira!.Value));
        }

        var candidateRows = await candidateQuery
            .Select(movement => new ShipmentDuplicateRow(
                movement.sth_evrakno_seri ?? string.Empty,
                movement.sth_evrakno_sira,
                movement.sth_tarih,
                movement.sth_belge_tarih,
                movement.sth_belge_no ?? string.Empty,
                movement.sth_cikis_depo_no ?? 0,
                movement.sth_nakliyedeposu ?? 0,
                movement.sth_giris_depo_no ?? 0,
                movement.sth_satirno,
                movement.sth_stok_kod,
                movement.sth_miktar ?? 0d,
                movement.sth_birim_pntr ?? 0,
                movement.sth_tutar ?? 0d,
                movement.sth_aciklama,
                movement.sth_parti_kodu,
                movement.sth_lot_no ?? 0,
                movement.sth_proje_kodu,
                movement.sth_cari_srm_merkezi,
                movement.sth_stok_srm_merkezi,
                movement.sth_eticaret_kanal_kodu))
            .ToMeasuredListAsync(
                logger,
                "Create:InterWarehouseShipment:LinkedDuplicateRows",
                cancellationToken);

        foreach (var candidate in candidateRows.GroupBy(row => new
                 {
                     row.DocumentSerie,
                     row.DocumentOrderNo,
                     row.SourceWarehouseNo,
                     row.TargetWarehouseNo,
                     row.TransitWarehouseNo
                 }))
        {
            var rows = candidate.ToArray();
            if (rows.Length != lines.Count ||
                !InterWarehouseShipmentRecoveryMatcher.Matches(
                    request,
                    lines,
                    rows.Select(row => row.ToRecoveryLine()).ToArray()))
            {
                continue;
            }

            var firstRow = rows[0];
            logger.LogWarning(
                "Linked warehouse order lines already have the exact Mikro shipment. Duplicate create was skipped. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, LineCount={LineCount}",
                firstRow.DocumentSerie,
                firstRow.DocumentOrderNo,
                request.SourceWarehouseNo,
                request.TargetWarehouseNo,
                rows.Length);

            return new CreateInterWarehouseShipmentResponse(
                firstRow.DocumentSerie,
                firstRow.DocumentOrderNo ?? FirstDocumentOrderNo,
                firstRow.MovementDate?.Date ?? movementDate,
                firstRow.DocumentDate?.Date ?? documentDate,
                firstRow.DocumentNo,
                firstRow.SourceWarehouseNo,
                firstRow.TargetWarehouseNo,
                firstRow.TransitWarehouseNo,
                rows.Length,
                linkedOrderLineGuids.Length,
                rows.Sum(row => row.Quantity),
                rows.Sum(row => row.Amount),
                connectionStringName);
        }

        throw new OperationConflictException(
            OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
            "Siparis satirlari Mikro'da bir sevk hareketine bagli, ancak mevcut fis bu AXATA teslimatiyla birebir eslesmiyor. Yeni fis yazilmadi; mevcut sevk ve siparis baglantisi kontrol edilmelidir.",
            retryable: false);
    }

    private async Task<IAsyncDisposable> AcquireShipmentCreateLockAsync(
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var lockResource = $"FurpaMerkezApi:InterWarehouseShipmentCreate:{documentSerie}";
        var localLock = LocalShipmentCreateLocks.GetOrAdd(lockResource, _ => new SemaphoreSlim(1, 1));
        var localWaitStopwatch = Stopwatch.StartNew();
        var localLockAcquired = await localLock.WaitAsync(
            TimeSpan.FromMilliseconds(ShipmentCreateLockTimeoutMilliseconds),
            cancellationToken);

        if (!localLockAcquired)
        {
            logger.LogWarning(
                "Inter warehouse shipment create queue wait timed out. DocumentSerie={DocumentSerie}, WaitMs={WaitMs}, TimeoutMs={TimeoutMs}",
                documentSerie,
                localWaitStopwatch.ElapsedMilliseconds,
                ShipmentCreateLockTimeoutMilliseconds);

            throw CreateShipmentCreateQueueBusyConflict(documentSerie);
        }

        if (localWaitStopwatch.ElapsedMilliseconds >= 500)
        {
            logger.LogInformation(
                "Inter warehouse shipment local create lock acquired. DocumentSerie={DocumentSerie}, WaitMs={WaitMs}",
                documentSerie,
                localWaitStopwatch.ElapsedMilliseconds);
        }

        var connection = mikroWriteDbContext.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;

        try
        {
            var remainingLockTimeoutMilliseconds =
                ShipmentCreateLockTimeoutMilliseconds - (int)localWaitStopwatch.ElapsedMilliseconds;
            if (remainingLockTimeoutMilliseconds <= 0)
            {
                throw CreateShipmentCreateQueueBusyConflict(documentSerie);
            }

            if (closeConnection)
            {
                await connection.OpenAsync(cancellationToken);
            }

            remainingLockTimeoutMilliseconds =
                ShipmentCreateLockTimeoutMilliseconds - (int)localWaitStopwatch.ElapsedMilliseconds;
            if (remainingLockTimeoutMilliseconds <= 0)
            {
                throw CreateShipmentCreateQueueBusyConflict(documentSerie);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock
                    @Resource = @resource,
                    @LockMode = 'Exclusive',
                    @LockOwner = 'Session',
                    @LockTimeout = @lockTimeout;
                SELECT @result;
                """;
            command.CommandTimeout = (remainingLockTimeoutMilliseconds / 1000) + 10;
            AddParameter(command, "@resource", DbType.String, lockResource);
            AddParameter(command, "@lockTimeout", DbType.Int32, remainingLockTimeoutMilliseconds);

            var sqlWaitStopwatch = Stopwatch.StartNew();
            var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (result < 0)
            {
                logger.LogWarning(
                    "Inter warehouse shipment SQL create lock wait failed. DocumentSerie={DocumentSerie}, WaitMs={WaitMs}, TimeoutMs={TimeoutMs}, SqlResult={SqlResult}",
                    documentSerie,
                    sqlWaitStopwatch.ElapsedMilliseconds,
                    remainingLockTimeoutMilliseconds,
                    result);

                throw CreateShipmentCreateQueueBusyConflict(documentSerie);
            }

            if (sqlWaitStopwatch.ElapsedMilliseconds >= 500)
            {
                logger.LogInformation(
                    "Inter warehouse shipment SQL create lock acquired. DocumentSerie={DocumentSerie}, WaitMs={WaitMs}",
                    documentSerie,
                    sqlWaitStopwatch.ElapsedMilliseconds);
            }

            return new ShipmentCreateLockLease(
                connection,
                closeConnection,
                localLock,
                lockResource,
                logger);
        }
        catch
        {
            if (closeConnection && connection.State != ConnectionState.Closed)
            {
                await connection.CloseAsync();
            }

            localLock.Release();
            throw;
        }
    }

    internal static OperationConflictException CreateShipmentCreateQueueBusyConflict(string documentSerie) =>
        new(
            OperationConflictErrorCodes.MikroWriteQueueBusy,
            $"Another inter warehouse shipment for document series {documentSerie} is still being processed. Queue wait exceeded 180 seconds. Keep the same payload and clientRequestId, then retry.",
            retryable: true);

    private async Task<RecoveredInterWarehouseShipmentCreate> RecoverMikroApiCreateResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string rawResponse,
        bool uncertainWriteOutcome,
        CancellationToken cancellationToken)
    {
        var response = await MikroApiReadbackRetry.ExecuteAsync(
            uncertainWriteOutcome,
            readbackToken => TryRecoverInterWarehouseShipmentResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                lines,
                movementDate,
                documentDate,
                documentNo,
                readbackToken));

        return response ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
    }

    private static bool TryRecoverInterWarehouseShipmentResponseFromMikroApiResult(
        string documentSerie,
        int documentOrderNo,
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string rawResponse,
        out RecoveredInterWarehouseShipmentCreate recovered)
    {
        recovered = default!;
        var responseRows = MikroApiCreatedDocumentResultReader.ReadRows(rawResponse);
        if (responseRows.Count < lines.Count)
        {
            return false;
        }

        var movementGuidByRowNo = new Dictionary<int, Guid>(lines.Count);
        for (var rowNo = 0; rowNo < lines.Count; rowNo++)
        {
            movementGuidByRowNo[rowNo] = responseRows[rowNo].Guid;
        }

        var firstRow = responseRows[0];
        recovered = new RecoveredInterWarehouseShipmentCreate(
            firstRow.DocumentSerie ?? documentSerie,
            firstRow.DocumentOrderNo ?? documentOrderNo,
            movementDate,
            documentDate,
            documentNo,
            request.SourceWarehouseNo,
            request.TargetWarehouseNo,
            request.TransitWarehouseNo,
            lines.Count,
            lines.Sum(line => line.Quantity),
            lines.Sum(line => line.Quantity * line.UnitPrice),
            movementGuidByRowNo);

        return true;
    }

    private async Task<RecoveredInterWarehouseShipmentCreate?> TryRecoverInterWarehouseShipmentResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> expectedLines,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        CancellationToken cancellationToken)
    {
        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == MovementType &&
                movement.sth_cins == MovementGenre &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_evrakno_seri == documentSerie &&
                movement.sth_evrakno_sira == documentOrderNo &&
                movement.sth_cikis_depo_no == request.SourceWarehouseNo &&
                movement.sth_giris_depo_no == request.TransitWarehouseNo &&
                movement.sth_nakliyedeposu == request.TargetWarehouseNo)
            .Select(movement => new
            {
                movement.sth_Guid,
                movement.sth_tarih,
                movement.sth_belge_tarih,
                movement.sth_belge_no,
                movement.sth_evrakno_seri,
                movement.sth_evrakno_sira,
                movement.sth_satirno,
                movement.sth_cikis_depo_no,
                movement.sth_giris_depo_no,
                movement.sth_nakliyedeposu,
                movement.sth_nakliyedurumu,
                movement.sth_miktar,
                movement.sth_tutar,
                movement.sth_stok_kod,
                movement.sth_birim_pntr,
                movement.sth_aciklama,
                movement.sth_parti_kodu,
                movement.sth_lot_no,
                movement.sth_proje_kodu,
                movement.sth_cari_srm_merkezi,
                movement.sth_stok_srm_merkezi,
                movement.sth_eticaret_kanal_kodu
            })
            .ToListAsync(cancellationToken);

        if (!InterWarehouseShipmentRecoveryMatcher.Matches(
                request,
                expectedLines,
                rows.Select(row => new InterWarehouseShipmentRecoveryLine(
                    row.sth_satirno,
                    row.sth_stok_kod,
                    row.sth_miktar ?? 0d,
                    row.sth_birim_pntr ?? 0,
                    row.sth_tutar ?? 0d,
                    row.sth_aciklama,
                    row.sth_parti_kodu,
                    row.sth_lot_no ?? 0,
                    row.sth_proje_kodu,
                    row.sth_cari_srm_merkezi,
                    row.sth_stok_srm_merkezi,
                    row.sth_eticaret_kanal_kodu)).ToArray()))
        {
            return null;
        }

        var headerCount = rows
            .Select(row => new
            {
                row.sth_evrakno_seri,
                row.sth_evrakno_sira,
                row.sth_cikis_depo_no,
                row.sth_giris_depo_no,
                row.sth_nakliyedeposu,
                row.sth_nakliyedurumu
            })
            .Distinct()
            .Count();

        if (headerCount > 1)
        {
            throw new InvalidOperationException(
                "More than one inter warehouse shipment matched the same serie and order number.");
        }

        var duplicatedRowNo = rows
            .GroupBy(row => row.sth_satirno ?? -1)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicatedRowNo is not null)
        {
            throw new InvalidOperationException(
                "More than one inter warehouse shipment line matched the same row number.");
        }

        var movementGuidByRowNo = rows
            .Where(row => row.sth_satirno.HasValue)
            .ToDictionary(row => row.sth_satirno!.Value, row => row.sth_Guid);

        for (var rowNo = 0; rowNo < expectedLines.Count; rowNo++)
        {
            if (!movementGuidByRowNo.ContainsKey(rowNo))
            {
                return null;
            }
        }

        var firstRow = rows[0];

        return new RecoveredInterWarehouseShipmentCreate(
            firstRow.sth_evrakno_seri ?? documentSerie,
            firstRow.sth_evrakno_sira ?? documentOrderNo,
            firstRow.sth_tarih?.Date ?? movementDate,
            firstRow.sth_belge_tarih?.Date ?? documentDate,
            firstRow.sth_belge_no ?? documentNo,
            firstRow.sth_cikis_depo_no ?? request.SourceWarehouseNo,
            firstRow.sth_nakliyedeposu ?? request.TargetWarehouseNo,
            firstRow.sth_giris_depo_no ?? request.TransitWarehouseNo,
            rows.Count,
            rows.Sum(row => row.sth_miktar ?? 0d),
            rows.Sum(row => row.sth_tutar ?? 0d),
            movementGuidByRowNo);
    }

    private async Task<Dictionary<int, Guid>> CreateMikroApiAutomaticWarehouseOrderLineGuidsAsync(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        DateTime movementDate,
        CancellationToken cancellationToken)
    {
        var automaticRows = GetAutomaticWarehouseOrderRows(request, lines);
        if (automaticRows.Length == 0)
        {
            return new Dictionary<int, Guid>();
        }

        if (mikroWriteRoutingOptions.CurrentValue.IssuedWarehouseOrder != MikroWriteMode.MikroApi)
        {
            throw new InvalidOperationException(
                "Mikro API inter warehouse shipment automatic order creation requires MikroWriteRouting:IssuedWarehouseOrder to be MikroApi.");
        }

        var orderDate = movementDate;
        var deliveryDate = movementDate;
        var documentSerie = $"F{request.TargetWarehouseNo}";
        var documentOrderNo = await GetNextWarehouseOrderDocumentOrderNoAsync(
            documentSerie,
            cancellationToken);
        var orderRequest = new CreateIssuedWarehouseOrderRequest(
            request.TargetWarehouseNo,
            request.SourceWarehouseNo,
            orderDate,
            deliveryDate,
            request.Description,
            automaticRows
                .Select(row => new CreateIssuedWarehouseOrderLineRequest(
                    row.Line.StockCode,
                    row.Line.Quantity,
                    null,
                    row.Line.UnitPrice,
                    row.Line.UnitPointer,
                    row.Line.Description ?? request.Description,
                    null,
                    row.Line.ProjectCode,
                    row.Line.ProductResponsibilityCenter))
                .ToArray());
        var payload = IssuedWarehouseOrderMikroApiPayloadFactory.Create(
            orderRequest,
            orderRequest.Lines,
            orderDate,
            deliveryDate,
            documentSerie,
            documentOrderNo);

        logger.LogInformation(
            "Automatic warehouse order for inter warehouse shipment is routed to Mikro API {Path}. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}, LineCount={LineCount}",
            DepolarArasiSiparisKaydetPath,
            documentSerie,
            documentOrderNo,
            orderRequest.InWarehouseNo,
            orderRequest.OutWarehouseNo,
            automaticRows.Length);

        var result = await mikroApiClient.PostWithMikroPayloadAsync<JsonElement>(
            DepolarArasiSiparisKaydetPath,
            payload,
            cancellationToken);

        var recoverableCreateOutcome = MikroApiWriteAuditService.IsRecoverableCreateOutcome(result);
        if (result.IsError && !recoverableCreateOutcome)
        {
            throw new InvalidOperationException(
                result.ErrorMessage ?? "Mikro API automatic warehouse order create failed.");
        }

        Dictionary<int, Guid> recovered;
        try
        {
            recovered = await RecoverMikroApiAutomaticWarehouseOrderLineGuidsAsync(
                documentSerie,
                documentOrderNo,
                orderRequest,
                automaticRows,
                recoverableCreateOutcome,
                cancellationToken);
        }
        catch (Exception exception)
        {
            throw MikroApiCreateConflictFactory.Create(result, exception);
        }
        var recoveredGuid = recovered.Values.FirstOrDefault();
        await mikroApiClient.MarkRecoveredAsync(
            result,
            $"{documentSerie}/{documentOrderNo}",
            recoveredGuid == Guid.Empty ? null : recoveredGuid,
            cancellationToken: cancellationToken);

        return recovered;
    }

    private async Task<Dictionary<int, Guid>> RecoverMikroApiAutomaticWarehouseOrderLineGuidsAsync(
        string documentSerie,
        int documentOrderNo,
        CreateIssuedWarehouseOrderRequest orderRequest,
        IReadOnlyCollection<AutomaticWarehouseOrderRow> expectedRows,
        bool uncertainWriteOutcome,
        CancellationToken cancellationToken)
    {
        var response = await MikroApiReadbackRetry.ExecuteAsync(
            uncertainWriteOutcome,
            readbackToken => TryRecoverMikroApiAutomaticWarehouseOrderLineGuidsAsync(
                documentSerie,
                documentOrderNo,
                orderRequest,
                expectedRows,
                readbackToken));

        return response ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
    }

    private static bool TryMapMikroApiAutomaticWarehouseOrderResponseRows(
        string rawResponse,
        IReadOnlyCollection<AutomaticWarehouseOrderRow> expectedRows,
        out Dictionary<int, Guid> result)
    {
        result = new Dictionary<int, Guid>(expectedRows.Count);
        var responseRows = MikroApiCreatedDocumentResultReader.ReadRows(rawResponse);
        if (responseRows.Count < expectedRows.Count)
        {
            return false;
        }

        foreach (var expectedRow in expectedRows)
        {
            if (expectedRow.OrderRowNo < 0 || expectedRow.OrderRowNo >= responseRows.Count)
            {
                result.Clear();
                return false;
            }

            result[expectedRow.OriginalRowNo] = responseRows[expectedRow.OrderRowNo].Guid;
        }

        return true;
    }

    private async Task<Dictionary<int, Guid>?> TryRecoverMikroApiAutomaticWarehouseOrderLineGuidsAsync(
        string documentSerie,
        int documentOrderNo,
        CreateIssuedWarehouseOrderRequest orderRequest,
        IReadOnlyCollection<AutomaticWarehouseOrderRow> expectedRows,
        CancellationToken cancellationToken)
    {
        var rows = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_evrakno_seri == documentSerie &&
                order.ssip_evrakno_sira == documentOrderNo &&
                order.ssip_girdepo == orderRequest.InWarehouseNo &&
                order.ssip_cikdepo == orderRequest.OutWarehouseNo)
            .Select(order => new
            {
                order.ssip_Guid,
                order.ssip_satirno,
                order.ssip_stok_kod,
                order.ssip_miktar
            })
            .ToListAsync(cancellationToken);

        if (rows.Count < expectedRows.Count)
        {
            return null;
        }

        var duplicatedRowNo = rows
            .GroupBy(row => row.ssip_satirno ?? -1)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicatedRowNo is not null)
        {
            throw new InvalidOperationException(
                "More than one automatic warehouse order line matched the same row number.");
        }

        var rowByOrderRowNo = rows
            .Where(row => row.ssip_satirno.HasValue)
            .ToDictionary(row => row.ssip_satirno!.Value);
        var result = new Dictionary<int, Guid>(expectedRows.Count);

        foreach (var expectedRow in expectedRows)
        {
            if (!rowByOrderRowNo.TryGetValue(expectedRow.OrderRowNo, out var row))
            {
                return null;
            }

            if (!string.Equals(
                    row.ssip_stok_kod?.Trim(),
                    expectedRow.Line.StockCode.Trim(),
                    StringComparison.OrdinalIgnoreCase) ||
                Math.Abs((row.ssip_miktar ?? 0d) - expectedRow.Line.Quantity) > 0.0001d)
            {
                throw new InvalidOperationException(
                    "Mikro API automatic warehouse order line could not be matched safely.");
            }

            result[expectedRow.OriginalRowNo] = row.ssip_Guid;
        }

        return result;
    }

    private AutomaticWarehouseOrderRow[] GetAutomaticWarehouseOrderRows(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines)
    {
        var automationOptions = axataOptions.Value.WarehouseOrderAutomation;
        if (request.DisableAutomaticWarehouseOrderCreation ||
            GreenGrocerShipmentLineNormalizer.IsGreenGrocerSourceWarehouse(
                request.SourceWarehouseNo,
                ResolveGreenGrocerSourceWarehouseNo()) ||
            !automationOptions.Enabled ||
            !automationOptions.CreateForInterWarehouseShipments ||
            !automationOptions.WarehouseNos.Contains(request.TargetWarehouseNo))
        {
            return [];
        }

        return lines
            .Select((line, rowNo) => new { line, rowNo })
            .Where(item => !item.line.WarehouseOrderLineGuid.HasValue)
            .Select((item, orderRowNo) => new AutomaticWarehouseOrderRow(
                item.rowNo,
                orderRowNo,
                item.line))
            .ToArray();
    }

    private bool IsGreenGrocerOrderLinkingEnabled()
    {
        var currentOptions = greenGrocerProductCaseOptions.CurrentValue;
        return currentOptions.IsOrderLinkingEnabled();
    }

    private bool IsGreenGrocerWorkflowEnabled() =>
        greenGrocerProductCaseOptions.CurrentValue.IsWorkflowEnabled();

    private int ResolveGreenGrocerSourceWarehouseNo()
    {
        var configured = greenGrocerProductCaseOptions.CurrentValue.SourceWarehouseNo;
        return configured > 0 ? configured : 56;
    }

    private static CreateInterWarehouseShipmentLineRequest[] ApplyAutomaticWarehouseOrderLineGuids(
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        IReadOnlyDictionary<int, Guid> automaticWarehouseOrderLineGuids)
    {
        if (automaticWarehouseOrderLineGuids.Count == 0)
        {
            return lines.ToArray();
        }

        return lines
            .Select((line, rowNo) => automaticWarehouseOrderLineGuids.TryGetValue(rowNo, out var warehouseOrderLineGuid)
                ? line with { WarehouseOrderLineGuid = warehouseOrderLineGuid }
                : line)
            .ToArray();
    }

    private async Task<Dictionary<int, DEPOLAR_ARASI_SIPARISLER>> CreateAutomaticWarehouseOrderLinesAsync(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyList<CreateInterWarehouseShipmentLineRequest> lines,
        DateTime movementDate,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var automationOptions = axataOptions.Value.WarehouseOrderAutomation;
        if (request.DisableAutomaticWarehouseOrderCreation ||
            GreenGrocerShipmentLineNormalizer.IsGreenGrocerSourceWarehouse(
                request.SourceWarehouseNo,
                ResolveGreenGrocerSourceWarehouseNo()) ||
            !automationOptions.Enabled ||
            !automationOptions.CreateForInterWarehouseShipments ||
            !automationOptions.WarehouseNos.Contains(request.TargetWarehouseNo))
        {
            return new Dictionary<int, DEPOLAR_ARASI_SIPARISLER>();
        }

        var unlinkedRows = lines
            .Select((line, rowNo) => new { line, rowNo })
            .Where(item => !item.line.WarehouseOrderLineGuid.HasValue)
            .ToArray();

        if (unlinkedRows.Length == 0)
        {
            return new Dictionary<int, DEPOLAR_ARASI_SIPARISLER>();
        }

        var documentSerie = $"F{request.TargetWarehouseNo}";
        var documentOrderNo = await GetNextWarehouseOrderDocumentOrderNoAsync(documentSerie, cancellationToken);
        var result = new Dictionary<int, DEPOLAR_ARASI_SIPARISLER>(unlinkedRows.Length);

        for (var orderRowNo = 0; orderRowNo < unlinkedRows.Length; orderRowNo++)
        {
            var item = unlinkedRows[orderRowNo];
            result[item.rowNo] = AutomaticWarehouseOrderFactory.CreateOrderLine(
                request.TargetWarehouseNo,
                request.SourceWarehouseNo,
                movementDate,
                movementDate,
                documentSerie,
                documentOrderNo,
                orderRowNo,
                now,
                item.line.StockCode,
                item.line.Quantity,
                item.line.UnitPrice,
                item.line.UnitPointer,
                item.line.Description ?? request.Description,
                item.line.ProjectCode,
                item.line.ProductResponsibilityCenter);
        }

        return result;
    }

    private async Task<Dictionary<Guid, DEPOLAR_ARASI_SIPARISLER>> GetAndValidateLinkedOrderLinesAsync(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyCollection<CreateInterWarehouseShipmentLineRequest> lines,
        CancellationToken cancellationToken,
        bool logOverDeliveryWarnings = true)
    {
        var linkedGuids = lines
            .Where(line => line.WarehouseOrderLineGuid.HasValue)
            .Select(line => line.WarehouseOrderLineGuid!.Value)
            .Distinct()
            .ToArray();

        if (linkedGuids.Length == 0)
        {
            return new Dictionary<Guid, DEPOLAR_ARASI_SIPARISLER>();
        }

        var orderLines = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .Where(order => linkedGuids.Contains(order.ssip_Guid))
            .ToDictionaryAsync(order => order.ssip_Guid, cancellationToken);

        var greenGrocerStockCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (IsGreenGrocerWorkflowEnabled() &&
            GreenGrocerShipmentLineNormalizer.IsGreenGrocerSourceWarehouse(
                request.SourceWarehouseNo,
                ResolveGreenGrocerSourceWarehouseNo()))
        {
            var linkedStockCodes = orderLines.Values
                .Select(order => order.ssip_stok_kod?.Trim())
                .Where(stockCode => !string.IsNullOrWhiteSpace(stockCode))
                .Select(stockCode => stockCode!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var linkedStocks = await mikroWriteDbContext.STOKLARs
                .AsNoTracking()
                .Where(stock => linkedStockCodes.Contains(stock.sto_kod))
                .Select(stock => new
                {
                    stock.sto_kod,
                    stock.sto_model_kodu
                })
                .ToListAsync(cancellationToken);
            greenGrocerStockCodes.UnionWith(
                linkedStocks
                    .Where(stock =>
                        AllowsGreenGrocerLinkedOrderOverDelivery(
                            request.SourceWarehouseNo,
                            ResolveGreenGrocerSourceWarehouseNo(),
                            stock.sto_model_kodu))
                    .Select(stock => stock.sto_kod)
                    .Where(stockCode => !string.IsNullOrWhiteSpace(stockCode))!);
        }

        var missingGuid = linkedGuids.FirstOrDefault(guid => !orderLines.ContainsKey(guid));
        if (missingGuid != Guid.Empty)
        {
            throw new KeyNotFoundException($"Warehouse order line was not found: {missingGuid}");
        }

        foreach (var group in lines
                     .Where(line => line.WarehouseOrderLineGuid.HasValue)
                     .GroupBy(line => line.WarehouseOrderLineGuid!.Value))
        {
            var orderLine = orderLines[group.Key];
            var requestedQuantity = group.Sum(line => line.Quantity);
            var remainingQuantity = (orderLine.ssip_miktar ?? 0d) - (orderLine.ssip_teslim_miktar ?? 0d);
            var isGreenGrocerLine = group.Any(line =>
                    line.GreenGrocerReferenceOrderLineGuid == group.Key) ||
                greenGrocerStockCodes.Contains(orderLine.ssip_stok_kod?.Trim() ?? string.Empty);

            if (orderLine.ssip_girdepo != request.TargetWarehouseNo ||
                orderLine.ssip_cikdepo != request.SourceWarehouseNo)
            {
                throw new InvalidOperationException(
                    "Linked warehouse order line does not match the selected source and target warehouses.");
            }

            if (orderLine.ssip_kapat_fl == true)
            {
                throw new OperationConflictException(
                    OperationConflictErrorCodes.WarehouseOrderLineClosed,
                    OperationConflictMessages.WarehouseOrderLineClosed,
                    retryable: false);
            }

            if (IsLinkedOrderOverDeliveryBlocked(
                    request.AllowLinkedOrderOverDelivery,
                    requestedQuantity,
                    remainingQuantity,
                    isGreenGrocerLine))
            {
                throw new InvalidOperationException(
                    "Shipment quantity can not be greater than linked warehouse order remaining quantity.");
            }

            if (logOverDeliveryWarnings && requestedQuantity > remainingQuantity)
            {
                logger.LogInformation(
                    "Linked warehouse order over-delivery was allowed by policy. IsGreenGrocerLine={IsGreenGrocerLine}, OrderLineGuid={OrderLineGuid}, StockCode={StockCode}, RequestedQuantity={RequestedQuantity}, RemainingQuantity={RemainingQuantity}, ExcessQuantity={ExcessQuantity}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}",
                    isGreenGrocerLine,
                    orderLine.ssip_Guid,
                    orderLine.ssip_stok_kod,
                    requestedQuantity,
                    remainingQuantity,
                    requestedQuantity - remainingQuantity,
                    request.SourceWarehouseNo,
                    request.TargetWarehouseNo);
            }

            foreach (var line in group)
            {
                if (!string.Equals(
                        orderLine.ssip_stok_kod?.Trim(),
                        line.StockCode.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "Shipment stock code must match the linked warehouse order line stock code.");
                }
            }
        }

        return orderLines;
    }

    internal static bool AllowsGreenGrocerLinkedOrderOverDelivery(
        int sourceWarehouseNo,
        int configuredGreenGrocerSourceWarehouseNo,
        string? stockModelCode) =>
        GreenGrocerShipmentLineNormalizer.IsGreenGrocerSourceWarehouse(
            sourceWarehouseNo,
            configuredGreenGrocerSourceWarehouseNo) &&
        GreenGrocerShipmentLineNormalizer.IsGreenGrocerModelCode(stockModelCode);

    internal static bool IsLinkedOrderOverDeliveryBlocked(
        bool allowLinkedOrderOverDelivery,
        double requestedQuantity,
        double remainingQuantity,
        bool isGreenGrocerLine = false) =>
        !isGreenGrocerLine &&
        !allowLinkedOrderOverDelivery &&
        requestedQuantity > remainingQuantity;

    private async Task ValidateLinkedOrdersBeforeReservationAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        var lines = await GreenGrocerShipmentLineNormalizer.DetachWarehouseOrderLinksAsync(
            mikroWriteDbContext,
            request,
            request.Lines.ToArray(),
            IsGreenGrocerWorkflowEnabled(),
            IsGreenGrocerOrderLinkingEnabled(),
            cancellationToken,
            ResolveGreenGrocerSourceWarehouseNo());

        await GetAndValidateLinkedOrderLinesAsync(
            request,
            lines,
            cancellationToken,
            logOverDeliveryWarnings: false);
        await ValidateGreenGrocerShipmentReferencesAsync(request, cancellationToken);
        mikroWriteDbContext.ChangeTracker.Clear();
    }

    private async Task<CreateInterWarehouseShipmentRequest> AttachGreenGrocerReferencesAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        if (!greenGrocerProductCaseOptions.CurrentValue.Enabled ||
            !greenGrocerProductCaseOptions.CurrentValue.AuthDbTrackingEnabled ||
            !GreenGrocerShipmentLineNormalizer.IsGreenGrocerSourceWarehouse(
                request.SourceWarehouseNo,
                ResolveGreenGrocerSourceWarehouseNo()))
        {
            return DetachGreenGrocerReferences(request);
        }

        var candidateGuids = request.Lines
            .SelectMany(line => new[]
            {
                line.GreenGrocerReferenceOrderLineGuid,
                line.WarehouseOrderLineGuid
            })
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .Distinct()
            .ToArray();
        if (candidateGuids.Length == 0)
        {
            return request;
        }

        IReadOnlyCollection<Guid> snapshotLineGuids;
        try
        {
            snapshotLineGuids = await authDbContext.GreenGrocerOrderLineSnapshots
                .AsNoTracking()
                .Where(snapshot => candidateGuids.Contains(snapshot.WarehouseOrderLineGuid))
                .Select(snapshot => snapshot.WarehouseOrderLineGuid)
                .ToListAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Manav siparis snapshot tablosu okunamadi; sevk klasik Mikro akisi ile devam edecek.");
            return DetachGreenGrocerReferences(request);
        }

        var snapshotLineGuidSet = snapshotLineGuids.ToHashSet();

        return request with
        {
            Lines = request.Lines
                .Select(line => line.GreenGrocerReferenceOrderLineGuid.HasValue ||
                                !line.WarehouseOrderLineGuid.HasValue ||
                                !snapshotLineGuidSet.Contains(line.WarehouseOrderLineGuid.Value)
                    ? line
                    : line with
                    {
                        GreenGrocerReferenceOrderLineGuid = line.WarehouseOrderLineGuid
                    })
                .ToArray()
        };
    }

    private async Task ValidateGreenGrocerShipmentReferencesAsync(
        CreateInterWarehouseShipmentRequest request,
        CancellationToken cancellationToken)
    {
        if (!greenGrocerProductCaseOptions.CurrentValue.AuthDbTrackingEnabled)
        {
            return;
        }

        var referencedLines = request.Lines
            .Where(line => line.GreenGrocerReferenceOrderLineGuid.HasValue)
            .GroupBy(line => line.GreenGrocerReferenceOrderLineGuid!.Value)
            .ToArray();

        if (referencedLines.Length == 0)
        {
            return;
        }

        var referenceGuids = referencedLines.Select(group => group.Key).ToArray();
        IReadOnlyDictionary<Guid, GreenGrocerOrderLineSnapshot> snapshots;
        try
        {
            snapshots = await authDbContext.GreenGrocerOrderLineSnapshots
                .AsNoTracking()
                .Where(snapshot => referenceGuids.Contains(snapshot.WarehouseOrderLineGuid))
                .ToDictionaryAsync(snapshot => snapshot.WarehouseOrderLineGuid, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Manav sevk snapshot dogrulamasi calistirilamadi; sevk klasik Mikro kurallariyla devam edecek.");
            return;
        }

        foreach (var group in referencedLines)
        {
            if (!snapshots.TryGetValue(group.Key, out var snapshot))
            {
                logger.LogWarning(
                    "Manav sevk snapshot kaydi bulunamadi; Mikro siparis baglantisi ile sevke devam edilecek. OrderLineGuid={OrderLineGuid}",
                    group.Key);
                continue;
            }

            if (snapshot.SourceWarehouseNo != request.SourceWarehouseNo ||
                snapshot.TargetWarehouseNo != request.TargetWarehouseNo ||
                group.Any(line => !string.Equals(
                    line.StockCode.Trim(),
                    snapshot.StockCode,
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw new OperationConflictException(
                    OperationConflictErrorCodes.MikroDocumentContentMismatch,
                    "Manav sevk satiri secilen siparis, depo veya urunle eslesmiyor.",
                    retryable: false);
            }

            var currentShipmentQuantity = group.Sum(line => line.Quantity);
            var previousShipmentQuantity = snapshot.ActualShippedQuantity.GetValueOrDefault();
            var actualQuantity = previousShipmentQuantity + currentShipmentQuantity;
            var expectedQuantity = snapshot.EstimatedQuantity;
            var warningLimit = expectedQuantity * (1d + (snapshot.OverDeliveryTolerancePercent / 100d));
            var criticalLimit = expectedQuantity * snapshot.SevereOverDeliveryMultiplier;
            var currentShipmentCaseCount = group.Sum(line => line.GreenGrocerActualCaseCount.GetValueOrDefault());
            var previousShipmentCaseCount = snapshot.ActualShippedCaseCount.GetValueOrDefault();
            var actualCaseCount = previousShipmentCaseCount + currentShipmentCaseCount;
            var expectedCaseCount = snapshot.InputQuantity;

            if (expectedQuantity <= 0d || criticalLimit <= warningLimit)
            {
                logger.LogWarning(
                    "Manav siparis tolerans bilgisi gecersiz; sevk engellenmeden devam edecek. StockCode={StockCode}, ExpectedQuantity={ExpectedQuantity}, WarningLimit={WarningLimit}, CriticalLimit={CriticalLimit}",
                    snapshot.StockCode,
                    expectedQuantity,
                    warningLimit,
                    criticalLimit);
                continue;
            }

            var severity = EvaluateGreenGrocerShipmentSeverity(
                expectedQuantity,
                actualQuantity,
                snapshot.OverDeliveryTolerancePercent,
                snapshot.SevereOverDeliveryMultiplier);

            var quantityExceeded = actualQuantity > expectedQuantity;
            var caseCountExceeded = expectedCaseCount > 0d && actualCaseCount > expectedCaseCount;
            if (quantityExceeded || caseCountExceeded ||
                severity != GreenGrocerShipmentSeverity.Normal ||
                snapshot.RequiresManualApproval)
            {
                logger.LogWarning(
                    "Manav siparisli sevk miktari uyarisi; sevk engellenmeden devam edecek. StockCode={StockCode}, Severity={Severity}, ExpectedQuantity={ExpectedQuantity}, ActualQuantity={ActualQuantity}, ExpectedCaseCount={ExpectedCaseCount}, ActualCaseCount={ActualCaseCount}, QuantityExceeded={QuantityExceeded}, CaseCountExceeded={CaseCountExceeded}",
                    snapshot.StockCode,
                    severity,
                    expectedQuantity,
                    actualQuantity,
                    expectedCaseCount,
                    actualCaseCount,
                    quantityExceeded,
                    caseCountExceeded);
            }
        }
    }

    private static CreateInterWarehouseShipmentRequest DetachGreenGrocerReferences(
        CreateInterWarehouseShipmentRequest request) =>
        request with
        {
            Lines = request.Lines
                .Select(line => line with
                {
                    GreenGrocerReferenceOrderLineGuid = null,
                    GreenGrocerOverDeliveryConfirmed = false
                })
                .ToArray()
        };

    private async Task TryTrackGreenGrocerShipmentAsync(
        CreateInterWarehouseShipmentRequest request,
        CreateInterWarehouseShipmentResponse response)
    {
        if (!greenGrocerProductCaseOptions.CurrentValue.AuthDbTrackingEnabled)
        {
            return;
        }

        var referencedLines = request.Lines
            .Where(line => line.GreenGrocerReferenceOrderLineGuid.HasValue)
            .GroupBy(line => line.GreenGrocerReferenceOrderLineGuid!.Value)
            .ToArray();
        if (referencedLines.Length == 0 || !request.ClientRequestId.HasValue)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await TrackGreenGrocerShipmentAsync(request, response, referencedLines, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Manav sevk toplamlari destek tablosuna yazilamadi. ClientRequestId={ClientRequestId}, DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}",
                request.ClientRequestId,
                response.DocumentSerie,
                response.DocumentOrderNo);
        }
    }

    private async Task TrackGreenGrocerShipmentAsync(
        CreateInterWarehouseShipmentRequest request,
        CreateInterWarehouseShipmentResponse response,
        IReadOnlyCollection<IGrouping<Guid, CreateInterWarehouseShipmentLineRequest>> referencedLines,
        CancellationToken cancellationToken)
    {
        var clientRequestId = request.ClientRequestId
            ?? throw new InvalidOperationException("Client request id is required for green grocer shipment tracking.");
        var referenceGuids = referencedLines.Select(group => group.Key).ToArray();
        await using var transaction = await authDbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var snapshots = await authDbContext.GreenGrocerOrderLineSnapshots
            .Where(snapshot => referenceGuids.Contains(snapshot.WarehouseOrderLineGuid))
            .ToDictionaryAsync(snapshot => snapshot.WarehouseOrderLineGuid, cancellationToken);

        var existingReferences = await authDbContext.GreenGrocerShipmentLineRecords
            .AsNoTracking()
            .Where(record =>
                record.ClientRequestId == clientRequestId &&
                referenceGuids.Contains(record.WarehouseOrderLineGuid))
            .Select(record => record.WarehouseOrderLineGuid)
            .ToListAsync(cancellationToken);
        var existingReferenceSet = existingReferences.ToHashSet();
        var createdAtUtc = DateTime.UtcNow;

        foreach (var group in referencedLines)
        {
            if (existingReferenceSet.Contains(group.Key) ||
                !snapshots.TryGetValue(group.Key, out var snapshot))
            {
                continue;
            }

            var actualCaseCountForShipment = SumCompleteGreenGrocerCaseCount(
                group.Select(line => line.GreenGrocerActualCaseCount));

            await authDbContext.GreenGrocerShipmentLineRecords.AddAsync(
                new GreenGrocerShipmentLineRecord(
                    Guid.NewGuid(),
                    clientRequestId,
                    snapshot.Id,
                    group.Key,
                    response.DocumentSerie,
                    response.DocumentOrderNo,
                    group.Sum(line => line.Quantity),
                    createdAtUtc,
                    actualCaseCountForShipment),
                cancellationToken);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);

        var snapshotIds = snapshots.Values.Select(snapshot => snapshot.Id).ToArray();
        var shipmentTotals = await authDbContext.GreenGrocerShipmentLineRecords
            .AsNoTracking()
            .Where(record => snapshotIds.Contains(record.OrderLineSnapshotId))
            .GroupBy(record => record.OrderLineSnapshotId)
            .Select(group => new
            {
                SnapshotId = group.Key,
                ActualQuantity = group.Sum(item => item.ActualQuantity),
                RecordCount = group.Count(),
                MissingCaseCount = group.Count(item => !item.ActualCaseCount.HasValue),
                ActualCaseCount = group.Sum(item => item.ActualCaseCount ?? 0d)
            })
            .ToDictionaryAsync(item => item.SnapshotId, cancellationToken);

        foreach (var snapshot in snapshots.Values)
        {
            var hasTotals = shipmentTotals.TryGetValue(snapshot.Id, out var totals);
            var actualQuantity = hasTotals ? totals!.ActualQuantity : 0d;
            double? actualCaseCount = hasTotals && totals!.RecordCount > 0 && totals.MissingCaseCount == 0
                ? Math.Round(totals.ActualCaseCount, 3, MidpointRounding.AwayFromZero)
                : null;
            snapshot.RecordShipment(
                actualQuantity,
                actualCaseCount,
                request.RequestedByUserId,
                createdAtUtc);
        }

        await authDbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static GreenGrocerShipmentSeverity EvaluateGreenGrocerShipmentSeverity(
        double expectedQuantity,
        double actualQuantity,
        double tolerancePercent,
        double severeMultiplier)
    {
        var warningLimit = expectedQuantity * (1d + (tolerancePercent / 100d));
        var criticalLimit = expectedQuantity * severeMultiplier;
        if (actualQuantity >= criticalLimit)
        {
            return GreenGrocerShipmentSeverity.Critical;
        }

        return actualQuantity > warningLimit
            ? GreenGrocerShipmentSeverity.ConfirmationRequired
            : GreenGrocerShipmentSeverity.Normal;
    }

    internal static double? SumCompleteGreenGrocerCaseCount(IEnumerable<double?> caseCounts)
    {
        var values = caseCounts.ToArray();
        if (values.Length == 0 || values.Any(value => !value.HasValue || value.Value <= 0d))
        {
            return null;
        }

        return Math.Round(
            values.Sum(value => value!.Value),
            3,
            MidpointRounding.AwayFromZero);
    }

    private static bool ShouldUpdateLinkedOrderDeliveredQuantities(
        CreateInterWarehouseShipmentRequest request,
        IReadOnlyCollection<CreateInterWarehouseShipmentLineRequest> lines) =>
        request.UpdateLinkedOrderDeliveredQuantities ||
        lines.Any(line => line.WarehouseOrderLineGuid.HasValue);

    internal static void ApplyLinkedOrderDeliveredQuantities(
        IReadOnlyCollection<CreateInterWarehouseShipmentLineRequest> lines,
        IReadOnlyDictionary<Guid, DEPOLAR_ARASI_SIPARISLER> linkedOrderLines,
        DateTime now)
    {
        foreach (var group in lines
                     .Where(line => line.WarehouseOrderLineGuid.HasValue)
                     .GroupBy(line => line.WarehouseOrderLineGuid!.Value))
        {
            if (!linkedOrderLines.TryGetValue(group.Key, out var orderLine))
            {
                continue;
            }

            var deliveredQuantity = (orderLine.ssip_teslim_miktar ?? 0d) + group.Sum(line => line.Quantity);
            var totalQuantity = orderLine.ssip_miktar ?? 0d;

            orderLine.ssip_teslim_miktar = totalQuantity > 0d
                ? Math.Min(deliveredQuantity, totalQuantity)
                : deliveredQuantity;
            orderLine.ssip_kapat_fl = totalQuantity > 0d &&
                orderLine.ssip_teslim_miktar >= totalQuantity;
            orderLine.ssip_lastup_user = MikroUserNo;
            orderLine.ssip_lastup_date = now;
        }
    }

    private async Task<int> GetNextWarehouseOrderDocumentOrderNoAsync(
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .Where(order => order.ssip_evrakno_seri == documentSerie)
            .MaxAsync(order => order.ssip_evrakno_sira, cancellationToken);

        return currentMax.HasValue ? currentMax.Value + 1 : FirstDocumentOrderNo;
    }

    private async Task<int> GetNextDocumentOrderNoAsync(
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.STOK_HAREKETLERIs
            .Where(movement =>
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_evrakno_seri == documentSerie)
            .MaxAsync(movement => movement.sth_evrakno_sira, cancellationToken);

        return currentMax.HasValue ? currentMax.Value + 1 : FirstDocumentOrderNo;
    }

    private static STOK_HAREKETLERI CreateMovement(
        CreateInterWarehouseShipmentRequest request,
        CreateInterWarehouseShipmentLineRequest line,
        int rowNo,
        DateTime now,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string documentSerie,
        int documentOrderNo,
        string offlineTraceKey)
    {
        var unitPrice = line.UnitPrice;
        var amount = line.Quantity * unitPrice;

        return new STOK_HAREKETLERI
        {
            sth_Guid = Guid.NewGuid(),
            sth_DBCno = 0,
            sth_SpecRECno = 0,
            sth_iptal = false,
            sth_fileid = MovementFileId,
            sth_hidden = false,
            sth_kilitli = false,
            sth_degisti = false,
            sth_checksum = 0,
            sth_create_user = MikroUserNo,
            sth_create_date = now,
            sth_lastup_user = MikroUserNo,
            sth_lastup_date = now,
            sth_special1 = string.Empty,
            sth_special2 = string.Empty,
            sth_special3 = string.Empty,
            sth_firmano = 0,
            sth_subeno = 0,
            sth_tarih = movementDate,
            sth_tip = MovementType,
            sth_cins = MovementGenre,
            sth_normal_iade = NormalMovement,
            sth_evraktip = InterWarehouseShipmentDocumentType,
            sth_evrakno_seri = documentSerie,
            sth_evrakno_sira = documentOrderNo,
            sth_satirno = rowNo,
            sth_belge_no = "",
            sth_belge_tarih = documentDate,
            sth_stok_kod = line.StockCode.Trim(),
            sth_isk_mas1 = 0,
            sth_isk_mas2 = 1,
            sth_isk_mas3 = 1,
            sth_isk_mas4 = 1,
            sth_isk_mas5 = 1,
            sth_isk_mas6 = 1,
            sth_isk_mas7 = 1,
            sth_isk_mas8 = 1,
            sth_isk_mas9 = 1,
            sth_isk_mas10 = 1,
            sth_sat_iskmas1 = false,
            sth_sat_iskmas2 = false,
            sth_sat_iskmas3 = false,
            sth_sat_iskmas4 = false,
            sth_sat_iskmas5 = false,
            sth_sat_iskmas6 = false,
            sth_sat_iskmas7 = false,
            sth_sat_iskmas8 = false,
            sth_sat_iskmas9 = false,
            sth_sat_iskmas10 = false,
            sth_pos_satis = 0,
            sth_promosyon_fl = false,
            sth_cari_cinsi = 0,
            sth_cari_kodu = string.Empty,
            sth_cari_grup_no = 0,
            sth_isemri_gider_kodu = string.Empty,
            sth_plasiyer_kodu = string.Empty,
            sth_har_doviz_cinsi = 0,
            sth_har_doviz_kuru = 1d,
            sth_alt_doviz_kuru = 0d,
            sth_stok_doviz_cinsi = 0,
            sth_stok_doviz_kuru = 1d,
            sth_miktar = line.Quantity,
            sth_miktar2 = 0d,
            sth_birim_pntr = MikroUnitPointers.Primary,
            sth_tutar = amount,
            sth_iskonto1 = 0d,
            sth_iskonto2 = 0d,
            sth_iskonto3 = 0d,
            sth_iskonto4 = 0d,
            sth_iskonto5 = 0d,
            sth_iskonto6 = 0d,
            sth_masraf1 = 0d,
            sth_masraf2 = 0d,
            sth_masraf3 = 0d,
            sth_masraf4 = 0d,
            sth_vergi_pntr = 0,
            sth_vergi = 0d,
            sth_masraf_vergi_pntr = 0,
            sth_masraf_vergi = 0d,
            sth_netagirlik = 0d,
            sth_odeme_op = 0,
            sth_aciklama = NormalizeText(line.Description ?? request.Description),
            sth_sip_uid = Guid.Empty,
            sth_fat_uid = Guid.Empty,
            sth_giris_depo_no = request.TransitWarehouseNo,
            sth_cikis_depo_no = request.SourceWarehouseNo,
            sth_malkbl_sevk_tarihi = movementDate,
            sth_cari_srm_merkezi = NormalizeText(line.CustomerResponsibilityCenter),
            sth_stok_srm_merkezi = NormalizeText(line.ProductResponsibilityCenter),
            sth_fis_tarihi = MikroEmptyDate,
            sth_fis_sirano = 0,
            sth_vergisiz_fl = false,
            sth_maliyet_ana = 0d,
            sth_maliyet_alternatif = 0d,
            sth_maliyet_orjinal = 0d,
            sth_adres_no = 1,
            sth_parti_kodu = NormalizeText(line.PartyCode),
            sth_lot_no = line.LotNo,
            sth_kons_uid = Guid.Empty,
            sth_proje_kodu = NormalizeText(line.ProjectCode),
            sth_exim_kodu = string.Empty,
            sth_otv_pntr = 0,
            sth_otv_vergi = 0d,
            sth_brutagirlik = 0d,
            sth_disticaret_turu = 0,
            sth_otvtutari = 0d,
            sth_otvvergisiz_fl = false,
            sth_oiv_pntr = 0,
            sth_oiv_vergi = 0d,
            sth_oivvergisiz_fl = false,
            sth_fiyat_liste_no = -1,
            sth_oivtutari = 0d,
            sth_Tevkifat_turu = 0,
            sth_nakliyedeposu = request.TargetWarehouseNo,
            sth_nakliyedurumu = WaitingShippingState,
            sth_yetkili_uid = Guid.Empty,
            sth_taxfree_fl = false,
            sth_ilave_edilecek_kdv = 0d,
            sth_ismerkezi_kodu = string.Empty,
            sth_HareketGrupKodu1 = string.Empty,
            sth_HareketGrupKodu2 = string.Empty,
            sth_HareketGrupKodu3 = string.Empty,
            sth_Olcu1 = 0d,
            sth_Olcu2 = 0d,
            sth_Olcu3 = 0d,
            sth_Olcu4 = 0d,
            sth_Olcu5 = 0d,
            sth_FormulMiktarNo = 0,
            sth_FormulMiktar = 0d,
            sth_eirs_senaryo = 0,
            sth_eirs_tipi = 0,
            sth_teslim_tarihi = movementDate,
            sth_matbu_fl = false,
            sth_satis_fiyat_doviz_cinsi = 0,
            sth_satis_fiyat_doviz_kuru = 1d,
            sth_eticaret_kanal_kodu = offlineTraceKey,
            sth_bagli_ithalat_kodu = string.Empty,
            sth_tevkifat_sifirlandi_fl = false
        };
    }

    private static void Validate(CreateInterWarehouseShipmentRequest request)
    {
        if (request.SourceWarehouseNo <= 0)
        {
            throw new ArgumentException("Source warehouse no must be greater than zero.", nameof(request.SourceWarehouseNo));
        }

        if (request.TargetWarehouseNo <= 0)
        {
            throw new ArgumentException("Target warehouse no must be greater than zero.", nameof(request.TargetWarehouseNo));
        }

        if (request.TransitWarehouseNo <= 0)
        {
            throw new ArgumentException("Transit warehouse no must be greater than zero.", nameof(request.TransitWarehouseNo));
        }

        if (request.SourceWarehouseNo == request.TargetWarehouseNo)
        {
            throw new ArgumentException("Source warehouse and target warehouse can not be the same.");
        }

        if (request.DocumentDate.HasValue &&
            request.MovementDate.HasValue &&
            request.DocumentDate.Value.Date < request.MovementDate.Value.Date)
        {
            throw new ArgumentException("Document date can not be earlier than movement date.", nameof(request.DocumentDate));
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new ArgumentException("At least one shipment line is required.", nameof(request.Lines));
        }

        foreach (var line in request.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.StockCode))
            {
                throw new ArgumentException("Stock code is required.", nameof(request.Lines));
            }

            if (line.Quantity <= 0)
            {
                throw new ArgumentException("Line quantity must be greater than zero.", nameof(request.Lines));
            }

            CreateQuantityLimits.EnsureWithinMaximum(line.Quantity, nameof(request.Lines));

            if (line.UnitPrice < 0)
            {
                throw new ArgumentException("Line unit price can not be negative.", nameof(request.Lines));
            }

            if (line.UnitPointer is < 1 or > byte.MaxValue)
            {
                throw new ArgumentException("Line unit pointer must be between 1 and 255.", nameof(request.Lines));
            }

            if (line.LotNo < 0)
            {
                throw new ArgumentException("Line lot no can not be negative.", nameof(request.Lines));
            }

            if (line.GreenGrocerActualCaseCount.HasValue)
            {
                if (line.GreenGrocerActualCaseCount.Value <= 0d)
                {
                    throw new ArgumentException("Green grocer actual case count must be greater than zero.", nameof(request.Lines));
                }

                CreateQuantityLimits.EnsureWithinMaximum(line.GreenGrocerActualCaseCount.Value, nameof(request.Lines));
            }
        }
    }

    private static void AddParameter(
        DbCommand command,
        string name,
        DbType type,
        object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static string ResolveOfflineTraceKey(Guid? clientRequestId) =>
        clientRequestId.HasValue ? MobileOfflineSyncService.ToTraceKey(clientRequestId.Value) : string.Empty;

    private static bool IsStockMovementDuplicateDocumentLineException(Exception exception)
    {
        var sqlException = exception.GetBaseException() as SqlException;

        if (sqlException is null)
        {
            return false;
        }

        return sqlException.Errors
            .Cast<SqlError>()
            .Any(error =>
                error.Number is 2601 or 2627 &&
                error.Message.Contains("STOK_HAREKETLERI", StringComparison.OrdinalIgnoreCase) &&
                error.Message.Contains("NDX_STOK_HAREKETLERI_05", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsTransientSqlWriteException(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return false;
        }

        if (exception is TimeoutException)
        {
            return true;
        }

        if (exception is SqlException sqlException)
        {
            return ContainsTransientSqlError(sqlException);
        }

        if (exception is AggregateException aggregateException)
        {
            return aggregateException.InnerExceptions.Any(IsTransientSqlWriteException);
        }

        return exception.InnerException is not null &&
            IsTransientSqlWriteException(exception.InnerException);
    }

    private static bool ContainsTransientSqlError(SqlException sqlException)
    {
        foreach (SqlError error in sqlException.Errors)
        {
            if (IsTransientSqlErrorNumber(error.Number))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTransientSqlErrorNumber(int errorNumber) =>
        errorNumber is
            -2 or
            1205 or
            1222 or
            40613 or
            40197 or
            40501 or
            49918 or
            49919 or
            49920 or
            10928 or
            10929;

    private sealed record AutomaticWarehouseOrderRow(
        int OriginalRowNo,
        int OrderRowNo,
        CreateInterWarehouseShipmentLineRequest Line);

    private sealed record RecoveredInterWarehouseShipmentCreate(
        string DocumentSerie,
        int DocumentOrderNo,
        DateTime MovementDate,
        DateTime DocumentDate,
        string DocumentNo,
        int SourceWarehouseNo,
        int TargetWarehouseNo,
        int TransitWarehouseNo,
        int LineCount,
        double TotalQuantity,
        double TotalAmount,
        IReadOnlyDictionary<int, Guid> MovementGuidByRowNo);

    private sealed record ShipmentDuplicateRow(
        string DocumentSerie,
        int? DocumentOrderNo,
        DateTime? MovementDate,
        DateTime? DocumentDate,
        string DocumentNo,
        int SourceWarehouseNo,
        int TargetWarehouseNo,
        int TransitWarehouseNo,
        int? RowNo,
        string? StockCode,
        double Quantity,
        int UnitPointer,
        double Amount,
        string? Description,
        string? PartyCode,
        int LotNo,
        string? ProjectCode,
        string? CustomerResponsibilityCenter,
        string? ProductResponsibilityCenter,
        string? TraceKey)
    {
        public InterWarehouseShipmentRecoveryLine ToRecoveryLine() =>
            new(
                RowNo,
                StockCode,
                Quantity,
                UnitPointer,
                Amount,
                Description,
                PartyCode,
                LotNo,
                ProjectCode,
                CustomerResponsibilityCenter,
                ProductResponsibilityCenter,
                TraceKey);
    }

    private sealed class ShipmentDocumentSequenceCollisionException(
        string documentSerie,
        int documentOrderNo,
        Exception innerException)
        : InvalidOperationException(
            $"Inter warehouse shipment sequence {documentSerie}/{documentOrderNo} was occupied by another writer.",
            innerException)
    {
        public string DocumentSerie { get; } = documentSerie;

        public int DocumentOrderNo { get; } = documentOrderNo;
    }

    private sealed class ShipmentCreateLockLease(
        DbConnection connection,
        bool closeConnection,
        SemaphoreSlim localLock,
        string lockResource,
        ILogger<CreateInterWarehouseShipmentUseCase> leaseLogger)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (connection.State == ConnectionState.Open)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = """
                        EXEC sys.sp_releaseapplock
                            @Resource = @resource,
                            @LockOwner = 'Session';
                        """;
                    AddParameter(command, "@resource", DbType.String, lockResource);
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
            catch (Exception exception)
            {
                leaseLogger.LogWarning(
                    exception,
                    "Inter warehouse shipment create SQL application lock could not be released explicitly. Resource={LockResource}",
                    lockResource);
            }
            finally
            {
                if (closeConnection && connection.State != ConnectionState.Closed)
                {
                    await connection.CloseAsync();
                }

                localLock.Release();
            }
        }
    }
}
