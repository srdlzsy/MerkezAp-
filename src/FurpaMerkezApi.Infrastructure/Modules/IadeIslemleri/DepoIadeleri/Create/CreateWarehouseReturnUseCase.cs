using System.Data;
using System.Diagnostics;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.IadeIslemleri.DepoIadeleri.Create;

public sealed class CreateWarehouseReturnUseCase(
    MikroWriteDbContext mikroWriteDbContext,
    IOptions<MikroWriteOptions> mikroWriteOptions,
    IOptions<AxataSynchronizationOptions> axataOptions,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    IOptionsMonitor<MikroWriteBatchingOptions> mikroWriteBatchingOptions,
    MikroApiClient mikroApiClient,
    MobileOfflineSyncService mobileOfflineSyncService,
    ILogger<CreateWarehouseReturnUseCase> logger)
    : ICreateWarehouseReturnUseCase
{
    private const short MovementFileId = 16;
    private const short MikroUserNo = 39;
    private const byte MovementType = 2;
    private const byte MovementGenre = 6;
    private const byte ReturnMovement = 1;
    private const byte InterWarehouseShipmentDocumentType = 17;
    private const byte WaitingShippingState = 0;
    private const int FirstDocumentOrderNo = 0;
    private const string DahiliStokHareketKaydetPath = "/Api/apiMethods/DahiliStokHareketKaydetV2";
    private const string DepolarArasiSiparisKaydetPath = "/Api/apiMethods/DepolarArasiSiparisKaydetV2";
    private const string OfflineOperationCode = "iade-islemleri.giden-depo-iadeleri.create";
    private static readonly DateTime MikroEmptyDate = new(1899, 12, 30);

    public async Task<CreateWarehouseReturnResponse> ExecuteAsync(
        CreateWarehouseReturnRequest request,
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

        return await OfflineCreateGuard.ExecuteAsync(
            mobileOfflineSyncService,
            OfflineOperationCode,
            request.RequestedByUserId,
            request.SourceWarehouseNo,
            request.ClientRequestId,
            request,
            (stored, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                stored is null ? request : MobileOfflineSyncService.DeserializeRequest<CreateWarehouseReturnRequest>(stored),
                innerCancellationToken),
            innerCancellationToken => ExecuteRoutedAsync(request, innerCancellationToken),
            cancellationToken,
            preventReexecutionAfterUncertainOutcome: true,
            verifyCompletedWithRecovery: true);
    }

    public Task<OfflineSyncStatusDto<CreateWarehouseReturnResponse>> GetOfflineSyncStatusAsync(
        Guid requestedByUserId,
        Guid clientRequestId,
        CancellationToken cancellationToken) =>
        mobileOfflineSyncService.GetStatusAsync<CreateWarehouseReturnResponse>(
            OfflineOperationCode,
            requestedByUserId,
            clientRequestId,
            (storedRequestPayload, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                MobileOfflineSyncService.DeserializeRequest<CreateWarehouseReturnRequest>(storedRequestPayload),
                innerCancellationToken),
            cancellationToken,
            verifyCompletedWithRecovery: true);

    private Task<CreateWarehouseReturnResponse> ExecuteRoutedAsync(
        CreateWarehouseReturnRequest request,
        CancellationToken cancellationToken) =>
        mikroWriteRoutingOptions.CurrentValue.WarehouseReturn switch
        {
            MikroWriteMode.Database => ExecuteDatabaseAsync(request, cancellationToken),
            MikroWriteMode.MikroApi => ExecuteMikroApiAsync(request, cancellationToken),
            MikroWriteMode.DualShadow => ExecuteDualShadowAsync(request, cancellationToken),
            var mode => throw new InvalidOperationException(
                $"Unsupported MikroWriteRouting:WarehouseReturn mode '{mode}'.")
        };

    private async Task<CreateWarehouseReturnResponse> ExecuteDatabaseAsync(
        CreateWarehouseReturnRequest request,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var now = DateTime.Now;
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var documentSerie = $"F{request.SourceWarehouseNo}";
        var documentNo = NormalizeText(request.DocumentNo);
        var lines = request.Lines.ToArray();
        var offlineTraceKey = ResolveOfflineTraceKey(request.ClientRequestId);
        var totalStopwatch = Stopwatch.StartNew();
        var phaseStartedAt = Stopwatch.GetTimestamp();

        void LogCreatePhase(string phase, int lineCount)
        {
            var elapsed = Stopwatch.GetElapsedTime(phaseStartedAt);
            if (elapsed.TotalMilliseconds >= 500d)
            {
                logger.LogInformation(
                    "Warehouse return create phase {Phase} completed in {ElapsedMs} ms. TotalMs={TotalMs}, DocumentSerie={DocumentSerie}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, TransitWarehouseNo={TransitWarehouseNo}, LineCount={LineCount}, Route=Database",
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

        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();
        var executionAttempt = 0;

        var writeResult = await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            if (executionAttempt++ > 0)
            {
                var recovered = await TryRecoverOfflineResponseAsync(request, cancellationToken);
                if (recovered is not null)
                {
                    return recovered;
                }
            }

            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);
            await MikroStockMovementWriteCoordinator.AcquireAsync(
                mikroWriteDbContext,
                mikroWriteBatchingOptions.CurrentValue,
                cancellationToken);
            LogCreatePhase("begin-transaction", lines.Length);

            try
            {
                var documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);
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
                    var movement = CreateMovement(
                        request,
                        lines[rowNo],
                        rowNo,
                        now,
                        movementDate,
                        documentDate,
                        documentNo,
                        documentSerie,
                        documentOrderNo,
                        offlineTraceKey);

                    movements.Add(movement);

                    if (automaticOrderLines.TryGetValue(rowNo, out var automaticOrderLine))
                    {
                        movementExtras.Add(AutomaticWarehouseOrderFactory.CreateMovementExtra(
                            movement.sth_Guid,
                            automaticOrderLine.ssip_Guid,
                            now));
                    }
                }
                LogCreatePhase("build-movement-rows", movements.Count);

                var batchingOptions = mikroWriteBatchingOptions.CurrentValue;
                var useBulkMovementWrite = batchingOptions.WarehouseReturnEnabled;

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
                        "Warehouse return stock movements were inserted with single-row Mikro trigger batches. ElapsedMs={ElapsedMs}, BatchCount={BatchCount}, LineCount={LineCount}, DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, TransitWarehouseNo={TransitWarehouseNo}",
                        bulkStopwatch.Elapsed.TotalMilliseconds,
                        movements.Count,
                        movements.Count,
                        documentSerie,
                        documentOrderNo,
                        request.SourceWarehouseNo,
                        request.TargetWarehouseNo,
                        request.TransitWarehouseNo);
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

                return new CreateWarehouseReturnResponse(
                    documentSerie,
                    documentOrderNo,
                    movementDate,
                    documentDate,
                    documentNo,
                    request.SourceWarehouseNo,
                    request.TargetWarehouseNo,
                    request.TransitWarehouseNo,
                    movements.Count,
                    movements.Sum(movement => movement.sth_miktar ?? 0d),
                    movements.Sum(movement => movement.sth_tutar ?? 0d),
                    options.ConnectionStringName);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });

        mikroWriteDbContext.ChangeTracker.Clear();
        var verified = await TryRecoverWarehouseReturnResponseAsync(
            writeResult.DocumentSerie,
            writeResult.DocumentOrderNo,
            request,
            lines,
            movementDate,
            documentDate,
            documentNo,
            CancellationToken.None);

        return verified is null
            ? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed()
            : ToResponse(verified, options.ConnectionStringName);
    }

    private async Task<CreateWarehouseReturnResponse> ExecuteMikroApiAsync(
        CreateWarehouseReturnRequest request,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var documentSerie = $"F{request.SourceWarehouseNo}";
        var documentNo = NormalizeText(request.DocumentNo);
        var description = NormalizeText(request.Description);
        var lines = request.Lines.ToArray();
        var offlineTraceKey = ResolveOfflineTraceKey(request.ClientRequestId);

        mikroWriteDbContext.ChangeTracker.Clear();
        var automaticWarehouseOrderLineGuids = await CreateMikroApiAutomaticWarehouseOrderLineGuidsAsync(
            request,
            lines,
            movementDate,
            cancellationToken);

        await using var sequenceLock = await MikroDocumentSequenceLock.AcquireAsync(
            mikroWriteDbContext,
            "WarehouseReturn",
            documentSerie,
            cancellationToken);
        var documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);
        var payload = WarehouseReturnMikroApiPayloadFactory.Create(
            request,
            lines,
            movementDate,
            documentDate,
            documentNo,
            documentSerie,
            documentOrderNo,
            description,
            automaticWarehouseOrderLineGuids,
            offlineTraceKey);

        logger.LogInformation(
            "Warehouse return create is routed to Mikro API {Path}. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, SourceWarehouseNo={SourceWarehouseNo}, TargetWarehouseNo={TargetWarehouseNo}, TransitWarehouseNo={TransitWarehouseNo}, LineCount={LineCount}",
            DahiliStokHareketKaydetPath,
            documentSerie,
            documentOrderNo,
            request.SourceWarehouseNo,
            request.TargetWarehouseNo,
            request.TransitWarehouseNo,
            lines.Length);

        var result = await mikroApiClient.PostWithMikroPayloadAsync<JsonElement>(
            DahiliStokHareketKaydetPath,
            payload,
            cancellationToken);

        var recoverableCreateOutcome = MikroApiWriteAuditService.IsRecoverableCreateOutcome(result);
        if (result.IsError && !recoverableCreateOutcome)
        {
            throw new InvalidOperationException(
                result.ErrorMessage ?? "Mikro API warehouse return create failed.");
        }

        RecoveredWarehouseReturnCreate recovered;
        try
        {
            recovered = await RecoverMikroApiCreateResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                lines,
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

        var recoveredGuid = recovered.MovementGuidByRowNo.Values.FirstOrDefault();
        await mikroApiClient.MarkRecoveredAsync(
            result,
            recovered.DocumentNo,
            recoveredGuid == Guid.Empty ? null : recoveredGuid,
            cancellationToken: cancellationToken);

        if (result.IsError)
        {
            logger.LogWarning(
                "Recovered warehouse return after an unknown Mikro API write outcome. Document={DocumentSerie}/{DocumentOrderNo}, AuditId={AuditId}, RequestId={RequestId}",
                recovered.DocumentSerie,
                recovered.DocumentOrderNo,
                result.AuditId,
                result.RequestId);
        }

        return new CreateWarehouseReturnResponse(
            recovered.DocumentSerie,
            recovered.DocumentOrderNo,
            recovered.MovementDate,
            recovered.DocumentDate,
            recovered.DocumentNo,
            recovered.SourceWarehouseNo,
            recovered.TargetWarehouseNo,
            recovered.TransitWarehouseNo,
            recovered.LineCount,
            recovered.TotalQuantity,
            recovered.TotalAmount,
            options.ConnectionStringName);
    }

    private async Task<CreateWarehouseReturnResponse> ExecuteDualShadowAsync(
        CreateWarehouseReturnRequest request,
        CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "MikroWriteRouting:WarehouseReturn is DualShadow. DahiliStokHareketKaydetV2 has no dry-run contract, so only the database write path will run.");

        return await ExecuteDatabaseAsync(request, cancellationToken);
    }

    private async Task<CreateWarehouseReturnResponse?> TryRecoverOfflineResponseAsync(
        CreateWarehouseReturnRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.ClientRequestId.HasValue)
        {
            return null;
        }

        var traceKey = MobileOfflineSyncService.ToTraceKey(request.ClientRequestId.Value);
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == MovementType &&
                movement.sth_cins == MovementGenre &&
                movement.sth_normal_iade == ReturnMovement &&
                movement.sth_cikis_depo_no == request.SourceWarehouseNo &&
                movement.sth_tarih.HasValue &&
                movement.sth_eticaret_kanal_kodu == traceKey)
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
                movement.sth_tutar
            })
            .ToMeasuredListAsync(
                logger,
                "Recovery:WarehouseReturn:Trace",
                cancellationToken);

        if (rows.Count != request.Lines.Count ||
            rows.Any(row => !row.sth_satirno.HasValue) ||
            rows.Select(row => row.sth_satirno!.Value).Distinct().Count() != request.Lines.Count ||
            Enumerable.Range(0, request.Lines.Count)
                .Any(rowNo => rows.All(row => row.sth_satirno != rowNo)))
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
                "More than one warehouse return matched the same clientRequestId trace.");
        }

        var firstRow = rows[0];
        var documentDate = (request.DocumentDate ?? movementDate).Date;

        return new CreateWarehouseReturnResponse(
            firstRow.sth_evrakno_seri ?? $"F{request.SourceWarehouseNo}",
            firstRow.sth_evrakno_sira ?? FirstDocumentOrderNo,
            firstRow.sth_tarih?.Date ?? movementDate,
            firstRow.sth_belge_tarih?.Date ?? documentDate,
            firstRow.sth_belge_no ?? NormalizeText(request.DocumentNo),
            firstRow.sth_cikis_depo_no ?? request.SourceWarehouseNo,
            firstRow.sth_nakliyedeposu ?? request.TargetWarehouseNo,
            firstRow.sth_giris_depo_no ?? request.TransitWarehouseNo,
            rows.Count,
            rows.Sum(row => row.sth_miktar ?? 0d),
            rows.Sum(row => row.sth_tutar ?? 0d),
            mikroWriteOptions.Value.ConnectionStringName);
    }

    private async Task<RecoveredWarehouseReturnCreate> RecoverMikroApiCreateResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateWarehouseReturnRequest request,
        IReadOnlyList<CreateWarehouseReturnLineRequest> lines,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string rawResponse,
        bool uncertainWriteOutcome,
        CancellationToken cancellationToken)
    {
        var response = await MikroApiReadbackRetry.ExecuteAsync(
            uncertainWriteOutcome,
            readbackToken => TryRecoverWarehouseReturnResponseAsync(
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

    private static bool TryRecoverWarehouseReturnResponseFromMikroApiResult(
        string documentSerie,
        int documentOrderNo,
        CreateWarehouseReturnRequest request,
        IReadOnlyList<CreateWarehouseReturnLineRequest> lines,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string rawResponse,
        out RecoveredWarehouseReturnCreate recovered)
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
        recovered = new RecoveredWarehouseReturnCreate(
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

    private async Task<RecoveredWarehouseReturnCreate?> TryRecoverWarehouseReturnResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateWarehouseReturnRequest request,
        IReadOnlyList<CreateWarehouseReturnLineRequest> expectedLines,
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
                movement.sth_normal_iade == ReturnMovement &&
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

        if (!StockMovementRecoveryMatcher.IsCompleteOrThrow(
                WarehouseReturnRecoveryMatcher.Match(
                    request,
                    expectedLines,
                    rows.Select(row => new WarehouseReturnRecoveryLine(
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
                        row.sth_eticaret_kanal_kodu)).ToArray()),
                waitForIncomplete: true))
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
                "More than one warehouse return matched the same serie and order number.");
        }

        var duplicatedRowNo = rows
            .GroupBy(row => row.sth_satirno ?? -1)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicatedRowNo is not null)
        {
            throw new InvalidOperationException(
                "More than one warehouse return line matched the same row number.");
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

        return new RecoveredWarehouseReturnCreate(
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

    private static CreateWarehouseReturnResponse ToResponse(
        RecoveredWarehouseReturnCreate recovered,
        string connectionStringName) => new(
        recovered.DocumentSerie,
        recovered.DocumentOrderNo,
        recovered.MovementDate,
        recovered.DocumentDate,
        recovered.DocumentNo,
        recovered.SourceWarehouseNo,
        recovered.TargetWarehouseNo,
        recovered.TransitWarehouseNo,
        recovered.LineCount,
        recovered.TotalQuantity,
        recovered.TotalAmount,
        connectionStringName);

    private async Task<Dictionary<int, Guid>> CreateMikroApiAutomaticWarehouseOrderLineGuidsAsync(
        CreateWarehouseReturnRequest request,
        IReadOnlyList<CreateWarehouseReturnLineRequest> lines,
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
                "Mikro API warehouse return automatic order creation requires MikroWriteRouting:IssuedWarehouseOrder to be MikroApi.");
        }

        var orderDate = movementDate;
        var deliveryDate = movementDate;
        var documentSerie = $"F{request.TargetWarehouseNo}";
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
        var traceParts = ResolveOfflineTraceParts(request.ClientRequestId);

        await using var sequenceLock = await MikroDocumentSequenceLock.AcquireAsync(
            mikroWriteDbContext,
            "IssuedWarehouseOrder",
            documentSerie,
            cancellationToken);
        var existingOrderLines = await TryRecoverMikroApiAutomaticWarehouseOrderLineGuidsByTraceAsync(
            orderRequest,
            automaticRows,
            traceParts,
            cancellationToken);
        if (existingOrderLines is not null)
        {
            logger.LogInformation(
                "Existing automatic warehouse order for warehouse return was recovered by client request trace. InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}, LineCount={LineCount}",
                orderRequest.InWarehouseNo,
                orderRequest.OutWarehouseNo,
                existingOrderLines.Count);
            return existingOrderLines;
        }

        var documentOrderNo = await GetNextWarehouseOrderDocumentOrderNoAsync(
            documentSerie,
            cancellationToken);
        var payload = IssuedWarehouseOrderMikroApiPayloadFactory.Create(
            orderRequest,
            orderRequest.Lines,
            orderDate,
            deliveryDate,
            documentSerie,
            documentOrderNo,
            "0",
            traceParts.First,
            traceParts.Second);

        logger.LogInformation(
            "Automatic warehouse order for warehouse return is routed to Mikro API {Path}. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}, LineCount={LineCount}",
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

    private async Task<Dictionary<int, Guid>?> TryRecoverMikroApiAutomaticWarehouseOrderLineGuidsByTraceAsync(
        CreateIssuedWarehouseOrderRequest orderRequest,
        IReadOnlyCollection<AutomaticWarehouseOrderRow> expectedRows,
        (string First, string Second, string Third) traceParts,
        CancellationToken cancellationToken)
    {
        var documentKeys = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_girdepo == orderRequest.InWarehouseNo &&
                order.ssip_cikdepo == orderRequest.OutWarehouseNo &&
                order.ssip_special2 == traceParts.First &&
                order.ssip_special3 == traceParts.Second)
            .Select(order => new
            {
                order.ssip_evrakno_seri,
                order.ssip_evrakno_sira
            })
            .Distinct()
            .ToListAsync(cancellationToken);

        if (documentKeys.Count == 0)
        {
            return null;
        }

        if (documentKeys.Count != 1 ||
            string.IsNullOrWhiteSpace(documentKeys[0].ssip_evrakno_seri) ||
            !documentKeys[0].ssip_evrakno_sira.HasValue)
        {
            throw StockMovementRecoveryMatcher.ContentMismatch();
        }

        return await TryRecoverMikroApiAutomaticWarehouseOrderLineGuidsAsync(
                documentKeys[0].ssip_evrakno_seri!,
                documentKeys[0].ssip_evrakno_sira!.Value,
                orderRequest,
                expectedRows,
                cancellationToken)
            ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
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
        CreateWarehouseReturnRequest request,
        IReadOnlyList<CreateWarehouseReturnLineRequest> lines)
    {
        var automationOptions = axataOptions.Value.WarehouseOrderAutomation;
        if (!automationOptions.Enabled ||
            !automationOptions.CreateForWarehouseReturns ||
            !automationOptions.WarehouseNos.Contains(request.TargetWarehouseNo))
        {
            return [];
        }

        return lines
            .Select((line, rowNo) => new AutomaticWarehouseOrderRow(
                rowNo,
                rowNo,
                line))
            .ToArray();
    }

    private async Task<Dictionary<int, DEPOLAR_ARASI_SIPARISLER>> CreateAutomaticWarehouseOrderLinesAsync(
        CreateWarehouseReturnRequest request,
        IReadOnlyList<CreateWarehouseReturnLineRequest> lines,
        DateTime movementDate,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var automationOptions = axataOptions.Value.WarehouseOrderAutomation;
        if (!automationOptions.Enabled ||
            !automationOptions.CreateForWarehouseReturns ||
            !automationOptions.WarehouseNos.Contains(request.TargetWarehouseNo))
        {
            return new Dictionary<int, DEPOLAR_ARASI_SIPARISLER>();
        }

        var documentSerie = $"F{request.TargetWarehouseNo}";
        var documentOrderNo = await GetNextWarehouseOrderDocumentOrderNoAsync(documentSerie, cancellationToken);
        var result = new Dictionary<int, DEPOLAR_ARASI_SIPARISLER>(lines.Count);

        for (var rowNo = 0; rowNo < lines.Count; rowNo++)
        {
            var line = lines[rowNo];
            result[rowNo] = AutomaticWarehouseOrderFactory.CreateOrderLine(
                request.TargetWarehouseNo,
                request.SourceWarehouseNo,
                movementDate,
                movementDate,
                documentSerie,
                documentOrderNo,
                rowNo,
                now,
                line.StockCode,
                line.Quantity,
                line.UnitPrice,
                line.UnitPointer,
                line.Description ?? request.Description,
                line.ProjectCode,
                line.ProductResponsibilityCenter);
        }

        return result;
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
        CreateWarehouseReturnRequest request,
        CreateWarehouseReturnLineRequest line,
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
            sth_normal_iade = ReturnMovement,
            sth_evraktip = InterWarehouseShipmentDocumentType,
            sth_evrakno_seri = documentSerie,
            sth_evrakno_sira = documentOrderNo,
            sth_satirno = rowNo,
            sth_belge_no = documentNo,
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

    private static void Validate(CreateWarehouseReturnRequest request)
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
            throw new ArgumentException("At least one return line is required.", nameof(request.Lines));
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
        }
    }

    private static string NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static string ResolveOfflineTraceKey(Guid? clientRequestId) =>
        clientRequestId.HasValue ? MobileOfflineSyncService.ToTraceKey(clientRequestId.Value) : string.Empty;

    private static (string First, string Second, string Third) ResolveOfflineTraceParts(
        Guid? clientRequestId)
    {
        if (!clientRequestId.HasValue)
        {
            return ("0", string.Empty, string.Empty);
        }

        var traceKey = MobileOfflineSyncService.ToTraceKey(clientRequestId.Value)[..12];
        return (traceKey[..4], traceKey[4..8], traceKey[8..12]);
    }

    private sealed record AutomaticWarehouseOrderRow(
        int OriginalRowNo,
        int OrderRowNo,
        CreateWarehouseReturnLineRequest Line);

    private sealed record RecoveredWarehouseReturnCreate(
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
}
