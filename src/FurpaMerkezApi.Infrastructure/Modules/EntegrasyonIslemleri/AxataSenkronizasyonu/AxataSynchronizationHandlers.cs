using System.Text.Json;
using FurpaMerkezApi.Application.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari;
using FurpaMerkezApi.Infrastructure.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

internal sealed class FirmMasterSyncTaskHandler(
    MikroDbContext mikroDbContext,
    AxataSynchronizationOutboxWriter outboxWriter,
    AxataSynchronizationLiveTransportService liveTransportService,
    IOptionsMonitor<AxataSynchronizationOptions> options)
    : IAxataSynchronizationTaskHandler
{
    public string Code => "firm-master-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var query = CreateQuery();
        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query.Take(take).ToArrayAsync(cancellationToken);

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            null,
            totalCount,
            items.Length,
            DateTime.UtcNow,
            items.Select(item => new AxataSynchronizationPreviewItemDto(
                    item.CustomerCode,
                    item.DisplayName,
                    JsonSerializer.Serialize(item, AxataSynchronizationJson.Options)))
                .ToArray(),
            ["Canli Mikro cari hesaplari okunarak preview olusturuldu."]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        var items = await CreateQuery().ToArrayAsync(cancellationToken);

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            var succeededCount = 0;
            foreach (var item in items)
            {
                var dispatch = await liveTransportService.DispatchFirmMasterAsync(
                    context,
                    item,
                    cancellationToken);
                if (!dispatch.IsSuccess)
                {
                    throw new InvalidOperationException(
                        $"Firma AXATA'ya gonderilemedi. Cari={item.CustomerCode}, State={dispatch.ServiceState}, Message={dispatch.ServiceMessage}");
                }

                succeededCount++;
            }

            return new AxataSynchronizationTaskExecutionResult(
                succeededCount,
                $"{succeededCount} firma master/adres kaydi AXATA'ya canli gonderildi.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            recordCount = items.Length,
            records = items
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            items.Length,
            $"{items.Length} firma master kaydi hazirlandi.",
            artifacts);
    }

    private IQueryable<FirmMasterPayloadItem> CreateQuery()
    {
        var changedAfter = DateTime.Now.AddMinutes(-GetChangeLookbackMinutes(options.CurrentValue, Code));

        return
        mikroDbContext.CARI_HESAPLARs
            .AsNoTracking()
            .Where(customer =>
                customer.cari_iptal != true &&
                customer.cari_baglanti_tipi != 3 &&
                customer.cari_kod != null &&
                customer.cari_unvan1 != null &&
                (customer.cari_lastup_date ?? customer.cari_create_date) >= changedAfter)
            .GroupJoin(
                mikroDbContext.CARI_HESAP_ADRESLERIs.AsNoTracking(),
                customer => new
                {
                    CustomerCode = customer.cari_kod,
                    AddressNo = customer.cari_sevk_adres_no ?? customer.cari_fatura_adres_no ?? 1
                },
                address => new
                {
                    CustomerCode = address.adr_cari_kod,
                    AddressNo = address.adr_adres_no ?? 0
                },
                (customer, addresses) => new { customer, addresses })
            .SelectMany(
                item => item.addresses.DefaultIfEmpty(),
                (item, address) => new { item.customer, address })
            .OrderBy(item => item.customer.cari_kod)
            .Select(item => new FirmMasterPayloadItem(
                item.customer.cari_kod ?? string.Empty,
                item.customer.cari_unvan1 ?? string.Empty,
                item.customer.cari_unvan2 ?? string.Empty,
                ((item.customer.cari_unvan1 ?? string.Empty) + " " + (item.customer.cari_unvan2 ?? string.Empty)).Trim(),
                item.customer.cari_VergiKimlikNo ?? string.Empty,
                item.customer.cari_vdaire_no ?? string.Empty,
                item.customer.cari_EMail ?? string.Empty,
                item.customer.cari_CepTel ?? string.Empty,
                ((item.address!.adr_cadde ?? string.Empty) + " " + (item.address.adr_sokak ?? string.Empty)).Trim(),
                ((item.address.adr_ilce ?? string.Empty) + " " + (item.address.adr_il ?? string.Empty)).Trim(),
                item.customer.cari_fatura_adres_no,
                item.customer.cari_sevk_adres_no,
                item.customer.cari_efatura_fl ?? false,
                item.customer.cari_eirsaliye_fl ?? false));
    }

    private static int GetChangeLookbackMinutes(AxataSynchronizationOptions currentOptions, string taskCode) =>
        currentOptions.Tasks.TryGetValue(taskCode, out var taskOptions)
            ? Math.Max(1, taskOptions.ChangeLookbackMinutes)
            : 10;

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }

}

