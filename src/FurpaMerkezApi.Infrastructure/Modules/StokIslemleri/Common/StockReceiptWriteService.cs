using System.Data;
using System.Diagnostics;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.Common;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Common;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Common;

public sealed class StockReceiptWriteService(
    MikroWriteDbContext mikroWriteDbContext,
    IOptions<MikroWriteOptions> mikroWriteOptions,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    IOptionsMonitor<MikroWriteBatchingOptions> mikroWriteBatchingOptions,
    MikroApiClient mikroApiClient,
    MobileOfflineSyncService mobileOfflineSyncService,
    ILogger<StockReceiptWriteService> logger)
{
    private const int DatabaseDocumentSequenceRetryAttemptCount = 5;
    private const int DatabaseDocumentSequenceRetryDelayMilliseconds = 250;
    private const short MovementFileId = 16;
    private const short MikroUserNo = 39;
    private const byte StockReceiptDocumentType = 0;
    private const byte OutgoingMovementType = 1;
    private const byte NormalMovement = 0;
    private const byte OutageMovementGenre = 4;
    private const byte ExpenseMovementGenre = 5;
    private const int FirstDocumentOrderNo = 0;
    private const string DahiliStokHareketKaydetPath = "/Api/apiMethods/DahiliStokHareketKaydetV2";
    private const string OutageOfflineOperationCode = "stok-islemleri.zayiat-fisleri.create";
    private const string ExpenseOfflineOperationCode = "stok-islemleri.masraf-fisleri.create";
    private const string DocumentSequenceLockOperationCode = "StockMovement:0";
    private static readonly DateTime MikroEmptyDate = new(1899, 12, 30);

    public async Task<CreateStockReceiptResponse> ExecuteAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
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
            ResolveOfflineOperationCode(kind),
            request.RequestedByUserId,
            request.WarehouseNo,
            request.ClientRequestId,
            request,
            (stored, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                stored is null ? request : MobileOfflineSyncService.DeserializeRequest<CreateStockReceiptRequest>(stored),
                kind, innerCancellationToken),
            innerCancellationToken => ExecuteValidatedRoutedAsync(request, kind, innerCancellationToken),
            cancellationToken,
            preventReexecutionAfterUncertainOutcome: true,
            verifyCompletedWithRecovery: true);
    }

    private async Task<CreateStockReceiptResponse> ExecuteValidatedRoutedAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
        CancellationToken cancellationToken)
    {
        await ValidateLineUnitQuantitiesAsync(request.Lines, cancellationToken);
        return await ExecuteRoutedAsync(request, kind, cancellationToken);
    }

    public Task<OfflineSyncStatusDto<CreateStockReceiptResponse>> GetOfflineSyncStatusAsync(
        StockReceiptKind kind,
        Guid requestedByUserId,
        Guid clientRequestId,
        CancellationToken cancellationToken) =>
        mobileOfflineSyncService.GetStatusAsync<CreateStockReceiptResponse>(
            ResolveOfflineOperationCode(kind),
            requestedByUserId,
            clientRequestId,
            (storedRequestPayload, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                MobileOfflineSyncService.DeserializeRequest<CreateStockReceiptRequest>(storedRequestPayload),
                kind,
                innerCancellationToken),
            cancellationToken,
            verifyCompletedWithRecovery: true);

    private Task<CreateStockReceiptResponse> ExecuteRoutedAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
        CancellationToken cancellationToken) =>
        mikroWriteRoutingOptions.CurrentValue.StockReceipt switch
        {
            MikroWriteMode.Database => ExecuteDatabaseAsync(request, kind, cancellationToken),
            MikroWriteMode.MikroApi => ExecuteMikroApiAsync(request, kind, cancellationToken),
            MikroWriteMode.DualShadow => ExecuteDualShadowAsync(request, kind, cancellationToken),
            var mode => throw new InvalidOperationException(
                $"Unsupported MikroWriteRouting:StockReceipt mode '{mode}'.")
        };

    private async Task ValidateLineUnitQuantitiesAsync(
        IReadOnlyCollection<CreateStockReceiptLineRequest> lines,
        CancellationToken cancellationToken)
    {
        var stockCodes = lines
            .Select(line => line.StockCode.Trim())
            .Where(stockCode => stockCode.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var stockUnits = await mikroWriteDbContext.STOKLARs
            .AsNoTracking()
            .Where(stock => stockCodes.Contains(stock.sto_kod))
            .Select(stock => new { StockCode = stock.sto_kod, UnitName = stock.sto_birim1_ad })
            .ToListAsync(cancellationToken);
        var pieceStockCodes = stockUnits
            .Where(stock => BarcodeLookupNormalizer.IsPieceUnit(stock.UnitName))
            .Select(stock => stock.StockCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var line in lines)
        {
            if (pieceStockCodes.Contains(line.StockCode.Trim()) && !IsWholeQuantity(line.Quantity))
            {
                throw new ArgumentException(
                    $"{line.StockCode.Trim()} kodlu urun ADET birimlidir; miktar tam sayi olmalidir.",
                    nameof(lines));
            }
        }
    }

    internal static bool IsWholeQuantity(double quantity) =>
        Math.Abs(quantity - Math.Round(quantity)) <= 0.000000001d;

    private async Task<CreateStockReceiptResponse> ExecuteDatabaseAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var now = DateTime.Now;
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var documentSerie = $"F{request.WarehouseNo}";
        var documentNo = NormalizeText(request.DocumentNo, 50);
        var creator = NormalizeText(request.Creator, 25);
        var acceptor = NormalizeText(request.Acceptor, 25);
        var description = NormalizeText(request.Description, 50);
        var lines = request.Lines.ToArray();
        var movementGenre = ResolveMovementGenre(kind);
        var workOrderExpenseCode = ResolveWorkOrderExpenseCode(
            kind,
            options.StockReceiptExpenseCode);
        var offlineTraceKey = ResolveOfflineTraceKey(request.ClientRequestId);
        await using var sequenceLock = await MikroDocumentSequenceLock.AcquireAsync(
            mikroWriteDbContext,
            DocumentSequenceLockOperationCode,
            documentSerie,
            cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();
        var executionAttempt = 0;

        for (var attempt = 1; attempt <= DatabaseDocumentSequenceRetryAttemptCount; attempt++)
        {
            try
            {
                var writeResult = await executionStrategy.ExecuteAsync(async () =>
                {
                    mikroWriteDbContext.ChangeTracker.Clear();
                    if (executionAttempt++ > 0)
                    {
                        var recovered = await TryRecoverOfflineResponseAsync(request, kind, cancellationToken);
                        if (recovered is not null)
                        {
                            return recovered;
                        }
                    }

                    var pricedLines = await BuildPricedLinesAsync(lines, kind, cancellationToken);
                    // Prepare fresh, untracked rows per attempt. Only the sequence depends on the locked read.
                    var movements = pricedLines
                        .Select((pricedLine, rowNo) => CreateMovement(
                            request,
                            pricedLine.Line,
                            pricedLine.LineAmount,
                            creator,
                            acceptor,
                            description,
                            movementGenre,
                            workOrderExpenseCode,
                            rowNo,
                            now,
                            movementDate,
                            documentDate,
                            documentNo,
                            documentSerie,
                            offlineTraceKey))
                        .ToArray();
                    await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                        IsolationLevel.Serializable,
                        cancellationToken);
                    var sqlSession = mikroWriteDbContext.Database.IsSqlServer()
                        ? (mikroWriteDbContext.Database.GetDbConnection() as SqlConnection)?.ServerProcessId
                        : null;
                    var waitStarted = Stopwatch.GetTimestamp();
                    await MikroStockMovementWriteCoordinator.AcquireAsync(
                        mikroWriteDbContext,
                        mikroWriteBatchingOptions.CurrentValue,
                        cancellationToken);
                    var writeStarted = Stopwatch.GetTimestamp();
                    long? insertStarted = null;
                    long? commitStarted = null;
                    long writeEnded = 0;
                    var useBulk = false;
                    var committed = false;

                    try
                    {
                        var documentOrderNo = await GetNextDocumentOrderNoAsync(
                            documentSerie,
                            cancellationToken);
                        foreach (var movement in movements)
                        {
                            movement.sth_evrakno_sira = documentOrderNo;
                        }

                        var batchingOptions = mikroWriteBatchingOptions.CurrentValue;
                        useBulk = batchingOptions.StockReceiptEnabled;
                        insertStarted = Stopwatch.GetTimestamp();
                        if (useBulk)
                        {
                            await MikroStockMovementBulkWriter.WriteAsync(
                                mikroWriteDbContext,
                                movements,
                                batchingOptions.BulkCopyTimeoutSeconds,
                                batchingOptions.LockWaitTimeoutSeconds,
                                cancellationToken);
                        }
                        else
                        {
                            await mikroWriteDbContext.STOK_HAREKETLERIs.AddRangeAsync(movements, cancellationToken);
                            await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                        }
                        commitStarted = Stopwatch.GetTimestamp();
                        await transaction.CommitAsync(cancellationToken);
                        writeEnded = Stopwatch.GetTimestamp();
                        committed = true;

                        return new CreateStockReceiptResponse(
                            documentSerie,
                            documentOrderNo,
                            movementDate,
                            documentDate,
                            documentNo,
                            request.WarehouseNo,
                            creator,
                            acceptor,
                            movements.Length,
                            movements.Sum(movement => movement.sth_miktar ?? 0d),
                            movements.Sum(movement => movement.sth_tutar ?? 0d),
                            options.ConnectionStringName);
                    }
                    catch
                    {
                        writeEnded = Stopwatch.GetTimestamp();
                        await transaction.RollbackAsync(CancellationToken.None);
                        throw;
                    }
                    finally
                    {
                        // Emit one summary after commit or rollback, excluding queue time from the insert.
                        var elapsed = Stopwatch.GetElapsedTime(writeStarted, writeEnded);
                        if (elapsed.TotalSeconds >= 2)
                        {
                            var insertMs = insertStarted.HasValue
                                ? Stopwatch.GetElapsedTime(insertStarted.Value, commitStarted ?? writeEnded).TotalMilliseconds
                                : (double?)null;
                            logger.LogInformation(
                                "Stock receipt write phase ended. Kind={Kind}, WarehouseNo={WarehouseNo}, Attempt={Attempt}, SQL={Session}, CommitConfirmed={Committed}, LineCount={LineCount}, Bulk={Bulk}, WaitMs={WaitMs:F0}, SequenceMs={SequenceMs:F0}, InsertMs={InsertMs:F0}, InsertMsPerRow={InsertMsPerRow:F2}, CommitMs={CommitMs:F0}, ElapsedMs={ElapsedMs:F0}",
                                kind, request.WarehouseNo, executionAttempt, sqlSession, committed, movements.Length, useBulk,
                                Stopwatch.GetElapsedTime(waitStarted, writeStarted).TotalMilliseconds,
                                Stopwatch.GetElapsedTime(writeStarted, insertStarted ?? writeEnded).TotalMilliseconds,
                                insertMs, insertMs / movements.Length,
                                commitStarted.HasValue ? Stopwatch.GetElapsedTime(commitStarted.Value, writeEnded).TotalMilliseconds : (double?)null,
                                elapsed.TotalMilliseconds);
                        }
                    }
                });

                mikroWriteDbContext.ChangeTracker.Clear();
                return await TryRecoverStockReceiptResponseAsync(
                    writeResult.DocumentSerie,
                    writeResult.DocumentOrderNo,
                    request,
                    movementGenre,
                    movementDate,
                    documentDate,
                    documentNo,
                    creator,
                    acceptor,
                    options.ConnectionStringName,
                    CancellationToken.None)
                    ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
            }
            catch (Exception exception) when (
                attempt < DatabaseDocumentSequenceRetryAttemptCount &&
                IsStockMovementDuplicateDocumentLineException(exception))
            {
                mikroWriteDbContext.ChangeTracker.Clear();
                logger.LogWarning(
                    exception,
                    "Stock receipt document sequence was occupied by another writer. Retrying attempt {Attempt}/{AttemptCount}. Kind={Kind}, DocumentSerie={DocumentSerie}, WarehouseNo={WarehouseNo}",
                    attempt + 1,
                    DatabaseDocumentSequenceRetryAttemptCount,
                    kind,
                    documentSerie,
                    request.WarehouseNo);

                await Task.Delay(
                    TimeSpan.FromMilliseconds(DatabaseDocumentSequenceRetryDelayMilliseconds * attempt),
                    cancellationToken);
            }
        }

        throw new InvalidOperationException("Stock receipt database write retry loop completed unexpectedly.");
    }

    private async Task<CreateStockReceiptResponse> ExecuteMikroApiAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var documentDate = (request.DocumentDate ?? movementDate).Date;
        var documentSerie = $"F{request.WarehouseNo}";
        var documentNo = NormalizeText(request.DocumentNo, 50);
        var creator = NormalizeText(request.Creator, 25);
        var acceptor = NormalizeText(request.Acceptor, 25);
        var description = NormalizeText(request.Description, 50);
        var lines = request.Lines.ToArray();
        var movementGenre = ResolveMovementGenre(kind);
        var workOrderExpenseCode = ResolveWorkOrderExpenseCode(
            kind,
            options.StockReceiptExpenseCode);
        var offlineTraceKey = ResolveOfflineTraceKey(request.ClientRequestId);
        await using var sequenceLock = await MikroDocumentSequenceLock.AcquireAsync(
            mikroWriteDbContext,
            DocumentSequenceLockOperationCode,
            documentSerie,
            cancellationToken);
        var documentOrderNo = await GetNextDocumentOrderNoAsync(
            documentSerie,
            cancellationToken);
        var pricedLines = await BuildPricedLinesAsync(lines, kind, cancellationToken);
        var payload = StockMovementMikroApiPayloadFactory.CreateStockReceipt(
            request,
            pricedLines,
            movementGenre,
            workOrderExpenseCode,
            movementDate,
            documentDate,
            documentNo,
            documentSerie,
            documentOrderNo,
            creator,
            acceptor,
            description,
            offlineTraceKey);

        logger.LogInformation(
            "Stock receipt create is routed to Mikro API {Path}. Kind={Kind}, DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, WarehouseNo={WarehouseNo}, MovementGenre={MovementGenre}, LineCount={LineCount}",
            DahiliStokHareketKaydetPath,
            kind,
            documentSerie,
            documentOrderNo,
            request.WarehouseNo,
            movementGenre,
            lines.Length);

        var result = await mikroApiClient.PostWithMikroPayloadAsync<JsonElement>(
            DahiliStokHareketKaydetPath,
            payload,
            cancellationToken);

        var recoverableCreateOutcome = MikroApiWriteAuditService.IsRecoverableCreateOutcome(result);
        if (result.IsError && !recoverableCreateOutcome)
        {
            throw new InvalidOperationException(
                result.ErrorMessage ?? "Mikro API stock receipt create failed.");
        }

        CreateStockReceiptResponse recovered;
        try
        {
            recovered = await RecoverMikroApiCreateResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                pricedLines,
                movementGenre,
                movementDate,
                documentDate,
                documentNo,
                creator,
                acceptor,
                options.ConnectionStringName,
                result.RawResponse,
                recoverableCreateOutcome,
                cancellationToken);
        }
        catch (Exception exception)
        {
            throw MikroApiCreateConflictFactory.Create(result, exception);
        }

        await mikroApiClient.MarkRecoveredAsync(
            result,
            recovered.DocumentNo,
            cancellationToken: cancellationToken);

        if (result.IsError)
        {
            logger.LogWarning(
                "Recovered stock receipt after an unknown Mikro API write outcome. Kind={Kind}, Document={DocumentSerie}/{DocumentOrderNo}, AuditId={AuditId}, RequestId={RequestId}",
                kind,
                recovered.DocumentSerie,
                recovered.DocumentOrderNo,
                result.AuditId,
                result.RequestId);
        }

        return recovered;
    }

    private async Task<CreateStockReceiptResponse> ExecuteDualShadowAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
        CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "MikroWriteRouting:StockReceipt is DualShadow. DahiliStokHareketKaydetV2 has no dry-run contract, so only the database write path will run.");

        return await ExecuteDatabaseAsync(request, kind, cancellationToken);
    }

    private async Task<CreateStockReceiptResponse> RecoverMikroApiCreateResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateStockReceiptRequest request,
        IReadOnlyList<StockReceiptLineWithAmount> lines,
        byte movementGenre,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string creator,
        string acceptor,
        string writeConnectionName,
        string rawResponse,
        bool uncertainWriteOutcome,
        CancellationToken cancellationToken)
    {
        var response = await MikroApiReadbackRetry.ExecuteAsync(
            uncertainWriteOutcome,
            readbackToken => TryRecoverStockReceiptResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                movementGenre,
                movementDate,
                documentDate,
                documentNo,
                creator,
                acceptor,
                writeConnectionName,
                readbackToken));

        return response ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
    }

    private async Task<CreateStockReceiptResponse?> TryRecoverStockReceiptResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateStockReceiptRequest request,
        byte movementGenre,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string creator,
        string acceptor,
        string writeConnectionName,
        CancellationToken cancellationToken)
    {
        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_evraktip == StockReceiptDocumentType &&
                movement.sth_tip == OutgoingMovementType &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_evrakno_seri == documentSerie &&
                movement.sth_evrakno_sira == documentOrderNo)
            .ToMeasuredListAsync(
                logger,
                "Recovery:StockReceipt:Document",
                cancellationToken);

        if (rows.Count == 0)
        {
            return null;
        }

        if (!StockMovementRecoveryMatcher.IsCompleteOrThrow(
                StockMovementRecoveryMatcher.Receipt(request, movementGenre, rows), waitForIncomplete: true))
        {
            return null;
        }

        var headerCount = rows
            .Select(row => new
            {
                row.sth_evrakno_seri,
                row.sth_evrakno_sira,
                row.sth_cikis_depo_no
            })
            .Distinct()
            .Count();

        if (headerCount > 1)
        {
            throw new InvalidOperationException(
                "More than one stock receipt document matched the same serie and order number.");
        }

        var firstRow = rows[0];

        return new CreateStockReceiptResponse(
            firstRow.sth_evrakno_seri ?? documentSerie,
            firstRow.sth_evrakno_sira ?? documentOrderNo,
            firstRow.sth_tarih?.Date ?? movementDate,
            firstRow.sth_belge_tarih?.Date ?? documentDate,
            firstRow.sth_belge_no ?? documentNo,
            firstRow.sth_cikis_depo_no ?? request.WarehouseNo,
            firstRow.sth_HareketGrupKodu1 ?? creator,
            firstRow.sth_HareketGrupKodu2 ?? acceptor,
            rows.Count,
            rows.Sum(row => row.sth_miktar ?? 0d),
            rows.Sum(row => row.sth_tutar ?? 0d),
            writeConnectionName);
    }

    private async Task<CreateStockReceiptResponse?> TryRecoverOfflineResponseAsync(
        CreateStockReceiptRequest request,
        StockReceiptKind kind,
        CancellationToken cancellationToken)
    {
        if (!request.ClientRequestId.HasValue)
        {
            return null;
        }

        var traceKey = MobileOfflineSyncService.ToTraceKey(request.ClientRequestId.Value);
        var movementDate = (request.MovementDate ?? DateTime.Today).Date;
        var movementGenre = ResolveMovementGenre(kind);
        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_evraktip == StockReceiptDocumentType &&
                movement.sth_tip == OutgoingMovementType &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_cins == movementGenre &&
                movement.sth_cikis_depo_no == request.WarehouseNo &&
                movement.sth_tarih.HasValue &&
                movement.sth_eticaret_kanal_kodu == traceKey)
            .Select(movement => new
            {
                movement.sth_tarih,
                movement.sth_belge_tarih,
                movement.sth_belge_no,
                movement.sth_evrakno_seri,
                movement.sth_evrakno_sira,
                movement.sth_cikis_depo_no,
                movement.sth_HareketGrupKodu1,
                movement.sth_HareketGrupKodu2,
                movement.sth_miktar,
                movement.sth_tutar
            })
            .ToMeasuredListAsync(
                logger,
                "Recovery:StockReceipt:Trace",
                cancellationToken);

        if (rows.Count == 0)
        {
            return null;
        }

        var headerCount = rows
            .Select(row => new
            {
                row.sth_evrakno_seri,
                row.sth_evrakno_sira,
                row.sth_cikis_depo_no
            })
            .Distinct()
            .Count();

        if (headerCount > 1)
        {
            throw StockMovementRecoveryMatcher.ContentMismatch();
        }

        var firstRow = rows[0];
        var documentDate = (request.DocumentDate ?? movementDate).Date;

        return await TryRecoverStockReceiptResponseAsync(
            firstRow.sth_evrakno_seri!, firstRow.sth_evrakno_sira!.Value, request,
            movementGenre, movementDate, documentDate, NormalizeText(request.DocumentNo, 50),
            NormalizeText(request.Creator, 25), NormalizeText(request.Acceptor, 25),
            mikroWriteOptions.Value.ConnectionStringName, cancellationToken)
            ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
    }

    internal async Task<int> GetNextDocumentOrderNoAsync(
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.STOK_HAREKETLERIs
            .Where(movement =>
                movement.sth_evraktip == StockReceiptDocumentType &&
                movement.sth_evrakno_seri == documentSerie)
            .MaxAsync(movement => movement.sth_evrakno_sira, cancellationToken);

        return currentMax.HasValue ? currentMax.Value + 1 : FirstDocumentOrderNo;
    }

    private async Task<StockReceiptLineWithAmount[]> BuildPricedLinesAsync(
        IReadOnlyCollection<CreateStockReceiptLineRequest> lines,
        StockReceiptKind kind,
        CancellationToken cancellationToken)
    {
        var stockCodes = lines
            .Select(line => NormalizeText(line.StockCode, 25))
            .Where(stockCode => stockCode.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var unitPrices = await GetLatestPurchaseRequirementPricesAsync(stockCodes, cancellationToken);
        var missingStockCodes = stockCodes
            .Where(stockCode => !unitPrices.ContainsKey(stockCode))
            .ToArray();

        if (missingStockCodes.Length > 0)
        {
            logger.LogWarning(
                "Latest purchase requirement price could not be found for {Count} stock receipt line(s). Kind={Kind}, StockCodes={StockCodes}",
                missingStockCodes.Length,
                kind,
                string.Join(", ", missingStockCodes));
        }

        return lines
            .Select(line =>
            {
                var stockCode = NormalizeText(line.StockCode, 25);
                var lineAmount = unitPrices.TryGetValue(stockCode, out var unitPrice)
                    ? unitPrice * line.Quantity
                    : 0d;

                return new StockReceiptLineWithAmount(line, lineAmount);
            })
            .ToArray();
    }

    private async Task<Dictionary<string, double>> GetLatestPurchaseRequirementPricesAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        var unitPrices = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (stockCodes.Count == 0)
        {
            return unitPrices;
        }

        var purchaseRows = await mikroWriteDbContext.SATINALMA_SARTLARIs
            .AsNoTracking()
            .Where(purchase =>
                purchase.sas_stok_kod != null &&
                stockCodes.Contains(purchase.sas_stok_kod.Trim()))
            .Select(purchase => new
            {
                StockCode = purchase.sas_stok_kod!,
                purchase.sas_belge_tarih,
                purchase.sas_create_date,
                purchase.sas_net_alis_kdvli,
                purchase.sas_isk_miktar1,
                purchase.sas_isk_miktar2,
                purchase.sas_isk_miktar3,
                purchase.sas_isk_miktar4,
                purchase.sas_isk_miktar5,
                purchase.sas_isk_miktar6
            })
            .ToListAsync(cancellationToken);

        foreach (var row in purchaseRows
                     .GroupBy(row => NormalizeText(row.StockCode, 25), StringComparer.OrdinalIgnoreCase)
                     .Select(group => group
                         .OrderByDescending(row => row.sas_belge_tarih ?? DateTime.MinValue)
                         .ThenByDescending(row => row.sas_create_date ?? DateTime.MinValue)
                         .First()))
        {
            var stockCode = NormalizeText(row.StockCode, 25);
            unitPrices[stockCode] =
                (row.sas_net_alis_kdvli ?? 0d) -
                ((row.sas_isk_miktar1 ?? 0d) +
                 (row.sas_isk_miktar2 ?? 0d) +
                 (row.sas_isk_miktar3 ?? 0d) +
                 (row.sas_isk_miktar4 ?? 0d) +
                 (row.sas_isk_miktar5 ?? 0d) +
                 (row.sas_isk_miktar6 ?? 0d));
        }

        return unitPrices;
    }

    private static STOK_HAREKETLERI CreateMovement(
        CreateStockReceiptRequest request,
        CreateStockReceiptLineRequest line,
        double lineAmount,
        string creator,
        string acceptor,
        string description,
        byte movementGenre,
        string workOrderExpenseCode,
        int rowNo,
        DateTime now,
        DateTime movementDate,
        DateTime documentDate,
        string documentNo,
        string documentSerie,
        string offlineTraceKey) =>
        new()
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
            sth_tip = OutgoingMovementType,
            sth_cins = movementGenre,
            sth_normal_iade = NormalMovement,
            sth_evraktip = StockReceiptDocumentType,
            sth_evrakno_seri = documentSerie,
            sth_satirno = rowNo,
            sth_belge_no = documentNo,
            sth_belge_tarih = documentDate,
            sth_stok_kod = NormalizeText(line.StockCode, 25),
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
            sth_isemri_gider_kodu = workOrderExpenseCode,
            sth_plasiyer_kodu = string.Empty,
            sth_har_doviz_cinsi = 0,
            sth_har_doviz_kuru = 1d,
            sth_alt_doviz_kuru = 0d,
            sth_stok_doviz_cinsi = 0,
            sth_stok_doviz_kuru = 1d,
            sth_miktar = line.Quantity,
            sth_miktar2 = 0d,
            sth_birim_pntr = MikroUnitPointers.Primary,
            sth_tutar = lineAmount,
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
            sth_aciklama = NormalizeText(line.Description ?? description, 50),
            sth_sip_uid = Guid.Empty,
            sth_fat_uid = Guid.Empty,
            sth_giris_depo_no = 0,
            sth_cikis_depo_no = request.WarehouseNo,
            sth_malkbl_sevk_tarihi = movementDate,
            sth_cari_srm_merkezi = string.Empty,
            sth_stok_srm_merkezi = string.Empty,
            sth_fis_tarihi = MikroEmptyDate,
            sth_fis_sirano = 0,
            sth_vergisiz_fl = false,
            sth_maliyet_ana = 0d,
            sth_maliyet_alternatif = 0d,
            sth_maliyet_orjinal = 0d,
            sth_adres_no = 1,
            sth_parti_kodu = NormalizeText(line.PartyCode, 25),
            sth_lot_no = line.LotNo,
            sth_kons_uid = Guid.Empty,
            sth_proje_kodu = NormalizeText(line.ProjectCode, 25),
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
            sth_fiyat_liste_no = 1,
            sth_oivtutari = 0d,
            sth_Tevkifat_turu = 0,
            sth_nakliyedeposu = 0,
            sth_nakliyedurumu = 0,
            sth_yetkili_uid = Guid.Empty,
            sth_taxfree_fl = false,
            sth_ilave_edilecek_kdv = 0d,
            sth_ismerkezi_kodu = string.Empty,
            sth_HareketGrupKodu1 = creator,
            sth_HareketGrupKodu2 = acceptor,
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

    private static byte ResolveMovementGenre(StockReceiptKind kind) =>
        kind switch
        {
            StockReceiptKind.OutageReceipt => OutageMovementGenre,
            StockReceiptKind.ExpenseReceipt => ExpenseMovementGenre,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported stock receipt kind.")
        };

    internal static string ResolveWorkOrderExpenseCode(
        StockReceiptKind kind,
        string configuredExpenseCode)
    {
        _ = kind switch
        {
            StockReceiptKind.OutageReceipt => true,
            StockReceiptKind.ExpenseReceipt => true,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported stock receipt kind.")
        };

        var expenseCode = NormalizeText(configuredExpenseCode, 25);
        if (string.IsNullOrWhiteSpace(expenseCode))
        {
            throw new InvalidOperationException(
                "MikroWrite:StockReceiptExpenseCode must be configured for outage and expense receipts.");
        }

        return expenseCode;
    }

    private static string ResolveOfflineOperationCode(StockReceiptKind kind) =>
        kind switch
        {
            StockReceiptKind.OutageReceipt => OutageOfflineOperationCode,
            StockReceiptKind.ExpenseReceipt => ExpenseOfflineOperationCode,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported stock receipt kind.")
        };

    private static string ResolveOfflineTraceKey(Guid? clientRequestId) =>
        clientRequestId.HasValue ? MobileOfflineSyncService.ToTraceKey(clientRequestId.Value) : string.Empty;

    internal static bool IsStockMovementDuplicateDocumentLineException(Exception exception)
    {
        var sqlException = exception as SqlException ?? exception.GetBaseException() as SqlException;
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

    private static void Validate(CreateStockReceiptRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.Creator))
        {
            throw new ArgumentException("Creator is required.", nameof(request.Creator));
        }

        if (string.IsNullOrWhiteSpace(request.Acceptor))
        {
            throw new ArgumentException("Acceptor is required.", nameof(request.Acceptor));
        }

        if (request.DocumentDate.HasValue &&
            request.MovementDate.HasValue &&
            request.DocumentDate.Value.Date < request.MovementDate.Value.Date)
        {
            throw new ArgumentException("Document date can not be earlier than movement date.", nameof(request.DocumentDate));
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new ArgumentException("At least one receipt line is required.", nameof(request.Lines));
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

    private static string NormalizeText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
