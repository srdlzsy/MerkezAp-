using System.Data;
using System.Diagnostics;
using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;

public sealed class CreateIssuedWarehouseOrderUseCase(
    AuthDbContext authDbContext,
    MikroWriteDbContext mikroWriteDbContext,
    IOptions<MikroWriteOptions> mikroWriteOptions,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    IOptionsMonitor<GreenGrocerProductCaseOptions> greenGrocerProductCaseOptions,
    IGreenGrocerProductCaseService greenGrocerProductCaseService,
    IClock clock,
    MikroApiClient mikroApiClient,
    MobileOfflineSyncService mobileOfflineSyncService,
    ILogger<CreateIssuedWarehouseOrderUseCase> logger)
    : ICreateIssuedWarehouseOrderUseCase
{
    private const short FileId = 86;
    private const short MikroUserNo = 39;
    private const int StockCodeQueryBatchSize = 1000;
    private const int FirstDocumentOrderNo = 0;
    private const string DepolarArasiSiparisKaydetPath = "/Api/apiMethods/DepolarArasiSiparisKaydetV2";
    private const string OfflineOperationCode = "siparis-islemleri.verilen-depo-siparisleri.create";
    private static readonly DateTime MikroEmptyDate = new(1900, 1, 1);

    public async Task<CreateIssuedWarehouseOrderResponse> ExecuteAsync(
        CreateIssuedWarehouseOrderRequest request,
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
        request = await ResolveAndVerifyGreenGrocerLinesAsync(request, cancellationToken);

        // Existing completed/uncertain requests must go through recovery before new-write rules.
        var linesChecked = false;
        void CheckNewWrite()
        {
            if (linesChecked) return;
            EnsureDistinctLines(request);
            linesChecked = true;
        }

        return await OfflineCreateGuard.ExecuteAsync(
            mobileOfflineSyncService,
            OfflineOperationCode,
            request.CreatedByUserId,
            request.InWarehouseNo,
            request.ClientRequestId,
            request,
            (storedRequestPayload, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                storedRequestPayload is null
                    ? request
                    : MobileOfflineSyncService.DeserializeRequest<CreateIssuedWarehouseOrderRequest>(storedRequestPayload),
                innerCancellationToken),
            innerCancellationToken =>
            {
                CheckNewWrite(); // A retry of an old failure can reuse its reservation.
                return ExecuteRoutedAsync(request, innerCancellationToken);
            },
            cancellationToken,
            preventReexecutionAfterUncertainOutcome: true,
            verifyCompletedWithRecovery: true,
            validateBeforeReservation: async innerCancellationToken =>
            {
                CheckNewWrite();
                await ValidateSourceWarehouseProductsAsync(request, innerCancellationToken);
                await ValidateCentralWarehousePackageQuantitiesAsync(request, innerCancellationToken);
            });
    }

    public Task<OfflineSyncStatusDto<CreateIssuedWarehouseOrderResponse>> GetOfflineSyncStatusAsync(
        Guid requestedByUserId,
        Guid clientRequestId,
        CancellationToken cancellationToken) =>
        mobileOfflineSyncService.GetStatusAsync<CreateIssuedWarehouseOrderResponse>(
            OfflineOperationCode,
            requestedByUserId,
            clientRequestId,
            (storedRequestPayload, innerCancellationToken) => TryRecoverOfflineResponseAsync(
                MobileOfflineSyncService.DeserializeRequest<CreateIssuedWarehouseOrderRequest>(storedRequestPayload),
                innerCancellationToken),
            cancellationToken,
            verifyCompletedWithRecovery: true);

    private async Task<CreateIssuedWarehouseOrderResponse> ExecuteRoutedAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        return await (mikroWriteRoutingOptions.CurrentValue.IssuedWarehouseOrder switch
        {
            MikroWriteMode.Database => ExecuteDatabaseAsync(request, cancellationToken),
            MikroWriteMode.MikroApi => ExecuteMikroApiAsync(request, cancellationToken),
            MikroWriteMode.DualShadow => ExecuteDualShadowAsync(request, cancellationToken),
            var mode => throw new InvalidOperationException(
                $"Unsupported MikroWriteRouting:IssuedWarehouseOrder mode '{mode}'.")
        });
    }

    private async Task ValidateSourceWarehouseProductsAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        var requestedStockCodes = request.Lines
            .Select(line => line.StockCode.Trim())
            .Where(stockCode => stockCode.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var catalogStockCodes = await SourceWarehouseOrderCatalogReader.ReadStockCodesAsync(
            mikroWriteDbContext.Database.GetDbConnection(),
            request.OutWarehouseNo,
            stockCode: null,
            cancellationToken,
            request.InWarehouseNo);

        var decisions = new Dictionary<string, WarehouseOrderEligibilityDecision>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var stockCodeBatch in requestedStockCodes.Chunk(StockCodeQueryBatchSize))
        {
            var stockStates = await mikroWriteDbContext.STOKLARs
                .AsNoTracking()
                .Where(stock => stockCodeBatch.Contains(stock.sto_kod))
                .Select(stock => new
                {
                    StockCode = stock.sto_kod,
                    StockName = stock.sto_isim,
                    IsPassive = stock.sto_pasif_fl,
                    OrderBlockCode = stock.sto_siparis_dursun
                })
                .ToListAsync(cancellationToken);
            var targetStates = await mikroWriteDbContext.STOK_DEPO_DETAYLARIs
                .AsNoTracking()
                .Where(detail =>
                    detail.sdp_depo_no == request.InWarehouseNo &&
                    stockCodeBatch.Contains(detail.sdp_depo_kod))
                .Select(detail => new
                {
                    StockCode = detail.sdp_depo_kod,
                    IsPassive = detail.sdp_Pasif_fl,
                    OrderBlockCode = detail.sdp_sipdursun
                })
                .ToListAsync(cancellationToken);
            var targetStateByStockCode = targetStates
                .GroupBy(
                    state => (state.StockCode ?? string.Empty).Trim(),
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.OrdinalIgnoreCase);

            foreach (var stockState in stockStates)
            {
                var stockCode = (stockState.StockCode ?? string.Empty).Trim();
                targetStateByStockCode.TryGetValue(stockCode, out var targetState);
                decisions[stockCode] = WarehouseOrderEligibilityRules.Evaluate(
                    request.InWarehouseNo,
                    request.OutWarehouseNo,
                    (targetState?.IsPassive ?? stockState.IsPassive) == true,
                    WarehouseOrderEligibilityRules.IsDelisted(stockState.StockName),
                    (targetState?.OrderBlockCode ?? stockState.OrderBlockCode ?? 0) != 0,
                    catalogStockCodes.Contains(stockCode));
            }
        }

        var invalidProducts = requestedStockCodes
            .Select(stockCode =>
            {
                if (decisions.TryGetValue(stockCode, out var decision))
                {
                    return (StockCode: stockCode, Decision: decision);
                }

                return (
                    StockCode: stockCode,
                    Decision: WarehouseOrderEligibilityRules.Evaluate(
                        request.InWarehouseNo,
                        request.OutWarehouseNo,
                        false,
                        false,
                        false,
                        false));
            })
            .Where(item => !item.Decision.IsEligible)
            .OrderBy(item => item.StockCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (invalidProducts.Length == 0)
        {
            return;
        }

        throw new ArgumentException(
            "Depo siparisi kaydedilemedi. " +
            string.Join(
                "; ",
                invalidProducts.Select(item => $"{item.StockCode}: {item.Decision.Reason}")),
            nameof(request.Lines));
    }

    private async Task ValidateCentralWarehousePackageQuantitiesAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OutWarehouseNo != CentralWarehousePackageQuantityRule.WarehouseNo)
        {
            return;
        }

        var stockCodes = request.Lines
            .Select(line => line.StockCode.Trim())
            .Where(stockCode => stockCode.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var packageFactorByStockCode = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var stockCodeBatch in stockCodes.Chunk(StockCodeQueryBatchSize))
        {
            var stockPackageFactors = await mikroWriteDbContext.STOKLARs
                .AsNoTracking()
                .Where(stock => stockCodeBatch.Contains(stock.sto_kod) && stock.sto_iptal != true)
                .Select(stock => new
                {
                    StockCode = stock.sto_kod,
                    PackageFactor = stock.sto_birim2_katsayi ?? 0d
                })
                .ToListAsync(cancellationToken);

            foreach (var stockPackageFactor in stockPackageFactors)
            {
                packageFactorByStockCode[stockPackageFactor.StockCode.Trim()] =
                    stockPackageFactor.PackageFactor;
            }
        }

        foreach (var line in request.Lines)
        {
            var stockCode = line.StockCode.Trim();
            if (!packageFactorByStockCode.TryGetValue(stockCode, out var packageFactor))
            {
                continue;
            }

            var violation = CentralWarehousePackageQuantityRule.Validate(
                stockCode,
                line.Quantity,
                packageFactor);

            if (violation is null)
            {
                continue;
            }

            var validQuantities = violation.LowerQuantity.HasValue
                ? $"{FormatQuantity(violation.LowerQuantity.Value)} veya {FormatQuantity(violation.UpperQuantity)}"
                : FormatQuantity(violation.UpperQuantity);

            throw new ArgumentException(
                $"Merkez depo siparisinde {violation.StockCode} stogu icin miktar koli katinda olmalidir. " +
                $"Koli ici {FormatQuantity(violation.PackageFactor)}, girilen miktar {FormatQuantity(violation.Quantity)}. " +
                $"En yakin gecerli miktar: {validQuantities}.",
                nameof(request.Lines));
        }
    }

    private static string FormatQuantity(double quantity) => quantity.ToString("0.######");

    private async Task<CreateIssuedWarehouseOrderResponse> ExecuteDatabaseAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var now = DateTime.Now;
        var orderDate = (request.OrderDate ?? DateTime.Today).Date;
        var deliveryDate = (request.DeliveryDate ?? orderDate).Date;
        var documentSerie = $"F{request.InWarehouseNo}";
        var lines = request.Lines.ToArray();
        var traceParts = ResolveOfflineTraceParts(request.ClientRequestId);
        var totalStopwatch = Stopwatch.StartNew();
        var phaseStartedAt = Stopwatch.GetTimestamp();
        var executionAttempt = 0;

        void LogCreatePhase(string phase, int? documentOrderNo)
        {
            var elapsed = Stopwatch.GetElapsedTime(phaseStartedAt);
            if (elapsed.TotalMilliseconds >= 500d)
            {
                logger.LogInformation(
                    "Issued warehouse order create phase {Phase} completed in {ElapsedMs} ms. TotalMs={TotalMs}, DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}, LineCount={LineCount}, Route=Database",
                    phase,
                    elapsed.TotalMilliseconds,
                    totalStopwatch.Elapsed.TotalMilliseconds,
                    documentSerie,
                    documentOrderNo,
                    request.InWarehouseNo,
                    request.OutWarehouseNo,
                    lines.Length);
            }

            phaseStartedAt = Stopwatch.GetTimestamp();
        }

        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        var writeResult = await executionStrategy.ExecuteAsync(async () =>
        {
            if (executionAttempt++ > 0)
            {
                var recovered = await TryRecoverOfflineResponseAsync(request, cancellationToken);
                if (recovered is not null)
                {
                    var recoveredLineGuids = await GetOrderLineGuidByRowNoAsync(
                        recovered.DocumentSerie,
                        recovered.DocumentOrderNo,
                        request,
                        cancellationToken);
                    return (
                        DocumentOrderNo: recovered.DocumentOrderNo,
                        LineGuidByRowNo: recoveredLineGuids);
                }
            }

            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);
            LogCreatePhase("begin-transaction", null);

            try
            {
                var documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);
                LogCreatePhase("next-document-order-no", documentOrderNo);
                var entities = lines
                    .Select((line, rowNo) => CreateOrderLine(
                        request,
                        line,
                        rowNo,
                        now,
                        orderDate,
                        deliveryDate,
                        documentSerie,
                        documentOrderNo,
                        traceParts))
                    .ToArray();
                LogCreatePhase("build-order-rows", documentOrderNo);

                await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs.AddRangeAsync(entities, cancellationToken);
                LogCreatePhase("track-entities", documentOrderNo);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                LogCreatePhase("save-changes", documentOrderNo);
                await transaction.CommitAsync(cancellationToken);
                LogCreatePhase("commit", documentOrderNo);

                return (
                    DocumentOrderNo: documentOrderNo,
                    LineGuidByRowNo: entities.ToDictionary(
                        entity => entity.ssip_satirno ?? 0,
                        entity => entity.ssip_Guid));
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });

        await TryCreateGreenGrocerOrderLineSnapshotsAsync(
            request,
            lines,
            writeResult.LineGuidByRowNo,
            documentSerie,
            writeResult.DocumentOrderNo,
            orderDate,
            CancellationToken.None);
        LogCreatePhase("green-grocer-snapshots", writeResult.DocumentOrderNo);

        mikroWriteDbContext.ChangeTracker.Clear();
        return await RecoverMikroApiCreateResponseAsync(
            documentSerie,
            writeResult.DocumentOrderNo,
            request,
            lines,
            orderDate,
            deliveryDate,
            options.ConnectionStringName,
            rawResponse: string.Empty,
            uncertainWriteOutcome: false,
            cancellationToken: CancellationToken.None);
    }

    private async Task<CreateIssuedWarehouseOrderResponse> ExecuteMikroApiAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        var options = mikroWriteOptions.Value;
        var orderDate = (request.OrderDate ?? DateTime.Today).Date;
        var deliveryDate = (request.DeliveryDate ?? orderDate).Date;
        var documentSerie = $"F{request.InWarehouseNo}";
        var lines = request.Lines.ToArray();
        var traceParts = ResolveOfflineTraceParts(request.ClientRequestId);
        var totalStopwatch = Stopwatch.StartNew();
        var phaseStartedAt = Stopwatch.GetTimestamp();

        void LogCreatePhase(string phase, int? documentOrderNo)
        {
            var elapsed = Stopwatch.GetElapsedTime(phaseStartedAt);
            if (elapsed.TotalMilliseconds >= 500d)
            {
                logger.LogInformation(
                    "Issued warehouse order create phase {Phase} completed in {ElapsedMs} ms. TotalMs={TotalMs}, DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}, LineCount={LineCount}, Route=MikroApi",
                    phase,
                    elapsed.TotalMilliseconds,
                    totalStopwatch.Elapsed.TotalMilliseconds,
                    documentSerie,
                    documentOrderNo,
                    request.InWarehouseNo,
                    request.OutWarehouseNo,
                    lines.Length);
            }

            phaseStartedAt = Stopwatch.GetTimestamp();
        }

        await using var sequenceLock = await MikroDocumentSequenceLock.AcquireAsync(
            mikroWriteDbContext,
            "IssuedWarehouseOrder",
            documentSerie,
            cancellationToken);
        var documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);
        LogCreatePhase("next-document-order-no", documentOrderNo);
        var payload = IssuedWarehouseOrderMikroApiPayloadFactory.Create(
            request,
            lines,
            orderDate,
            deliveryDate,
            documentSerie,
            documentOrderNo,
            traceParts.First,
            traceParts.Second,
            traceParts.Third);
        LogCreatePhase("build-payload", documentOrderNo);

        logger.LogInformation(
            "Issued warehouse order create is routed to Mikro API {Path}. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}, LineCount={LineCount}",
            DepolarArasiSiparisKaydetPath,
            documentSerie,
            documentOrderNo,
            request.InWarehouseNo,
            request.OutWarehouseNo,
            lines.Length);

        var result = await mikroApiClient.PostWithMikroPayloadAsync<JsonElement>(
            DepolarArasiSiparisKaydetPath,
            payload,
            cancellationToken);
        LogCreatePhase("mikro-api-post", documentOrderNo);

        var recoverableCreateOutcome = MikroApiWriteAuditService.IsRecoverableCreateOutcome(result);
        if (result.IsError && !recoverableCreateOutcome)
        {
            throw new InvalidOperationException(
                result.ErrorMessage ?? "Mikro API issued warehouse order create failed.");
        }

        CreateIssuedWarehouseOrderResponse recovered;
        try
        {
            recovered = await RecoverMikroApiCreateResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                lines,
                orderDate,
                deliveryDate,
                options.ConnectionStringName,
                result.RawResponse,
                recoverableCreateOutcome,
                cancellationToken);
        }
        catch (Exception exception)
        {
            throw MikroApiCreateConflictFactory.Create(result, exception);
        }
        LogCreatePhase("recover-response", documentOrderNo);

        var orderLineGuidByRowNo = await GetOrderLineGuidByRowNoAsync(
            documentSerie,
            documentOrderNo,
            request,
            cancellationToken);
        LogCreatePhase("load-created-line-guids", documentOrderNo);
        if (orderLineGuidByRowNo.Count == 0)
        {
            orderLineGuidByRowNo = TryMapMikroApiResultRowsByRowNo(result.RawResponse, lines.Length, out var responseLineGuids)
                ? responseLineGuids
                : orderLineGuidByRowNo;
        }

        await TryCreateGreenGrocerOrderLineSnapshotsAsync(
            request,
            lines,
            orderLineGuidByRowNo,
            recovered.DocumentSerie,
            recovered.DocumentOrderNo,
            recovered.OrderDate,
            CancellationToken.None);
        LogCreatePhase("green-grocer-snapshots", recovered.DocumentOrderNo);

        await mikroApiClient.MarkRecoveredAsync(
            result,
            $"{recovered.DocumentSerie}/{recovered.DocumentOrderNo}",
            cancellationToken: cancellationToken);
        LogCreatePhase("mark-recovered", recovered.DocumentOrderNo);

        if (result.IsError)
        {
            logger.LogWarning(
                "Recovered issued warehouse order after an unknown Mikro API write outcome. Document={DocumentSerie}/{DocumentOrderNo}, AuditId={AuditId}, RequestId={RequestId}",
                recovered.DocumentSerie,
                recovered.DocumentOrderNo,
                result.AuditId,
                result.RequestId);
        }

        return recovered;
    }

    private async Task<CreateIssuedWarehouseOrderResponse> ExecuteDualShadowAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "MikroWriteRouting:IssuedWarehouseOrder is DualShadow. DepolarArasiSiparisKaydetV2 has no dry-run contract, so only the database write path will run.");

        return await ExecuteDatabaseAsync(request, cancellationToken);
    }

    private async Task<CreateIssuedWarehouseOrderResponse> RecoverMikroApiCreateResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateIssuedWarehouseOrderRequest request,
        IReadOnlyList<CreateIssuedWarehouseOrderLineRequest> lines,
        DateTime orderDate,
        DateTime deliveryDate,
        string writeConnectionName,
        string rawResponse,
        bool uncertainWriteOutcome,
        CancellationToken cancellationToken)
    {
        var response = await MikroApiReadbackRetry.ExecuteAsync(
            uncertainWriteOutcome,
            readbackToken => TryRecoverWarehouseOrderResponseAsync(
                documentSerie,
                documentOrderNo,
                request,
                lines,
                orderDate,
                deliveryDate,
                writeConnectionName,
                readbackToken));

        return response ?? throw StockMovementRecoveryMatcher.OutcomeUnconfirmed();
    }

    private static bool TryRecoverWarehouseOrderResponseFromMikroApiResult(
        string documentSerie,
        int documentOrderNo,
        CreateIssuedWarehouseOrderRequest request,
        IReadOnlyList<CreateIssuedWarehouseOrderLineRequest> lines,
        DateTime orderDate,
        DateTime deliveryDate,
        string writeConnectionName,
        string rawResponse,
        out CreateIssuedWarehouseOrderResponse response)
    {
        response = default!;
        var responseRows = MikroApiCreatedDocumentResultReader.ReadRows(rawResponse);
        if (responseRows.Count != lines.Count)
        {
            return false;
        }

        var firstRow = responseRows[0];
        response = new CreateIssuedWarehouseOrderResponse(
            firstRow.DocumentSerie ?? documentSerie,
            firstRow.DocumentOrderNo ?? documentOrderNo,
            orderDate,
            deliveryDate,
            request.InWarehouseNo,
            request.OutWarehouseNo,
            lines.Count,
            lines.Sum(line => line.Quantity),
            writeConnectionName);

        return true;
    }

    private static bool TryMapMikroApiResultRowsByRowNo(
        string rawResponse,
        int expectedLineCount,
        out Dictionary<int, Guid> result)
    {
        result = new Dictionary<int, Guid>(expectedLineCount);
        var responseRows = MikroApiCreatedDocumentResultReader.ReadRows(rawResponse);
        if (responseRows.Count < expectedLineCount)
        {
            return false;
        }

        for (var rowNo = 0; rowNo < expectedLineCount; rowNo++)
        {
            result[rowNo] = responseRows[rowNo].Guid;
        }

        return true;
    }

    private async Task<CreateIssuedWarehouseOrderResponse?> TryRecoverWarehouseOrderResponseAsync(
        string documentSerie,
        int documentOrderNo,
        CreateIssuedWarehouseOrderRequest request,
        IReadOnlyList<CreateIssuedWarehouseOrderLineRequest> lines,
        DateTime orderDate,
        DateTime deliveryDate,
        string writeConnectionName,
        CancellationToken cancellationToken)
    {
        var rows = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_evrakno_seri == documentSerie &&
                order.ssip_evrakno_sira == documentOrderNo)
            .Select(order => new
            {
                order.ssip_tarih,
                order.ssip_teslim_tarih,
                order.ssip_evrakno_seri,
                order.ssip_evrakno_sira,
                order.ssip_girdepo,
                order.ssip_cikdepo,
                order.ssip_satirno,
                order.ssip_stok_kod,
                order.ssip_miktar,
                order.ssip_b_fiyat,
                order.ssip_tutar,
                order.ssip_birim_pntr,
                order.ssip_paket_kod,
                order.ssip_projekodu,
                order.ssip_sormerkezi,
                order.ssip_rezervasyon_miktari,
                order.ssip_iptal
            })
            .ToListAsync(cancellationToken);

        var match = IssuedWarehouseOrderRecoveryMatcher.Match(request, lines, rows.Select(row =>
            new IssuedWarehouseOrderRecoveryRow(
                row.ssip_tarih,
                row.ssip_teslim_tarih,
                row.ssip_evrakno_seri,
                row.ssip_evrakno_sira,
                row.ssip_satirno,
                row.ssip_stok_kod,
                row.ssip_miktar,
                row.ssip_b_fiyat,
                row.ssip_tutar,
                row.ssip_girdepo,
                row.ssip_cikdepo,
                row.ssip_birim_pntr,
                row.ssip_paket_kod,
                row.ssip_projekodu,
                row.ssip_sormerkezi,
                row.ssip_rezervasyon_miktari,
                row.ssip_iptal)).ToArray());

        if (match is IssuedWarehouseOrderMatch.Missing or IssuedWarehouseOrderMatch.Incomplete)
        {
            return null;
        }

        if (match == IssuedWarehouseOrderMatch.Mismatch)
        {
            throw StockMovementRecoveryMatcher.ContentMismatch();
        }

        var firstRow = rows[0];

        return new CreateIssuedWarehouseOrderResponse(
            firstRow.ssip_evrakno_seri ?? documentSerie,
            firstRow.ssip_evrakno_sira ?? documentOrderNo,
            firstRow.ssip_tarih?.Date ?? orderDate,
            rows.Max(row => row.ssip_teslim_tarih)?.Date ?? deliveryDate,
            firstRow.ssip_girdepo ?? request.InWarehouseNo,
            firstRow.ssip_cikdepo ?? request.OutWarehouseNo,
            rows.Count,
            rows.Sum(row => row.ssip_miktar ?? 0d),
            writeConnectionName);
    }

    private async Task<CreateIssuedWarehouseOrderResponse?> TryRecoverOfflineResponseAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.ClientRequestId.HasValue)
        {
            return null;
        }

        var traceParts = ResolveOfflineTraceParts(request.ClientRequestId);
        var traceRows = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_girdepo == request.InWarehouseNo &&
                order.ssip_cikdepo == request.OutWarehouseNo &&
                order.ssip_special1 == traceParts.First &&
                order.ssip_special2 == traceParts.Second &&
                order.ssip_special3 == traceParts.Third)
            .Select(order => new
            {
                order.ssip_evrakno_seri,
                order.ssip_evrakno_sira,
                order.ssip_tarih,
                order.ssip_teslim_tarih
            })
            .ToListAsync(cancellationToken);

        if (traceRows.Count == 0)
        {
            return null;
        }

        var documentKeys = traceRows
            .Select(row => new { row.ssip_evrakno_seri, row.ssip_evrakno_sira })
            .Distinct()
            .ToArray();
        if (documentKeys.Length != 1 ||
            string.IsNullOrWhiteSpace(documentKeys[0].ssip_evrakno_seri) ||
            !documentKeys[0].ssip_evrakno_sira.HasValue)
        {
            throw StockMovementRecoveryMatcher.ContentMismatch();
        }

        var orderDates = traceRows
            .Where(row => row.ssip_tarih.HasValue)
            .Select(row => row.ssip_tarih!.Value.Date)
            .Distinct()
            .ToArray();
        var deliveryDates = traceRows
            .Where(row => row.ssip_teslim_tarih.HasValue)
            .Select(row => row.ssip_teslim_tarih!.Value.Date)
            .Distinct()
            .ToArray();
        if (orderDates.Length > 1 || deliveryDates.Length > 1)
        {
            throw StockMovementRecoveryMatcher.ContentMismatch();
        }

        var recoveredOrderDate = orderDates.SingleOrDefault();
        var recoveredDeliveryDate = deliveryDates.SingleOrDefault();
        var recoveryRequest = request with
        {
            OrderDate = request.OrderDate ?? (recoveredOrderDate == default ? null : recoveredOrderDate),
            DeliveryDate = request.DeliveryDate ?? (recoveredDeliveryDate == default ? null : recoveredDeliveryDate)
        };
        var orderDate = (recoveryRequest.OrderDate ?? DateTime.Today).Date;
        var deliveryDate = (recoveryRequest.DeliveryDate ?? orderDate).Date;

        var documentOrderNo = documentKeys[0].ssip_evrakno_sira.GetValueOrDefault();
        return await TryRecoverWarehouseOrderResponseAsync(
            documentKeys[0].ssip_evrakno_seri!,
            documentOrderNo,
            recoveryRequest,
            recoveryRequest.Lines.ToArray(),
            orderDate,
            deliveryDate,
            mikroWriteOptions.Value.ConnectionStringName,
            cancellationToken);
    }

    private async Task<int> GetNextDocumentOrderNoAsync(
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .Where(order => order.ssip_evrakno_seri == documentSerie)
            .MaxAsync(order => order.ssip_evrakno_sira, cancellationToken);

        return currentMax.HasValue ? currentMax.Value + 1 : FirstDocumentOrderNo;
    }

    private async Task<Dictionary<int, Guid>> GetOrderLineGuidByRowNoAsync(
        string documentSerie,
        int documentOrderNo,
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        return await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_evrakno_seri == documentSerie &&
                order.ssip_evrakno_sira == documentOrderNo &&
                order.ssip_girdepo == request.InWarehouseNo &&
                order.ssip_cikdepo == request.OutWarehouseNo &&
                order.ssip_satirno.HasValue)
            .Select(order => new
            {
                RowNo = order.ssip_satirno!.Value,
                order.ssip_Guid
            })
            .ToDictionaryAsync(row => row.RowNo, row => row.ssip_Guid, cancellationToken);
    }

    private async Task TryCreateGreenGrocerOrderLineSnapshotsAsync(
        CreateIssuedWarehouseOrderRequest request,
        IReadOnlyList<CreateIssuedWarehouseOrderLineRequest> lines,
        IReadOnlyDictionary<int, Guid> lineGuidByRowNo,
        string documentSerie,
        int documentOrderNo,
        DateTime orderDate,
        CancellationToken cancellationToken)
    {
        if (!greenGrocerProductCaseOptions.CurrentValue.IsQuantityConversionEnabled() ||
            !greenGrocerProductCaseOptions.CurrentValue.AuthDbTrackingEnabled ||
            request.OutWarehouseNo != ResolveGreenGrocerSourceWarehouseNo() ||
            !request.CreatedByUserId.HasValue ||
            lines.All(line => line.GreenGrocerCase is null))
        {
            return;
        }

        try
        {
            var requestedSnapshots = lines
                .Select((line, rowNo) => new { line, rowNo, line.GreenGrocerCase })
                .Where(item => item.GreenGrocerCase is not null &&
                               lineGuidByRowNo.ContainsKey(item.rowNo))
                .ToArray();

            if (requestedSnapshots.Length == 0)
            {
                return;
            }

            var lineGuids = requestedSnapshots
                .Select(item => lineGuidByRowNo[item.rowNo])
                .ToArray();
            var existingLineGuids = await authDbContext.GreenGrocerOrderLineSnapshots
                .AsNoTracking()
                .Where(snapshot => lineGuids.Contains(snapshot.WarehouseOrderLineGuid))
                .Select(snapshot => snapshot.WarehouseOrderLineGuid)
                .ToListAsync(cancellationToken);
            var existingLineGuidSet = existingLineGuids.ToHashSet();
            var createdAtUtc = clock.UtcNow;
            var snapshots = requestedSnapshots
                .Where(item => !existingLineGuidSet.Contains(lineGuidByRowNo[item.rowNo]))
                .Select(item =>
                {
                    var snapshot = item.GreenGrocerCase!;
                    return new GreenGrocerOrderLineSnapshot(
                        Guid.NewGuid(),
                        lineGuidByRowNo[item.rowNo],
                        documentSerie,
                        documentOrderNo,
                        item.rowNo,
                        orderDate,
                        request.OutWarehouseNo,
                        request.InWarehouseNo,
                        item.line.StockCode,
                        RoundMetric(snapshot.InputQuantity),
                        snapshot.InputMode,
                        snapshot.ConversionMode,
                        RoundMetricOrNull(snapshot.AverageKgPerCase),
                        RoundMetricOrNull(snapshot.UnitsPerCase),
                        RoundMetric(snapshot.EstimatedQuantity),
                        snapshot.MicroUnit,
                        snapshot.AverageSource,
                        snapshot.AverageRecordCount,
                        snapshot.AverageCaseCount,
                        RoundMetricOrNull(snapshot.CoefficientOfVariation),
                        snapshot.Confidence,
                        snapshot.RequiresManualApproval,
                        snapshot.AllowOrderLinking,
                        RoundMetric(snapshot.OverDeliveryTolerancePercent),
                        RoundMetric(snapshot.SevereOverDeliveryMultiplier),
                        request.CreatedByUserId.Value,
                        createdAtUtc,
                        snapshot.CalculationTier,
                        snapshot.AverageWindowDaysUsed,
                        snapshot.LabelAgeDays,
                        RoundMetricOrNull(snapshot.PriorAverageKgPerCase),
                        snapshot.DriftPercent.HasValue
                            ? Math.Round(snapshot.DriftPercent.Value, 1, MidpointRounding.AwayFromZero)
                            : null,
                        snapshot.ManualApprovalConfirmed,
                        RoundMetricOrNull(snapshot.ApprovedKgPerCase));
                })
                .ToArray();

            if (snapshots.Length == 0)
            {
                return;
            }

            await authDbContext.GreenGrocerOrderLineSnapshots.AddRangeAsync(snapshots, cancellationToken);
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Green grocer order line snapshots could not be saved. DocumentSerie={DocumentSerie}, DocumentOrderNo={DocumentOrderNo}, InWarehouseNo={InWarehouseNo}, OutWarehouseNo={OutWarehouseNo}",
                documentSerie,
                documentOrderNo,
                request.InWarehouseNo,
                request.OutWarehouseNo);
        }
    }

    private async Task<CreateIssuedWarehouseOrderRequest> ResolveAndVerifyGreenGrocerLinesAsync(
        CreateIssuedWarehouseOrderRequest request,
        CancellationToken cancellationToken)
    {
        var options = greenGrocerProductCaseOptions.CurrentValue;
        if (options.IsCaseRequestReferenceMode() &&
            request.OutWarehouseNo == ResolveGreenGrocerSourceWarehouseNo())
        {
            return request with
            {
                Lines = request.Lines
                    .Select(line => line with { GreenGrocerCase = null })
                    .ToArray()
            };
        }

        if (!options.IsQuantityConversionEnabled() ||
            request.OutWarehouseNo != ResolveGreenGrocerSourceWarehouseNo() ||
            !request.Lines.Any(line => line.GreenGrocerCase is not null))
        {
            return request;
        }

        var orderDate = (request.OrderDate ?? DateTime.Today).Date;
        var verifiedLines = new List<CreateIssuedWarehouseOrderLineRequest>(request.Lines.Count);

        foreach (var line in request.Lines)
        {
            if (line.GreenGrocerCase is not { } clientSnapshot)
            {
                verifiedLines.Add(line);
                continue;
            }

            var resolved = await greenGrocerProductCaseService.PreviewResolutionAsync(
                new GreenGrocerProductCaseResolutionRequest(
                    line.StockCode,
                    clientSnapshot.InputQuantity,
                    request.OutWarehouseNo,
                    request.InWarehouseNo,
                    orderDate),
                cancellationToken);

            var hasBlockingRuleError =
                string.Equals(resolved.ConversionMode, GreenGrocerProductCaseModes.ConversionBlocked, StringComparison.OrdinalIgnoreCase) ||
                resolved.Errors.Any(error =>
                    error.Contains("Pasif", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("DLS", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("model kodlari", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("engelli", StringComparison.OrdinalIgnoreCase) ||
                    error.Contains("desteklenmiyor", StringComparison.OrdinalIgnoreCase));

            if (hasBlockingRuleError)
            {
                var message = resolved.Errors.FirstOrDefault() ??
                              $"'{resolved.StockCode}' manav kasa siparisine eklenemez.";
                throw new ArgumentException(message, nameof(request.Lines));
            }

            EnsureGreenGrocerManualApprovalConfirmed(
                resolved.StockCode,
                resolved.StockName,
                resolved.RequiresManualApproval,
                clientSnapshot.ManualApprovalConfirmed);

            if (resolved.RequiresManualApproval && clientSnapshot.ManualApprovalConfirmed)
            {
                if (string.Equals(resolved.MicroUnit, "KG", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(resolved.InputMode, GreenGrocerProductCaseModes.InputKgDirect, StringComparison.OrdinalIgnoreCase))
                {
                    var approvedKg = clientSnapshot.ApprovedKgPerCase ?? resolved.AverageKgPerCase;
                    if (approvedKg is null or <= 0d)
                    {
                        throw new ArgumentException(
                            $"'{resolved.StockCode}' ({resolved.StockName}) icin gecerli bir onayli KG/kasa katsayisi girilmelidir.",
                            nameof(request.Lines));
                    }

                    var authoritativeQuantity = RoundMetric(clientSnapshot.InputQuantity * approvedKg.Value);
                    CreateQuantityLimits.EnsureWithinMaximum(authoritativeQuantity, nameof(request.Lines));

                    if (Math.Abs(authoritativeQuantity - line.Quantity) > 0.05d)
                    {
                        throw new ArgumentException(
                            $"'{resolved.StockCode}' icin onaylanan katsayi ({approvedKg.Value:N3} KG/kasa) ile satir miktari ({line.Quantity:N3}) uyusmuyor.",
                            nameof(request.Lines));
                    }

                    var isCustomOverride = !resolved.AverageKgPerCase.HasValue ||
                                           Math.Abs(approvedKg.Value - resolved.AverageKgPerCase.Value) > 0.001d;

                    var authoritativeSnapshot = new GreenGrocerOrderLineSnapshotRequest(
                        RoundMetric(clientSnapshot.InputQuantity),
                        resolved.InputMode,
                        isCustomOverride
                            ? GreenGrocerProductCaseModes.ConversionManualKgPerCase
                            : resolved.ConversionMode,
                        resolved.MicroUnit,
                        authoritativeQuantity,
                        RoundMetric(approvedKg.Value),
                        resolved.UnitsPerCase,
                        isCustomOverride ? "ManualApproval" : resolved.AverageSource,
                        resolved.AverageRecordCount,
                        resolved.AverageCaseCount,
                        resolved.CoefficientOfVariation,
                        resolved.Confidence,
                        true,
                        resolved.IsOrderLinkable,
                        resolved.OverDeliveryTolerancePercent,
                        resolved.SevereOverDeliveryMultiplier,
                        resolved.CalculationTier,
                        resolved.AverageWindowDaysUsed,
                        resolved.LabelAgeDays,
                        resolved.PriorAverageKgPerCase,
                        resolved.DriftPercent,
                        true,
                        RoundMetric(approvedKg.Value));

                    verifiedLines.Add(line with
                    {
                        Quantity = authoritativeQuantity,
                        GreenGrocerCase = authoritativeSnapshot
                    });
                    continue;
                }
            }

            if (!resolved.IsUsable || resolved.EstimatedQuantity <= 0d)
            {
                var message = resolved.Errors.FirstOrDefault() ??
                              $"'{resolved.StockCode}' icin gecerli manav kasa hesabi yapilamadi.";
                throw new ArgumentException(message, nameof(request.Lines));
            }

            if (ShouldRejectGreenGrocerQuantityDrift(
                    resolved.ConversionMode,
                    resolved.AverageSource,
                    resolved.EstimatedQuantity,
                    line.Quantity))
            {
                throw new ArgumentException(
                    $"'{resolved.StockCode}' ({resolved.StockName}) icin guncel kasa katsayisi degisti " +
                    $"(sunucu: {resolved.AverageKgPerCase?.ToString("N2") ?? "-"} KG/kasa, tahmini: {resolved.EstimatedQuantity:N2} {resolved.MicroUnit}). " +
                    "Satiri yenileyip tekrar kaydedin.",
                    nameof(request.Lines));
            }

            var verifiedSnapshot = new GreenGrocerOrderLineSnapshotRequest(
                RoundMetric(clientSnapshot.InputQuantity),
                resolved.InputMode,
                resolved.ConversionMode,
                resolved.MicroUnit,
                RoundMetric(resolved.EstimatedQuantity),
                resolved.AverageKgPerCase,
                resolved.UnitsPerCase,
                resolved.AverageSource,
                resolved.AverageRecordCount,
                resolved.AverageCaseCount,
                resolved.CoefficientOfVariation,
                resolved.Confidence,
                resolved.RequiresManualApproval,
                resolved.IsOrderLinkable,
                resolved.OverDeliveryTolerancePercent,
                resolved.SevereOverDeliveryMultiplier,
                resolved.CalculationTier,
                resolved.AverageWindowDaysUsed,
                resolved.LabelAgeDays,
                resolved.PriorAverageKgPerCase,
                resolved.DriftPercent,
                resolved.RequiresManualApproval,
                resolved.RequiresManualApproval ? clientSnapshot.ApprovedKgPerCase : null);

            verifiedLines.Add(line with
            {
                Quantity = RoundMetric(resolved.EstimatedQuantity),
                GreenGrocerCase = verifiedSnapshot
            });
        }

        return request with { Lines = verifiedLines };
    }

    internal static void EnsureGreenGrocerManualApprovalConfirmed(
        string stockCode,
        string stockName,
        bool requiresManualApproval,
        bool manualApprovalConfirmed)
    {
        if (requiresManualApproval && !manualApprovalConfirmed)
        {
            throw new ArgumentException(
                $"'{stockCode}' ({stockName}) icin kasa hesabi manuel onay gerektiriyor. " +
                "Gosterilen KG/kasa katsayisini kontrol edip onaylayin.",
                "Lines");
        }
    }

    internal static bool ShouldRejectGreenGrocerQuantityDrift(
        string conversionMode,
        string averageSource,
        double serverQuantity,
        double clientQuantity)
    {
        var isDirectFallback =
            string.Equals(
                conversionMode,
                GreenGrocerProductCaseModes.ConversionDirectQuantity,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                averageSource,
                GreenGrocerProductCaseModes.AverageSourceNone,
                StringComparison.OrdinalIgnoreCase);

        if (isDirectFallback)
        {
            return false;
        }

        var driftFromClient = Math.Abs(serverQuantity - clientQuantity);
        var allowedSlip = Math.Max(0.05d, clientQuantity * 0.05d);
        return driftFromClient > allowedSlip;
    }

    private int ResolveGreenGrocerSourceWarehouseNo()
    {
        var configured = greenGrocerProductCaseOptions.CurrentValue.SourceWarehouseNo;
        return configured > 0 ? configured : 56;
    }

    private static DEPOLAR_ARASI_SIPARISLER CreateOrderLine(
        CreateIssuedWarehouseOrderRequest request,
        CreateIssuedWarehouseOrderLineRequest line,
        int rowNo,
        DateTime now,
        DateTime orderDate,
        DateTime deliveryDate,
        string documentSerie,
        int documentOrderNo,
        (string First, string Second, string Third) traceParts)
    {
        var unitPrice = line.UnitPrice;
        var amount = line.Quantity * unitPrice;

        return new DEPOLAR_ARASI_SIPARISLER
        {
            ssip_Guid = Guid.NewGuid(),
            ssip_DBCno = 0,
            ssip_SpecRECno = 0,
            ssip_iptal = false,
            ssip_fileid = FileId,
            ssip_hidden = false,
            ssip_kilitli = false,
            ssip_degisti = false,
            ssip_checksum = 0,
            ssip_create_user = MikroUserNo,
            ssip_create_date = now,
            ssip_lastup_user = MikroUserNo,
            ssip_lastup_date = now,
            ssip_special1 = traceParts.First,
            ssip_special2 = traceParts.Second,
            ssip_special3 = traceParts.Third,
            ssip_firmano = 0,
            ssip_subeno = 0,
            ssip_tarih = orderDate,
            ssip_teslim_tarih = deliveryDate,
            ssip_evrakno_seri = documentSerie,
            ssip_evrakno_sira = documentOrderNo,
            ssip_satirno = rowNo,
            ssip_belgeno = string.Empty,
            ssip_belge_tarih = orderDate,
            ssip_stok_kod = line.StockCode.Trim(),
            ssip_miktar = line.Quantity,
            ssip_b_fiyat = unitPrice,
            ssip_tutar = amount,
            ssip_teslim_miktar = 0d,
            ssip_aciklama = NormalizeText(line.Description ?? request.Description),
            ssip_girdepo = request.InWarehouseNo,
            ssip_cikdepo = request.OutWarehouseNo,
            ssip_kapat_fl = false,
            ssip_birim_pntr = MikroUnitPointers.Primary,
            ssip_fiyat_liste_no = 0,
            ssip_stal_uid = Guid.Empty,
            ssip_paket_kod = NormalizeText(line.PackageCode),
            ssip_kapatmanedenkod = string.Empty,
            ssip_projekodu = NormalizeText(line.ProjectCode),
            ssip_sormerkezi = NormalizeText(line.ResponsibilityCenter),
            ssip_gecerlilik_tarihi = MikroEmptyDate,
            ssip_rezervasyon_miktari = line.RecommendedQuantity ?? 0d,
            ssip_rezerveden_teslim_edilen = 0d
        };
    }

    internal static void EnsureDistinctLines(CreateIssuedWarehouseOrderRequest request)
    {
        var firstLines = new Dictionary<CreateIssuedWarehouseOrderLineRequest, int>();
        var number = 0;
        foreach (var line in request.Lines)
        {
            number++;
            // Compare business fields only. Never sum quantities or rewrite the stored payload.
            var key = line with
            {
                StockCode = line.StockCode.Trim().ToUpperInvariant(),
                Quantity = 0,
                RecommendedQuantity = line.RecommendedQuantity ?? 0,
                Description = line.Description?.Trim() ?? "",
                PackageCode = line.PackageCode?.Trim() ?? "",
                ProjectCode = line.ProjectCode?.Trim() ?? "",
                ResponsibilityCenter = line.ResponsibilityCenter?.Trim() ?? ""
            };
            if (!firstLines.TryAdd(key, number))
                throw new DuplicateWarehouseOrderLineException(request, key.StockCode, firstLines[key], number);
        }
    }

    private static void Validate(CreateIssuedWarehouseOrderRequest request)
    {
        if (request.InWarehouseNo <= 0)
        {
            throw new ArgumentException("In warehouse no must be greater than zero.", nameof(request.InWarehouseNo));
        }

        if (request.OutWarehouseNo <= 0)
        {
            throw new ArgumentException("Out warehouse no must be greater than zero.", nameof(request.OutWarehouseNo));
        }

        if (request.InWarehouseNo == request.OutWarehouseNo)
        {
            throw new ArgumentException("In warehouse and out warehouse can not be the same.");
        }

        if (request.Lines is null || request.Lines.Count == 0)
        {
            throw new ArgumentException("At least one order line is required.", nameof(request.Lines));
        }

        if (request.DeliveryDate.HasValue &&
            request.OrderDate.HasValue &&
            request.DeliveryDate.Value.Date < request.OrderDate.Value.Date)
        {
            throw new ArgumentException("Delivery date can not be earlier than order date.", nameof(request.DeliveryDate));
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

            if (line.RecommendedQuantity is < 0)
            {
                throw new ArgumentException("Line recommended quantity can not be negative.", nameof(request.Lines));
            }

            if (line.RecommendedQuantity.HasValue)
            {
                CreateQuantityLimits.EnsureWithinMaximum(line.RecommendedQuantity.Value, nameof(request.Lines));
            }

            if (line.GreenGrocerCase is not null)
            {
                ValidateGreenGrocerSnapshot(line.GreenGrocerCase, line.Quantity);
            }
        }
    }

    private static void ValidateGreenGrocerSnapshot(
        GreenGrocerOrderLineSnapshotRequest snapshot,
        double lineQuantity)
    {
        if (snapshot.InputQuantity <= 0)
        {
            throw new ArgumentException("Green grocer input quantity must be greater than zero.");
        }

        CreateQuantityLimits.EnsureWithinMaximum(snapshot.InputQuantity, nameof(snapshot.InputQuantity));

        if (snapshot.EstimatedQuantity <= 0)
        {
            throw new ArgumentException("Green grocer estimated quantity must be greater than zero.");
        }

        CreateQuantityLimits.EnsureWithinMaximum(snapshot.EstimatedQuantity, nameof(snapshot.EstimatedQuantity));

        if (Math.Abs(snapshot.EstimatedQuantity - lineQuantity) > 0.0001d)
        {
            throw new ArgumentException("Green grocer estimated quantity must match the order line quantity.");
        }

        if (string.IsNullOrWhiteSpace(snapshot.InputMode) ||
            string.IsNullOrWhiteSpace(snapshot.ConversionMode) ||
            string.IsNullOrWhiteSpace(snapshot.MicroUnit) ||
            string.IsNullOrWhiteSpace(snapshot.AverageSource) ||
            string.IsNullOrWhiteSpace(snapshot.Confidence))
        {
            throw new ArgumentException("Green grocer snapshot fields are required.");
        }

        if (snapshot.OverDeliveryTolerancePercent is < 0d or > 1000d)
        {
            throw new ArgumentException("Green grocer over delivery tolerance percent must be between 0 and 1000.");
        }

        if (snapshot.SevereOverDeliveryMultiplier <= 1d)
        {
            throw new ArgumentException("Green grocer severe over delivery multiplier must be greater than 1.");
        }

        if (snapshot.OverDeliveryTolerancePercent >=
            (snapshot.SevereOverDeliveryMultiplier - 1d) * 100d)
        {
            throw new ArgumentException("Green grocer tolerance must stay below the critical delivery limit.");
        }
    }

    private static string NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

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

    private static double Round(double value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static double? RoundOrNull(double? value) =>
        value.HasValue ? Round(value.Value) : null;

    private static double RoundMetric(double value) =>
        Math.Round(value, 3, MidpointRounding.AwayFromZero);

    private static double? RoundMetricOrNull(double? value) =>
        value.HasValue ? RoundMetric(value.Value) : null;
}