internal sealed class ProductMasterSyncTaskHandler(
    MikroDbContext mikroDbContext,
    AxataSynchronizationOutboxWriter outboxWriter,
    IAxataProductSynchronizationService productSynchronizationService,
    AxataSynchronizationDocumentStateService documentStates,
    IOptionsMonitor<AxataSynchronizationOptions> options)
    : IAxataSynchronizationTaskHandler
{
    public string Code => "product-master-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var query = CreateQuery();
        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query.Take(take).ToArrayAsync(cancellationToken);

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            null,
            totalCount,
            items.Length,
            DateTime.UtcNow,
            items.Select(item => new AxataSynchronizationPreviewItemDto(
                    item.ProductCode,
                    $"{item.ProductName} / {item.Barcode}",
                    JsonSerializer.Serialize(item, AxataSynchronizationJson.Options)))
                .ToArray(),
            ["Canli Mikro stok ve barkod kayitlari okunarak preview olusturuldu."]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            var changed = await CreateChangedProductCodesQuery().ToArrayAsync(cancellationToken);
            var changedProductCodes = await documentStates.PrepareProductsAsync(Code, changed, cancellationToken);
            if (changedProductCodes.Length == 0)
            {
                return new AxataSynchronizationTaskExecutionResult(
                    0,
                    "AXATA'ya gonderilecek yeni veya degismis urun bulunamadi.",
                    Array.Empty<AxataSynchronizationJobArtifactDto>());
            }

            var succeededCount = 0;
            var failedCount = 0;
            var failedResults = new List<AxataProductSynchronizationResultDto>();
            var batchSize = Math.Min(GetBatchSize(options.CurrentValue, Code), AxataProductSynchronizationService.DispatchBatchSize);
            var recent = changed.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var pending in changedProductCodes.Chunk(batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var recovered = pending.Where(code => !recent.Contains(code)).ToArray();
                var productCodeBatch = pending;
                if (recovered.Length > 0)
                {
                    var eligible = await EligibleStocks().Where(x => recovered.Contains(x.sto_kod))
                        .Select(x => x.sto_kod).ToArrayAsync(cancellationToken);
                    var inactive = recovered.Except(eligible, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (inactive.Length > 0)
                    {
                        await documentStates.RecordOutcomeAsync(Code, inactive, [], cancellationToken);
                        productCodeBatch = pending.Except(inactive, StringComparer.OrdinalIgnoreCase).ToArray();
                        if (productCodeBatch.Length == 0)
                            continue;
                    }
                }
                var dispatch = await productSynchronizationService.DispatchAsync(
                    new AxataProductSynchronizationDispatchRequest(
                        productCodeBatch,
                        productCodeBatch.Length,
                        true),
                    cancellationToken);
                await documentStates.RecordOutcomeAsync(Code,
                    dispatch.Results.Where(x => x.IsSuccess).Select(x => x.ProductCode),
                    dispatch.Results.Where(x => !x.IsSuccess).Select(x => new AxataSynchronizationDocumentFailure(
                        x.ProductCode, string.IsNullOrWhiteSpace(x.ServiceMessage) ? "Ürün aktarımı başarısız." : x.ServiceMessage)),
                    cancellationToken);
                succeededCount += dispatch.SucceededProductCount;
                failedCount += dispatch.FailedProductCount;
                failedResults.AddRange(dispatch.Results.Where(result => !result.IsSuccess));
            }

            if (failedCount > 0)
            {
                throw new InvalidOperationException(
                    BuildProductFailureMessage(failedCount, succeededCount, failedResults));
            }

            return new AxataSynchronizationTaskExecutionResult(
                succeededCount,
                $"{succeededCount} yeni veya degismis urun AXATA addSKUMaster operasyonuyla canli gonderildi.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var items = await CreateQuery().ToArrayAsync(cancellationToken);
        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            recordCount = items.Length,
            records = items
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            items.Length,
            $"{items.Length} urun master kaydi hazirlandi.",
            artifacts);
    }

    internal static string BuildProductFailureMessage(
        int failedCount,
        int succeededCount,
        IReadOnlyCollection<AxataProductSynchronizationResultDto> failedResults)
    {
        var details = failedResults
            .Take(5)
            .Select(result =>
            {
                var message = string.Join(
                    ' ',
                    (result.ServiceMessage ?? string.Empty)
                        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (message.Length > 300)
                {
                    message = message[..300];
                }

                return $"Urun={result.ProductCode}, State={result.ServiceState?.ToString() ?? "-"}, Neden={message}";
            })
            .ToArray();
        var suffix = details.Length == 0
            ? string.Empty
            : $" Ilk hatalar: {string.Join(" | ", details)}";

        return $"{failedCount} urun AXATA'ya gonderilemedi. Basarili: {succeededCount}.{suffix}";
    }

    private IQueryable<ProductMasterPayloadItem> CreateQuery()
    {
        var changedProductCodes = CreateChangedProductCodesQuery();

        return
        from stock in mikroDbContext.STOKLARs.AsNoTracking()
        where !(stock.sto_pasif_fl ?? false) &&
              stock.sto_kod != null &&
              changedProductCodes.Contains(stock.sto_kod)
        let barcodeRow = mikroDbContext.BARKOD_TANIMLARIs
            .AsNoTracking()
            .Where(item => item.bar_stokkodu == stock.sto_kod && item.bar_kodu != null)
            .OrderByDescending(item => item.bar_master ?? false)
            .ThenBy(item => item.bar_birimpntr ?? 0)
            .ThenByDescending(item => item.bar_create_date)
            .Select(item => new
            {
                item.bar_kodu,
                item.bar_icerigi
            })
            .FirstOrDefault()
        where barcodeRow != null && barcodeRow.bar_kodu != null
        orderby stock.sto_kod
        select new ProductMasterPayloadItem(
            stock.sto_kod,
            stock.sto_isim ?? string.Empty,
            barcodeRow!.bar_kodu ?? string.Empty,
            stock.sto_birim1_ad ?? string.Empty,
            stock.sto_plu_no,
            (byte)(stock.sto_perakende_vergi ?? 0),
            stock.sto_kasa_tarti_fl ?? false,
            (barcodeRow.bar_icerigi ?? 0) == 1,
            (stock.sto_satis_dursun ?? 0) != 0,
            (stock.sto_siparis_dursun ?? 0) != 0,
            (stock.sto_malkabul_dursun ?? 0) != 0);
    }

    private IQueryable<string> CreateChangedProductCodesQuery()
    {
        var changedAfter = DateTime.Now.AddMinutes(-GetChangeLookbackMinutes(options.CurrentValue, Code));
        return EligibleStocks().Where(stock =>
                (stock.sto_lastup_date ?? stock.sto_create_date) >= changedAfter ||
                 mikroDbContext.BARKOD_TANIMLARIs.Any(barcode =>
                     barcode.bar_iptal != true &&
                     barcode.bar_stokkodu == stock.sto_kod &&
                     (barcode.bar_lastup_date ?? barcode.bar_create_date) >= changedAfter))
            .OrderBy(stock => stock.sto_kod)
            .Select(stock => stock.sto_kod);
    }

    private IQueryable<STOKLAR> EligibleStocks()
    {
        var supportedModelCodes = new[] { "01", "02", "03", "04", "20" };

        return mikroDbContext.STOKLARs
            .AsNoTracking()
            .Where(stock =>
                stock.sto_iptal != true &&
                !(stock.sto_pasif_fl ?? false) &&
                stock.sto_kod != null &&
                supportedModelCodes.Contains(stock.sto_model_kodu!));
    }

    private static int GetChangeLookbackMinutes(AxataSynchronizationOptions currentOptions, string taskCode) =>
        currentOptions.Tasks.TryGetValue(taskCode, out var taskOptions)
            ? Math.Max(1, taskOptions.ChangeLookbackMinutes)
            : 10;

    private static int GetBatchSize(AxataSynchronizationOptions currentOptions, string taskCode) =>
        currentOptions.Tasks.TryGetValue(taskCode, out var taskOptions)
            ? Math.Clamp(taskOptions.BatchSize, 1, 1000)
            : 1000;

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }
}

internal sealed class IssuedWarehouseOrderSyncTaskHandler(
    WarehouseOrderListQueryExecutor listQueryExecutor,
    WarehouseOrderDetailQueryExecutor detailQueryExecutor,
    IOptionsMonitor<AxataSynchronizationOptions> options,
    AxataSynchronizationOutboxWriter outboxWriter,
    AxataSynchronizationLiveTransportService liveTransportService,
    AxataOrderSentFlagService sentFlagService,
    AxataOrderDocumentFlowRecorder documentFlowRecorder,
    AxataSynchronizationDocumentStateService documentStateService,
    ILogger<IssuedWarehouseOrderSyncTaskHandler> logger)
    : IAxataSynchronizationTaskHandler
{
    private const WarehouseOrderListDirection AxataWarehouseOrderDirection = WarehouseOrderListDirection.Received;

    public string Code => "issued-warehouse-order-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateWarehouseOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataWarehouseOrderDirection,
            cancellationToken);

        var selected = documents.Take(take).ToArray();
        var previewItems = new List<AxataSynchronizationPreviewItemDto>(selected.Length);

        foreach (var document in selected)
        {
            var detail = await detailQueryExecutor.ExecuteAsync(
                new WarehouseOrderDetailRequest(warehouseNo, document.DocumentSerie, document.DocumentOrderNo),
                AxataWarehouseOrderDirection,
                cancellationToken);

            var payload = AxataSynchronizationPayloadFactory.BuildWarehouseOrderDocument(detail);
            previewItems.Add(new AxataSynchronizationPreviewItemDto(
                $"{document.DocumentSerie}.{document.DocumentOrderNo}",
                $"{document.LineCount} satir / {document.TotalQuantity:0.##} miktar",
                JsonSerializer.Serialize(payload, AxataSynchronizationJson.Options)));
        }

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            warehouseNo,
            documents.Count,
            previewItems.Count,
            DateTime.UtcNow,
            previewItems,
            [$"Son {Math.Max(1, options.CurrentValue.DefaultLookbackDays)} gun icindeki AXATA kaynak/cikis depo siparisleri tarandi."]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateWarehouseOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataWarehouseOrderDirection,
            cancellationToken);
        var deferredDocumentKeys = context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live
            ? await documentStateService.GetDeferredDocumentKeysAsync(Code, cancellationToken)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var payloadDocuments = new List<object>(documents.Count);
        var succeededDocumentKeys = new List<string>();
        var businessFailures = new List<AxataSynchronizationDocumentFailure>();
        var infrastructureFailures = new List<string>();

        foreach (var document in documents)
        {
            var documentReference = $"{document.DocumentSerie}.{document.DocumentOrderNo}";
            if (deferredDocumentKeys.Contains(documentReference))
            {
                continue;
            }

            try
            {
                var detailRequest = new WarehouseOrderDetailRequest(
                    warehouseNo,
                    document.DocumentSerie,
                    document.DocumentOrderNo);
                var detail = await detailQueryExecutor.ExecuteAsync(
                    detailRequest,
                    AxataWarehouseOrderDirection,
                    cancellationToken);

                if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
                {
                    var dispatch = await liveTransportService.DispatchWarehouseOrderAsync(
                        context,
                        detail,
                        cancellationToken);
                    if (!dispatch.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"AXATA C01 cikis siparisi gonderilemedi. Belge={document.DocumentSerie}.{document.DocumentOrderNo}, State={dispatch.ServiceState}, Message={dispatch.ServiceMessage}");
                    }

                    var markResult = await sentFlagService.MarkWarehouseOrderAsSentAsync(
                        detailRequest,
                        AxataWarehouseOrderDirection,
                        cancellationToken);

                    if (markResult.LineCount > 0)
                    {
                        await documentFlowRecorder.RecordWarehouseOrderSentAsync(
                            detail,
                            "C01",
                            context.RequestedByUserId,
                            cancellationToken);
                    }

                    payloadDocuments.Add(new
                    {
                        document = documentReference,
                        dispatch.OperationName,
                        dispatch.ServiceState,
                        dispatch.ServiceMessage,
                        sentFlagLineCount = markResult.LineCount,
                        sentFlagWriteChannel = markResult.WriteChannel
                    });
                    succeededDocumentKeys.Add(documentReference);
                    continue;
                }

                payloadDocuments.Add(AxataSynchronizationPayloadFactory.BuildWarehouseOrderDocument(detail));
            }
            catch (AxataOutboundOrderValidationException exception)
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    exception.Message));
                logger.LogWarning(
                    exception,
                    "AXATA C01 warehouse order {DocumentReference} has invalid business data. Remaining documents will continue.",
                    documentReference);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                infrastructureFailures.Add($"{documentReference}: {exception.Message}");
                logger.LogError(
                    exception,
                    "AXATA C01 warehouse order {DocumentReference} failed. Remaining documents will continue.",
                    documentReference);
            }
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            await documentStateService.RecordOutcomeAsync(
                Code,
                succeededDocumentKeys,
                businessFailures,
                cancellationToken);
        }

        if (infrastructureFailures.Count > 0)
        {
            throw new InvalidOperationException(
                $"AXATA C01 taramasi {payloadDocuments.Count} basarili, {infrastructureFailures.Count} altyapi hatali evrakla tamamlandi. Ilk hata: {infrastructureFailures[0]}");
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            return new AxataSynchronizationTaskExecutionResult(
                payloadDocuments.Count,
                $"{payloadDocuments.Count} verilen depo siparisi AXATA C01 olarak tamamlandi. Veri bekleyen={businessFailures.Count}, ertelenen={deferredDocumentKeys.Count}.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            warehouseNo,
            documentCount = payloadDocuments.Count,
            documents = payloadDocuments
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            payloadDocuments.Count,
            $"{payloadDocuments.Count} verilen depo siparisi payload'a donusturuldu.",
            artifacts);
    }

    private static WarehouseOrderListRequest CreateWarehouseOrderListRequest(int lookbackDays, int warehouseNo)
    {
        var normalizedLookbackDays = Math.Max(1, lookbackDays);
        var endDate = DateTime.Today;
        var startDate = endDate.AddDays(-(normalizedLookbackDays - 1));

        return new WarehouseOrderListRequest(warehouseNo, startDate, endDate, true);
    }

    private static int GetRequiredWarehouseNo(AxataSynchronizationTaskExecutionContext context) =>
        context.WarehouseNo is > 0
            ? context.WarehouseNo.Value
            : throw new ArgumentException("Warehouse number is required for this synchronization task.");

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }
}

internal sealed class ReceivedCompanyOrderSyncTaskHandler(
    CompanyOrderListQueryExecutor listQueryExecutor,
    CompanyOrderDetailQueryExecutor detailQueryExecutor,
    IOptionsMonitor<AxataSynchronizationOptions> options,
    AxataSynchronizationOutboxWriter outboxWriter,
    AxataSynchronizationLiveTransportService liveTransportService,
    AxataOrderSentFlagService sentFlagService,
    AxataOrderDocumentFlowRecorder documentFlowRecorder,
    AxataSynchronizationDocumentStateService documentStateService,
    ILogger<ReceivedCompanyOrderSyncTaskHandler> logger)
    : IAxataSynchronizationTaskHandler
{
    private const CompanyOrderListDirection AxataCompanyOrderDirection = CompanyOrderListDirection.Received;

    public string Code => "received-company-order-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetOptionalWarehouseNo(context);
        var request = CreateCompanyOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataCompanyOrderDirection,
            cancellationToken);

        var selected = documents.Take(take).ToArray();
        var previewItems = new List<AxataSynchronizationPreviewItemDto>(selected.Length);

        foreach (var document in selected)
        {
            var detail = await detailQueryExecutor.ExecuteAsync(
                new CompanyOrderDetailRequest(document.WarehouseNo, document.DocumentSerie, document.DocumentOrderNo),
                AxataCompanyOrderDirection,
                cancellationToken);

            var payload = AxataSynchronizationPayloadFactory.BuildCompanyOrderDocument(detail);
            previewItems.Add(new AxataSynchronizationPreviewItemDto(
                $"{document.DocumentSerie}.{document.DocumentOrderNo}",
                $"{document.CustomerDisplayName} / {document.LineCount} satir / {document.TotalRemainingQuantity:0.##} kalan miktar",
                JsonSerializer.Serialize(payload, AxataSynchronizationJson.Options)));
        }

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            warehouseNo,
            documents.Count,
            previewItems.Count,
            DateTime.UtcNow,
            previewItems,
            [$"Son {Math.Max(1, options.CurrentValue.DefaultLookbackDays)} gun icindeki acik alinan firma siparisleri AXATA C02 icin tarandi."]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetOptionalWarehouseNo(context);
        var request = CreateCompanyOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataCompanyOrderDirection,
            cancellationToken);
        var deferredDocumentKeys = context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live
            ? await documentStateService.GetDeferredDocumentKeysAsync(Code, cancellationToken)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var payloadDocuments = new List<object>(documents.Count);
        var succeededDocumentKeys = new List<string>();
        var businessFailures = new List<AxataSynchronizationDocumentFailure>();
        var infrastructureFailures = new List<string>();

        foreach (var document in documents)
        {
            var documentReference = $"{document.DocumentSerie}.{document.DocumentOrderNo}";
            if (deferredDocumentKeys.Contains(documentReference))
            {
                continue;
            }

            try
            {
                var detailRequest = new CompanyOrderDetailRequest(
                    document.WarehouseNo,
                    document.DocumentSerie,
                    document.DocumentOrderNo);
                var detail = await detailQueryExecutor.ExecuteAsync(
                    detailRequest,
                    AxataCompanyOrderDirection,
                    cancellationToken);

                if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
                {
                    var dispatch = await liveTransportService.DispatchCustomerOutboundOrderAsync(
                        context,
                        detail,
                        cancellationToken);
                    if (!dispatch.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"AXATA C02 cikis siparisi gonderilemedi. Belge={documentReference}, State={dispatch.ServiceState}, Message={dispatch.ServiceMessage}");
                    }

                    var markResult = await sentFlagService.MarkCompanyOrderAsSentAsync(
                        detailRequest,
                        AxataCompanyOrderDirection,
                        cancellationToken);

                    if (markResult.LineCount > 0)
                    {
                        await documentFlowRecorder.RecordCompanyOrderSentAsync(
                            detail,
                            "C02",
                            context.RequestedByUserId,
                            cancellationToken);
                    }

                    payloadDocuments.Add(new
                    {
                        document = documentReference,
                        dispatch.OperationName,
                        dispatch.ServiceState,
                        dispatch.ServiceMessage,
                        sentFlagLineCount = markResult.LineCount,
                        sentFlagWriteChannel = markResult.WriteChannel
                    });
                    succeededDocumentKeys.Add(documentReference);
                    continue;
                }

                payloadDocuments.Add(AxataSynchronizationPayloadFactory.BuildCompanyOrderDocument(detail));
            }
            catch (AxataOutboundOrderValidationException exception)
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    exception.Message));
                logger.LogWarning(
                    exception,
                    "AXATA C02 company order {DocumentReference} has invalid business data. Remaining documents will continue.",
                    documentReference);
            }
            catch (Exception exception) when (AxataImportFailureClassifier.IsDocumentDataFailure(exception))
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    AxataImportFailureClassifier.FormatExceptionMessage(exception)));
                logger.LogWarning(
                    exception,
                    "AXATA C02 company order {DocumentReference} changed between list and detail queries. The document will be retried in a controlled manner.",
                    documentReference);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                infrastructureFailures.Add(
                    $"{documentReference}: {AxataImportFailureClassifier.FormatExceptionMessage(exception)}");
                logger.LogError(
                    exception,
                    "AXATA C02 company order {DocumentReference} failed. Remaining documents will continue.",
                    documentReference);
            }
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            await documentStateService.RecordOutcomeAsync(
                Code,
                succeededDocumentKeys,
                businessFailures,
                cancellationToken);
        }

        if (infrastructureFailures.Count > 0)
        {
            throw new InvalidOperationException(
                $"AXATA C02 taramasi {payloadDocuments.Count} basarili, {infrastructureFailures.Count} altyapi hatali evrakla tamamlandi. Ilk hata: {infrastructureFailures[0]}");
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            return new AxataSynchronizationTaskExecutionResult(
                payloadDocuments.Count,
                $"{payloadDocuments.Count} alinan firma siparisi AXATA C02 olarak tamamlandi. Veri bekleyen={businessFailures.Count}, ertelenen={deferredDocumentKeys.Count}.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            warehouseNo,
            documentCount = payloadDocuments.Count,
            documents = payloadDocuments
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            payloadDocuments.Count,
            $"{payloadDocuments.Count} alinan firma siparisi payload'a donusturuldu.",
            artifacts);
    }

    private static CompanyOrderListRequest CreateCompanyOrderListRequest(int lookbackDays, int? warehouseNo)
    {
        var normalizedLookbackDays = Math.Max(1, lookbackDays);
        var endDate = DateTime.Today;
        var startDate = endDate.AddDays(-(normalizedLookbackDays - 1));

        return new CompanyOrderListRequest(warehouseNo, startDate, endDate, null, true, true);
    }

    private static int? GetOptionalWarehouseNo(AxataSynchronizationTaskExecutionContext context) =>
        context.WarehouseNo is > 0 ? context.WarehouseNo : null;

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }
}

internal sealed class WarehouseInboundOrderSyncTaskHandler(
    WarehouseOrderListQueryExecutor listQueryExecutor,
    WarehouseOrderDetailQueryExecutor detailQueryExecutor,
    IOptionsMonitor<AxataSynchronizationOptions> options,
    AxataSynchronizationOutboxWriter outboxWriter,
    AxataSynchronizationLiveTransportService liveTransportService,
    AxataOrderSentFlagService sentFlagService,
    AxataOrderDocumentFlowRecorder documentFlowRecorder,
    AxataSynchronizationDocumentStateService documentStateService,
    ILogger<WarehouseInboundOrderSyncTaskHandler> logger)
    : IAxataSynchronizationTaskHandler
{
    private const WarehouseOrderListDirection AxataWarehouseOrderDirection = WarehouseOrderListDirection.Issued;

    public string Code => "warehouse-inbound-order-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateWarehouseOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataWarehouseOrderDirection,
            cancellationToken);

        var selected = documents.Take(take).ToArray();
        var previewItems = new List<AxataSynchronizationPreviewItemDto>(selected.Length);

        foreach (var document in selected)
        {
            var detail = await detailQueryExecutor.ExecuteAsync(
                new WarehouseOrderDetailRequest(warehouseNo, document.DocumentSerie, document.DocumentOrderNo),
                AxataWarehouseOrderDirection,
                cancellationToken);

            var payload = AxataSynchronizationPayloadFactory.BuildWarehouseOrderDocument(detail);
            previewItems.Add(new AxataSynchronizationPreviewItemDto(
                $"{document.DocumentSerie}.{document.DocumentOrderNo}",
                $"{document.LineCount} satir / {document.TotalQuantity:0.##} miktar / kaynak depo {document.RelatedWarehouseName}",
                JsonSerializer.Serialize(payload, AxataSynchronizationJson.Options)));
        }

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            warehouseNo,
            documents.Count,
            previewItems.Count,
            DateTime.UtcNow,
            previewItems,
            [$"Son {Math.Max(1, options.CurrentValue.DefaultLookbackDays)} gun icindeki AXATA hedef/giris depo siparisleri tarandi."]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateWarehouseOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataWarehouseOrderDirection,
            cancellationToken);
        var deferredDocumentKeys = context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live
            ? await documentStateService.GetDeferredDocumentKeysAsync(Code, cancellationToken)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var payloadDocuments = new List<object>(documents.Count);
        var succeededDocumentKeys = new List<string>();
        var businessFailures = new List<AxataSynchronizationDocumentFailure>();
        var infrastructureFailures = new List<string>();

        foreach (var document in documents)
        {
            var documentReference = $"{document.DocumentSerie}.{document.DocumentOrderNo}";
            if (deferredDocumentKeys.Contains(documentReference))
            {
                continue;
            }

            try
            {
                var detailRequest = new WarehouseOrderDetailRequest(
                    warehouseNo,
                    document.DocumentSerie,
                    document.DocumentOrderNo);
                var detail = await detailQueryExecutor.ExecuteAsync(
                    detailRequest,
                    AxataWarehouseOrderDirection,
                    cancellationToken);

                if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
                {
                    var dispatch = await liveTransportService.DispatchWarehouseInboundOrderAsync(
                        context,
                        detail,
                        cancellationToken);
                    if (!dispatch.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"AXATA G02 giris siparisi gonderilemedi. Belge={documentReference}, State={dispatch.ServiceState}, Message={dispatch.ServiceMessage}");
                    }

                    var markResult = await sentFlagService.MarkWarehouseOrderAsSentAsync(
                        detailRequest,
                        AxataWarehouseOrderDirection,
                        cancellationToken);

                    if (markResult.LineCount > 0)
                    {
                        await documentFlowRecorder.RecordWarehouseOrderSentAsync(
                            detail,
                            "G02",
                            context.RequestedByUserId,
                            cancellationToken);
                    }

                    payloadDocuments.Add(new
                    {
                        document = documentReference,
                        dispatch.OperationName,
                        dispatch.ServiceState,
                        dispatch.ServiceMessage,
                        sentFlagLineCount = markResult.LineCount,
                        sentFlagWriteChannel = markResult.WriteChannel
                    });
                    succeededDocumentKeys.Add(documentReference);
                    continue;
                }

                payloadDocuments.Add(AxataSynchronizationPayloadFactory.BuildWarehouseOrderDocument(detail));
            }
            catch (AxataOutboundOrderValidationException exception)
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    exception.Message));
                logger.LogWarning(
                    exception,
                    "AXATA G02 warehouse order {DocumentReference} has invalid business data. Remaining documents will continue.",
                    documentReference);
            }
            catch (Exception exception) when (AxataImportFailureClassifier.IsDocumentDataFailure(exception))
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    AxataImportFailureClassifier.FormatExceptionMessage(exception)));
                logger.LogWarning(
                    exception,
                    "AXATA G02 warehouse order {DocumentReference} changed between list and detail queries. The document will be retried in a controlled manner.",
                    documentReference);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                infrastructureFailures.Add(
                    $"{documentReference}: {AxataImportFailureClassifier.FormatExceptionMessage(exception)}");
                logger.LogError(
                    exception,
                    "AXATA G02 warehouse order {DocumentReference} failed. Remaining documents will continue.",
                    documentReference);
            }
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            await documentStateService.RecordOutcomeAsync(
                Code,
                succeededDocumentKeys,
                businessFailures,
                cancellationToken);
        }

        if (infrastructureFailures.Count > 0)
        {
            throw new InvalidOperationException(
                $"AXATA G02 taramasi {payloadDocuments.Count} basarili, {infrastructureFailures.Count} altyapi hatali evrakla tamamlandi. Ilk hata: {infrastructureFailures[0]}");
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            return new AxataSynchronizationTaskExecutionResult(
                payloadDocuments.Count,
                $"{payloadDocuments.Count} merkez depo giris siparisi AXATA G02 olarak tamamlandi. Veri bekleyen={businessFailures.Count}, ertelenen={deferredDocumentKeys.Count}.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            warehouseNo,
            documentCount = payloadDocuments.Count,
            documents = payloadDocuments
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            payloadDocuments.Count,
            $"{payloadDocuments.Count} merkez depo giris siparisi payload'a donusturuldu.",
            artifacts);
    }

    private static WarehouseOrderListRequest CreateWarehouseOrderListRequest(int lookbackDays, int warehouseNo)
    {
        var normalizedLookbackDays = Math.Max(1, lookbackDays);
        var endDate = DateTime.Today;
        var startDate = endDate.AddDays(-(normalizedLookbackDays - 1));

        return new WarehouseOrderListRequest(warehouseNo, startDate, endDate, true);
    }

    private static int GetRequiredWarehouseNo(AxataSynchronizationTaskExecutionContext context) =>
        context.WarehouseNo is > 0
            ? context.WarehouseNo.Value
            : throw new ArgumentException("Warehouse number is required for this synchronization task.");

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }
}

internal sealed class CompanyReceivingSyncTaskHandler(
    CompanyOrderListQueryExecutor listQueryExecutor,
    CompanyOrderDetailQueryExecutor detailQueryExecutor,
    IOptionsMonitor<AxataSynchronizationOptions> options,
    AxataSynchronizationOutboxWriter outboxWriter,
    AxataSynchronizationLiveTransportService liveTransportService,
    AxataOrderSentFlagService sentFlagService,
    AxataOrderDocumentFlowRecorder documentFlowRecorder,
    AxataSynchronizationDocumentStateService documentStateService,
    ILogger<CompanyReceivingSyncTaskHandler> logger)
    : IAxataSynchronizationTaskHandler
{
    private const CompanyOrderListDirection AxataCompanyOrderDirection = CompanyOrderListDirection.Issued;

    public string Code => "company-receiving-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateCompanyOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataCompanyOrderDirection,
            cancellationToken);

        var selected = documents.Take(take).ToArray();
        var previewItems = new List<AxataSynchronizationPreviewItemDto>(selected.Length);

        foreach (var document in selected)
        {
            var validationWarning = GetDocumentValidationWarning(document);
            if (validationWarning is not null)
            {
                previewItems.Add(new AxataSynchronizationPreviewItemDto(
                    $"{document.DocumentSerie.Trim()}.{document.DocumentOrderNo}",
                    validationWarning,
                    JsonSerializer.Serialize(new
                    {
                        document.WarehouseNo,
                        document.CustomerCode,
                        document.DocumentSerie,
                        document.DocumentOrderNo,
                        canDispatch = false,
                        warning = validationWarning
                    }, AxataSynchronizationJson.Options)));
                continue;
            }

            var detail = await detailQueryExecutor.ExecuteAsync(
                new CompanyOrderDetailRequest(warehouseNo, document.DocumentSerie, document.DocumentOrderNo),
                AxataCompanyOrderDirection,
                cancellationToken);

            var payload = AxataSynchronizationPayloadFactory.BuildCompanyOrderDocument(detail);
            previewItems.Add(new AxataSynchronizationPreviewItemDto(
                $"{document.DocumentSerie.Trim()}.{document.DocumentOrderNo}",
                $"{document.CustomerDisplayName} / {document.LineCount} satir / {document.TotalRemainingQuantity:0.##} kalan miktar",
                JsonSerializer.Serialize(payload, AxataSynchronizationJson.Options)));
        }

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            warehouseNo,
            documents.Count,
            previewItems.Count,
            DateTime.UtcNow,
            previewItems,
            [
                $"Son {Math.Max(1, options.CurrentValue.DefaultLookbackDays)} gun icindeki acik verilen firma/satinalma siparisleri AXATA G01 icin tarandi.",
                "Serisi bos siparisler listede uyariyla gosterilir; AXATA'ya gonderilmez ve canli calismada kontrollu yeniden denemeye alinir."
            ]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateCompanyOrderListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(
            request,
            AxataCompanyOrderDirection,
            cancellationToken);
        var deferredDocumentKeys = context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live
            ? await documentStateService.GetDeferredDocumentKeysAsync(Code, cancellationToken)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var payloadDocuments = new List<object>(documents.Count);
        var succeededDocumentKeys = new List<string>();
        var businessFailures = new List<AxataSynchronizationDocumentFailure>();
        var infrastructureFailures = new List<string>();

        foreach (var document in documents)
        {
            // AXATA and persisted retry keys use the same trimmed series.
            var documentReference = $"{document.DocumentSerie.Trim()}.{document.DocumentOrderNo}";
            if (deferredDocumentKeys.Contains(documentReference))
            {
                continue;
            }

            try
            {
                var validationWarning = GetDocumentValidationWarning(document);
                if (validationWarning is not null)
                {
                    throw new AxataOutboundOrderValidationException(validationWarning);
                }

                var detailRequest = new CompanyOrderDetailRequest(
                    warehouseNo,
                    document.DocumentSerie,
                    document.DocumentOrderNo);
                var detail = await detailQueryExecutor.ExecuteAsync(
                    detailRequest,
                    AxataCompanyOrderDirection,
                    cancellationToken);

                if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
                {
                    var dispatch = await liveTransportService.DispatchCompanyReceivingAsync(
                        context,
                        detail,
                        cancellationToken);
                    if (!dispatch.IsSuccess)
                    {
                        throw new InvalidOperationException(
                            $"AXATA G01 giris siparisi gonderilemedi. Belge={documentReference}, State={dispatch.ServiceState}, Message={dispatch.ServiceMessage}");
                    }

                    var markResult = await sentFlagService.MarkCompanyOrderAsSentAsync(
                        detailRequest,
                        AxataCompanyOrderDirection,
                        cancellationToken);

                    if (markResult.LineCount > 0)
                    {
                        await documentFlowRecorder.RecordCompanyOrderSentAsync(
                            detail,
                            "G01",
                            context.RequestedByUserId,
                            cancellationToken);
                    }

                    payloadDocuments.Add(new
                    {
                        document = documentReference,
                        dispatch.OperationName,
                        dispatch.ServiceState,
                        dispatch.ServiceMessage,
                        sentFlagLineCount = markResult.LineCount,
                        sentFlagWriteChannel = markResult.WriteChannel
                    });
                    succeededDocumentKeys.Add(documentReference);
                    continue;
                }

                payloadDocuments.Add(AxataSynchronizationPayloadFactory.BuildCompanyOrderDocument(detail));
            }
            catch (AxataOutboundOrderValidationException exception)
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    exception.Message));
                logger.LogWarning(
                    exception,
                    "AXATA G01 company order {DocumentReference} has invalid business data. Remaining documents will continue.",
                    documentReference);
            }
            catch (Exception exception) when (AxataImportFailureClassifier.IsDocumentDataFailure(exception))
            {
                businessFailures.Add(new AxataSynchronizationDocumentFailure(
                    documentReference,
                    AxataImportFailureClassifier.FormatExceptionMessage(exception)));
                logger.LogWarning(
                    exception,
                    "AXATA G01 company order {DocumentReference} changed between list and detail queries. The document will be retried in a controlled manner.",
                    documentReference);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                infrastructureFailures.Add(
                    $"{documentReference}: {AxataImportFailureClassifier.FormatExceptionMessage(exception)}");
                logger.LogError(
                    exception,
                    "AXATA G01 company order {DocumentReference} failed. Remaining documents will continue.",
                    documentReference);
            }
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            await documentStateService.RecordOutcomeAsync(
                Code,
                succeededDocumentKeys,
                businessFailures,
                cancellationToken);
        }

        if (infrastructureFailures.Count > 0)
        {
            throw new InvalidOperationException(
                $"AXATA G01 taramasi {payloadDocuments.Count} basarili, {infrastructureFailures.Count} altyapi hatali evrakla tamamlandi. Ilk hata: {infrastructureFailures[0]}");
        }

        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            return new AxataSynchronizationTaskExecutionResult(
                payloadDocuments.Count,
                $"{payloadDocuments.Count} verilen firma/satinalma siparisi AXATA G01 olarak tamamlandi. Veri bekleyen={businessFailures.Count}, ertelenen={deferredDocumentKeys.Count}.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            warehouseNo,
            documentCount = payloadDocuments.Count,
            documents = payloadDocuments
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            payloadDocuments.Count,
            $"{payloadDocuments.Count} verilen firma/satinalma siparisi payload'a donusturuldu. Veri bekleyen={businessFailures.Count}.",
            artifacts);
    }

    internal static string? GetDocumentValidationWarning(CompanyOrderListItemDto document) =>
        CompanyOrderDocumentKey.IsSupportedSerie(document.DocumentSerie)
            ? null
            : $"Siparisin evrak serisi bos; AXATA G01 aktarimi ve mal kabul eslestirmesi icin seri gereklidir. " +
              $"Depo={document.WarehouseNo}, Cari={document.CustomerCode}, Sira={document.DocumentOrderNo}. " +
              "Siparisi Mikro'da kontrol edin; otomatik seri atanmaz ve gonderildi isaretlenmez.";

    private static CompanyOrderListRequest CreateCompanyOrderListRequest(int lookbackDays, int warehouseNo)
    {
        var normalizedLookbackDays = Math.Max(1, lookbackDays);
        var endDate = DateTime.Today;
        var startDate = endDate.AddDays(-(normalizedLookbackDays - 1));

        return new CompanyOrderListRequest(warehouseNo, startDate, endDate, null, true, true);
    }

    private static int GetRequiredWarehouseNo(AxataSynchronizationTaskExecutionContext context) =>
        context.WarehouseNo is > 0
            ? context.WarehouseNo.Value
            : throw new ArgumentException("Warehouse number is required for this synchronization task.");

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }
}

internal sealed class InventoryCountSyncTaskHandler(
    InventoryCountListQueryExecutor listQueryExecutor,
    InventoryCountDetailQueryExecutor detailQueryExecutor,
    IOptionsMonitor<AxataSynchronizationOptions> options,
    AxataSynchronizationOutboxWriter outboxWriter,
    IAxataDynamicCensusImportService dynamicCensusImportService)
    : IAxataSynchronizationTaskHandler
{
    public string Code => "inventory-count-sync";

    public async Task<AxataSynchronizationPreviewDto> PreviewAsync(
        AxataSynchronizationTaskExecutionContext context,
        int take,
        CancellationToken cancellationToken)
    {
        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateInventoryCountListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(request, cancellationToken);

        var selected = documents.Take(take).ToArray();
        var previewItems = new List<AxataSynchronizationPreviewItemDto>(selected.Length);

        foreach (var document in selected)
        {
            var detail = await detailQueryExecutor.ExecuteAsync(
                new InventoryCountDetailRequest(warehouseNo, document.DocumentNo, document.DocumentDate ?? DateTime.Today),
                cancellationToken);

            var payload = AxataSynchronizationPayloadFactory.BuildInventoryCountDocument(detail);
            previewItems.Add(new AxataSynchronizationPreviewItemDto(
                document.DocumentNo.ToString(),
                $"{document.LineCount} satir / {document.TotalQuantity:0.##} miktar",
                JsonSerializer.Serialize(payload, AxataSynchronizationJson.Options)));
        }

        return new AxataSynchronizationPreviewDto(
            context.Definition.Code,
            context.Definition.Name,
            warehouseNo,
            documents.Count,
            previewItems.Count,
            DateTime.UtcNow,
            previewItems,
            [$"Son {Math.Max(1, options.CurrentValue.DefaultLookbackDays)} gun icindeki sayim belgeleri tarandi."]);
    }

    public async Task<AxataSynchronizationTaskExecutionResult> ExecuteAsync(
        AxataSynchronizationTaskExecutionContext context,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode == AxataSynchronizationJobExecutionMode.Live)
        {
            var result = await dynamicCensusImportService.ExecuteAsync(
                new AxataDynamicCensusExecuteRequest(
                    500,
                    ContinueOnError: true,
                    Acknowledge: true),
                context.RequestedByUserId,
                cancellationToken);

            return new AxataSynchronizationTaskExecutionResult(
                result.SucceededLineCount,
                $"{result.SucceededLineCount} AXATA dynamic census satiri Mikro'ya islendi. Created={result.CreatedMovementLineCount}, Failed={result.FailedLineCount}, Skipped={result.SkippedLineCount}.",
                Array.Empty<AxataSynchronizationJobArtifactDto>());
        }

        var warehouseNo = GetRequiredWarehouseNo(context);
        var request = CreateInventoryCountListRequest(options.CurrentValue.DefaultLookbackDays, warehouseNo);
        var documents = await listQueryExecutor.ExecuteAsync(request, cancellationToken);

        var payloadDocuments = new List<object>(documents.Count);

        foreach (var document in documents)
        {
            var detail = await detailQueryExecutor.ExecuteAsync(
                new InventoryCountDetailRequest(warehouseNo, document.DocumentNo, document.DocumentDate ?? DateTime.Today),
                cancellationToken);

            payloadDocuments.Add(AxataSynchronizationPayloadFactory.BuildInventoryCountDocument(detail));
        }

        var payload = new
        {
            task = context.Definition.Code,
            taskName = context.Definition.Name,
            generatedAtUtc = context.RequestedAtUtc,
            warehouseNo,
            documentCount = payloadDocuments.Count,
            documents = payloadDocuments
        };

        var artifacts = await WriteArtifactsIfNeededAsync(context, payload, cancellationToken);

        return new AxataSynchronizationTaskExecutionResult(
            payloadDocuments.Count,
            $"{payloadDocuments.Count} sayim sonucu belgesi payload'a donusturuldu.",
            artifacts);
    }

    private static InventoryCountListRequest CreateInventoryCountListRequest(int lookbackDays, int warehouseNo)
    {
        var normalizedLookbackDays = Math.Max(1, lookbackDays);
        var endDate = DateTime.Today;
        var startDate = endDate.AddDays(-(normalizedLookbackDays - 1));

        return new InventoryCountListRequest(warehouseNo, startDate, endDate);
    }

    private static int GetRequiredWarehouseNo(AxataSynchronizationTaskExecutionContext context) =>
        context.WarehouseNo is > 0
            ? context.WarehouseNo.Value
            : throw new ArgumentException("Warehouse number is required for this synchronization task.");

    private async Task<IReadOnlyCollection<AxataSynchronizationJobArtifactDto>> WriteArtifactsIfNeededAsync(
        AxataSynchronizationTaskExecutionContext context,
        object payload,
        CancellationToken cancellationToken)
    {
        if (context.ExecutionMode != AxataSynchronizationJobExecutionMode.Outbox)
        {
            return Array.Empty<AxataSynchronizationJobArtifactDto>();
        }

        return [await outboxWriter.WritePayloadAsync(context, payload, cancellationToken)];
    }
}

internal sealed record FirmMasterPayloadItem(
    string CustomerCode,
    string Title1,
    string Title2,
    string DisplayName,
    string TaxNumber,
    string TaxOfficeNo,
    string Email,
    string MobilePhone,
    string AddressLine1,
    string AddressLine2,
    int? DefaultInvoiceAddressNo,
    int? DefaultShipmentAddressNo,
    bool EInvoiceEnabled,
    bool EDespatchEnabled);

internal sealed record ProductMasterPayloadItem(
    string ProductCode,
    string ProductName,
    string Barcode,
    string UnitName,
    int PluNo,
    byte RetailTaxRate,
    bool ScaleProduct,
    bool BarcodeContent,
    bool SaleBlocked,
    bool OrderBlocked,
    bool GoodsAcceptanceBlocked);
