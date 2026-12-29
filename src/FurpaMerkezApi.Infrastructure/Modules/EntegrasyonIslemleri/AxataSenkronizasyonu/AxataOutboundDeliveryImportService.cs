using System.Globalization;
using System.Data;
using System.ServiceModel;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.CompanyMovements;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.DepolarArasiSevkler.Create;
using FurpaMerkezApi.Application.Modules.SevkIslemleri.FirmaSevkleri.Create;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Axata;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AxataExt = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu.ServiceReferences.Ext;
using AxataMain = FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu.ServiceReferences.Main;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

internal sealed class AxataOutboundDeliveryImportService(
    IOptionsMonitor<AxataSynchronizationOptions> options,
    MikroWriteDbContext mikroWriteDbContext,
    ICreateInterWarehouseShipmentUseCase createInterWarehouseShipmentUseCase,
    IAcceptWarehouseReceivingUseCase acceptWarehouseReceivingUseCase,
    ICreateCompanyShipmentUseCase createCompanyShipmentUseCase,
    IOptionsMonitor<MikroWriteRoutingOptions> mikroWriteRoutingOptions,
    IOptionsMonitor<MikroWriteBatchingOptions> mikroWriteBatchingOptions,
    IDocumentFlowService documentFlowService,
    AxataImportDocumentFlowRecorder importDocumentFlowRecorder,
    ILogger<AxataOutboundDeliveryImportService> logger,
    AxataDbContext? axataDbContext = null)
    : IAxataOutboundDeliveryImportService,
        IAxataIntegrationAuditService
{
    private const string PendingStatus = "0";
    private const string CompletedStatus = "1";
    private const string C01MovementType = "C01";
    private const string C02MovementType = "C02";
    private const string C03MovementType = "C03";
    private const string C04LegacyMovementType = "C4";
    private const string G02MovementType = "G02";
    internal const string WaitingForEDespatch = "G02 için sevkin e-irsaliyesi bekleniyor.";
    private const string CompanyCode = "01";
    private const string WarehouseCode = "01";
    private const int TransitWarehouseNo = 60;
    private const int DefaultTake = 20;
    private const int MaxTake = 200;
    private const int ExistingShipmentLookupLookAheadDays = 7;
    private const string FetchOperationName = "getOutBoundDeliveryList";
    private const string InboundDeliveryFetchOperationName = "getInboundDeliveryList";
    private const string AckOperationName = "updIntegrationTable";
    private const byte InterWarehouseShipmentDocumentType = 17;
    private const byte InterWarehouseShipmentMovementType = 2;
    private const byte InterWarehouseShipmentMovementGenre = 6;
    private const byte CompanyShipmentDocumentType = 1;
    private const byte CompanyShipmentMovementType = 1;
    private const byte NormalMovement = 0;
    private const byte ReturnMovement = 1;
    private const byte LegacyTransferMovementType = 2;
    private const byte LegacyTransferMovementGenre = 6;
    private const byte LegacyTransferDocumentType = 2;
    private const string LegacyC03DocumentSerie = "F50";
    private const string LegacyC04DocumentSerie = "F50";
    private const int LegacyC03WarehouseNo = 50;
    private const int LegacyC04SourceWarehouseNo = 50;
    private const int LegacyC04TargetWarehouseNo = 51;
    private const byte DeliveredToTargetWarehouseState = 1;
    private const short MikroUserNo = 39;
    private const int DefaultWarehouseOrderSourceWarehouseNo = 50;
    private const double QuantityTolerance = 0.000001d;

    private static readonly IReadOnlyCollection<string> AuditMovementTypes =
    [
        C01MovementType,
        C02MovementType,
        C03MovementType,
        C04LegacyMovementType
    ];

    public async Task<AxataOutboundDeliveryQueuePreviewDto> PreviewOutboundDeliveriesAsync(
        AxataOutboundDeliveryQueuePreviewRequest request,
        CancellationToken cancellationToken)
    {
        var movementType = ResolveOutboundDeliveryMovementType(request.MovementType);
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(movementType, cancellationToken);
        var selectedDocuments = documents
            .Take(take)
            .ToArray();
        var hasLiveImport = HasLiveOutboundDeliveryImport(movementType);

        return new AxataOutboundDeliveryQueuePreviewDto(
            movementType,
            PendingStatus,
            DateTime.UtcNow,
            documents.Count,
            selectedDocuments.Length,
            selectedDocuments.Sum(document => document.Lines.Count),
            selectedDocuments.Sum(document => document.Lines.Sum(line => line.Quantity)),
            selectedDocuments.Select(document => ToQueuePreviewDocumentDto(document, hasLiveImport)).ToArray(),
            hasLiveImport
                ? [
                    "AXATA outbound delivery kuyrugu canli servisten okundu.",
                    "C01/C02/C03/C4 icin detayli Mikro eslesme ve import kontrolu ilgili live/axata/outbound-deliveries/{movement}/preview endpoint'inde yapilir."
                ]
                : [
                    "AXATA outbound delivery kuyrugu canli servisten okundu.",
                    "Bu hareket tipi icin su an sadece kuyruk preview vardir; Mikro'ya yazma ve AXATA ack akisi acik degildir."
                ]);
    }

    public async Task<AxataIntegrationAuditDto> GetOverviewAsync(
        AxataIntegrationAuditRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ResolveDateRange(request.StartDate, request.EndDate);
        var take = NormalizeTake(request.Take);
        var outboundDeliveryStatuses = ResolveAuditOutboundDeliveryStatuses(request.Statuses);
        var outboundDeliveryStatusLabel = FormatStatuses(outboundDeliveryStatuses);
        var warehouseOrderSourceWarehouseNos = ResolveWarehouseOrderSourceWarehouseNos(request.WarehouseNo);
        var warehouseAudit = await GetWarehouseOrderAuditAsync(
            startDate,
            endDate,
            warehouseOrderSourceWarehouseNos,
            request.DocumentSerie,
            request.DocumentOrderNo,
            take,
            cancellationToken);
        var orderWorkflowAudit = await GetOrderWorkflowAuditAsync(
            startDate,
            endDate,
            warehouseOrderSourceWarehouseNos,
            request.DocumentSerie,
            request.DocumentOrderNo,
            take,
            cancellationToken);

        var movementDocuments = new Dictionary<string, IReadOnlyCollection<AxataOutboundDeliveryDocument>>(
            StringComparer.OrdinalIgnoreCase);
        var movementFetchErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var movementType in AuditMovementTypes)
        {
            var fetchResult = await TryFetchOutboundDeliveriesForAuditAsync(
                movementType,
                outboundDeliveryStatuses,
                startDate,
                endDate,
                warehouseOrderSourceWarehouseNos,
                request.DocumentSerie,
                request.DocumentOrderNo,
                cancellationToken);
            if (!fetchResult.IsSuccess)
            {
                movementFetchErrors[movementType] = fetchResult.ErrorMessage
                    ?? "AXATA fetch failed.";
                if (fetchResult.Documents.Count == 0)
                {
                    movementDocuments[movementType] = Array.Empty<AxataOutboundDeliveryDocument>();
                    continue;
                }
            }

            movementDocuments[movementType] = fetchResult.Documents;
        }

        var c01Analyses = await AnalyzeC01DocumentsAsync(
            movementDocuments.TryGetValue(C01MovementType, out var c01Documents)
                ? c01Documents
                : Array.Empty<AxataOutboundDeliveryDocument>(),
            cancellationToken);

        var c01OutboundDeliveryDocuments = c01Analyses
            .Select(ToPendingOutboundDeliveryDto)
            .ToArray();

        var axataOutboundDeliveryDtos = new List<AxataPendingOutboundDeliveryDto>();
        axataOutboundDeliveryDtos.AddRange(c01OutboundDeliveryDocuments);

        foreach (var movementGroup in movementDocuments.Where(item => item.Key != C01MovementType))
        {
            axataOutboundDeliveryDtos.AddRange(movementGroup.Value.Select(document => ToQueueOnlyPendingDto(document)));
        }

        var pendingDeliveryDtos = axataOutboundDeliveryDtos
            .Where(document => IsPendingStatus(document.Status))
            .ToArray();
        var sentMissingMikroShipmentDocuments = c01Analyses
            .Where(IsAxataCompletedC01ShipmentMissingMikro)
            .Select(ToAxataSourceMissingShipmentDto)
            .ToArray();
        var sentShipmentDifferenceDocuments = warehouseAudit.SentShipmentDifferenceDocuments.ToArray();
        var mikroMarkedSentMissingAxataOutboundDeliveryDocuments = warehouseAudit.SentMissingMikroShipmentDocuments
            .Where(document => !HasMatchingAxataOutboundDelivery(document, axataOutboundDeliveryDtos))
            .ToArray();
        var cancelledOutboundDeliveryDtos = axataOutboundDeliveryDtos
            .Where(document => document.IsCancelled)
            .ToArray();

        var movementSummaries = AuditMovementTypes
            .Select(movementType =>
            {
                var movementDocumentsForSummary = axataOutboundDeliveryDtos
                    .Where(document => document.MovementType.Equals(movementType, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                var hasFetchError = movementFetchErrors.TryGetValue(movementType, out var fetchError);
                var isC01 = movementType == C01MovementType;

                return new AxataOutboundDeliveryMovementSummaryDto(
                    movementType,
                    hasFetchError ? $"FetchFailed: {outboundDeliveryStatusLabel}" : outboundDeliveryStatusLabel,
                    movementDocumentsForSummary.Length,
                    movementDocumentsForSummary.Sum(document => document.LineCount),
                    movementDocumentsForSummary.Sum(document => document.Quantity),
                    isC01
                        ? movementDocumentsForSummary.Count(document =>
                            IsCompletedStatus(document.Status) &&
                            !document.IsCancelled &&
                            document.Quantity > QuantityTolerance &&
                            document.ExistingLinkedMovementLineCount == 0)
                        : 0,
                    isC01
                        ? movementDocumentsForSummary.Count(document => document.MikroCheckState == "MikroShipmentExistsPendingAck")
                        : 0,
                    hasFetchError
                        ? $"AXATA fetch failed: {fetchError}"
                        : isC01
                        ? "AXATA SQL ENT006/ENT007 + C01 order and shipment link check"
                        : "AXATA SQL ENT006/ENT007 queue check");
            })
            .ToArray();

        var c01MissingInMikroDocumentCount = c01OutboundDeliveryDocuments.Count(document =>
            IsCompletedStatus(document.Status) &&
            !document.IsCancelled &&
            document.Quantity > QuantityTolerance &&
            document.ExistingLinkedMovementLineCount == 0);
        var c01MikroExistsPendingAckDocumentCount = c01OutboundDeliveryDocuments.Count(document =>
            document.MikroCheckState == "MikroShipmentExistsPendingAck");
        var summary = new AxataIntegrationAuditSummaryDto(
            warehouseAudit.DocumentCount,
            warehouseAudit.SentDocumentCount,
            warehouseAudit.PartiallySentDocumentCount,
            warehouseAudit.UnsentDocumentCount,
            sentMissingMikroShipmentDocuments.Length,
            sentMissingMikroShipmentDocuments.Sum(document => document.MissingMovementLinkLineCount),
            sentMissingMikroShipmentDocuments.Sum(document => document.MissingMovementLinkQuantity),
            sentMissingMikroShipmentDocuments.Length,
            sentMissingMikroShipmentDocuments.Sum(document => document.MissingMovementLinkLineCount),
            sentMissingMikroShipmentDocuments.Sum(document => document.MissingMovementLinkQuantity),
            mikroMarkedSentMissingAxataOutboundDeliveryDocuments.Length,
            mikroMarkedSentMissingAxataOutboundDeliveryDocuments.Sum(document => document.MissingMovementLinkLineCount),
            mikroMarkedSentMissingAxataOutboundDeliveryDocuments.Sum(document => document.MissingMovementLinkQuantity),
            sentShipmentDifferenceDocuments.Length,
            sentShipmentDifferenceDocuments.Sum(document => document.DifferenceLineCount),
            sentShipmentDifferenceDocuments.Sum(document => document.DifferenceQuantity),
            pendingDeliveryDtos.Length,
            pendingDeliveryDtos.Sum(document => document.LineCount),
            pendingDeliveryDtos.Sum(document => document.Quantity),
            c01OutboundDeliveryDocuments.Count(document => IsPendingStatus(document.Status)),
            c01MissingInMikroDocumentCount,
            c01MikroExistsPendingAckDocumentCount,
            axataOutboundDeliveryDtos.Count,
            axataOutboundDeliveryDtos.Sum(document => document.LineCount),
            axataOutboundDeliveryDtos.Sum(document => document.Quantity),
            axataOutboundDeliveryDtos.Count(document => IsCompletedStatus(document.Status)),
            cancelledOutboundDeliveryDtos.Length,
            cancelledOutboundDeliveryDtos.Sum(document => document.LineCount),
            cancelledOutboundDeliveryDtos.Sum(document => document.Quantity),
            axataOutboundDeliveryDtos.Count(document => document.LineCount == 0));

        var interventionCandidates = axataOutboundDeliveryDtos
            .Where(document => document.CanIntervene)
            .OrderBy(document => document.AxataSequenceNo)
            .Take(take)
            .ToArray();
        var returnedPendingDocuments = pendingDeliveryDtos
            .OrderBy(document => document.MovementType)
            .ThenBy(document => document.AxataSequenceNo)
            .Take(take)
            .ToArray();
        var returnedOutboundDeliveries = axataOutboundDeliveryDtos
            .OrderBy(document => document.MovementType)
            .ThenBy(document => document.Status)
            .ThenBy(document => document.AxataSequenceNo)
            .Take(take)
            .ToArray();
        var isInSync = summary.UnsentWarehouseOrderDocumentCount == 0 &&
                       summary.PartiallySentWarehouseOrderDocumentCount == 0 &&
                       summary.SentWarehouseOrderMissingMikroShipmentDocumentCount == 0 &&
                       summary.SentWarehouseOrderShipmentDifferenceDocumentCount == 0 &&
                       summary.PendingOutboundDeliveryDocumentCount == 0 &&
                       summary.AxataEmptyOutboundDeliveryDocumentCount == 0 &&
                       orderWorkflowAudit.Summary.AxataOrderMissingDocumentCount == 0 &&
                       orderWorkflowAudit.Summary.AxataOrderUnknownDocumentCount == 0 &&
                       orderWorkflowAudit.Summary.WaitingForMikroTransferDocumentCount == 0 &&
                       orderWorkflowAudit.Summary.PartiallyLinkedInMikroDocumentCount == 0 &&
                       orderWorkflowAudit.Summary.ManualActionRequiredDocumentCount == 0 &&
                       orderWorkflowAudit.Summary.FullySynchronizedDocumentCount ==
                       orderWorkflowAudit.Summary.MikroOrderDocumentCount &&
                       movementFetchErrors.Count == 0;
        var operations = BuildAuditOperations(summary);
        var flowOverview = BuildFlowOverview(
            isInSync,
            summary,
            orderWorkflowAudit.Summary,
            orderWorkflowAudit.AllDocuments);
        var notes = new List<string>
        {
            $"Siparis kontrolu sadece AXATA kaynak/cikis depo(lar)i ({FormatWarehouseNos(warehouseOrderSourceWarehouseNos)}) icin ssip_cikdepo uzerinden yapilir.",
            "Mikro depolar arasi siparislerdeki ssip_special1 worker basari bayragi kontrol edilir.",
            "Audit tarih filtresi ssip_tarih uzerindedir; ssip_lastup_date problem listelerinde en yeni guncellenen belgeyi one almak icin kullanilir.",
            "Ana sevk donus kontrolu AXATA C01 ENT006/ENT007 kaynaklidir; pozitif miktarli, iptal olmayan AXATA sevki Mikro STOK_HAREKETLERI_EK.sth_subesip_uid linki yoksa eksik kabul edilir.",
            axataDbContext is null
                ? $"Sevk kontrolu AXATA getOutBoundDeliveryListAsync status {outboundDeliveryStatusLabel} kuyrugundan okunur; AxataConnection tanimli degilse WCF fallback kullanilir."
                : $"Sevk kontrolu AxataConnection uzerinden AXATA SQL ENT006/ENT007 status {outboundDeliveryStatusLabel} kayitlarindan okunur; WCF canli servis import/ack icin kullanilir.",
            "AXATA S06IPTKOD dolu olan veya S06STTU=3 ve toplam sevk miktari 0 olan belgeler iptal/zero-quantity sevk olarak ayrilir; Mikro'ya sevk fisi beklenmez.",
            "Mikro ssip_special1=1 olup AXATA outbound delivery kaydi bulunmayan belgeler ikincil tutarsizlik olarak ozetlenir; ana eksik sevk alarmi sayilmaz.",
            "pendingOutboundDeliveries yalnizca Status=0 bekleyen AXATA sevklerini dondurur; axataOutboundDeliveries secili status kaynak evrenini dondurur.",
            "C01 mikroCheckState=Synchronized ise AXATA Status=1 ve Mikro sevk linki mevcut demektir; UI bunu tamamlanmis kabul etmeli ve manuel islem gostermemelidir.",
            "C01 mikroCheckState=MikroShipmentExistsPendingAck ise AXATA Status=0 iken Mikro sevk linki zaten vardir; duplicate fis olusturulmadan sadece AXATA ack aksiyonu dusunulebilir.",
            "C01 icin Mikro siparis satiri ve STOK_HAREKETLERI_EK linki kontrol edilir; diger hareket tipleri bu raporda kuyruk seviyesinde izlenir.",
            "workflowSummary ve orderLifecycles Mikro siparisini baslangic kabul eder; AXATA ENT000/ENT001 siparisi ve bu siparise ait tum C01 ENT006/ENT007 sevkleri, sevk tarihinden bagimsiz olarak izlenir."
        };
        notes.AddRange(movementFetchErrors.Select(error =>
            $"AXATA {error.Key} status {outboundDeliveryStatusLabel} sevk kuyrugu okunamadi: {error.Value}"));

        return new AxataIntegrationAuditDto(
            isInSync,
            DateTime.UtcNow,
            startDate,
            endDate,
            request.WarehouseNo,
            summary,
            orderWorkflowAudit.Summary,
            flowOverview,
            orderWorkflowAudit.Documents,
            movementSummaries,
            warehouseAudit.UnsyncedDocuments,
            sentMissingMikroShipmentDocuments.Take(take).ToArray(),
            sentShipmentDifferenceDocuments.Take(take).ToArray(),
            returnedPendingDocuments,
            returnedOutboundDeliveries,
            interventionCandidates,
            operations,
            notes);
    }

    public async Task<AxataOutboundDeliveryImportPreviewDto> PreviewC01Async(
        AxataOutboundDeliveryImportPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(
            C01MovementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyAxataDateFilter(
            ApplyMinimumAxataDate(documents, request.MinimumAxataDate),
            request.AxataDate);
        var readyDocuments = eligibleDocuments
            .Where(IsOutboundDeliveryReadyForProcessing)
            .ToArray();
        var selectedDocuments = readyDocuments.Take(take).ToArray();
        var analyses = await AnalyzeC01DocumentsAsync(selectedDocuments, cancellationToken);

        return new AxataOutboundDeliveryImportPreviewDto(
            C01MovementType,
            PendingStatus,
            DateTime.UtcNow,
            readyDocuments.Length,
            analyses.Count,
            selectedDocuments.Sum(document => document.Lines.Count),
            selectedDocuments.Sum(document => document.Lines.Sum(line => line.Quantity)),
            analyses.Select(analysis => analysis.ImportDto).ToArray(),
            [
                axataDbContext is null || !request.AxataDate.HasValue
                    ? "AXATA C01 teslimatlar getOutBoundDeliveryListAsync ile Status=0 olarak okunur."
                    : $"AXATA C01 teslimatlar AXATA SQL ENT006/ENT007 tablolarindan Status=0 ve tam {request.AxataDate.Value:yyyy-MM-dd} tarihi icin okunur.",
                $"Henuz teslimat satiri olusmamis {eligibleDocuments.Count - readyDocuments.Length} AXATA basligi hazir olmadigi icin listeye alinmadi.",
                "CanImport=true olan belgelerde AXATA fiziksel cikisi guvenli aktarim ve duplicate kontrollerini gecmistir.",
                "Mikro siparisi silinmis ancak AXATA fiziksel cikis satirlari tam olan belgeler, mevcut Mikro sevki bulunmadigi dogrulandiktan sonra siparis baglantisiz sevk fisi olarak aktarilir.",
                "AXATA fiziksel cikisi Mikro siparis kalanini asiyorsa tam AXATA miktari sevk fisine yazilir; siparis teslim miktari siparis miktarinda kapatilir.",
                "Mikro fis linki zaten varsa tekrar fis uretilmez; execute sirasinda uygun durumda sadece AXATA ack yapilabilir."
            ]);
    }

    public async Task<AxataOutboundDeliveryImportExecuteDto> ExecuteC01Async(
        AxataOutboundDeliveryImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(
            C01MovementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var selectedDocuments = ExcludeDeferredDocuments(
                eligibleDocuments.Where(IsOutboundDeliveryReadyForProcessing),
                request.ExcludedAxataSequenceNos)
            .Take(take)
            .ToArray();
        var analyses = await AnalyzeC01DocumentsAsync(selectedDocuments, cancellationToken);
        var results = new List<AxataOutboundDeliveryImportResultDto>(analyses.Count);
        var failures = new List<AxataOutboundDeliveryImportFailureDto>();
        var skippedDocumentCount = 0;

        foreach (var analysis in analyses)
        {
            try
            {
                if (analysis.ImportDto.CanImport)
                {
                    var shipmentResponse = await createInterWarehouseShipmentUseCase.ExecuteAsync(
                        BuildCreateShipmentRequest(
                            analysis,
                            requestedByUserId,
                            request.DateMode,
                            request.MovementDate,
                            request.DocumentDate),
                        cancellationToken);
                    var acknowledged = false;

                    if (request.Acknowledge)
                    {
                        await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                        acknowledged = true;
                    }

                    var result = new AxataOutboundDeliveryImportResultDto(
                        analysis.Document.AxataSequenceNo,
                        analysis.Document.AxataDeliveryNo,
                        analysis.Document.DocumentSerie,
                        analysis.Document.DocumentOrderNo ?? 0,
                        shipmentResponse.DocumentSerie,
                        shipmentResponse.DocumentOrderNo,
                        shipmentResponse.LineCount,
                        shipmentResponse.TotalQuantity,
                        acknowledged,
                        BuildC01ShipmentCreatedMessage(analysis, acknowledged, documentScoped: false),
                        analysis.Document.AxataDate,
                        shipmentResponse.MovementDate,
                        shipmentResponse.DocumentDate,
                        shipmentResponse.DocumentNo);
                    results.Add(result);
                    await importDocumentFlowRecorder.RecordAsync(
                        C01MovementType,
                        DocumentFlowType.InterWarehouseShipment,
                        analysis.ImportDto.SourceWarehouseNo,
                        analysis.ImportDto.TargetWarehouseNo,
                        result.MovementSerie,
                        result.MovementOrderNo,
                        result.AxataDeliveryNo,
                        result.Message,
                        requestedByUserId,
                        cancellationToken);

                    continue;
                }

                if (request.Acknowledge &&
                    IsPendingStatus(analysis.Document.Status) &&
                    IsCancelledOutboundDelivery(analysis.Document))
                {
                    await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                    skippedDocumentCount++;
                    results.Add(CreateTerminalOutboundAcknowledgementResult(
                        analysis.Document,
                        "AXATA C01 sevki iptal veya sifir miktarli oldugu icin Mikro fis uretilmeden tamamlandi."));
                    continue;
                }

                if (request.Acknowledge && CanReconcileExistingC01Shipment(analysis))
                {
                    var shipmentResponse = await createInterWarehouseShipmentUseCase.ExecuteAsync(
                        BuildCreateShipmentRequest(
                            analysis,
                            requestedByUserId,
                            request.DateMode,
                            request.MovementDate,
                            request.DocumentDate),
                        cancellationToken);
                    await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                    skippedDocumentCount++;
                    results.Add(new AxataOutboundDeliveryImportResultDto(
                        analysis.Document.AxataSequenceNo,
                        analysis.Document.AxataDeliveryNo,
                        analysis.Document.DocumentSerie,
                        analysis.Document.DocumentOrderNo ?? 0,
                        shipmentResponse.DocumentSerie,
                        shipmentResponse.DocumentOrderNo,
                        shipmentResponse.LineCount,
                        shipmentResponse.TotalQuantity,
                        true,
                        "Mikro sevk fisi satir ve miktar bazinda dogrulandi; duplicate fis olusturulmadan AXATA ENT006.S06STAT=1 yapildi.",
                        analysis.Document.AxataDate,
                        shipmentResponse.MovementDate,
                        shipmentResponse.DocumentDate,
                        shipmentResponse.DocumentNo));

                    continue;
                }

                if (request.Acknowledge && CanAcknowledgeExistingUnlinkedC01Shipment(analysis))
                {
                    await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                    skippedDocumentCount++;
                    results.Add(CreateExistingUnlinkedC01AcknowledgementResult(analysis));
                    continue;
                }

                skippedDocumentCount++;
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    analysis.ImportDto.Warning ?? "C01 delivery can not be imported safely."));

                if (!request.ContinueOnError)
                {
                    break;
                }
            }
            catch (Exception exception)
            {
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    exception.Message,
                    IsInfrastructureFailure: AxataImportFailureClassifier.IsInfrastructureFailure(exception)));

                if (!request.ContinueOnError)
                {
                    break;
                }
            }
        }

        return new AxataOutboundDeliveryImportExecuteDto(
            C01MovementType,
            PendingStatus,
            DateTime.UtcNow,
            analyses.Count,
            results.Count(result => result.CreatedMovementLineCount > 0 || result.Acknowledged),
            failures.Count,
            skippedDocumentCount,
            results.Sum(result => result.CreatedMovementLineCount),
            results.Sum(result => result.CreatedMovementQuantity),
            results,
            failures,
            [
                "AXATA ack islemi Mikro sevk fisi basariyla olustuktan sonra yapilir.",
                "Mikro fis linki mevcutsa duplicate fis olusturulmaz.",
                "Silinmis siparis kurtarmasinda otomatik yeni siparis acilmaz ve siparis teslim miktari guncellenmez.",
                $"Talep eden kullanici: {requestedByUserId}"
            ]);
    }

    public async Task<AxataOutboundDeliveryImportPreviewDto> PreviewC01DocumentAsync(
        AxataOutboundDeliveryDocumentImportPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var analysis = await GetC01DocumentAnalysisAsync(
            request.DocumentSerie,
            request.DocumentOrderNo,
            request.Status,
            request.AxataSequenceNo,
            cancellationToken);

        return new AxataOutboundDeliveryImportPreviewDto(
            C01MovementType,
            analysis.Document.Status,
            DateTime.UtcNow,
            1,
            1,
            analysis.Document.Lines.Count,
            analysis.Document.Lines.Sum(line => line.Quantity),
            [analysis.ImportDto],
            [
                $"AXATA C01 teslimat belge bazinda arandi: {FormatAxataDocumentNo(request.DocumentSerie, request.DocumentOrderNo)}.",
                string.IsNullOrWhiteSpace(request.Status)
                    ? "Status belirtilmedigi icin once 0, sonra 1 denendi."
                    : $"AXATA status {request.Status.Trim()} ile arandi.",
                "CanImport=true ise Mikro sevk fisi eksiktir; siparis silinmisse AXATA fiziksel cikisi siparis baglantisiz sevk olarak aktarilabilir."
            ]);
    }

    public async Task<AxataOutboundDeliveryImportExecuteDto> ExecuteC01DocumentAsync(
        AxataOutboundDeliveryDocumentImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var analysis = await GetC01DocumentAnalysisAsync(
            request.DocumentSerie,
            request.DocumentOrderNo,
            request.Status,
            request.AxataSequenceNo,
            cancellationToken);
        var results = new List<AxataOutboundDeliveryImportResultDto>();
        var failures = new List<AxataOutboundDeliveryImportFailureDto>();
        var skippedDocumentCount = 0;

        try
        {
            if (analysis.ImportDto.CanImport)
            {
                var shipmentResponse = await createInterWarehouseShipmentUseCase.ExecuteAsync(
                    BuildCreateShipmentRequest(
                        analysis,
                        requestedByUserId,
                        request.DateMode,
                        request.MovementDate,
                        request.DocumentDate),
                    cancellationToken);
                var acknowledged = false;

                if (request.Acknowledge)
                {
                    await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                    acknowledged = true;
                }

                results.Add(new AxataOutboundDeliveryImportResultDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    analysis.Document.DocumentSerie,
                    analysis.Document.DocumentOrderNo ?? 0,
                    shipmentResponse.DocumentSerie,
                    shipmentResponse.DocumentOrderNo,
                    shipmentResponse.LineCount,
                    shipmentResponse.TotalQuantity,
                    acknowledged,
                    BuildC01ShipmentCreatedMessage(analysis, acknowledged, documentScoped: true),
                    analysis.Document.AxataDate,
                    shipmentResponse.MovementDate,
                    shipmentResponse.DocumentDate,
                    shipmentResponse.DocumentNo));
            }
            else if (request.Acknowledge && CanReconcileExistingC01Shipment(analysis))
            {
                var shipmentResponse = await createInterWarehouseShipmentUseCase.ExecuteAsync(
                    BuildCreateShipmentRequest(
                        analysis,
                        requestedByUserId,
                        request.DateMode,
                        request.MovementDate,
                        request.DocumentDate),
                    cancellationToken);
                await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                skippedDocumentCount++;
                results.Add(new AxataOutboundDeliveryImportResultDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    analysis.Document.DocumentSerie,
                    analysis.Document.DocumentOrderNo ?? 0,
                    shipmentResponse.DocumentSerie,
                    shipmentResponse.DocumentOrderNo,
                    shipmentResponse.LineCount,
                    shipmentResponse.TotalQuantity,
                    true,
                    "Mikro sevk fisi satir ve miktar bazinda dogrulandi; duplicate fis olusturulmadan AXATA ENT006.S06STAT=1 yapildi.",
                    analysis.Document.AxataDate,
                    shipmentResponse.MovementDate,
                    shipmentResponse.DocumentDate,
                    shipmentResponse.DocumentNo));
            }
            else if (request.Acknowledge && CanAcknowledgeExistingUnlinkedC01Shipment(analysis))
            {
                await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                skippedDocumentCount++;
                results.Add(CreateExistingUnlinkedC01AcknowledgementResult(analysis));
            }
            else
            {
                skippedDocumentCount++;
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    analysis.ImportDto.Warning ?? "C01 delivery can not be imported safely."));
            }
        }
        catch (Exception exception)
        {
            failures.Add(new AxataOutboundDeliveryImportFailureDto(
                analysis.Document.AxataSequenceNo,
                analysis.Document.AxataDeliveryNo,
                exception.Message));
        }

        return new AxataOutboundDeliveryImportExecuteDto(
            C01MovementType,
            analysis.Document.Status,
            DateTime.UtcNow,
            1,
            results.Count(result => result.CreatedMovementLineCount > 0 || result.Acknowledged),
            failures.Count,
            skippedDocumentCount,
            results.Sum(result => result.CreatedMovementLineCount),
            results.Sum(result => result.CreatedMovementQuantity),
            results,
            failures,
            [
                $"Belge bazli rescue: {FormatAxataDocumentNo(request.DocumentSerie, request.DocumentOrderNo)}.",
                "Mikro'ya yazim AXATA teslimat detaylari Mikro siparis satirlariyla guvenli eslesirse yapilir; fiziksel AXATA cikisi siparis kalanini asarsa tam miktar sevk fisine yazilir.",
                $"Talep eden kullanici: {requestedByUserId}"
            ]);
    }

    public async Task<AxataOutboundDeliveryImportPreviewDto> PreviewC02Async(
        AxataOutboundDeliveryImportPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(
            C02MovementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var readyDocuments = eligibleDocuments
            .Where(IsOutboundDeliveryReadyForProcessing)
            .ToArray();
        var selectedDocuments = readyDocuments.Take(take).ToArray();
        var analyses = await AnalyzeC02DocumentsAsync(selectedDocuments, cancellationToken);

        return new AxataOutboundDeliveryImportPreviewDto(
            C02MovementType,
            PendingStatus,
            DateTime.UtcNow,
            readyDocuments.Length,
            analyses.Count,
            selectedDocuments.Sum(document => document.Lines.Count),
            selectedDocuments.Sum(document => document.Lines.Sum(line => line.Quantity)),
            analyses.Select(analysis => analysis.ImportDto).ToArray(),
            [
                axataDbContext is null || !request.MinimumAxataDate.HasValue
                    ? "AXATA C02 teslimatlar getOutBoundDeliveryListAsync ile Status=0 olarak okunur."
                    : $"AXATA C02 teslimatlar AXATA SQL ENT006/ENT007 tablolarindan Status=0 ve {request.MinimumAxataDate.Value:yyyy-MM-dd} sonrasi olarak okunur.",
                $"Henuz ENT007 satiri olusmamis {eligibleDocuments.Count - readyDocuments.Length} AXATA teslimat basligi hazir olmadigi icin listeye alinmadi.",
                "CanImport=true olan belgelerde AXATA satirlari Mikro alinan firma siparisi satirlariyla eslesmistir.",
                "C02 import firma sevki STOK_HAREKETLERI olusturur ve siparis teslim miktarlarini gunceller."
            ]);
    }

    public async Task<AxataOutboundDeliveryImportExecuteDto> ExecuteC02Async(
        AxataOutboundDeliveryImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(
            C02MovementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var selectedDocuments = ExcludeDeferredDocuments(
                eligibleDocuments.Where(IsOutboundDeliveryReadyForProcessing),
                request.ExcludedAxataSequenceNos)
            .Take(take)
            .ToArray();
        var analyses = await AnalyzeC02DocumentsAsync(selectedDocuments, cancellationToken);
        var results = new List<AxataOutboundDeliveryImportResultDto>(analyses.Count);
        var failures = new List<AxataOutboundDeliveryImportFailureDto>();
        var skippedDocumentCount = 0;

        foreach (var analysis in analyses)
        {
            try
            {
                if (!analysis.ImportDto.CanImport)
                {
                    if (analysis.ImportDto.ExistingLinkedMovementLineCount > 0)
                    {
                        var existingShipment = await TryFindExistingC02ShipmentAsync(
                            analysis,
                            cancellationToken);
                        if (existingShipment is not null)
                        {
                            var reconciledResult = await CompleteExistingC02ShipmentAsync(
                                analysis,
                                existingShipment,
                                request.Acknowledge,
                                cancellationToken);
                            results.Add(reconciledResult);
                            skippedDocumentCount++;
                            await importDocumentFlowRecorder.RecordAsync(
                                C02MovementType,
                                DocumentFlowType.CompanyShipment,
                                analysis.ImportDto.SourceWarehouseNo,
                                null,
                                reconciledResult.MovementSerie,
                                reconciledResult.MovementOrderNo,
                                reconciledResult.AxataDeliveryNo,
                                reconciledResult.Message,
                                requestedByUserId,
                                cancellationToken);
                            continue;
                        }
                    }

                    if (request.Acknowledge &&
                        IsPendingStatus(analysis.Document.Status) &&
                        IsCancelledOutboundDelivery(analysis.Document))
                    {
                        await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                        skippedDocumentCount++;
                        results.Add(CreateTerminalOutboundAcknowledgementResult(
                            analysis.Document,
                            "AXATA C02 teslimati iptal veya sifir miktarli oldugu icin Mikro fis uretilmeden tamamlandi."));
                        continue;
                    }

                    skippedDocumentCount++;
                    failures.Add(new AxataOutboundDeliveryImportFailureDto(
                        analysis.Document.AxataSequenceNo,
                        analysis.Document.AxataDeliveryNo,
                        analysis.ImportDto.Warning ?? "C02 delivery can not be imported safely."));

                    if (!request.ContinueOnError)
                    {
                        break;
                    }

                    continue;
                }

                var result = await ExecuteC02AnalysisAsync(
                    analysis,
                    request.Acknowledge,
                    requestedByUserId,
                    cancellationToken);
                results.Add(result);
                await importDocumentFlowRecorder.RecordAsync(
                    C02MovementType,
                    DocumentFlowType.CompanyShipment,
                    analysis.ImportDto.SourceWarehouseNo,
                    null,
                    result.MovementSerie,
                    result.MovementOrderNo,
                    result.AxataDeliveryNo,
                    result.Message,
                    requestedByUserId,
                    cancellationToken);
            }
            catch (Exception exception)
            {
                var errorMessage = AxataImportFailureClassifier.FormatExceptionMessage(exception);
                logger.LogError(
                    exception,
                    "AXATA {MovementType} import failed for document {AxataDeliveryNo} (sequence {AxataSequenceNo}).",
                    C02MovementType,
                    analysis.Document.AxataDeliveryNo,
                    analysis.Document.AxataSequenceNo);
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    errorMessage,
                    IsInfrastructureFailure: AxataImportFailureClassifier.IsInfrastructureFailure(exception)));

                if (!request.ContinueOnError)
                {
                    break;
                }
            }
        }

        return new AxataOutboundDeliveryImportExecuteDto(
            C02MovementType,
            PendingStatus,
            DateTime.UtcNow,
            analyses.Count,
            results.Count,
            failures.Count,
            skippedDocumentCount,
            results.Sum(result => result.CreatedMovementLineCount),
            results.Sum(result => result.CreatedMovementQuantity),
            results,
            failures,
            [
                "C02 import duplicate riskine karsi mevcut siparis bagli firma sevki varsa tekrar fis olusturmaz.",
                "AXATA ack islemi Mikro firma sevki ve siparis teslim miktari guncellemesi basarili olduktan sonra yapilir.",
                $"Talep eden kullanici: {requestedByUserId}"
            ]);
    }

    public Task<AxataOutboundDeliveryImportPreviewDto> PreviewC03Async(
        AxataOutboundDeliveryImportPreviewRequest request,
        CancellationToken cancellationToken) =>
        PreviewLegacyOutboundAsync(
            C03MovementType,
            request,
            "C03 legacy firma iade/ozel cikis hareketi olarak Mikro'ya yazilabilir.",
            cancellationToken);

    public Task<AxataOutboundDeliveryImportExecuteDto> ExecuteC03Async(
        AxataOutboundDeliveryImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken) =>
        ExecuteLegacyOutboundAsync(
            C03MovementType,
            request,
            requestedByUserId,
            cancellationToken);

    public Task<AxataOutboundDeliveryImportPreviewDto> PreviewC04Async(
        AxataOutboundDeliveryImportPreviewRequest request,
        CancellationToken cancellationToken) =>
        PreviewLegacyOutboundAsync(
            C04LegacyMovementType,
            request,
            "C4 legacy 50 -> 51 ozel depo hareketi olarak Mikro'ya yazilabilir.",
            cancellationToken);

    public Task<AxataOutboundDeliveryImportExecuteDto> ExecuteC04Async(
        AxataOutboundDeliveryImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken) =>
        ExecuteLegacyOutboundAsync(
            C04LegacyMovementType,
            request,
            requestedByUserId,
            cancellationToken);

    public async Task<AxataOutboundDeliveryImportPreviewDto> PreviewG02Async(
        AxataOutboundDeliveryImportPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingInboundDeliveriesAsync(
            G02MovementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var readyDocuments = eligibleDocuments
            .Where(HasPositiveAxataQuantity)
            .ToArray();
        var selectedDocuments = readyDocuments.Take(take).ToArray();
        var analyses = await AnalyzeG02DocumentsAsync(selectedDocuments, cancellationToken);

        return new AxataOutboundDeliveryImportPreviewDto(
            G02MovementType,
            PendingStatus,
            DateTime.UtcNow,
            readyDocuments.Length,
            analyses.Count,
            selectedDocuments.Sum(document => document.Lines.Count),
            selectedDocuments.Sum(document => document.Lines.Sum(line => line.Quantity)),
            analyses.Select(analysis => analysis.ImportDto).ToArray(),
            [
                axataDbContext is null || !request.MinimumAxataDate.HasValue
                    ? "AXATA G02 giris teslimatlari getInboundDeliveryListAsync ile Status=0 olarak okunur."
                    : $"AXATA G02 giris teslimatlari AXATA SQL ENT016_MST/ENT016 tablolarindan Status=0 ve {request.MinimumAxataDate.Value:yyyy-MM-dd} sonrasi olarak okunur.",
                $"Henuz kabul satiri olusmamis {eligibleDocuments.Count - readyDocuments.Length} AXATA basligi hazir olmadigi icin listeye alinmadi.",
                "CanImport=true olan belgelerde AXATA kabul satirlari Mikro siparis satiri ve bekleyen sevk fisiyle guvenli eslesmistir.",
                "Mikro mal kabul zaten yapilmissa duplicate kabul uretilmez; uygun durumda sadece AXATA ENT016_MST ack yapilabilir."
            ]);
    }

    public async Task<AxataOutboundDeliveryImportExecuteDto> ExecuteG02Async(
        AxataOutboundDeliveryImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingInboundDeliveriesAsync(
            G02MovementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var selectedDocuments = ExcludeDeferredDocuments(
                eligibleDocuments.Where(HasPositiveAxataQuantity),
                request.ExcludedAxataSequenceNos)
            .Take(take)
            .ToArray();
        var analyses = await AnalyzeG02DocumentsAsync(selectedDocuments, cancellationToken);
        var results = new List<AxataOutboundDeliveryImportResultDto>(analyses.Count);
        var failures = new List<AxataOutboundDeliveryImportFailureDto>();
        var skippedDocumentCount = 0;

        foreach (var analysis in analyses)
        {
            try
            {
                var result = await ExecuteG02AnalysisAsync(
                    analysis,
                    request.Acknowledge,
                    requestedByUserId,
                    cancellationToken);

                if (result is not null)
                {
                    results.Add(result);
                    LogG02Success(analysis, result);
                    continue;
                }

                var warning = analysis.ImportDto.Warning ?? "G02 delivery can not be imported safely.";
                skippedDocumentCount++;
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    warning));
                LogG02Skipped(analysis, warning);

                if (!request.ContinueOnError)
                {
                    break;
                }
            }
            catch (OperationConflictException exception) when (
                exception.ErrorCode == OperationConflictErrorCodes.WarehouseReceivingEDespatchRequired)
            {
                // A marker can be present but not yet confirmed when acceptance rechecks it.
                skippedDocumentCount++;
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo, analysis.Document.AxataDeliveryNo, WaitingForEDespatch));
                if (!request.ContinueOnError)
                    break;
            }
            catch (Exception exception)
            {
                // Worker bu iş hatasını belge durumuyla birlikte kaydeder. Manuel işlemde uyarıyı burada tut.
                LogG02Failure(analysis, exception, request.ExcludedAxataSequenceNos is not null &&
                    options.CurrentValue.DocumentRetryState.Enabled);
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    exception.Message,
                    IsInfrastructureFailure: AxataImportFailureClassifier.IsInfrastructureFailure(exception)));

                if (!request.ContinueOnError)
                {
                    break;
                }
            }
        }

        return new AxataOutboundDeliveryImportExecuteDto(
            G02MovementType,
            PendingStatus,
            DateTime.UtcNow,
            analyses.Count,
            results.Count(result => result.CreatedMovementLineCount > 0 || result.Acknowledged),
            failures.Count,
            skippedDocumentCount,
            results.Sum(result => result.CreatedMovementLineCount),
            results.Sum(result => result.CreatedMovementQuantity),
            results,
            failures,
            [
                "AXATA ack islemi Mikro mal kabul basariyla uygulandiktan ve siparis teslim miktari guncellendikten sonra yapilir.",
                "Mikro mal kabul linki mevcutsa duplicate kabul olusturulmaz.",
                $"Talep eden kullanici: {requestedByUserId}"
            ]);
    }

    public async Task<AxataOutboundDeliveryImportPreviewDto> PreviewG02DocumentAsync(
        AxataOutboundDeliveryDocumentImportPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var analysis = await GetG02DocumentAnalysisAsync(
            request.DocumentSerie,
            request.DocumentOrderNo,
            request.Status,
            cancellationToken);

        return new AxataOutboundDeliveryImportPreviewDto(
            G02MovementType,
            analysis.Document.Status,
            DateTime.UtcNow,
            1,
            1,
            analysis.Document.Lines.Count,
            analysis.Document.Lines.Sum(line => line.Quantity),
            [analysis.ImportDto],
            [
                $"AXATA G02 teslimat belge bazinda arandi: {FormatAxataDocumentNo(request.DocumentSerie, request.DocumentOrderNo)}.",
                string.IsNullOrWhiteSpace(request.Status)
                    ? "Status belirtilmedigi icin once 0, sonra 1 denendi."
                    : $"AXATA status {request.Status.Trim()} ile arandi.",
                "CanImport=true ise bekleyen Mikro sevk fisi AXATA kabul miktarlariyla mal kabul edilebilir."
            ]);
    }

    public async Task<AxataOutboundDeliveryImportExecuteDto> ExecuteG02DocumentAsync(
        AxataOutboundDeliveryDocumentImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var analysis = await GetG02DocumentAnalysisAsync(
            request.DocumentSerie,
            request.DocumentOrderNo,
            request.Status,
            cancellationToken);
        var results = new List<AxataOutboundDeliveryImportResultDto>();
        var failures = new List<AxataOutboundDeliveryImportFailureDto>();
        var skippedDocumentCount = 0;

        try
        {
            var result = await ExecuteG02AnalysisAsync(
                analysis,
                request.Acknowledge,
                requestedByUserId,
                cancellationToken);

            if (result is not null)
            {
                results.Add(result);
                LogG02Success(analysis, result);
            }
            else
            {
                var warning = analysis.ImportDto.Warning ?? "G02 delivery can not be imported safely.";
                skippedDocumentCount++;
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    warning));
                LogG02Skipped(analysis, warning);
            }
        }
        catch (Exception exception)
        {
            LogG02Failure(analysis, exception);
            failures.Add(new AxataOutboundDeliveryImportFailureDto(
                analysis.Document.AxataSequenceNo,
                analysis.Document.AxataDeliveryNo,
                exception.Message));
        }

        return new AxataOutboundDeliveryImportExecuteDto(
            G02MovementType,
            analysis.Document.Status,
            DateTime.UtcNow,
            1,
            results.Count(result => result.CreatedMovementLineCount > 0 || result.Acknowledged),
            failures.Count,
            skippedDocumentCount,
            results.Sum(result => result.CreatedMovementLineCount),
            results.Sum(result => result.CreatedMovementQuantity),
            results,
            failures,
            [
                $"Belge bazli G02 rescue: {FormatAxataDocumentNo(request.DocumentSerie, request.DocumentOrderNo)}.",
                "Mikro'ya yazim sadece AXATA kabul satirlari Mikro siparis ve bekleyen sevk fisiyle guvenli eslesirse yapilir.",
                $"Talep eden kullanici: {requestedByUserId}"
            ]);
    }

    private int[] ResolveWarehouseOrderSourceWarehouseNos(int? requestedWarehouseNo)
    {
        var configuredWarehouseNos = options.CurrentValue.WarehouseOrderAutomation.WarehouseNos
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .OrderBy(warehouseNo => warehouseNo)
            .ToArray();

        if (configuredWarehouseNos.Length == 0)
        {
            configuredWarehouseNos = [DefaultWarehouseOrderSourceWarehouseNo];
        }

        if (requestedWarehouseNo is > 0)
        {
            return configuredWarehouseNos.Contains(requestedWarehouseNo.Value)
                ? [requestedWarehouseNo.Value]
                : Array.Empty<int>();
        }

        return configuredWarehouseNos;
    }

    private async Task<OrderWorkflowAuditResult> GetOrderWorkflowAuditAsync(
        DateTime startDate,
        DateTime endDate,
        IReadOnlyCollection<int> sourceWarehouseNos,
        string? documentSerie,
        int? documentOrderNo,
        int take,
        CancellationToken cancellationToken)
    {
        var sourceWarehouseNoArray = sourceWarehouseNos
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .ToArray();
        if (sourceWarehouseNoArray.Length == 0)
        {
            return OrderWorkflowAuditResult.Empty;
        }

        var endDateExclusive = endDate.Date.AddDays(1);
        var normalizedDocumentSerie = NormalizeQueryValue(documentSerie);
        var mikroQuery = mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_iptal != true &&
                order.ssip_tarih.HasValue &&
                order.ssip_tarih.Value >= startDate.Date &&
                order.ssip_tarih.Value < endDateExclusive &&
                order.ssip_evrakno_seri != null &&
                order.ssip_evrakno_sira.HasValue &&
                sourceWarehouseNoArray.Contains(order.ssip_cikdepo ?? 0));

        if (!string.IsNullOrWhiteSpace(normalizedDocumentSerie))
        {
            mikroQuery = mikroQuery.Where(order => order.ssip_evrakno_seri == normalizedDocumentSerie);
        }

        if (documentOrderNo.HasValue)
        {
            mikroQuery = mikroQuery.Where(order => order.ssip_evrakno_sira == documentOrderNo.Value);
        }

        var mikroRows = await mikroQuery
            .Select(order => new OrderWorkflowMikroRow(
                order.ssip_evrakno_seri ?? string.Empty,
                order.ssip_evrakno_sira ?? 0,
                order.ssip_tarih ?? DateTime.MinValue,
                order.ssip_cikdepo ?? 0,
                order.ssip_girdepo ?? 0,
                order.ssip_Guid,
                order.ssip_stok_kod ?? string.Empty,
                order.ssip_miktar ?? 0d,
                order.ssip_teslim_miktar ?? 0d,
                order.ssip_special1 ?? string.Empty))
            .ToListAsync(cancellationToken);

        if (mikroRows.Count == 0)
        {
            return OrderWorkflowAuditResult.Empty;
        }

        var mikroDocuments = mikroRows
            .GroupBy(row => new MikroDocumentKey(row.DocumentSerie, row.DocumentOrderNo))
            .Select(group => new OrderWorkflowMikroDocument(
                group.Key,
                group.Min(row => row.DocumentDate).Date,
                group.First().SourceWarehouseNo,
                group.First().TargetWarehouseNo,
                group.Count(),
                group.Sum(row => row.Quantity),
                group.Sum(row => row.DeliveredQuantity),
                group.Count(row => IsAxataSentFlag(row.Special1)),
                group.ToArray()))
            .OrderBy(document => document.DocumentDate)
            .ThenBy(document => document.Key.DocumentSerie)
            .ThenBy(document => document.Key.DocumentOrderNo)
            .ToArray();
        var documentNos = mikroDocuments
            .Select(document => FormatAxataDocumentNo(
                document.Key.DocumentSerie,
                document.Key.DocumentOrderNo))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var orderLineGuids = mikroRows
            .Select(row => row.OrderLineGuid)
            .Distinct()
            .ToArray();
        var movementLinkCounts = await GetWarehouseOrderMovementLinkCountsAsync(
            orderLineGuids,
            cancellationToken);
        var linkedMovementQuantities = await GetWarehouseOrderLinkedMovementQuantitiesAsync(
            orderLineGuids,
            cancellationToken);
        var existingMikroShipments = await GetExistingC01ShipmentSummariesAsync(
            mikroDocuments,
            cancellationToken);

        Dictionary<string, OrderWorkflowAxataOrder> axataOrders;
        Dictionary<string, IReadOnlyCollection<OrderWorkflowShipment>> shipmentsByDocument;
        if (axataDbContext is null)
        {
            axataOrders = new Dictionary<string, OrderWorkflowAxataOrder>(StringComparer.OrdinalIgnoreCase);
            shipmentsByDocument =
                new Dictionary<string, IReadOnlyCollection<OrderWorkflowShipment>>(StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            axataOrders = await GetAxataOrdersForWorkflowAsync(documentNos, cancellationToken);
            shipmentsByDocument = await GetAxataShipmentsForWorkflowAsync(documentNos, cancellationToken);
        }

        var documents = mikroDocuments
            .Select(mikroDocument =>
            {
                var documentNo = FormatAxataDocumentNo(
                    mikroDocument.Key.DocumentSerie,
                    mikroDocument.Key.DocumentOrderNo);
                var axataOrderExists = axataDbContext is null
                    ? (bool?)null
                    : axataOrders.ContainsKey(documentNo);
                var axataOrder = axataOrders.GetValueOrDefault(documentNo);
                var shipments = shipmentsByDocument.GetValueOrDefault(documentNo)
                    ?? Array.Empty<OrderWorkflowShipment>();
                var activeShipments = shipments
                    .Where(shipment => !shipment.IsCancelled && shipment.Quantity > QuantityTolerance)
                    .ToArray();
                var existingMikroShipment = existingMikroShipments.GetValueOrDefault(documentNo);
                var existingMikroShipmentQuantity = existingMikroShipment?.Quantity ?? 0d;
                var shipmentQuantity = activeShipments.Sum(shipment => shipment.Quantity);
                var linkedLineCount = mikroDocument.Rows.Sum(row =>
                    movementLinkCounts.GetValueOrDefault(row.OrderLineGuid));
                var linkedMovementQuantity = mikroDocument.Rows.Sum(row =>
                    linkedMovementQuantities.GetValueOrDefault(row.OrderLineGuid));
                var linkedDeliveredQuantity = mikroDocument.Rows
                    .Where(row => movementLinkCounts.GetValueOrDefault(row.OrderLineGuid) > 0)
                    .Sum(row => row.DeliveredQuantity);
                var linkedQuantity = linkedMovementQuantity > QuantityTolerance
                    ? linkedMovementQuantity
                    : linkedDeliveredQuantity;
                var dispatchFlagState = mikroDocument.SentFlagLineCount == mikroDocument.LineCount
                    ? "Sent"
                    : mikroDocument.SentFlagLineCount > 0
                        ? "PartiallySent"
                        : "NotSent";
                var axataOrderState = ResolveAxataOrderState(
                    axataOrderExists,
                    mikroDocument.Quantity,
                    axataOrder?.Quantity ?? 0d);
                var shipmentState = ResolveOrderShipmentState(
                    axataOrderExists,
                    mikroDocument.Quantity,
                    shipmentQuantity,
                    shipments.Count(shipment => shipment.IsCancelled));
                var mikroTransferState = ResolveMikroTransferState(
                    shipmentQuantity,
                    linkedQuantity,
                    existingMikroShipmentQuantity,
                    mikroDocument.DeliveredQuantity);
                var pendingShipmentCount = activeShipments.Count(shipment =>
                    IsPendingStatus(shipment.Status));
                var synchronizationState = ResolveOrderSynchronizationState(
                    axataOrderState,
                    shipmentState,
                    mikroTransferState,
                    pendingShipmentCount);
                var action = BuildOrderRecommendedAction(
                    mikroDocument.Key,
                    axataOrderState,
                    shipmentState,
                    mikroTransferState,
                    pendingShipmentCount,
                    shipmentQuantity,
                    linkedQuantity,
                    existingMikroShipmentQuantity,
                    mikroDocument.DeliveredQuantity);

                return new AxataOrderLifecycleDto(
                    mikroDocument.Key.DocumentSerie,
                    mikroDocument.Key.DocumentOrderNo,
                    documentNo,
                    mikroDocument.DocumentDate,
                    mikroDocument.SourceWarehouseNo,
                    mikroDocument.TargetWarehouseNo,
                    mikroDocument.LineCount,
                    mikroDocument.Quantity,
                    mikroDocument.DeliveredQuantity,
                    mikroDocument.SentFlagLineCount,
                    dispatchFlagState,
                    axataOrderExists,
                    axataOrder?.LineCount ?? 0,
                    axataOrder?.Quantity ?? 0d,
                    axataOrderState,
                    activeShipments.Length,
                    pendingShipmentCount,
                    activeShipments.Count(shipment => IsCompletedStatus(shipment.Status)),
                    shipments.Count(shipment => shipment.IsCancelled),
                    activeShipments.Sum(shipment => shipment.LineCount),
                    shipmentQuantity,
                    shipmentState,
                    linkedLineCount,
                    linkedQuantity,
                    existingMikroShipment?.LineCount ?? 0,
                    existingMikroShipmentQuantity,
                    existingMikroShipment?.DocumentNo,
                    mikroTransferState,
                    synchronizationState,
                    action,
                    shipments
                        .OrderBy(shipment => shipment.ShipmentDate)
                        .ThenBy(shipment => shipment.AxataSequenceNo)
                        .Select(shipment => new AxataOrderShipmentReferenceDto(
                            shipment.AxataSequenceNo,
                            shipment.AxataDeliveryNo,
                            shipment.Status,
                            shipment.ShipmentDate,
                            shipment.LineCount,
                            shipment.Quantity,
                            shipment.IsCancelled,
                            NormalizeNullableValue(shipment.CancellationCode)))
                        .ToArray());
            })
            .ToArray();

        var summary = new AxataOrderWorkflowSummaryDto(
            documents.Length,
            documents.Count(document => document.AxataOrderExists == true),
            documents.Count(document => document.AxataOrderExists == false),
            documents.Count(document => !document.AxataOrderExists.HasValue),
            documents.Count(document => document.AxataOrderState == "QuantityMismatch"),
            documents.Sum(document => document.Shipments.Count),
            documents.Count(document => document.ShipmentState == "WaitingForAxataShipment"),
            documents.Count(document => document.ShipmentState == "PartiallyShipped"),
            documents.Count(document => document.ShipmentState == "FullyShipped"),
            documents.Count(document => document.ShipmentState == "OverShipped"),
            documents.Count(document => document.MikroLinkedShipmentLineCount > 0),
            documents.Count(document => document.MikroTransferState == "WaitingForMikroTransfer"),
            documents.Count(document => document.MikroTransferState == "PartiallyLinked"),
            documents.Count(document => document.MikroTransferState == "FullyLinked"),
            documents.Count(document => document.SynchronizationState == "FullySynchronized"),
            documents.Count(document => document.RecommendedAction.RequiresManualAction));

        return new OrderWorkflowAuditResult(
            summary,
            documents
                .OrderByDescending(document => document.RecommendedAction.RequiresManualAction)
                .ThenBy(document => document.DocumentDate)
                .ThenBy(document => document.DocumentSerie)
                .ThenBy(document => document.DocumentOrderNo)
                .Take(take)
                .ToArray(),
            documents);
    }

    private async Task<Dictionary<Guid, double>> GetWarehouseOrderLinkedMovementQuantitiesAsync(
        IReadOnlyCollection<Guid> orderLineGuids,
        CancellationToken cancellationToken)
    {
        var distinctOrderLineGuids = orderLineGuids
            .Where(guid => guid != Guid.Empty)
            .Distinct()
            .ToArray();
        if (distinctOrderLineGuids.Length == 0)
        {
            return new Dictionary<Guid, double>();
        }

        var rows = await (
                from movementExtra in mikroWriteDbContext.STOK_HAREKETLERI_EKs.AsNoTracking()
                join movement in mikroWriteDbContext.STOK_HAREKETLERIs.AsNoTracking()
                    on movementExtra.sthek_related_uid equals movement.sth_Guid
                where movementExtra.sth_subesip_uid.HasValue &&
                      distinctOrderLineGuids.Contains(movementExtra.sth_subesip_uid.Value) &&
                      movement.sth_iptal != true
                select new
                {
                    OrderLineGuid = movementExtra.sth_subesip_uid!.Value,
                    Quantity = movement.sth_miktar ?? 0d
                })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.OrderLineGuid)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Quantity));
    }

    private async Task<Dictionary<string, OrderWorkflowExistingMikroShipment>> GetExistingC01ShipmentSummariesAsync(
        IReadOnlyCollection<OrderWorkflowMikroDocument> documents,
        CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return new Dictionary<string, OrderWorkflowExistingMikroShipment>(StringComparer.OrdinalIgnoreCase);
        }

        var documentByNo = documents
            .GroupBy(document => FormatAxataDocumentNo(
                document.Key.DocumentSerie,
                document.Key.DocumentOrderNo), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.OrdinalIgnoreCase);
        var sourceWarehouseNos = documents
            .Select(document => document.SourceWarehouseNo)
            .Distinct()
            .ToArray();
        var targetWarehouseNos = documents
            .Select(document => document.TargetWarehouseNo)
            .Distinct()
            .ToArray();
        var stockCodes = documents
            .SelectMany(document => document.Rows)
            .Select(row => NormalizeCode(row.StockCode))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (stockCodes.Length == 0)
        {
            return new Dictionary<string, OrderWorkflowExistingMikroShipment>(StringComparer.OrdinalIgnoreCase);
        }

        var minMovementDate = documents.Min(document => document.DocumentDate).Date.AddDays(-1);
        var maxMovementDateExclusive = documents
            .Max(document => document.DocumentDate)
            .Date
            .AddDays(ExistingShipmentLookupLookAheadDays + 1);

        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_tarih.HasValue &&
                movement.sth_tarih.Value >= minMovementDate &&
                movement.sth_tarih.Value < maxMovementDateExclusive &&
                movement.sth_iptal != true &&
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == InterWarehouseShipmentMovementType &&
                movement.sth_cins == InterWarehouseShipmentMovementGenre &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_stok_kod != null &&
                stockCodes.Contains(movement.sth_stok_kod) &&
                movement.sth_cikis_depo_no.HasValue &&
                sourceWarehouseNos.Contains(movement.sth_cikis_depo_no.Value) &&
                ((movement.sth_nakliyedurumu == DeliveredToTargetWarehouseState &&
                  movement.sth_giris_depo_no.HasValue &&
                  targetWarehouseNos.Contains(movement.sth_giris_depo_no.Value)) ||
                 (movement.sth_nakliyedurumu != DeliveredToTargetWarehouseState &&
                  movement.sth_nakliyedeposu.HasValue &&
                  targetWarehouseNos.Contains(movement.sth_nakliyedeposu.Value))))
            .Select(movement => new ExistingC01ShipmentCandidateRow(
                movement.sth_evrakno_seri,
                movement.sth_evrakno_sira,
                movement.sth_belge_no,
                movement.sth_tarih,
                movement.sth_aciklama,
                movement.sth_cikis_depo_no ?? 0,
                movement.sth_nakliyedurumu == DeliveredToTargetWarehouseState
                    ? movement.sth_giris_depo_no ?? 0
                    : movement.sth_nakliyedeposu ?? 0,
                movement.sth_stok_kod,
                movement.sth_miktar ?? 0d
            ))
            .ToListAsync(cancellationToken);
        var candidateDocuments = rows
            .GroupBy(row => new
            {
                row.MovementDocumentSerie,
                row.MovementDocumentOrderNo,
                row.MovementDocumentNo,
                MovementDate = row.MovementDate?.Date,
                row.Description,
                row.SourceWarehouseNo,
                row.TargetWarehouseNo
            })
            .Select(group => new ExistingC01ShipmentCandidateDocument(
                group.Key.MovementDocumentSerie,
                group.Key.MovementDocumentOrderNo,
                group.Key.MovementDocumentNo,
                group.Key.MovementDate,
                group.Key.Description,
                group.Key.SourceWarehouseNo,
                group.Key.TargetWarehouseNo,
                group.Count(),
                group.Sum(row => row.Quantity),
                group
                    .Select(row => new ExistingC01ShipmentCandidateLine(
                        NormalizeCode(row.StockCode),
                        row.Quantity))
                    .ToArray()))
            .ToArray();
        var result = new Dictionary<string, OrderWorkflowExistingMikroShipment>(StringComparer.OrdinalIgnoreCase);

        foreach (var (documentNo, document) in documentByNo)
        {
            var scopedCandidates = candidateDocuments
                .Where(candidate =>
                    candidate.SourceWarehouseNo == document.SourceWarehouseNo &&
                    candidate.TargetWarehouseNo == document.TargetWarehouseNo &&
                    CandidateDateMatches(document, candidate))
                .ToArray();
            var exactDescriptionCandidates = scopedCandidates
                .Where(candidate => TextEquals(candidate.Description, documentNo))
                .ToArray();
            var matchingCandidates = exactDescriptionCandidates.Length > 0
                ? exactDescriptionCandidates
                : scopedCandidates
                    .Where(candidate => ShipmentFingerprintMatches(document, candidate))
                    .ToArray();

            if (matchingCandidates.Length > 0)
            {
                result[documentNo] = BuildExistingMikroShipmentSummary(matchingCandidates);
            }
        }

        return result;
    }

    private async Task<Dictionary<string, OrderWorkflowAxataOrder>> GetAxataOrdersForWorkflowAsync(
        IReadOnlyCollection<string> documentNos,
        CancellationToken cancellationToken)
    {
        if (axataDbContext is null || documentNos.Count == 0)
        {
            return new Dictionary<string, OrderWorkflowAxataOrder>(StringComparer.OrdinalIgnoreCase);
        }

        var normalizedDocumentNos = documentNos
            .Select(documentNo => documentNo.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var headers = await axataDbContext.ENT000s
            .AsNoTracking()
            .Where(header =>
                header.S00TESN != null &&
                normalizedDocumentNos.Contains(header.S00TESN) &&
                ((header.S00HTP1 != null && header.S00HTP1 == C01MovementType) ||
                 (header.S00HTP2 != null && header.S00HTP2 == C01MovementType)))
            .Select(header => header.S00TESN ?? string.Empty)
            .ToListAsync(cancellationToken);
        var lines = await axataDbContext.ENT001s
            .AsNoTracking()
            .Where(line =>
                line.S01TESL != null &&
                normalizedDocumentNos.Contains(line.S01TESL))
            .Select(line => new
            {
                DocumentNo = line.S01TESL ?? string.Empty,
                Quantity = line.S01MIKT
            })
            .ToListAsync(cancellationToken);
        var lineGroups = lines
            .GroupBy(line => line.DocumentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => new OrderWorkflowAxataOrder(
                    group.Count(),
                    group.Sum(line => line.Quantity.HasValue ? (double)line.Quantity.Value : 0d)),
                StringComparer.OrdinalIgnoreCase);

        return headers
            .Select(documentNo => documentNo.Trim())
            .Where(documentNo => !string.IsNullOrWhiteSpace(documentNo))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                documentNo => documentNo,
                documentNo => lineGroups.GetValueOrDefault(documentNo)
                              ?? new OrderWorkflowAxataOrder(0, 0d),
                StringComparer.OrdinalIgnoreCase);
    }

    private async Task<Dictionary<string, IReadOnlyCollection<OrderWorkflowShipment>>> GetAxataShipmentsForWorkflowAsync(
        IReadOnlyCollection<string> documentNos,
        CancellationToken cancellationToken)
    {
        if (axataDbContext is null || documentNos.Count == 0)
        {
            return new Dictionary<string, IReadOnlyCollection<OrderWorkflowShipment>>(
                StringComparer.OrdinalIgnoreCase);
        }

        var normalizedDocumentNos = documentNos
            .Select(documentNo => documentNo.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var headers = await axataDbContext.ENT006s
            .AsNoTracking()
            .Where(header =>
                header.S06SKOD == CompanyCode &&
                header.S06TESL != null &&
                normalizedDocumentNos.Contains(header.S06TESL) &&
                header.S06OHTP != null &&
                header.S06OHTP == C01MovementType &&
                header.S06STAT.HasValue &&
                (header.S06STAT.Value == 0m || header.S06STAT.Value == 1m))
            .Select(header => new AxataAuditOutboundDeliveryHeaderRow(
                header.S06SIRA,
                header.S06TESL ?? string.Empty,
                header.S06OHTP ?? C01MovementType,
                header.S06STAT,
                header.S06STTU,
                header.S06IPTKOD,
                header.S06FIRM,
                header.S06TFIR,
                header.S06ITAR))
            .ToListAsync(cancellationToken);
        var deliveryNos = headers
            .Select(header => header.AxataDeliveryNo.Trim())
            .Where(deliveryNo => !string.IsNullOrWhiteSpace(deliveryNo))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var lines = deliveryNos.Length == 0
            ? []
            : await axataDbContext.ENT007s
                .AsNoTracking()
                .Where(line =>
                    line.S07SIRK == CompanyCode &&
                    line.S07TESL != null &&
                    deliveryNos.Contains(line.S07TESL))
                .Select(line => new AxataAuditOutboundDeliveryLineRow(
                    line.S07TESL ?? string.Empty,
                    line.S07KALN,
                    line.S07SKOD,
                    line.S07MIKT))
                .ToListAsync(cancellationToken);
        var lineGroups = lines
            .GroupBy(line => line.AxataDeliveryNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => new
                {
                    LineCount = group.Count(),
                    Quantity = group.Sum(line => line.Quantity.HasValue ? (double)line.Quantity.Value : 0d)
                },
                StringComparer.OrdinalIgnoreCase);

        return headers
            .Select(header =>
            {
                var documentNo = header.AxataDeliveryNo.Trim();
                var lineGroup = lineGroups.GetValueOrDefault(documentNo);
                var quantity = lineGroup?.Quantity ?? 0d;
                var cancellationCode = NormalizeQueryValue(header.CancellationCode);
                var isCancelled = !string.IsNullOrWhiteSpace(cancellationCode) ||
                                  (string.Equals(
                                       NormalizeQueryValue(header.ShipmentState),
                                       "3",
                                       StringComparison.OrdinalIgnoreCase) &&
                                   quantity <= QuantityTolerance);

                return new OrderWorkflowShipment(
                    documentNo,
                    header.AxataSequenceNo,
                    documentNo,
                    FirstNonEmpty(FormatDecimal(header.Status), PendingStatus),
                    ParseDate(FormatDecimal(header.AxataDateKey)),
                    lineGroup?.LineCount ?? 0,
                    quantity,
                    isCancelled,
                    cancellationCode);
            })
            .GroupBy(shipment => shipment.DocumentNo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray() as IReadOnlyCollection<OrderWorkflowShipment>,
                StringComparer.OrdinalIgnoreCase);
    }

    private static string ResolveAxataOrderState(
        bool? axataOrderExists,
        double mikroOrderQuantity,
        double axataOrderQuantity)
    {
        if (!axataOrderExists.HasValue)
        {
            return "Unknown";
        }

        if (!axataOrderExists.Value)
        {
            return "NotFound";
        }

        return HasQuantityDifference(mikroOrderQuantity, axataOrderQuantity)
            ? "QuantityMismatch"
            : "Confirmed";
    }

    private static string ResolveOrderShipmentState(
        bool? axataOrderExists,
        double orderQuantity,
        double shipmentQuantity,
        int cancelledShipmentCount)
    {
        if (!axataOrderExists.HasValue)
        {
            return "Unknown";
        }

        if (!axataOrderExists.Value)
        {
            return shipmentQuantity > QuantityTolerance
                ? "ShipmentExistsWithoutAxataOrder"
                : "WaitingForAxataOrder";
        }

        if (shipmentQuantity <= QuantityTolerance)
        {
            return cancelledShipmentCount > 0
                ? "CancelledInAxata"
                : "WaitingForAxataShipment";
        }

        if (shipmentQuantity + QuantityTolerance < orderQuantity)
        {
            return "PartiallyShipped";
        }

        return shipmentQuantity > orderQuantity + QuantityTolerance
            ? "OverShipped"
            : "FullyShipped";
    }

    private static string ResolveMikroTransferState(
        double shipmentQuantity,
        double linkedQuantity,
        double existingMikroShipmentQuantity,
        double deliveredQuantity)
    {
        if (shipmentQuantity <= QuantityTolerance)
        {
            return "NotApplicable";
        }

        if (linkedQuantity <= QuantityTolerance)
        {
            if (existingMikroShipmentQuantity > QuantityTolerance)
            {
                return "ExistingMikroShipmentMissingLink";
            }

            return deliveredQuantity > QuantityTolerance
                ? "MikroOrderMarkedDeliveredMissingLink"
                : "WaitingForMikroTransfer";
        }

        if (linkedQuantity + QuantityTolerance < shipmentQuantity)
        {
            return "PartiallyLinked";
        }

        return linkedQuantity > shipmentQuantity + QuantityTolerance
            ? "QuantityMismatch"
            : "FullyLinked";
    }

    private static string ResolveOrderSynchronizationState(
        string axataOrderState,
        string shipmentState,
        string mikroTransferState,
        int pendingShipmentCount)
    {
        if (axataOrderState == "Unknown")
        {
            return "UnableToVerify";
        }

        if (axataOrderState == "NotFound")
        {
            return shipmentState == "ShipmentExistsWithoutAxataOrder"
                ? "InconsistentAxataData"
                : "WaitingForAxataTransfer";
        }

        if (axataOrderState == "QuantityMismatch" ||
            shipmentState == "OverShipped" ||
            mikroTransferState == "QuantityMismatch")
        {
            return "QuantityMismatch";
        }

        if (shipmentState == "CancelledInAxata")
        {
            return "CancelledInAxata";
        }

        if (shipmentState == "WaitingForAxataShipment")
        {
            return "WaitingForAxataShipment";
        }

        if (mikroTransferState == "ExistingMikroShipmentMissingLink")
        {
            return "MikroShipmentLinkMissing";
        }

        if (mikroTransferState == "MikroOrderMarkedDeliveredMissingLink")
        {
            return "MikroOrderDeliveredMissingLink";
        }

        if (mikroTransferState == "WaitingForMikroTransfer")
        {
            return "WaitingForMikroTransfer";
        }

        if (mikroTransferState == "PartiallyLinked")
        {
            return "ManualReviewRequired";
        }

        if (pendingShipmentCount > 0 && mikroTransferState == "FullyLinked")
        {
            return "WaitingForAxataAck";
        }

        if (shipmentState == "PartiallyShipped" && mikroTransferState == "FullyLinked")
        {
            return "WaitingForRemainingAxataShipment";
        }

        return shipmentState == "FullyShipped" && mikroTransferState == "FullyLinked"
            ? "FullySynchronized"
            : "ReviewRequired";
    }

    private static AxataOrderRecommendedActionDto BuildOrderRecommendedAction(
        MikroDocumentKey documentKey,
        string axataOrderState,
        string shipmentState,
        string mikroTransferState,
        int pendingShipmentCount,
        double shipmentQuantity,
        double linkedQuantity,
        double existingMikroShipmentQuantity,
        double deliveredQuantity)
    {
        var documentPath =
            $"/api/integrations/axata-sync/live/axata/outbound-deliveries/c01/documents/{Uri.EscapeDataString(documentKey.DocumentSerie)}/{documentKey.DocumentOrderNo}";

        if (axataOrderState == "Unknown")
        {
            return new AxataOrderRecommendedActionDto(
                "VERIFY_AXATA_CONNECTION",
                "AXATA siparis kaydini dogrula",
                "Warning",
                true,
                false,
                "/api/integrations/axata-sync/health",
                null,
                "AXATA SQL baglantisi olmadigi icin siparisin AXATA'ya gercekten dustugu dogrulanamadi.");
        }

        if (axataOrderState == "NotFound")
        {
            if (shipmentQuantity > QuantityTolerance)
            {
                return new AxataOrderRecommendedActionDto(
                    "REVIEW_SHIPMENT_WITHOUT_AXATA_ORDER",
                    "AXATA kayit tutarsizligini incele",
                    "Critical",
                    true,
                    false,
                    documentPath + "/preview",
                    null,
                    "AXATA siparis basligi bulunamadi ancak bu evrak numarasina ait SEV var; siparisi yeniden gondermek duplicate riski tasir.");
            }

            return new AxataOrderRecommendedActionDto(
                "RESEND_ORDER_TO_AXATA",
                "Siparisi AXATA'ya yeniden gonder",
                "Critical",
                true,
                true,
                "/api/integrations/axata-sync/manual/tasks/issued-warehouse-order-sync/documents/preview",
                "/api/integrations/axata-sync/manual/tasks/issued-warehouse-order-sync/documents/dispatch",
                "Siparis Mikro'da var ancak AXATA ENT000/ENT001 kaydi bulunamadi.");
        }

        if (axataOrderState == "QuantityMismatch" ||
            shipmentState == "OverShipped" ||
            mikroTransferState == "QuantityMismatch")
        {
            return new AxataOrderRecommendedActionDto(
                "REVIEW_QUANTITY_MISMATCH",
                "Miktar farkini manuel incele",
                "Critical",
                true,
                false,
                documentPath + "/preview",
                null,
                "Mikro siparis, AXATA siparis/sevk veya Mikro bagli sevk miktarlari birbiriyle uyusmuyor.");
        }

        if (shipmentState == "CancelledInAxata")
        {
            return new AxataOrderRecommendedActionDto(
                "NO_ACTION_CANCELLED",
                "Islem yapma",
                "Info",
                false,
                false,
                null,
                null,
                "AXATA sevki iptal veya sifir miktarli; Mikro sevk fisi beklenmez.");
        }

        if (shipmentState == "WaitingForAxataShipment")
        {
            return new AxataOrderRecommendedActionDto(
                "WAIT_FOR_AXATA_SHIPMENT",
                "AXATA sevkini bekle",
                "Info",
                false,
                false,
                null,
                null,
                "Siparis AXATA'da mevcut ancak henuz pozitif miktarli SEV olusmamis.");
        }

        if (mikroTransferState == "ExistingMikroShipmentMissingLink")
        {
            return new AxataOrderRecommendedActionDto(
                "REVIEW_EXISTING_MIKRO_SHIPMENT_LINK",
                "Mikro sevki var, siparis linkini incele",
                "Critical",
                true,
                false,
                documentPath + "/preview?status=1",
                null,
                $"Mikro'da {existingMikroShipmentQuantity:0.###} miktar sevk fisi bulundu ama siparis satiri linki yok. Tekrar import duplicate sevk olusturabilir; mevcut evrak linki onarilmali veya manuel dogrulanmalidir.");
        }

        if (mikroTransferState == "MikroOrderMarkedDeliveredMissingLink")
        {
            return new AxataOrderRecommendedActionDto(
                "REVIEW_DELIVERED_ORDER_MISSING_LINK",
                "Siparis teslim kapanmis, sevk linkini incele",
                "Critical",
                true,
                false,
                documentPath + "/preview?status=1",
                null,
                $"Mikro siparis teslim miktari {deliveredQuantity:0.###}, AXATA sevk miktari {shipmentQuantity:0.###}; ancak siparise bagli sevk linki yok. Kalan miktar olmadigi icin tekrar import fazla sevk olusturur.");
        }

        if (mikroTransferState == "WaitingForMikroTransfer")
        {
            var pending = pendingShipmentCount > 0;
            return new AxataOrderRecommendedActionDto(
                pending ? "IMPORT_PENDING_C01" : "RESCUE_COMPLETED_C01",
                pending ? "Bekleyen AXATA SEV'ini Mikro'ya isle" : "Tamamlanmis AXATA SEV'inin eksik Mikro linkini isle",
                "Critical",
                true,
                true,
                documentPath + $"/preview?status={(pending ? "0" : "1")}",
                documentPath + "/import",
                $"AXATA'da {shipmentQuantity:0.###} miktar SEV var, Mikro siparisine bagli sevk bulunamadi.");
        }

        if (mikroTransferState == "PartiallyLinked")
        {
            return new AxataOrderRecommendedActionDto(
                "REVIEW_PARTIAL_MIKRO_LINK",
                "Eksik Mikro baglantisini incele",
                "Warning",
                true,
                false,
                documentPath + "/preview",
                null,
                $"AXATA sevk miktari {shipmentQuantity:0.###}, Mikro'ya bagli miktar {linkedQuantity:0.###}.");
        }

        if (pendingShipmentCount > 0 && mikroTransferState == "FullyLinked")
        {
            return new AxataOrderRecommendedActionDto(
                "ACK_AXATA_ONLY",
                "Yalnizca AXATA durumunu onayla",
                "Warning",
                true,
                true,
                documentPath + "/preview?status=0",
                documentPath + "/import",
                "Mikro sevk baglantisi tamam ancak AXATA SEV hala Status=0; duplicate fis olusturmadan ACK gerekir.");
        }

        if (shipmentState == "PartiallyShipped")
        {
            return new AxataOrderRecommendedActionDto(
                "WAIT_FOR_REMAINING_SHIPMENT",
                "Kalan AXATA sevkini bekle",
                "Info",
                false,
                false,
                null,
                null,
                "Olusan AXATA sevkleri Mikro'ya tam baglanmis, siparisin kalan miktari henuz sevk edilmemis.");
        }

        return new AxataOrderRecommendedActionDto(
            "NO_ACTION_FULLY_SYNCHRONIZED",
            "Islem gerekmiyor",
            "Success",
            false,
            false,
            null,
            null,
            "Siparis AXATA'da mevcut, sevk tamam ve Mikro siparis baglantisi miktar olarak uyumlu.");
    }

    private async Task<WarehouseOrderAuditResult> GetWarehouseOrderAuditAsync(
        DateTime startDate,
        DateTime endDate,
        IReadOnlyCollection<int> sourceWarehouseNos,
        string? documentSerie,
        int? documentOrderNo,
        int take,
        CancellationToken cancellationToken)
    {
        var endDateExclusive = endDate.Date.AddDays(1);
        var normalizedDocumentSerie = NormalizeQueryValue(documentSerie);
        var sourceWarehouseNoArray = sourceWarehouseNos
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .ToArray();

        if (sourceWarehouseNoArray.Length == 0)
        {
            return new WarehouseOrderAuditResult(
                0,
                0,
                0,
                0,
                0,
                0,
                0d,
                Array.Empty<AxataSentWarehouseOrderMissingShipmentDto>(),
                0,
                0,
                0d,
                Array.Empty<AxataSentWarehouseOrderMissingShipmentDto>(),
                Array.Empty<AxataUnsyncedWarehouseOrderDto>());
        }

        var query = mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .AsNoTracking()
            .Where(order =>
                order.ssip_iptal != true &&
                order.ssip_tarih.HasValue &&
                order.ssip_tarih.Value >= startDate.Date &&
                order.ssip_tarih.Value < endDateExclusive &&
                order.ssip_evrakno_seri != null &&
                order.ssip_evrakno_sira.HasValue &&
                sourceWarehouseNoArray.Contains(order.ssip_cikdepo ?? 0));

        if (!string.IsNullOrWhiteSpace(normalizedDocumentSerie))
        {
            query = query.Where(order => order.ssip_evrakno_seri == normalizedDocumentSerie);
        }

        if (documentOrderNo.HasValue)
        {
            query = query.Where(order => order.ssip_evrakno_sira == documentOrderNo.Value);
        }

        var rows = await query
            .Select(order => new WarehouseOrderAuditRow(
                order.ssip_evrakno_seri ?? string.Empty,
                order.ssip_evrakno_sira ?? 0,
                order.ssip_tarih ?? DateTime.MinValue,
                order.ssip_girdepo ?? 0,
                order.ssip_cikdepo ?? 0,
                order.ssip_satirno ?? 0,
                order.ssip_Guid,
                order.ssip_miktar ?? 0d,
                order.ssip_teslim_miktar ?? 0d,
                order.ssip_special1 ?? string.Empty,
                order.ssip_lastup_date))
            .ToListAsync(cancellationToken);

        var movementLinkCounts = await GetWarehouseOrderMovementLinkCountsAsync(
            rows.Select(row => row.OrderLineGuid).Distinct().ToArray(),
            cancellationToken);

        var documents = rows
            .GroupBy(row => new
            {
                row.DocumentSerie,
                row.DocumentOrderNo,
                DocumentDate = row.DocumentDate.Date,
                row.InWarehouseNo,
                row.OutWarehouseNo
            })
            .Select(group =>
            {
                var sentLines = group
                    .Where(row => IsAxataSentFlag(row.Special1))
                    .ToArray();
                var lineCount = group.Count();
                var sentLineCount = sentLines.Length;
                var state = sentLineCount == lineCount
                    ? "Sent"
                    : sentLineCount > 0
                        ? "PartiallySent"
                        : "NotSent";

                return new AxataUnsyncedWarehouseOrderDto(
                    group.Key.DocumentSerie,
                    group.Key.DocumentOrderNo,
                    group.Key.DocumentDate,
                    group.Key.InWarehouseNo,
                    group.Key.OutWarehouseNo,
                    lineCount,
                    sentLineCount,
                    lineCount - sentLineCount,
                    group.Sum(row => row.Quantity),
                    sentLines.Sum(row => row.Quantity),
                    group.Where(row => !IsAxataSentFlag(row.Special1)).Sum(row => row.Quantity),
                    state,
                    group.Max(row => row.LastUpdateDate),
                    state == "Sent"
                        ? string.Empty
                        : "Mikro ssip_special1 worker basari bayragi tum satirlarda 1 degil.");
            })
            .OrderBy(document => document.DocumentDate)
            .ThenBy(document => document.DocumentSerie)
            .ThenBy(document => document.DocumentOrderNo)
            .ToArray();

        var sentShipmentLinkDocuments = rows
            .GroupBy(row => new
            {
                row.DocumentSerie,
                row.DocumentOrderNo,
                DocumentDate = row.DocumentDate.Date,
                row.InWarehouseNo,
                row.OutWarehouseNo
            })
            .Select(group =>
            {
                var sentRows = group
                    .Where(row => IsAxataSentFlag(row.Special1))
                    .ToArray();
                var missingRows = sentRows
                    .Where(row => movementLinkCounts.GetValueOrDefault(row.OrderLineGuid) == 0)
                    .ToArray();
                var quantityDifferenceRows = sentRows
                    .Where(row => HasQuantityDifference(row.Quantity, row.DeliveredQuantity))
                    .ToArray();
                var linkedMovementLineCount = sentRows
                    .Sum(row => movementLinkCounts.GetValueOrDefault(row.OrderLineGuid));
                var hasAnyMikroShipmentLink = linkedMovementLineCount > 0;
                var sentQuantity = sentRows.Sum(row => row.Quantity);
                var deliveredQuantity = sentRows.Sum(row => row.DeliveredQuantity);
                var differenceRows = sentRows
                    .Where(row =>
                        movementLinkCounts.GetValueOrDefault(row.OrderLineGuid) == 0 ||
                        HasQuantityDifference(row.Quantity, row.DeliveredQuantity))
                    .ToArray();
                var hasMissingMovementLink = missingRows.Length > 0;
                var hasQuantityDifference = quantityDifferenceRows.Length > 0 ||
                                            HasQuantityDifference(sentQuantity, deliveredQuantity);

                return new AxataSentWarehouseOrderMissingShipmentDto(
                    group.Key.DocumentSerie,
                    group.Key.DocumentOrderNo,
                    group.Key.DocumentDate,
                    group.Key.InWarehouseNo,
                    group.Key.OutWarehouseNo,
                    group.Count(),
                    sentRows.Length,
                    missingRows.Length,
                    group.Sum(row => row.Quantity),
                    sentQuantity,
                    missingRows.Sum(row => row.Quantity),
                    deliveredQuantity,
                    linkedMovementLineCount,
                    differenceRows.Length,
                    differenceRows.Sum(row => Math.Abs(row.Quantity - row.DeliveredQuantity)),
                    BuildShipmentDifferenceReason(hasMissingMovementLink, hasQuantityDifference),
                    hasAnyMikroShipmentLink
                        ? "SentToAxataShipmentDifference"
                        : "SentToAxataMissingMikroShipment",
                    group.Max(row => row.LastUpdateDate),
                    hasAnyMikroShipmentLink
                        ? "Belgede en az bir Mikro sevk linki var; eksik link veya siparis-teslim miktar farki bulundugu icin kismi sevk/satir farki olarak incelenmelidir."
                        : "Siparis AXATA'ya gonderildi olarak isaretli, ancak belge genelinde Mikro sevk fisi linki STOK_HAREKETLERI_EK.sth_subesip_uid uzerinden bulunamadi.",
                    false,
                    null,
                    null,
                    0,
                    0d);
            })
            .Where(document => document.SentLineCount > 0 && document.DifferenceLineCount > 0)
            .OrderByDescending(document => document.LastUpdateDate ?? document.DocumentDate)
            .ThenByDescending(document => document.DocumentDate)
            .ThenBy(document => document.DocumentSerie)
            .ThenBy(document => document.DocumentOrderNo)
            .ToArray();
        var sentMissingMikroShipmentDocuments = sentShipmentLinkDocuments
            .Where(document => document.LinkedMovementLineCount == 0)
            .ToArray();
        var sentShipmentDifferenceDocuments = sentShipmentLinkDocuments
            .Where(document => document.LinkedMovementLineCount > 0)
            .ToArray();

        var unsyncedDocuments = documents
            .Where(document => document.State != "Sent")
            .Take(take)
            .ToArray();

        return new WarehouseOrderAuditResult(
            documents.Length,
            documents.Count(document => document.State == "Sent"),
            documents.Count(document => document.State == "PartiallySent"),
            documents.Count(document => document.State == "NotSent"),
            sentMissingMikroShipmentDocuments.Length,
            sentMissingMikroShipmentDocuments.Sum(document => document.MissingMovementLinkLineCount),
            sentMissingMikroShipmentDocuments.Sum(document => document.MissingMovementLinkQuantity),
            sentMissingMikroShipmentDocuments,
            sentShipmentDifferenceDocuments.Length,
            sentShipmentDifferenceDocuments.Sum(document => document.DifferenceLineCount),
            sentShipmentDifferenceDocuments.Sum(document => document.DifferenceQuantity),
            sentShipmentDifferenceDocuments,
            unsyncedDocuments);
    }

    private static string FormatWarehouseNos(IReadOnlyCollection<int> warehouseNos) =>
        warehouseNos.Count == 0
            ? "AXATA kaynak/cikis depo yok"
            : string.Join(", ", warehouseNos.OrderBy(warehouseNo => warehouseNo));

    private static IReadOnlyCollection<AxataIntegrationAuditOperationDto> BuildAuditOperations(
        AxataIntegrationAuditSummaryDto summary)
    {
        var unsentDocumentCount = summary.UnsentWarehouseOrderDocumentCount +
                                  summary.PartiallySentWarehouseOrderDocumentCount;
        var pendingOutboundDocumentCount = summary.PendingOutboundDeliveryDocumentCount;
        var cancelledOutboundDocumentCount = summary.AxataCancelledOutboundDeliveryDocumentCount;
        var missingMikroShipmentDocumentCount =
            summary.SentWarehouseOrderMissingMikroShipmentWithAxataDeliveryDocumentCount;
        var missingAxataOutboundDeliveryDocumentCount =
            summary.SentWarehouseOrderMissingAxataOutboundDeliveryDocumentCount;
        var shipmentDifferenceDocumentCount = summary.SentWarehouseOrderShipmentDifferenceDocumentCount;

        return
        [
            new AxataIntegrationAuditOperationDto(
                "warehouse-orders-not-sent-to-axata",
                "Mikro siparis AXATA gonderim kontrolu",
                unsentDocumentCount == 0 ? "Ok" : "ActionRequired",
                unsentDocumentCount == 0 ? "Success" : "Warning",
                unsentDocumentCount,
                0,
                0d,
                "/api/integrations/axata-sync/manual/tasks/issued-warehouse-order-sync/documents/candidates",
                "/api/integrations/axata-sync/manual/tasks/issued-warehouse-order-sync/documents/preview-batch",
                "/api/integrations/axata-sync/manual/tasks/issued-warehouse-order-sync/documents/dispatch-batch",
                true,
                true,
                "ssip_special1 basari bayragi eksik olan depolar arasi siparisler AXATA'ya manuel tekrar gonderilebilir."),
            new AxataIntegrationAuditOperationDto(
                "axata-pending-outbound-deliveries",
                "AXATA bekleyen sevk kuyrugu",
                pendingOutboundDocumentCount == 0 ? "Ok" : "ActionRequired",
                pendingOutboundDocumentCount == 0 ? "Success" : "Warning",
                pendingOutboundDocumentCount,
                summary.PendingOutboundDeliveryLineCount,
                summary.PendingOutboundDeliveryQuantity,
                "/api/integrations/axata-sync/live/axata/outbound-deliveries/preview?movementType={C01|C02|C03|C4}",
                "/api/integrations/axata-sync/live/axata/outbound-deliveries/c01/preview",
                "/api/integrations/axata-sync/live/axata/outbound-deliveries/c01/import",
                pendingOutboundDocumentCount > 0,
                true,
                "AXATA Status=0 sevk kuyrugu izlenir; C01/C02/C03/C4 icin ilgili live import/ack route'u kullanilabilir."),
            new AxataIntegrationAuditOperationDto(
                "axata-cancelled-outbound-deliveries",
                "AXATA iptal/zero sevkler",
                cancelledOutboundDocumentCount == 0 ? "Ok" : "Review",
                cancelledOutboundDocumentCount == 0 ? "Success" : "Info",
                cancelledOutboundDocumentCount,
                summary.AxataCancelledOutboundDeliveryLineCount,
                summary.AxataCancelledOutboundDeliveryQuantity,
                "/api/integrations/axata-sync/live/audit/overview#axataOutboundDeliveries",
                null,
                null,
                false,
                false,
                "AXATA tarafinda iptal kodu olan veya S06STTU=3 ve miktari 0 olan sevkler ayrica izlenir; Mikro sevk fisi beklenmez."),
            new AxataIntegrationAuditOperationDto(
                "sent-to-axata-missing-mikro-shipment",
                "AXATA sevk kesilmis Mikro donus eksik",
                missingMikroShipmentDocumentCount == 0 ? "Ok" : "ActionRequired",
                missingMikroShipmentDocumentCount == 0 ? "Success" : "Critical",
                missingMikroShipmentDocumentCount,
                summary.SentWarehouseOrderMissingMikroShipmentWithAxataDeliveryLineCount,
                summary.SentWarehouseOrderMissingMikroShipmentWithAxataDeliveryQuantity,
                "/api/integrations/axata-sync/live/audit/overview#sentWarehouseOrdersMissingMikroShipments",
                "/api/integrations/axata-sync/live/axata/outbound-deliveries/c01/documents/{documentSerie}/{documentOrderNo}/preview",
                "/api/integrations/axata-sync/live/axata/outbound-deliveries/c01/documents/{documentSerie}/{documentOrderNo}/import",
                true,
                true,
                "AXATA C01 outbound delivery kaydi bulunan, pozitif miktarli ve iptal olmayan sevklerde Mikro STOK_HAREKETLERI_EK sevk linki yoksa listelenir; belge bazli C01 rescue Mikro sevk fisini olusturabilir."),
            new AxataIntegrationAuditOperationDto(
                "sent-to-axata-missing-axata-outbound-delivery",
                "Mikro gonderildi isaretli AXATA sevk yok",
                missingAxataOutboundDeliveryDocumentCount == 0 ? "Ok" : "Review",
                missingAxataOutboundDeliveryDocumentCount == 0 ? "Success" : "Warning",
                missingAxataOutboundDeliveryDocumentCount,
                summary.SentWarehouseOrderMissingAxataOutboundDeliveryLineCount,
                summary.SentWarehouseOrderMissingAxataOutboundDeliveryQuantity,
                "/api/integrations/axata-sync/live/audit/overview#sentWarehouseOrdersMissingMikroShipments",
                null,
                null,
                false,
                false,
                "Mikro siparis AXATA'ya gonderildi olarak isaretli fakat AXATA ENT006/ENT007 C01 outbound delivery kaydi bulunamadi; once AXATA tarafinda sevk olusup olusmadigi incelenmelidir."),
            new AxataIntegrationAuditOperationDto(
                "sent-to-axata-shipment-differences",
                "Kismi sevk / satir farki izleme",
                shipmentDifferenceDocumentCount == 0 ? "Ok" : "Review",
                shipmentDifferenceDocumentCount == 0 ? "Success" : "Warning",
                shipmentDifferenceDocumentCount,
                summary.SentWarehouseOrderShipmentDifferenceLineCount,
                summary.SentWarehouseOrderShipmentDifferenceQuantity,
                "/api/integrations/axata-sync/live/audit/overview#sentWarehouseOrdersWithShipmentDifferences",
                null,
                null,
                false,
                false,
                "Belgede en az bir Mikro sevk linki vardir, ancak eksik link veya siparis-teslim miktar farki bulunur; kismi sevk veya satir farki olarak incelenir.")
        ];
    }

    private static AxataIntegrationFlowOverviewDto BuildFlowOverview(
        bool isInSync,
        AxataIntegrationAuditSummaryDto summary,
        AxataOrderWorkflowSummaryDto workflowSummary,
        IReadOnlyCollection<AxataOrderLifecycleDto> lifecycles)
    {
        var axataOrderDifferenceDocumentCount =
            workflowSummary.AxataOrderMissingDocumentCount +
            workflowSummary.AxataOrderUnknownDocumentCount +
            workflowSummary.AxataOrderQuantityMismatchDocumentCount;
        var readyToImportToMikroDocumentCount = lifecycles.Count(document =>
            document.RecommendedAction.Code is "IMPORT_PENDING_C01" or "RESCUE_COMPLETED_C01");
        var ackOnlyDocumentCount = lifecycles.Count(document =>
            document.RecommendedAction.Code == "ACK_AXATA_ONLY");
        var mikroShipmentMissingLinkDocumentCount = lifecycles.Count(document =>
            document.MikroTransferState is "ExistingMikroShipmentMissingLink" or "MikroOrderMarkedDeliveredMissingLink");
        var manualReviewDocumentCount = lifecycles.Count(document =>
            document.RecommendedAction.RequiresManualAction &&
            !document.RecommendedAction.CanExecute);
        var actionRequiredDocumentCount =
            workflowSummary.ManualActionRequiredDocumentCount +
            axataOrderDifferenceDocumentCount +
            summary.UnsentWarehouseOrderDocumentCount +
            summary.PartiallySentWarehouseOrderDocumentCount;
        var severity = isInSync
            ? "Success"
            : readyToImportToMikroDocumentCount > 0 ||
              workflowSummary.WaitingForMikroTransferDocumentCount > 0 ||
              mikroShipmentMissingLinkDocumentCount > 0
                ? "Critical"
                : actionRequiredDocumentCount > 0
                    ? "Warning"
                    : "Info";
        var state = isInSync
            ? "Synchronized"
            : readyToImportToMikroDocumentCount > 0
                ? "MikroTransferRequired"
                : actionRequiredDocumentCount > 0
                    ? "ActionRequired"
                    : "Waiting";

        var narrative = isInSync
            ? "Secilen aralikta Mikro siparis, AXATA siparis, AXATA sevk ve Mikro sevk baglantisi ayni akista temiz gorunuyor."
            : $"Mikro'da {workflowSummary.MikroOrderDocumentCount} siparis var; AXATA siparis eslesmesi {workflowSummary.AxataOrderDocumentCount}, AXATA sevk {workflowSummary.AxataShipmentDocumentCount}, Mikro'ya baglanan sevk {workflowSummary.MikroLinkedShipmentDocumentCount}. Mikro'ya aktarilabilir {readyToImportToMikroDocumentCount}, ACK bekleyen {ackOnlyDocumentCount}, manuel inceleme isteyen {manualReviewDocumentCount} belge var.";

        return new AxataIntegrationFlowOverviewDto(
            "Mikro -> AXATA -> Mikro fark kontrolu",
            state,
            severity,
            narrative,
            workflowSummary.MikroOrderDocumentCount,
            workflowSummary.AxataOrderDocumentCount,
            axataOrderDifferenceDocumentCount,
            workflowSummary.AxataShipmentDocumentCount,
            summary.AxataCompletedOutboundDeliveryDocumentCount,
            summary.PendingOutboundDeliveryDocumentCount,
            summary.AxataCancelledOutboundDeliveryDocumentCount,
            workflowSummary.WaitingForAxataShipmentDocumentCount,
            workflowSummary.MikroLinkedShipmentDocumentCount,
            workflowSummary.WaitingForMikroTransferDocumentCount,
            readyToImportToMikroDocumentCount,
            ackOnlyDocumentCount,
            workflowSummary.FullySynchronizedDocumentCount,
            manualReviewDocumentCount,
            BuildFlowSteps(
                summary,
                workflowSummary,
                axataOrderDifferenceDocumentCount,
                mikroShipmentMissingLinkDocumentCount),
            BuildFlowActionGroups(lifecycles));
    }

    private static IReadOnlyCollection<AxataIntegrationFlowStepDto> BuildFlowSteps(
        AxataIntegrationAuditSummaryDto summary,
        AxataOrderWorkflowSummaryDto workflowSummary,
        int axataOrderDifferenceDocumentCount,
        int existingMikroShipmentMissingLinkDocumentCount) =>
    [
        new AxataIntegrationFlowStepDto(
            "mikro-orders",
            "1. Mikro siparis evreni",
            workflowSummary.MikroOrderDocumentCount == 0 ? "Empty" : "Ok",
            workflowSummary.MikroOrderDocumentCount == 0 ? "Info" : "Success",
            workflowSummary.MikroOrderDocumentCount,
            workflowSummary.MikroOrderDocumentCount,
            0,
            "Secilen tarihte Mikro depolar arasi siparis evreni. Sonraki tum kontroller bu belge listesinden yurur.",
            null),
        new AxataIntegrationFlowStepDto(
            "axata-orders",
            "2. AXATA siparis eslesmesi",
            axataOrderDifferenceDocumentCount == 0 ? "Ok" : "Difference",
            axataOrderDifferenceDocumentCount == 0 ? "Success" : "Warning",
            workflowSummary.AxataOrderDocumentCount,
            workflowSummary.MikroOrderDocumentCount,
            axataOrderDifferenceDocumentCount,
            "Mikro siparis numarasi AXATA ENT000/ENT001 tarafinda var mi ve miktar uyuyor mu kontrol eder.",
            "/api/integrations/axata-sync/live/audit/overview#orderLifecycles"),
        new AxataIntegrationFlowStepDto(
            "axata-shipments",
            "3. AXATA sevk durumu",
            workflowSummary.WaitingForAxataShipmentDocumentCount == 0 ? "Ok" : "Waiting",
            workflowSummary.WaitingForAxataShipmentDocumentCount == 0 ? "Success" : "Info",
            workflowSummary.AxataShipmentDocumentCount,
            workflowSummary.AxataOrderDocumentCount,
            workflowSummary.WaitingForAxataShipmentDocumentCount,
            "AXATA C01 SEV belgeleri; tamamlanan, bekleyen, iptal edilen ve henuz sevki olmayan siparisler burada ayrilir.",
            "/api/integrations/axata-sync/live/audit/overview#axataOutboundDeliveries"),
        new AxataIntegrationFlowStepDto(
            "mikro-transfer",
            "4. Mikro sevk donusu",
            workflowSummary.WaitingForMikroTransferDocumentCount == 0 &&
            workflowSummary.PartiallyLinkedInMikroDocumentCount == 0 &&
            existingMikroShipmentMissingLinkDocumentCount == 0
                ? "Ok"
                : "Difference",
            workflowSummary.WaitingForMikroTransferDocumentCount == 0 &&
            workflowSummary.PartiallyLinkedInMikroDocumentCount == 0 &&
            existingMikroShipmentMissingLinkDocumentCount == 0
                ? "Success"
                : "Critical",
            workflowSummary.MikroLinkedShipmentDocumentCount,
            workflowSummary.AxataShipmentDocumentCount,
            workflowSummary.WaitingForMikroTransferDocumentCount +
            workflowSummary.PartiallyLinkedInMikroDocumentCount +
            existingMikroShipmentMissingLinkDocumentCount,
            "AXATA'da sevki olusmus belgelerin Mikro sevk fisi ve STOK_HAREKETLERI_EK siparis linki var mi kontrol eder.",
            "/api/integrations/axata-sync/live/audit/overview#interventionCandidates"),
        new AxataIntegrationFlowStepDto(
            "fully-synchronized",
            "5. Tamamlanan akis",
            workflowSummary.FullySynchronizedDocumentCount == workflowSummary.MikroOrderDocumentCount
                ? "Ok"
                : "Open",
            workflowSummary.FullySynchronizedDocumentCount == workflowSummary.MikroOrderDocumentCount
                ? "Success"
                : "Warning",
            workflowSummary.FullySynchronizedDocumentCount,
            workflowSummary.MikroOrderDocumentCount,
            workflowSummary.MikroOrderDocumentCount - workflowSummary.FullySynchronizedDocumentCount,
            "Mikro siparis, AXATA siparis, AXATA sevk ve Mikro sevk linki miktar olarak tam uyusan belge sayisi.",
            "/api/integrations/axata-sync/live/audit/overview#orderLifecycles")
    ];

    private static IReadOnlyCollection<AxataIntegrationFlowActionGroupDto> BuildFlowActionGroups(
        IReadOnlyCollection<AxataOrderLifecycleDto> lifecycles) =>
        lifecycles
            .GroupBy(document => document.RecommendedAction.Code)
            .OrderByDescending(group => group.Any(document => document.RecommendedAction.RequiresManualAction))
            .ThenByDescending(group => group.Any(document => document.RecommendedAction.CanExecute))
            .ThenBy(group => group.Key)
            .Select(group =>
            {
                var first = group.First().RecommendedAction;

                return new AxataIntegrationFlowActionGroupDto(
                    group.Key,
                    first.Title,
                    first.Severity,
                    group.Count(),
                    group.Any(document => document.RecommendedAction.CanExecute),
                    first.PreviewRoute,
                    first.ExecuteRoute,
                    first.Reason,
                    group
                        .OrderBy(document => document.DocumentDate)
                        .ThenBy(document => document.DocumentSerie)
                        .ThenBy(document => document.DocumentOrderNo)
                        .Take(MaxTake)
                        .Select(document => new AxataIntegrationFlowDocumentRefDto(
                            document.DocumentSerie,
                            document.DocumentOrderNo,
                            document.DocumentNo,
                            document.DocumentDate,
                            document.SynchronizationState,
                            document.RecommendedAction.Code,
                            document.MikroOrderQuantity,
                            document.AxataShipmentQuantity,
                            document.MikroLinkedShipmentQuantity,
                            document.RecommendedAction.Reason))
                        .ToArray());
            })
            .ToArray();

    private async Task<AxataOutboundDeliveryImportResultDto?> ExecuteG02AnalysisAsync(
        G02DeliveryAnalysis analysis,
        bool acknowledge,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        if (analysis.ImportDto.CanImport)
        {
            var acceptanceResponse = await acceptWarehouseReceivingUseCase.ExecuteAsync(
                BuildAcceptG02Request(analysis),
                cancellationToken);

            await UpdateG02LinkedOrderDeliveredQuantitiesAsync(analysis, cancellationToken);
            var acknowledged = false;

            if (acknowledge)
            {
                await AcknowledgeInboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                acknowledged = true;
            }

            await RecordG02AcceptanceFlowAsync(
                acceptanceResponse.IsReturn,
                acceptanceResponse.SourceWarehouseNo,
                acceptanceResponse.WarehouseNo,
                acceptanceResponse.DocumentSerie,
                acceptanceResponse.DocumentOrderNo,
                analysis.Document.AxataDeliveryNo,
                requestedByUserId,
                acknowledged,
                wasAlreadyAccepted: false,
                cancellationToken: cancellationToken);

            return new AxataOutboundDeliveryImportResultDto(
                analysis.Document.AxataSequenceNo,
                analysis.Document.AxataDeliveryNo,
                analysis.Document.DocumentSerie,
                analysis.Document.DocumentOrderNo ?? 0,
                acceptanceResponse.DocumentSerie,
                acceptanceResponse.DocumentOrderNo,
                acceptanceResponse.LineCount,
                acceptanceResponse.TotalReceivedQuantity,
                acknowledged,
                acknowledged
                    ? "Mikro bekleyen sevk fisi mal kabul edildi, siparis teslim miktari AXATA kabul miktarina gore guncellendi ve AXATA ENT016_MST.S16STAT=1 yapildi."
                    : "Mikro bekleyen sevk fisi mal kabul edildi ve siparis teslim miktari AXATA kabul miktarina gore guncellendi; AXATA status degistirilmedi.");
        }

        if (acknowledge && CanAcknowledgeExistingG02Receiving(analysis))
        {
            await AcknowledgeInboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
            var movementLine = analysis.MatchedLines.First().ShipmentLine;
            var targetWarehouseNo = analysis.MatchedLines
                .Select(line => line.OrderLine.ssip_girdepo ?? 0)
                .First(warehouseNo => warehouseNo > 0);

            await RecordG02AcceptanceFlowAsync(
                movementLine.NormalReturn == ReturnMovement,
                movementLine.SourceWarehouseNo,
                targetWarehouseNo,
                movementLine.DocumentSerie,
                movementLine.DocumentOrderNo,
                analysis.Document.AxataDeliveryNo,
                requestedByUserId,
                acknowledged: true,
                wasAlreadyAccepted: true,
                cancellationToken: cancellationToken);

            return new AxataOutboundDeliveryImportResultDto(
                analysis.Document.AxataSequenceNo,
                analysis.Document.AxataDeliveryNo,
                analysis.Document.DocumentSerie,
                analysis.Document.DocumentOrderNo ?? 0,
                movementLine.DocumentSerie,
                movementLine.DocumentOrderNo,
                0,
                0d,
                true,
                "Mikro mal kabul zaten vardi; duplicate kabul uretilmeden AXATA ENT016_MST.S16STAT=1 yapildi.");
        }

        return null;
    }

    private async Task<IReadOnlyCollection<C02DeliveryAnalysis>> AnalyzeC02DocumentsAsync(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return Array.Empty<C02DeliveryAnalysis>();
        }

        var parsedDocuments = documents
            .Where(RequiresC02MikroAnalysis)
            .ToArray();
        var orderLines = Array.Empty<SIPARISLER>();

        if (parsedDocuments.Length > 0)
        {
            var documentSeries = parsedDocuments
                .Select(document => document.DocumentSerie)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var documentOrderNos = parsedDocuments
                .Select(document => document.DocumentOrderNo!.Value)
                .Distinct()
                .ToArray();

            orderLines = await mikroWriteDbContext.SIPARISLERs
                .AsNoTracking()
                .Where(order =>
                    order.sip_iptal != true &&
                    order.sip_tip == 0 &&
                    order.sip_cins == 0 &&
                    order.sip_evrakno_seri != null &&
                    documentSeries.Contains(order.sip_evrakno_seri) &&
                    order.sip_evrakno_sira.HasValue &&
                    documentOrderNos.Contains(order.sip_evrakno_sira.Value))
                .ToArrayAsync(cancellationToken);
        }

        var linkedMovementCounts = await GetCompanyOrderLinkedMovementCountsAsync(orderLines, cancellationToken);
        var orderLinesByDocument = orderLines
            .GroupBy(order => new MikroDocumentKey(order.sip_evrakno_seri ?? string.Empty, order.sip_evrakno_sira ?? 0))
            .ToDictionary(
                group => group.Key,
                group => group.ToArray());

        return documents
            .Select(document =>
            {
                var documentOrderLines = document.DocumentOrderNo.HasValue
                    ? orderLinesByDocument.GetValueOrDefault(new MikroDocumentKey(document.DocumentSerie, document.DocumentOrderNo.Value))
                      ?? Array.Empty<SIPARISLER>()
                    : Array.Empty<SIPARISLER>();
                var positiveLines = document.Lines
                    .Where(line => line.Quantity > 0d)
                    .ToArray();
                var matchedLines = MatchC02Lines(document, documentOrderLines, positiveLines);
                var existingLinkedMovementLineCount = documentOrderLines
                    .Sum(order => linkedMovementCounts.GetValueOrDefault(order.sip_Guid));
                var warning = BuildC02Warning(
                    document,
                    documentOrderLines,
                    positiveLines,
                    matchedLines,
                    existingLinkedMovementLineCount);
                var canImport = string.IsNullOrWhiteSpace(warning);
                var warehouseNo = documentOrderLines
                    .Select(order => order.sip_depono ?? 0)
                    .Where(value => value > 0)
                    .Distinct()
                    .SingleOrDefault();
                var customerCode = documentOrderLines
                    .Select(order => order.sip_musteri_kod ?? string.Empty)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .SingleOrDefault() ?? string.Empty;

                return new C02DeliveryAnalysis(
                    document with
                    {
                        SourceWarehouseNo = document.SourceWarehouseNo > 0 ? document.SourceWarehouseNo : warehouseNo,
                        TargetWarehouseNo = document.TargetWarehouseNo > 0 ? document.TargetWarehouseNo : warehouseNo
                    },
                    new AxataOutboundDeliveryImportDocumentDto(
                        document.AxataSequenceNo,
                        document.AxataDeliveryNo,
                        document.DocumentSerie,
                        document.DocumentOrderNo ?? 0,
                        document.MovementType,
                        document.Status,
                        document.SourceWarehouseNo > 0 ? document.SourceWarehouseNo : warehouseNo,
                        document.TargetWarehouseNo > 0 ? document.TargetWarehouseNo : warehouseNo,
                        document.AxataDate,
                        document.Lines.Count,
                        document.Lines.Sum(line => line.Quantity),
                        documentOrderLines.Length,
                        documentOrderLines.Sum(order => order.sip_miktar ?? 0d),
                        documentOrderLines.Sum(order => order.sip_teslim_miktar ?? 0d),
                        existingLinkedMovementLineCount,
                        canImport,
                        warning),
                    matchedLines,
                    customerCode,
                    warehouseNo);
            })
            .ToArray();
    }

    private async Task<Dictionary<Guid, int>> GetCompanyOrderLinkedMovementCountsAsync(
        IReadOnlyCollection<SIPARISLER> orderLines,
        CancellationToken cancellationToken)
    {
        var orderLineGuids = orderLines
            .Select(order => order.sip_Guid)
            .Where(guid => guid != Guid.Empty)
            .Distinct()
            .ToArray();

        if (orderLineGuids.Length == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var linkedOrderLineGuids = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_sip_uid.HasValue &&
                orderLineGuids.Contains(movement.sth_sip_uid.Value) &&
                movement.sth_iptal != true &&
                movement.sth_tip == CompanyShipmentMovementType &&
                movement.sth_cins == NormalMovement &&
                movement.sth_evraktip == CompanyShipmentDocumentType)
            .Select(movement => movement.sth_sip_uid!.Value)
            .ToListAsync(cancellationToken);

        return linkedOrderLineGuids
            .GroupBy(guid => guid)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    private static IReadOnlyCollection<MatchedC02Line> MatchC02Lines(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<SIPARISLER> orderLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines)
    {
        var result = new List<MatchedC02Line>(positiveLines.Count);
        var matchedQuantitiesByOrderLine = new Dictionary<Guid, double>();

        foreach (var axataLine in positiveLines)
        {
            var orderLine = FindC02OrderLine(orderLines, axataLine, matchedQuantitiesByOrderLine);

            if (orderLine is not null)
            {
                result.Add(new MatchedC02Line(document, axataLine, orderLine));
                matchedQuantitiesByOrderLine[orderLine.sip_Guid] =
                    matchedQuantitiesByOrderLine.GetValueOrDefault(orderLine.sip_Guid) + axataLine.Quantity;
            }
        }

        return result;
    }

    private static SIPARISLER? FindC02OrderLine(
        IReadOnlyCollection<SIPARISLER> orderLines,
        AxataOutboundDeliveryLine axataLine,
        IReadOnlyDictionary<Guid, double> matchedQuantitiesByOrderLine)
    {
        var sameStockLines = orderLines
            .Where(order => string.Equals(
                NormalizeCode(order.sip_stok_kod),
                NormalizeCode(axataLine.StockCode),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var exactLineNoCandidate = sameStockLines.FirstOrDefault(order =>
            (order.sip_satirno ?? -1) == axataLine.LineNo);

        if (exactLineNoCandidate is not null)
        {
            return exactLineNoCandidate;
        }

        var oneBasedLineNoCandidate = sameStockLines.FirstOrDefault(order =>
            (order.sip_satirno ?? -1) + 1 == axataLine.LineNo);

        if (oneBasedLineNoCandidate is not null)
        {
            return oneBasedLineNoCandidate;
        }

        var safeStockCandidates = sameStockLines
            .Where(order =>
                order.sip_kapat_fl != true &&
                GetRemainingCompanyOrderQuantity(order) -
                matchedQuantitiesByOrderLine.GetValueOrDefault(order.sip_Guid) + QuantityTolerance >= axataLine.Quantity)
            .ToArray();

        if (safeStockCandidates.Length == 1)
        {
            return safeStockCandidates[0];
        }

        var exactQuantityCandidates = safeStockCandidates
            .Where(order =>
                !HasQuantityDifference(GetRemainingCompanyOrderQuantity(order), axataLine.Quantity) ||
                !HasQuantityDifference(order.sip_miktar ?? 0d, axataLine.Quantity))
            .ToArray();

        return exactQuantityCandidates.Length == 1
            ? exactQuantityCandidates[0]
            : null;
    }

    private static string? BuildC02Warning(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<SIPARISLER> orderLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines,
        IReadOnlyCollection<MatchedC02Line> matchedLines,
        int existingLinkedMovementLineCount)
    {
        if (document.AxataSequenceNo <= 0)
        {
            return "AXATA S06SIRA bulunamadi; ENT006 ack guvenli degil.";
        }

        if (!document.DocumentOrderNo.HasValue || string.IsNullOrWhiteSpace(document.DocumentSerie))
        {
            return "AXATA S06TESL seri.sira formatinda degil.";
        }

        if (IsCancelledOutboundDelivery(document))
        {
            return "AXATA C02 teslimati iptal/zero-quantity gorunuyor; Mikro firma sevki beklenmez.";
        }

        if (positiveLines.Count == 0)
        {
            return "AXATA C02 teslimat satiri yok veya miktarlar sifir.";
        }

        if (orderLines.Count == 0)
        {
            return "Mikro alinan firma siparisi bulunamadi.";
        }

        if (matchedLines.Count != positiveLines.Count)
        {
            return "AXATA C02 satirlari Mikro firma siparisi satirlariyla guvenli eslesmedi.";
        }

        if (existingLinkedMovementLineCount > 0)
        {
            return IsCompletedStatus(document.Status)
                ? "Mikro firma sevki mevcut ve AXATA status tamamlandi; islem gerekmiyor."
                : "Mikro firma sevki zaten mevcut; duplicate fis uretilmeden manuel ack gerekir.";
        }

        var warehouseNos = matchedLines
            .Select(line => line.OrderLine.sip_depono ?? 0)
            .Where(value => value > 0)
            .Distinct()
            .ToArray();
        var customerCodes = matchedLines
            .Select(line => NormalizeCode(line.OrderLine.sip_musteri_kod))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (warehouseNos.Length != 1 || customerCodes.Length != 1)
        {
            return "Mikro C02 siparis satirlari tek depo ve tek cari icermiyor.";
        }

        if (matchedLines.Any(line => line.OrderLine.sip_kapat_fl == true))
        {
            return "Mikro firma siparis satiri kapali.";
        }

        if (matchedLines
            .GroupBy(line => line.OrderLine.sip_Guid)
            .Any(group =>
            {
                var orderLine = group.First().OrderLine;
                return group.Sum(line => line.AxataLine.Quantity) >
                       GetRemainingCompanyOrderQuantity(orderLine) + QuantityTolerance;
            }))
        {
            return "AXATA C02 teslim miktari Mikro firma siparis kalan miktarindan buyuk.";
        }

        return null;
    }

    private async Task<AxataOutboundDeliveryImportResultDto> ExecuteC02AnalysisAsync(
        C02DeliveryAnalysis analysis,
        bool acknowledge,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var existingShipment = await TryFindExistingC02ShipmentAsync(analysis, cancellationToken);
        if (existingShipment is not null)
        {
            return await CompleteExistingC02ShipmentAsync(
                analysis,
                existingShipment,
                acknowledge,
                cancellationToken);
        }

        if (mikroWriteRoutingOptions.CurrentValue.CompanyMovement == MikroWriteMode.MikroApi)
        {
            return await ExecuteC02AnalysisWithMikroApiAsync(
                analysis,
                acknowledge,
                requestedByUserId,
                cancellationToken);
        }

        var now = DateTime.Now;
        var movementDate = DateTime.Today;
        var documentDate = analysis.Document.AxataDate?.Date ?? movementDate;
        var documentSerie = analysis.Document.DocumentSerie;
        var description = FormatAxataDocumentNo(
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0);
        var movementResponse = await mikroWriteDbContext.Database
            .CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                mikroWriteDbContext.ChangeTracker.Clear();
                await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);
                await MikroStockMovementWriteCoordinator.AcquireAsync(
                    mikroWriteDbContext,
                    mikroWriteBatchingOptions.CurrentValue,
                    cancellationToken);

                try
                {
                    var orderGuids = analysis.MatchedLines
                        .Select(line => line.OrderLine.sip_Guid)
                        .Distinct()
                        .ToArray();
                    var alreadyLinkedCount = await mikroWriteDbContext.STOK_HAREKETLERIs
                        .Where(movement =>
                            movement.sth_sip_uid.HasValue &&
                            orderGuids.Contains(movement.sth_sip_uid.Value) &&
                            movement.sth_iptal != true &&
                            movement.sth_tip == CompanyShipmentMovementType &&
                            movement.sth_cins == NormalMovement &&
                            movement.sth_evraktip == CompanyShipmentDocumentType)
                        .CountAsync(cancellationToken);

                    if (alreadyLinkedCount > 0)
                    {
                        var concurrentShipment = await TryFindExistingC02ShipmentAsync(
                            analysis,
                            cancellationToken);
                        if (concurrentShipment is null)
                        {
                            throw new InvalidOperationException(
                                "Mikro firma sevki siparis satirlarina bagli, ancak AXATA C02 teslimatiyla birebir dogrulanamadi; duplicate fis olusturulmadi.");
                        }

                        await transaction.CommitAsync(cancellationToken);
                        return new MikroDocumentCreateResult(
                            concurrentShipment.DocumentSerie,
                            concurrentShipment.DocumentOrderNo,
                            0,
                            0d,
                            ReconciledExisting: true,
                            concurrentShipment.MovementDate,
                            concurrentShipment.DocumentDate,
                            concurrentShipment.DocumentNo);
                    }

                    var documentOrderNo = await GetNextMovementDocumentOrderNoAsync(
                        CompanyShipmentDocumentType,
                        documentSerie,
                        cancellationToken);
                    var stockWeights = await GetStockUnitWeightsAsync(
                        analysis.MatchedLines.Select(line => line.AxataLine.StockCode).ToArray(),
                        cancellationToken);
                    var movementRows = analysis.MatchedLines
                        .OrderBy(line => line.OrderLine.sip_satirno ?? line.AxataLine.LineNo)
                        .Select((line, rowNo) => CreateLegacyMovement(
                            line.Document,
                            line.AxataLine,
                            documentSerie,
                            documentOrderNo,
                            rowNo,
                            now,
                            movementDate,
                            documentDate,
                            CompanyShipmentMovementType,
                            NormalMovement,
                            NormalMovement,
                            CompanyShipmentDocumentType,
                            line.OrderLine.sip_musteri_kod ?? analysis.CustomerCode,
                            analysis.WarehouseNo,
                            analysis.WarehouseNo,
                            line.OrderLine.sip_Guid,
                            description,
                            string.Empty,
                            1,
                            stockWeights.GetValueOrDefault(line.AxataLine.StockCode)))
                        .ToArray();

                    await WriteStockMovementsAsync(movementRows, cancellationToken);
                    await UpdateC02OrderDeliveredQuantitiesAsync(analysis, cancellationToken);
                    await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);

                    return new MikroDocumentCreateResult(
                        documentSerie,
                        documentOrderNo,
                        movementRows.Length,
                        movementRows.Sum(row => row.sth_miktar ?? 0d));
                }
                catch
                {
                    await transaction.RollbackAsync(cancellationToken);
                    throw;
                }
            });

        var acknowledged = false;
        if (acknowledge)
        {
            await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
            acknowledged = true;
        }

        return new AxataOutboundDeliveryImportResultDto(
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0,
            movementResponse.DocumentSerie,
            movementResponse.DocumentOrderNo,
            movementResponse.LineCount,
            movementResponse.TotalQuantity,
            acknowledged,
            movementResponse.ReconciledExisting
                ? acknowledged
                    ? "Mikro C02 firma sevki zaten vardi; siparis, cari, depo ve miktar dogrulanarak duplicate fis uretilmeden AXATA ENT006.S06STAT=1 yapildi."
                    : "Mikro C02 firma sevki zaten vardi ve birebir dogrulandi; duplicate fis uretilmedi, AXATA status degistirilmedi."
                : acknowledged
                    ? "Mikro C02 firma sevki olusturuldu, siparis teslim miktari guncellendi ve AXATA ENT006.S06STAT=1 yapildi."
                    : "Mikro C02 firma sevki olusturuldu ve siparis teslim miktari guncellendi; AXATA status degistirilmedi.",
            analysis.Document.AxataDate,
            movementResponse.MovementDate,
            movementResponse.DocumentDate,
            movementResponse.DocumentNo);
    }

    private async Task<AxataOutboundDeliveryImportResultDto> ExecuteC02AnalysisWithMikroApiAsync(
        C02DeliveryAnalysis analysis,
        bool acknowledge,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var orderGuids = GetC02OrderLineGuids(analysis);
        var existingMovementLineCount = await CountExistingC02MikroApiMovementLinesAsync(
            analysis,
            orderGuids,
            cancellationToken);

        if (existingMovementLineCount > 0)
        {
            var existingShipment = await TryFindExistingC02ShipmentAsync(analysis, cancellationToken);
            if (existingShipment is not null)
            {
                return await CompleteExistingC02ShipmentAsync(
                    analysis,
                    existingShipment,
                    acknowledge,
                    cancellationToken);
            }

            throw new InvalidOperationException(
                "Mikro firma sevki siparis satirlarina bagli, ancak AXATA C02 teslimatiyla birebir dogrulanamadi; duplicate fis olusturulmadi.");
        }

        var movementResponse = await createCompanyShipmentUseCase.ExecuteAsync(
            BuildCreateCompanyShipmentRequest(analysis, requestedByUserId),
            cancellationToken);

        await VerifyC02MikroApiOrderLinksAsync(analysis, orderGuids, cancellationToken);
        await VerifyC02MikroApiOrderDeliveredQuantitiesAsync(analysis, cancellationToken);

        var acknowledged = false;
        if (acknowledge)
        {
            await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
            acknowledged = true;
        }

        return new AxataOutboundDeliveryImportResultDto(
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0,
            movementResponse.DocumentSerie,
            movementResponse.DocumentOrderNo,
            movementResponse.LineCount,
            movementResponse.TotalQuantity,
            acknowledged,
            acknowledged
                ? "Mikro C02 firma sevki Mikro API ile olusturuldu, siparis teslim miktari guncellendi ve AXATA ENT006.S06STAT=1 yapildi."
                : "Mikro C02 firma sevki Mikro API ile olusturuldu ve siparis teslim miktari guncellendi; AXATA status degistirilmedi.");
    }

    private async Task<int> CountExistingC02MikroApiMovementLinesAsync(
        C02DeliveryAnalysis analysis,
        IReadOnlyCollection<Guid> orderGuids,
        CancellationToken cancellationToken)
    {
        var documentNo = NormalizeText(analysis.Document.AxataDeliveryNo);
        var description = FormatAxataDocumentNo(
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0);
        var hasDocumentNo = !string.IsNullOrWhiteSpace(documentNo);
        var hasDescription = !string.IsNullOrWhiteSpace(description);
        var customerCode = NormalizeCode(analysis.CustomerCode);
        var (lookupStartDate, lookupEndDateExclusive) = ResolveMovementLookupRange(analysis.Document.AxataDate);
        var baseQuery = mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_iptal != true &&
                movement.sth_tip == CompanyShipmentMovementType &&
                movement.sth_cins == NormalMovement &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_evraktip == CompanyShipmentDocumentType &&
                movement.sth_cikis_depo_no == analysis.WarehouseNo &&
                movement.sth_cari_kodu == customerCode);

        if (orderGuids.Count > 0)
        {
            var linkedCount = await baseQuery
                .Where(movement =>
                    movement.sth_sip_uid.HasValue &&
                    orderGuids.Contains(movement.sth_sip_uid.Value))
                .CountMeasuredAsync(
                    logger,
                    "Axata:C02:ExistingByOrderLink",
                    cancellationToken);

            if (linkedCount > 0)
            {
                return linkedCount;
            }
        }

        var datedFallbackQuery = baseQuery;
        if (lookupStartDate.HasValue)
        {
            datedFallbackQuery = datedFallbackQuery.Where(movement =>
                movement.sth_tarih.HasValue &&
                movement.sth_tarih.Value >= lookupStartDate.Value &&
                movement.sth_tarih.Value < lookupEndDateExclusive);
        }

        if (hasDocumentNo)
        {
            var documentCount = await datedFallbackQuery
                .Where(movement => movement.sth_belge_no == documentNo)
                .CountMeasuredAsync(
                    logger,
                    "Axata:C02:ExistingByDocumentNo",
                    cancellationToken);

            if (documentCount > 0)
            {
                return documentCount;
            }
        }

        return !hasDescription
            ? 0
            : await datedFallbackQuery
                .Where(movement => movement.sth_aciklama == description)
                .CountMeasuredAsync(
                    logger,
                    "Axata:C02:ExistingByDescription",
                    cancellationToken);
    }

    private async Task<ExistingC02Shipment?> TryFindExistingC02ShipmentAsync(
        C02DeliveryAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var expectedQuantities = analysis.MatchedLines
            .GroupBy(line => line.OrderLine.sip_Guid)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.AxataLine.Quantity));
        if (expectedQuantities.Count == 0)
        {
            return null;
        }

        var orderGuids = expectedQuantities.Keys.ToArray();
        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_sip_uid.HasValue &&
                orderGuids.Contains(movement.sth_sip_uid.Value) &&
                movement.sth_iptal != true &&
                movement.sth_tip == CompanyShipmentMovementType &&
                movement.sth_cins == NormalMovement &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_evraktip == CompanyShipmentDocumentType)
            .Select(movement => new ExistingC02MovementRow(
                movement.sth_sip_uid!.Value,
                movement.sth_evrakno_seri ?? string.Empty,
                movement.sth_evrakno_sira ?? 0,
                movement.sth_satirno ?? 0,
                movement.sth_miktar ?? 0d,
                movement.sth_cari_kodu ?? string.Empty,
                movement.sth_cikis_depo_no ?? 0,
                movement.sth_tarih,
                movement.sth_belge_tarih,
                movement.sth_belge_no ?? string.Empty))
            .ToMeasuredListAsync(
                logger,
                "Axata:C02:ReconcileExistingShipment",
                cancellationToken);

        if (rows.Count == 0)
        {
            return null;
        }

        return MatchExistingC02Shipment(
            rows,
            expectedQuantities,
            analysis.CustomerCode,
            analysis.WarehouseNo);
    }

    internal static ExistingC02Shipment MatchExistingC02Shipment(
        IReadOnlyCollection<ExistingC02MovementRow> rows,
        IReadOnlyDictionary<Guid, double> expectedQuantities,
        string customerCode,
        int warehouseNo)
    {
        var expectedCustomerCode = NormalizeCode(customerCode);
        var matchingDocuments = rows
            .GroupBy(row => new MikroDocumentKey(row.DocumentSerie, row.DocumentOrderNo))
            .Where(group =>
                !string.IsNullOrWhiteSpace(group.Key.DocumentSerie) &&
                group.Key.DocumentOrderNo > 0 &&
                group.All(row =>
                    string.Equals(
                        NormalizeCode(row.CustomerCode),
                        expectedCustomerCode,
                        StringComparison.OrdinalIgnoreCase) &&
                    row.WarehouseNo == warehouseNo) &&
                expectedQuantities.All(expected =>
                    Math.Abs(
                        group.Where(row => row.OrderLineGuid == expected.Key).Sum(row => row.Quantity) -
                        expected.Value) <= QuantityTolerance) &&
                group.Select(row => row.OrderLineGuid).Distinct().Count() == expectedQuantities.Count)
            .Select(group =>
            {
                var first = group.First();
                return new ExistingC02Shipment(
                    group.Key.DocumentSerie,
                    group.Key.DocumentOrderNo,
                    group.Count(),
                    group.Sum(row => row.Quantity),
                    first.MovementDate,
                    first.DocumentDate,
                    first.DocumentNo);
            })
            .ToArray();

        if (matchingDocuments.Length == 1)
        {
            return matchingDocuments[0];
        }

        var reason = matchingDocuments.Length == 0
            ? "bagli Mikro sevklerinden hicbiri cari, depo ve miktar olarak AXATA C02 teslimatiyla eslesmiyor"
            : "birden fazla Mikro sevki ayni AXATA C02 teslimatiyla eslesiyor";
        throw new OperationConflictException(
            OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed,
            $"C02 uzlastirmasi guvenli tamamlanamadi: {reason}. Duplicate fis yazilmadi; Mikro sevkleri manuel kontrol edilmelidir.",
            retryable: false);
    }

    private async Task<AxataOutboundDeliveryImportResultDto> CompleteExistingC02ShipmentAsync(
        C02DeliveryAnalysis analysis,
        ExistingC02Shipment existingShipment,
        bool acknowledge,
        CancellationToken cancellationToken)
    {
        var acknowledged = false;
        if (acknowledge && IsPendingStatus(analysis.Document.Status))
        {
            await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
            acknowledged = true;
        }

        return new AxataOutboundDeliveryImportResultDto(
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0,
            existingShipment.DocumentSerie,
            existingShipment.DocumentOrderNo,
            0,
            0d,
            acknowledged,
            acknowledged
                ? "Mikro C02 firma sevki zaten vardi; siparis GUID, cari, depo ve miktar birebir dogrulanarak duplicate fis uretilmeden AXATA ENT006.S06STAT=1 yapildi."
                : "Mikro C02 firma sevki zaten vardi ve birebir dogrulandi; duplicate fis uretilmedi, AXATA status degistirilmedi.",
            analysis.Document.AxataDate,
            existingShipment.MovementDate,
            existingShipment.DocumentDate,
            existingShipment.DocumentNo);
    }

    private async Task VerifyC02MikroApiOrderLinksAsync(
        C02DeliveryAnalysis analysis,
        IReadOnlyCollection<Guid> orderGuids,
        CancellationToken cancellationToken)
    {
        var linkedOrderGuids = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_sip_uid.HasValue &&
                orderGuids.Contains(movement.sth_sip_uid.Value) &&
                movement.sth_iptal != true &&
                movement.sth_tip == CompanyShipmentMovementType &&
                movement.sth_cins == NormalMovement &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_evraktip == CompanyShipmentDocumentType)
            .Select(movement => movement.sth_sip_uid!.Value)
            .Distinct()
            .ToMeasuredListAsync(
                logger,
                "Axata:C02:VerifyOrderLinks",
                cancellationToken);

        var missingOrderGuids = orderGuids
            .Where(orderGuid => !linkedOrderGuids.Contains(orderGuid))
            .ToArray();

        if (missingOrderGuids.Length == 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Mikro API C02 firma sevki olustu ancak {missingOrderGuids.Length} siparis satiri STOK_HAREKETLERI.sth_sip_uid ile dogrulanamadi; siparis teslimi ve AXATA ack yapilmadi.");
    }

    private static Guid[] GetC02OrderLineGuids(C02DeliveryAnalysis analysis) =>
        analysis.MatchedLines
            .Select(line => line.OrderLine.sip_Guid)
            .Where(guid => guid != Guid.Empty)
            .Distinct()
            .ToArray();

    private async Task UpdateC02OrderDeliveredQuantitiesAsync(
        C02DeliveryAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var deliveredQuantityByOrderGuid = analysis.MatchedLines
            .GroupBy(line => line.OrderLine.sip_Guid)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.AxataLine.Quantity));
        var orderGuids = deliveredQuantityByOrderGuid.Keys.ToArray();
        var orders = await mikroWriteDbContext.SIPARISLERs
            .Where(order => orderGuids.Contains(order.sip_Guid))
            .ToArrayAsync(cancellationToken);
        var now = DateTime.Now;

        foreach (var order in orders)
        {
            var deliveredQuantity = deliveredQuantityByOrderGuid.GetValueOrDefault(order.sip_Guid);
            order.sip_teslim_miktar = deliveredQuantity;
            order.sip_kapat_fl = deliveredQuantity + QuantityTolerance >= (order.sip_miktar ?? 0d);
            order.sip_lastup_user = MikroUserNo;
            order.sip_lastup_date = now;
        }
    }

    private async Task VerifyC02MikroApiOrderDeliveredQuantitiesAsync(
        C02DeliveryAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var expectedDeliveredByOrderGuid = analysis.MatchedLines
            .GroupBy(line => line.OrderLine.sip_Guid)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.AxataLine.Quantity));
        var orderGuids = expectedDeliveredByOrderGuid.Keys.ToArray();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var orders = await mikroWriteDbContext.SIPARISLERs
                .AsNoTracking()
                .Where(order => orderGuids.Contains(order.sip_Guid))
                .Select(order => new
                {
                    order.sip_Guid,
                    order.sip_miktar,
                    order.sip_teslim_miktar,
                    order.sip_kapat_fl
                })
                .ToArrayAsync(cancellationToken);

            var isVerified = orders.Length == orderGuids.Length && orders.All(order =>
            {
                var expectedDelivered = expectedDeliveredByOrderGuid[order.sip_Guid];
                var expectedClosed = expectedDelivered + QuantityTolerance >= (order.sip_miktar ?? 0d);
                return Math.Abs((order.sip_teslim_miktar ?? 0d) - expectedDelivered) <= QuantityTolerance &&
                       order.sip_kapat_fl == expectedClosed;
            });

            if (isVerified)
            {
                return;
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
        }

        throw new InvalidOperationException(
            "Mikro API C02 firma sevki olustu ancak SIPARISLER teslim miktari/kapanis etkisi dogrulanamadi; dogrudan DB duzeltmesi ve AXATA ack yapilmadi.");
    }

    private async Task<AxataOutboundDeliveryImportPreviewDto> PreviewLegacyOutboundAsync(
        string movementType,
        AxataOutboundDeliveryImportPreviewRequest request,
        string handlingNote,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(
            movementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var readyDocuments = eligibleDocuments
            .Where(IsOutboundDeliveryReadyForProcessing)
            .ToArray();
        var selectedDocuments = readyDocuments.Take(take).ToArray();
        var analyses = await AnalyzeLegacyOutboundDocumentsAsync(selectedDocuments, movementType, cancellationToken);

        return new AxataOutboundDeliveryImportPreviewDto(
            movementType,
            PendingStatus,
            DateTime.UtcNow,
            readyDocuments.Length,
            analyses.Count,
            selectedDocuments.Sum(document => document.Lines.Count),
            selectedDocuments.Sum(document => document.Lines.Sum(line => line.Quantity)),
            analyses.Select(analysis => analysis.ImportDto).ToArray(),
            [
                $"AXATA {movementType} teslimatlar getOutBoundDeliveryListAsync ile Status=0 olarak okunur.",
                $"Henuz teslimat satiri olusmamis {eligibleDocuments.Count - readyDocuments.Length} AXATA basligi hazir olmadigi icin listeye alinmadi.",
                handlingNote,
                "Ayni AXATA belge aciklamasiyla Mikro hareketi varsa duplicate yazim engellenir."
            ]);
    }

    private async Task<AxataOutboundDeliveryImportExecuteDto> ExecuteLegacyOutboundAsync(
        string movementType,
        AxataOutboundDeliveryImportExecuteRequest request,
        Guid requestedByUserId,
        CancellationToken cancellationToken)
    {
        var take = NormalizeTake(request.Take);
        var documents = await FetchPendingOutboundDeliveriesAsync(
            movementType,
            request.MinimumAxataDate,
            cancellationToken);
        var eligibleDocuments = ApplyMinimumAxataDate(documents, request.MinimumAxataDate);
        var selectedDocuments = ExcludeDeferredDocuments(
                eligibleDocuments.Where(IsOutboundDeliveryReadyForProcessing),
                request.ExcludedAxataSequenceNos)
            .Take(take)
            .ToArray();
        var analyses = await AnalyzeLegacyOutboundDocumentsAsync(selectedDocuments, movementType, cancellationToken);
        var results = new List<AxataOutboundDeliveryImportResultDto>(analyses.Count);
        var failures = new List<AxataOutboundDeliveryImportFailureDto>();
        var skippedDocumentCount = 0;

        foreach (var analysis in analyses)
        {
            try
            {
                if (!analysis.ImportDto.CanImport)
                {
                    if (request.Acknowledge &&
                        IsPendingStatus(analysis.Document.Status) &&
                        IsCancelledOutboundDelivery(analysis.Document))
                    {
                        await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
                        skippedDocumentCount++;
                        results.Add(CreateTerminalOutboundAcknowledgementResult(
                            analysis.Document,
                            $"AXATA {movementType} teslimati iptal veya sifir miktarli oldugu icin Mikro hareketi uretilmeden tamamlandi."));
                        continue;
                    }

                    skippedDocumentCount++;
                    failures.Add(new AxataOutboundDeliveryImportFailureDto(
                        analysis.Document.AxataSequenceNo,
                        analysis.Document.AxataDeliveryNo,
                        analysis.ImportDto.Warning ?? $"{movementType} delivery can not be imported safely."));

                    if (!request.ContinueOnError)
                    {
                        break;
                    }

                    continue;
                }

                var result = await ExecuteLegacyOutboundAnalysisAsync(
                    analysis,
                    request.Acknowledge,
                    cancellationToken);
                results.Add(result);
                var documentType = movementType.Equals(
                    C04LegacyMovementType,
                    StringComparison.OrdinalIgnoreCase)
                    ? DocumentFlowType.InterWarehouseShipment
                    : DocumentFlowType.CompanyReturn;
                await importDocumentFlowRecorder.RecordAsync(
                    movementType,
                    documentType,
                    analysis.ImportDto.SourceWarehouseNo,
                    analysis.ImportDto.TargetWarehouseNo,
                    result.MovementSerie,
                    result.MovementOrderNo,
                    result.AxataDeliveryNo,
                    result.Message,
                    requestedByUserId,
                    cancellationToken);
            }
            catch (Exception exception)
            {
                failures.Add(new AxataOutboundDeliveryImportFailureDto(
                    analysis.Document.AxataSequenceNo,
                    analysis.Document.AxataDeliveryNo,
                    exception.Message,
                    IsInfrastructureFailure: AxataImportFailureClassifier.IsInfrastructureFailure(exception)));

                if (!request.ContinueOnError)
                {
                    break;
                }
            }
        }

        return new AxataOutboundDeliveryImportExecuteDto(
            movementType,
            PendingStatus,
            DateTime.UtcNow,
            analyses.Count,
            results.Count,
            failures.Count,
            skippedDocumentCount,
            results.Sum(result => result.CreatedMovementLineCount),
            results.Sum(result => result.CreatedMovementQuantity),
            results,
            failures,
            [
                $"AXATA {movementType} legacy import tamamlandi.",
                "Ack islemi Mikro hareketleri basariyla yazildiktan sonra yapilir.",
                $"Talep eden kullanici: {requestedByUserId}"
            ]);
    }

    private async Task<IReadOnlyCollection<LegacyOutboundDeliveryAnalysis>> AnalyzeLegacyOutboundDocumentsAsync(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        string movementType,
        CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return Array.Empty<LegacyOutboundDeliveryAnalysis>();
        }

        var documentDescriptions = documents
            .Where(document => document.DocumentOrderNo.HasValue)
            .Select(document => FormatAxataDocumentNo(document.DocumentSerie, document.DocumentOrderNo!.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var isC04 = movementType.Equals(C04LegacyMovementType, StringComparison.OrdinalIgnoreCase);
        var movementByte = isC04 ? LegacyTransferMovementType : CompanyShipmentMovementType;
        var movementGenre = isC04 ? LegacyTransferMovementGenre : NormalMovement;
        var normalReturn = isC04 ? NormalMovement : ReturnMovement;
        var documentType = isC04 ? LegacyTransferDocumentType : CompanyShipmentDocumentType;
        var documentSerie = isC04 ? LegacyC04DocumentSerie : LegacyC03DocumentSerie;
        var sourceWarehouseNo = isC04 ? LegacyC04SourceWarehouseNo : LegacyC03WarehouseNo;
        var duplicateCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        if (documentDescriptions.Length > 0)
        {
            var duplicateQuery = mikroWriteDbContext.STOK_HAREKETLERIs
                .AsNoTracking()
                .Where(movement =>
                    movement.sth_iptal != true &&
                    movement.sth_evraktip == documentType &&
                    movement.sth_tip == movementByte &&
                    movement.sth_cins == movementGenre &&
                    movement.sth_normal_iade == normalReturn &&
                    movement.sth_evrakno_seri == documentSerie &&
                    movement.sth_cikis_depo_no == sourceWarehouseNo &&
                    movement.sth_aciklama != null &&
                    documentDescriptions.Contains(movement.sth_aciklama));

            var axataDates = documents
                .Where(document => document.AxataDate.HasValue)
                .Select(document => document.AxataDate!.Value.Date)
                .ToArray();
            if (axataDates.Length == documents.Count)
            {
                var lookupStartDate = (axataDates.Min() < DateTime.Today
                        ? axataDates.Min()
                        : DateTime.Today)
                    .AddDays(-1);
                var lookupEndDateExclusive = DateTime.Today.AddDays(2);
                duplicateQuery = duplicateQuery.Where(movement =>
                    movement.sth_tarih.HasValue &&
                    movement.sth_tarih.Value >= lookupStartDate &&
                    movement.sth_tarih.Value < lookupEndDateExclusive);
            }

            var duplicateRows = await duplicateQuery
                .GroupBy(movement => movement.sth_aciklama!)
                .Select(group => new { Description = group.Key, Count = group.Count() })
                .ToMeasuredListAsync(
                    logger,
                    "Axata:LegacyOutbound:ExistingDescriptions",
                    cancellationToken);
            duplicateCounts = duplicateRows.ToDictionary(
                item => item.Description,
                item => item.Count,
                StringComparer.OrdinalIgnoreCase);
        }

        return documents
            .Select(document =>
            {
                var description = document.DocumentOrderNo.HasValue
                    ? FormatAxataDocumentNo(document.DocumentSerie, document.DocumentOrderNo.Value)
                    : document.AxataDeliveryNo;
                var positiveLines = document.Lines
                    .Where(line => line.Quantity > 0d)
                    .ToArray();
                duplicateCounts.TryGetValue(description, out var existingMovementLineCount);
                var warning = BuildLegacyOutboundWarning(document, positiveLines, existingMovementLineCount);
                var canImport = string.IsNullOrWhiteSpace(warning);
                var sourceWarehouseNo = movementType.Equals(C04LegacyMovementType, StringComparison.OrdinalIgnoreCase)
                    ? LegacyC04SourceWarehouseNo
                    : LegacyC03WarehouseNo;
                var targetWarehouseNo = movementType.Equals(C04LegacyMovementType, StringComparison.OrdinalIgnoreCase)
                    ? LegacyC04TargetWarehouseNo
                    : LegacyC03WarehouseNo;

                return new LegacyOutboundDeliveryAnalysis(
                    document with
                    {
                        SourceWarehouseNo = sourceWarehouseNo,
                        TargetWarehouseNo = targetWarehouseNo
                    },
                    new AxataOutboundDeliveryImportDocumentDto(
                        document.AxataSequenceNo,
                        document.AxataDeliveryNo,
                        document.DocumentSerie,
                        document.DocumentOrderNo ?? 0,
                        document.MovementType,
                        document.Status,
                        sourceWarehouseNo,
                        targetWarehouseNo,
                        document.AxataDate,
                        document.Lines.Count,
                        document.Lines.Sum(line => line.Quantity),
                        0,
                        0d,
                        0d,
                        existingMovementLineCount,
                        canImport,
                        warning),
                    positiveLines,
                    description);
            })
            .ToArray();
    }

    private static string? BuildLegacyOutboundWarning(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines,
        int existingMovementLineCount)
    {
        if (document.AxataSequenceNo <= 0)
        {
            return "AXATA S06SIRA bulunamadi; ENT006 ack guvenli degil.";
        }

        if (IsCancelledOutboundDelivery(document))
        {
            return "AXATA legacy teslimat iptal/zero-quantity gorunuyor; Mikro hareketi beklenmez.";
        }

        if (positiveLines.Count == 0)
        {
            return "AXATA legacy teslimat satiri yok veya miktarlar sifir.";
        }

        if (existingMovementLineCount > 0)
        {
            return IsCompletedStatus(document.Status)
                ? "Mikro legacy hareketi mevcut ve AXATA status tamamlandi; islem gerekmiyor."
                : "Mikro legacy hareketi zaten mevcut; duplicate fis uretilmeden manuel ack gerekir.";
        }

        if (document.MovementType.Equals(C03MovementType, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(document.SourceCode))
        {
            return "AXATA C03 S06FIRM/cari kodu bulunamadi; Mikro hareketine cari kodu guvenli yazilamaz.";
        }

        return null;
    }

    private async Task<AxataOutboundDeliveryImportResultDto> ExecuteLegacyOutboundAnalysisAsync(
        LegacyOutboundDeliveryAnalysis analysis,
        bool acknowledge,
        CancellationToken cancellationToken)
    {
        var now = DateTime.Now;
        var movementDate = DateTime.Today;
        var documentDate = analysis.Document.AxataDate?.Date ?? movementDate;
        var movementType = analysis.Document.MovementType;
        var isC04 = movementType.Equals(C04LegacyMovementType, StringComparison.OrdinalIgnoreCase);
        var documentSerie = isC04 ? LegacyC04DocumentSerie : LegacyC03DocumentSerie;
        var movementByte = isC04 ? LegacyTransferMovementType : CompanyShipmentMovementType;
        var movementGenre = isC04 ? LegacyTransferMovementGenre : NormalMovement;
        var normalReturn = isC04 ? NormalMovement : ReturnMovement;
        var documentType = isC04 ? LegacyTransferDocumentType : CompanyShipmentDocumentType;
        var sourceWarehouseNo = isC04 ? LegacyC04SourceWarehouseNo : LegacyC03WarehouseNo;
        var targetWarehouseNo = isC04 ? LegacyC04TargetWarehouseNo : LegacyC03WarehouseNo;
        var customerCode = isC04
            ? string.Empty
            : FirstNonEmpty(
                analysis.Document.SourceCode,
                analysis.Document.SourceWarehouseNo > 0
                    ? analysis.Document.SourceWarehouseNo.ToString(CultureInfo.InvariantCulture)
                    : string.Empty);

        if (!isC04 && mikroWriteRoutingOptions.CurrentValue.CompanyMovement == MikroWriteMode.MikroApi)
        {
            return await ExecuteLegacyC03WithMikroApiAsync(
                analysis,
                customerCode,
                acknowledge,
                cancellationToken);
        }

        var movementResponse = await mikroWriteDbContext.Database
            .CreateExecutionStrategy()
            .ExecuteAsync(async () =>
            {
                mikroWriteDbContext.ChangeTracker.Clear();
                await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable,
                    cancellationToken);
                await MikroStockMovementWriteCoordinator.AcquireAsync(
                    mikroWriteDbContext,
                    mikroWriteBatchingOptions.CurrentValue,
                    cancellationToken);

                try
                {
                    var duplicateCount = await mikroWriteDbContext.STOK_HAREKETLERIs
                        .Where(movement =>
                            movement.sth_iptal != true &&
                            movement.sth_aciklama == analysis.Description &&
                            movement.sth_tip == movementByte &&
                            movement.sth_cins == movementGenre &&
                            movement.sth_normal_iade == normalReturn &&
                            movement.sth_evraktip == documentType &&
                            movement.sth_evrakno_seri == documentSerie &&
                            movement.sth_cikis_depo_no == sourceWarehouseNo)
                        .CountMeasuredAsync(
                            logger,
                            "Axata:LegacyOutbound:DuplicateBeforeCreate",
                            cancellationToken);

                    if (duplicateCount > 0)
                    {
                        throw new InvalidOperationException(
                            "Mikro legacy hareketi bu AXATA belgesi icin zaten mevcut; duplicate fis olusturulmedi.");
                    }

                    var documentOrderNo = await GetNextMovementDocumentOrderNoAsync(
                        documentType,
                        documentSerie,
                        cancellationToken);
                    var stockWeights = await GetStockUnitWeightsAsync(
                        analysis.PositiveLines.Select(line => line.StockCode).ToArray(),
                        cancellationToken);
                    var movementRows = analysis.PositiveLines
                        .OrderBy(line => line.LineNo)
                        .Select((line, rowNo) => CreateLegacyMovement(
                            analysis.Document,
                            line,
                            documentSerie,
                            documentOrderNo,
                            rowNo,
                            now,
                            movementDate,
                            documentDate,
                            movementByte,
                            movementGenre,
                            normalReturn,
                            documentType,
                            customerCode,
                            targetWarehouseNo,
                            sourceWarehouseNo,
                            Guid.Empty,
                            analysis.Description,
                            line.LineNo.ToString(CultureInfo.InvariantCulture),
                            isC04 ? 0 : 1,
                            stockWeights.GetValueOrDefault(line.StockCode)))
                        .ToArray();

                    await WriteStockMovementsAsync(movementRows, cancellationToken);
                    await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);

                    return new MikroDocumentCreateResult(
                        documentSerie,
                        documentOrderNo,
                        movementRows.Length,
                        movementRows.Sum(row => row.sth_miktar ?? 0d));
                }
                catch
                {
                    await transaction.RollbackAsync(cancellationToken);
                    throw;
                }
            });

        var acknowledged = false;
        if (acknowledge)
        {
            await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
            acknowledged = true;
        }

        return new AxataOutboundDeliveryImportResultDto(
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0,
            movementResponse.DocumentSerie,
            movementResponse.DocumentOrderNo,
            movementResponse.LineCount,
            movementResponse.TotalQuantity,
            acknowledged,
            acknowledged
                ? $"Mikro {movementType} legacy hareketi olusturuldu ve AXATA ENT006.S06STAT=1 yapildi."
                : $"Mikro {movementType} legacy hareketi olusturuldu; AXATA status degistirilmedi.");
    }

    private async Task WriteStockMovementsAsync(
        IReadOnlyCollection<STOK_HAREKETLERI> movements,
        CancellationToken cancellationToken)
    {
        var batchingOptions = mikroWriteBatchingOptions.CurrentValue;
        if (!batchingOptions.AxataEnabled)
        {
            await mikroWriteDbContext.STOK_HAREKETLERIs.AddRangeAsync(movements, cancellationToken);
            return;
        }

        await MikroStockMovementBulkWriter.WriteAsync(
            mikroWriteDbContext,
            movements,
            batchingOptions.BulkCopyTimeoutSeconds,
            batchingOptions.LockWaitTimeoutSeconds,
            cancellationToken);
    }

    private async Task<AxataOutboundDeliveryImportResultDto> ExecuteLegacyC03WithMikroApiAsync(
        LegacyOutboundDeliveryAnalysis analysis,
        string customerCode,
        bool acknowledge,
        CancellationToken cancellationToken)
    {
        var movementResponse = await createCompanyShipmentUseCase.ExecuteAsync(
            new CreateCompanyMovementRequest(
                LegacyC03WarehouseNo,
                customerCode,
                DateTime.Today,
                analysis.Document.AxataDate?.Date ?? DateTime.Today,
                analysis.Document.AxataDeliveryNo,
                analysis.Description,
                analysis.PositiveLines
                    .OrderBy(line => line.LineNo)
                    .Select(line => new CreateCompanyMovementLineRequest(
                        line.StockCode,
                        line.Quantity,
                        Description: analysis.Description))
                    .ToArray()),
            cancellationToken);

        var acknowledged = false;
        if (acknowledge)
        {
            await AcknowledgeOutboundDeliveryAsync(analysis.Document.AxataSequenceNo, cancellationToken);
            acknowledged = true;
        }

        return new AxataOutboundDeliveryImportResultDto(
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0,
            movementResponse.DocumentSerie,
            movementResponse.DocumentOrderNo,
            movementResponse.LineCount,
            movementResponse.TotalQuantity,
            acknowledged,
            acknowledged
                ? "Mikro C03 firma sevki Mikro API ile olusturuldu ve AXATA ENT006.S06STAT=1 yapildi."
                : "Mikro C03 firma sevki Mikro API ile olusturuldu; AXATA status degistirilmedi.");
    }

    private async Task<G02DeliveryAnalysis> GetG02DocumentAnalysisAsync(
        string documentSerie,
        int documentOrderNo,
        string? status,
        CancellationToken cancellationToken)
    {
        var normalizedDocumentSerie = NormalizeRequiredDocumentSerie(documentSerie);
        if (documentOrderNo <= 0)
        {
            throw new ArgumentException("Document order no must be greater than zero.", nameof(documentOrderNo));
        }

        var axataDocumentNo = FormatAxataDocumentNo(normalizedDocumentSerie, documentOrderNo);
        var statuses = ResolveOutboundDeliveryStatuses(status);
        var fetchedDocuments = new List<AxataOutboundDeliveryDocument>();

        foreach (var candidateStatus in statuses)
        {
            var documents = await FetchInboundDeliveriesAsync(
                G02MovementType,
                candidateStatus,
                axataDocumentNo,
                cancellationToken);
            var matches = documents
                .Where(document => MatchesAxataDocument(document, normalizedDocumentSerie, documentOrderNo))
                .ToArray();

            fetchedDocuments.AddRange(matches);

            if (matches.Length > 0)
            {
                break;
            }
        }

        var selectedDocument = fetchedDocuments
            .OrderBy(document => document.Status == PendingStatus ? 0 : 1)
            .ThenBy(document => document.AxataSequenceNo)
            .FirstOrDefault();

        if (selectedDocument is null)
        {
            throw new KeyNotFoundException(
                $"AXATA G02 delivery was not found for document {axataDocumentNo} with status {FormatStatuses(statuses)}.");
        }

        var analyses = await AnalyzeG02DocumentsAsync([selectedDocument], cancellationToken);
        return analyses.Single();
    }

    private async Task<IReadOnlyCollection<G02DeliveryAnalysis>> AnalyzeG02DocumentsAsync(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return Array.Empty<G02DeliveryAnalysis>();
        }

        var parsedDocuments = documents
            .Where(document => document.DocumentOrderNo.HasValue && !string.IsNullOrWhiteSpace(document.DocumentSerie))
            .ToArray();
        var orderLines = Array.Empty<DEPOLAR_ARASI_SIPARISLER>();

        if (parsedDocuments.Length > 0)
        {
            var documentSeries = parsedDocuments
                .Select(document => document.DocumentSerie)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var documentOrderNos = parsedDocuments
                .Select(document => document.DocumentOrderNo!.Value)
                .Distinct()
                .ToArray();

            orderLines = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
                .AsNoTracking()
                .Where(order =>
                    order.ssip_iptal != true &&
                    order.ssip_evrakno_seri != null &&
                    documentSeries.Contains(order.ssip_evrakno_seri) &&
                    order.ssip_evrakno_sira.HasValue &&
                    documentOrderNos.Contains(order.ssip_evrakno_sira.Value))
                .ToArrayAsync(cancellationToken);
        }

        var linkedShipmentLines = await GetLinkedShipmentLinesAsync(
            orderLines.Select(order => order.ssip_Guid).ToArray(),
            cancellationToken);
        var orderLinesByDocument = orderLines
            .GroupBy(order => new MikroDocumentKey(order.ssip_evrakno_seri ?? string.Empty, order.ssip_evrakno_sira ?? 0))
            .ToDictionary(
                group => group.Key,
                group => group.ToArray());
        var shipmentLinesByOrderLineGuid = linkedShipmentLines
            .GroupBy(line => line.OrderLineGuid)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray());

        return documents
            .Select(document =>
            {
                var documentOrderLines = document.DocumentOrderNo.HasValue
                    ? orderLinesByDocument.GetValueOrDefault(new MikroDocumentKey(document.DocumentSerie, document.DocumentOrderNo.Value))
                      ?? Array.Empty<DEPOLAR_ARASI_SIPARISLER>()
                    : Array.Empty<DEPOLAR_ARASI_SIPARISLER>();
                var documentShipmentLines = documentOrderLines
                    .SelectMany(order => shipmentLinesByOrderLineGuid.GetValueOrDefault(order.ssip_Guid) ?? Array.Empty<LinkedWarehouseShipmentLine>())
                    .ToArray();
                var receivableLines = document.Lines
                    .Where(line => line.Quantity >= 0d)
                    .ToArray();
                var matchedLines = MatchG02Lines(
                    document,
                    documentOrderLines,
                    documentShipmentLines,
                    receivableLines);
                var warning = BuildG02Warning(
                    document,
                    documentOrderLines,
                    documentShipmentLines,
                    receivableLines,
                    matchedLines);
                var canImport = string.IsNullOrWhiteSpace(warning);
                var targetWarehouseNo = documentOrderLines
                    .Select(order => order.ssip_girdepo ?? 0)
                    .Where(warehouseNo => warehouseNo > 0)
                    .Distinct()
                    .SingleOrDefault();
                var sourceWarehouseNo = documentOrderLines
                    .Select(order => order.ssip_cikdepo ?? 0)
                    .Where(warehouseNo => warehouseNo > 0)
                    .Distinct()
                    .SingleOrDefault();

                return new G02DeliveryAnalysis(
                    document with
                    {
                        SourceWarehouseNo = document.SourceWarehouseNo > 0 ? document.SourceWarehouseNo : sourceWarehouseNo,
                        TargetWarehouseNo = targetWarehouseNo
                    },
                    new AxataOutboundDeliveryImportDocumentDto(
                        document.AxataSequenceNo,
                        document.AxataDeliveryNo,
                        document.DocumentSerie,
                        document.DocumentOrderNo ?? 0,
                        document.MovementType,
                        document.Status,
                        document.SourceWarehouseNo > 0 ? document.SourceWarehouseNo : sourceWarehouseNo,
                        targetWarehouseNo,
                        document.AxataDate,
                        document.Lines.Count,
                        document.Lines.Sum(line => line.Quantity),
                        documentOrderLines.Length,
                        documentOrderLines.Sum(order => order.ssip_miktar ?? 0d),
                        documentOrderLines.Sum(order => order.ssip_teslim_miktar ?? 0d),
                        documentShipmentLines.Length,
                        canImport,
                        warning),
                    matchedLines,
                    documentShipmentLines);
            })
            .ToArray();
    }

    private async Task<IReadOnlyCollection<LinkedWarehouseShipmentLine>> GetLinkedShipmentLinesAsync(
        IReadOnlyCollection<Guid> orderLineGuids,
        CancellationToken cancellationToken)
    {
        var distinctOrderLineGuids = orderLineGuids
            .Where(guid => guid != Guid.Empty)
            .Distinct()
            .ToArray();

        if (distinctOrderLineGuids.Length == 0)
        {
            return Array.Empty<LinkedWarehouseShipmentLine>();
        }

        return await (
            from extra in mikroWriteDbContext.STOK_HAREKETLERI_EKs.AsNoTracking()
            join movement in mikroWriteDbContext.STOK_HAREKETLERIs.AsNoTracking()
                on extra.sthek_related_uid equals movement.sth_Guid
            where extra.sth_subesip_uid.HasValue &&
                  distinctOrderLineGuids.Contains(extra.sth_subesip_uid.Value) &&
                  movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                  movement.sth_iptal != true
            select new LinkedWarehouseShipmentLine(
                extra.sth_subesip_uid!.Value,
                movement.sth_Guid,
                movement.sth_evrakno_seri ?? string.Empty,
                movement.sth_evrakno_sira ?? 0,
                movement.sth_satirno ?? 0,
                movement.sth_stok_kod ?? string.Empty,
                movement.sth_miktar ?? 0d,
                movement.sth_FormulMiktar ?? 0d,
                movement.sth_cikis_depo_no ?? 0,
                movement.sth_giris_depo_no ?? 0,
                movement.sth_nakliyedeposu ?? 0,
                movement.sth_nakliyedurumu ?? 0,
                movement.sth_normal_iade ?? NormalMovement,
                movement.sth_belge_no,
                movement.sth_aciklama))
            .ToArrayAsync(cancellationToken);
    }

    private async Task RecordG02AcceptanceFlowAsync(
        bool isReturn,
        int sourceWarehouseNo,
        int targetWarehouseNo,
        string documentSerie,
        int documentOrderNo,
        string axataDeliveryNo,
        Guid requestedByUserId,
        bool acknowledged,
        bool wasAlreadyAccepted,
        CancellationToken cancellationToken)
    {
        var documentType = isReturn
            ? DocumentFlowType.WarehouseReturn
            : DocumentFlowType.InterWarehouseShipment;
        var acceptanceState = wasAlreadyAccepted
            ? "Mikro depo mal kabulu daha once tamamlanmisti"
            : "Mikro depo mal kabulu tamamlandi";
        var acknowledgementState = acknowledged
            ? "AXATA teslimati kapatildi"
            : "AXATA teslimati acik birakildi";

        await documentFlowService.RecordAsync(
            new RecordDocumentFlowRequest(
                DocumentFlowKeys.Create(
                    documentType,
                    sourceWarehouseNo,
                    documentSerie,
                    documentOrderNo),
                documentType,
                sourceWarehouseNo,
                targetWarehouseNo,
                documentSerie,
                documentOrderNo,
                DocumentFlowStep.WarehouseReceivingAccepted,
                DocumentFlowStatus.Succeeded,
                $"AXATA G02: {acceptanceState}; {acknowledgementState}. AXATA belge: {axataDeliveryNo}.",
                ChangedByUserId: requestedByUserId == Guid.Empty ? null : requestedByUserId,
                ExternalDocumentNo: axataDeliveryNo),
            cancellationToken);
    }

    private void LogG02Success(
        G02DeliveryAnalysis analysis,
        AxataOutboundDeliveryImportResultDto result) =>
        logger.LogDebug(
            "AXATA G02 belge islendi. SequenceNo={SequenceNo}, AxataDeliveryNo={AxataDeliveryNo}, SourceDocument={SourceDocumentSerie}/{SourceDocumentOrderNo}, MovementDocument={MovementDocumentSerie}/{MovementDocumentOrderNo}, CreatedLineCount={CreatedLineCount}, Acknowledged={Acknowledged}",
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo,
            result.MovementSerie,
            result.MovementOrderNo,
            result.CreatedMovementLineCount,
            result.Acknowledged);

    private void LogG02Skipped(G02DeliveryAnalysis analysis, string warning) =>
        logger.LogDebug(
            "AXATA G02 belge guvenli aktarim kosullarini saglamadigi icin atlandi. SequenceNo={SequenceNo}, AxataDeliveryNo={AxataDeliveryNo}, SourceDocument={SourceDocumentSerie}/{SourceDocumentOrderNo}, Reason={Reason}",
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo,
            warning);

    private void LogG02Failure(G02DeliveryAnalysis analysis, Exception exception, bool trackedByWorker = false)
    {
        if (AxataImportFailureClassifier.IsOperationConflict(
                exception,
                OperationConflictErrorCodes.WarehouseReceivingEDespatchRequired))
        {
            logger.Log(trackedByWorker ? LogLevel.Debug : LogLevel.Warning,
                "AXATA G02 belge e-irsaliye gonderimi tamamlanmadigi icin kontrollu olarak bekletildi. SequenceNo={SequenceNo}, AxataDeliveryNo={AxataDeliveryNo}, SourceDocument={SourceDocumentSerie}/{SourceDocumentOrderNo}, ErrorCode={ErrorCode}, Reason={Reason}",
                analysis.Document.AxataSequenceNo,
                analysis.Document.AxataDeliveryNo,
                analysis.Document.DocumentSerie,
                analysis.Document.DocumentOrderNo,
                OperationConflictErrorCodes.WarehouseReceivingEDespatchRequired,
                exception.Message);
            return;
        }

        logger.LogError(
            exception,
            "AXATA G02 belge aktarimi hata verdi. SequenceNo={SequenceNo}, AxataDeliveryNo={AxataDeliveryNo}, SourceDocument={SourceDocumentSerie}/{SourceDocumentOrderNo}",
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo);
    }

    private static IReadOnlyCollection<MatchedG02Line> MatchG02Lines(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<LinkedWarehouseShipmentLine> shipmentLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> axataLines)
    {
        var result = new List<MatchedG02Line>(axataLines.Count);
        var matchedMovementGuids = new HashSet<Guid>();

        foreach (var axataLine in axataLines)
        {
            var candidates =
                (from order in orderLines
                 join shipmentLine in shipmentLines on order.ssip_Guid equals shipmentLine.OrderLineGuid
                 where !matchedMovementGuids.Contains(shipmentLine.MovementGuid) &&
                       string.Equals(
                           NormalizeCode(order.ssip_stok_kod),
                           NormalizeCode(axataLine.StockCode),
                           StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(
                           NormalizeCode(shipmentLine.StockCode),
                           NormalizeCode(axataLine.StockCode),
                           StringComparison.OrdinalIgnoreCase)
                 select new { OrderLine = order, ShipmentLine = shipmentLine })
                .ToArray();

            var exactLineNoCandidate = candidates.FirstOrDefault(candidate =>
                (candidate.OrderLine.ssip_satirno ?? -1) == axataLine.LineNo ||
                candidate.ShipmentLine.LineNo == axataLine.LineNo);
            var oneBasedLineNoCandidate = candidates.FirstOrDefault(candidate =>
                (candidate.OrderLine.ssip_satirno ?? -1) + 1 == axataLine.LineNo ||
                candidate.ShipmentLine.LineNo + 1 == axataLine.LineNo);
            var selected = exactLineNoCandidate
                ?? oneBasedLineNoCandidate
                ?? (candidates.Length == 1 ? candidates[0] : null);

            if (selected is null)
            {
                continue;
            }

            matchedMovementGuids.Add(selected.ShipmentLine.MovementGuid);
            result.Add(new MatchedG02Line(document, axataLine, selected.OrderLine, selected.ShipmentLine));
        }

        return result;
    }

    internal static bool HasG02Marker(string? number, string? uuid) =>
        number?.Trim().StartsWith("FRM", StringComparison.OrdinalIgnoreCase) == true && Guid.TryParse(uuid, out _);

    private static string? BuildG02Warning(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<LinkedWarehouseShipmentLine> shipmentLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> axataLines,
        IReadOnlyCollection<MatchedG02Line> matchedLines)
    {
        if (document.AxataSequenceNo <= 0)
        {
            return "AXATA S16ID bulunamadi; ENT016_MST ack guvenli degil.";
        }

        if (!document.DocumentOrderNo.HasValue || string.IsNullOrWhiteSpace(document.DocumentSerie))
        {
            return "AXATA S16BNUM seri.sira formatinda degil.";
        }

        if (axataLines.Count == 0)
        {
            return "AXATA G02 kabul satiri yok.";
        }

        if (axataLines.All(line => Math.Abs(line.Quantity) <= QuantityTolerance))
        {
            return "AXATA G02 kabul miktarlari sifir.";
        }

        if (orderLines.Count == 0)
        {
            return "Mikro depolar arasi siparis bulunamadi.";
        }

        if (shipmentLines.Count == 0)
        {
            return "Mikroda bu siparise bagli sevk fisi linki bulunamadi.";
        }

        if (matchedLines.Count != axataLines.Count)
        {
            return "AXATA G02 kabul satirlari Mikro siparis ve sevk satirlariyla guvenli eslesmedi.";
        }

        var movementDocumentKeys = matchedLines
            .Select(line => new MikroDocumentKey(line.ShipmentLine.DocumentSerie, line.ShipmentLine.DocumentOrderNo))
            .Distinct()
            .ToArray();

        if (movementDocumentKeys.Length != 1)
        {
            return "AXATA G02 satirlari tek bir Mikro sevk fisiyle eslesmedi.";
        }

        var movementDocumentLines = shipmentLines
            .Where(line =>
                string.Equals(line.DocumentSerie, movementDocumentKeys[0].DocumentSerie, StringComparison.OrdinalIgnoreCase) &&
                line.DocumentOrderNo == movementDocumentKeys[0].DocumentOrderNo)
            .ToArray();

        if (movementDocumentLines.Length != matchedLines.Count)
        {
            return "Mikro sevk fisinin tum satirlari AXATA G02 teslimatiyla eslesmedi.";
        }

        var sourceWarehouseNos = orderLines
            .Select(order => order.ssip_cikdepo ?? 0)
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .ToArray();
        var targetWarehouseNos = orderLines
            .Select(order => order.ssip_girdepo ?? 0)
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .ToArray();

        if (sourceWarehouseNos.Length != 1 || targetWarehouseNos.Length != 1)
        {
            return "Mikro siparis tek kaynak ve tek hedef depo icermiyor.";
        }

        if (document.SourceWarehouseNo > 0 && document.SourceWarehouseNo != sourceWarehouseNos[0])
        {
            return "AXATA kaynak depo bilgisi Mikro siparis kaynak deposuyla uyusmuyor.";
        }

        if (matchedLines.Any(line => line.OrderLine.ssip_kapat_fl == true &&
                                     (line.OrderLine.ssip_teslim_miktar ?? 0d) <= QuantityTolerance))
        {
            return "Mikro siparis satiri kapali gorunuyor ancak teslim miktari yok.";
        }

        var acceptedLines = matchedLines
            .Where(line => line.ShipmentLine.ShippingState == DeliveredToTargetWarehouseState)
            .ToArray();

        if (acceptedLines.Length == matchedLines.Count)
        {
            return acceptedLines.All(line =>
                       !HasQuantityDifference(line.ShipmentLine.ReceivedQuantity, line.AxataLine.Quantity))
                ? "Mikro mal kabul zaten tamamlanmis; duplicate kabul uretilmeden AXATA ack yapilabilir."
                : "Mikro mal kabul zaten tamamlanmis ancak kabul miktari AXATA G02 miktariyla uyusmuyor.";
        }

        if (acceptedLines.Length > 0)
        {
            return "Mikro sevk fisinde kabul edilmis ve bekleyen satirlar karisik; manuel kontrol gerekir.";
        }

        if (matchedLines.Any(line =>
                line.ShipmentLine.ShippingState == DeliveredToTargetWarehouseState ||
                line.ShipmentLine.TransitWarehouseNo != targetWarehouseNos[0]))
        {
            return "Mikro sevk fisi hedef depo icin bekleyen mal kabul durumunda degil.";
        }

        // The acceptance service still verifies the lock and can repair it from a completed submission.
        return matchedLines.Any(x => !HasG02Marker(x.ShipmentLine.DocumentNo, x.ShipmentLine.Description))
            ? WaitingForEDespatch : null;
    }

    private static bool CanAcknowledgeExistingG02Receiving(G02DeliveryAnalysis analysis) =>
        HasPositiveAxataQuantity(analysis.Document) &&
        IsPendingStatus(analysis.Document.Status) &&
        analysis.MatchedLines.Count > 0 &&
        analysis.MatchedLines.All(line =>
            line.ShipmentLine.ShippingState == DeliveredToTargetWarehouseState &&
            !HasQuantityDifference(line.ShipmentLine.ReceivedQuantity, line.AxataLine.Quantity));

    private static AcceptWarehouseReceivingRequest BuildAcceptG02Request(G02DeliveryAnalysis analysis)
    {
        var movementDocumentKey = analysis.MatchedLines
            .Select(line => new MikroDocumentKey(line.ShipmentLine.DocumentSerie, line.ShipmentLine.DocumentOrderNo))
            .Distinct()
            .Single();
        var targetWarehouseNo = analysis.MatchedLines
            .Select(line => line.OrderLine.ssip_girdepo ?? 0)
            .Where(warehouseNo => warehouseNo > 0)
            .Distinct()
            .Single();
        var receivedQuantityByMovementGuid = analysis.MatchedLines
            .GroupBy(line => line.ShipmentLine.MovementGuid)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.AxataLine.Quantity));

        return new AcceptWarehouseReceivingRequest(
            targetWarehouseNo,
            movementDocumentKey.DocumentSerie,
            movementDocumentKey.DocumentOrderNo,
            true,
            analysis.ShipmentLines
                .Where(line =>
                    string.Equals(line.DocumentSerie, movementDocumentKey.DocumentSerie, StringComparison.OrdinalIgnoreCase) &&
                    line.DocumentOrderNo == movementDocumentKey.DocumentOrderNo)
                .OrderBy(line => line.LineNo)
                .Select(line => new AcceptWarehouseReceivingLineRequest(
                    line.MovementGuid,
                    receivedQuantityByMovementGuid.GetValueOrDefault(line.MovementGuid)))
                .ToArray());
    }

    private async Task UpdateG02LinkedOrderDeliveredQuantitiesAsync(
        G02DeliveryAnalysis analysis,
        CancellationToken cancellationToken)
    {
        var acceptedQuantityByOrderLineGuid = analysis.MatchedLines
            .GroupBy(line => line.OrderLine.ssip_Guid)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.AxataLine.Quantity));
        var lineGuids = acceptedQuantityByOrderLineGuid.Keys.ToArray();
        var orderLines = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
            .Where(order => lineGuids.Contains(order.ssip_Guid))
            .ToArrayAsync(cancellationToken);
        var now = DateTime.Now;

        foreach (var orderLine in orderLines)
        {
            var acceptedQuantity = acceptedQuantityByOrderLineGuid.GetValueOrDefault(orderLine.ssip_Guid);
            var totalQuantity = orderLine.ssip_miktar ?? 0d;

            orderLine.ssip_teslim_miktar = totalQuantity > 0d
                ? Math.Min(acceptedQuantity, totalQuantity)
                : acceptedQuantity;
            orderLine.ssip_kapat_fl = totalQuantity > 0d &&
                orderLine.ssip_teslim_miktar >= totalQuantity;
            orderLine.ssip_lastup_user = MikroUserNo;
            orderLine.ssip_lastup_date = now;
            orderLine.ssip_degisti = true;
        }

        await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<C01DeliveryAnalysis> GetC01DocumentAnalysisAsync(
        string documentSerie,
        int documentOrderNo,
        string? status,
        long? axataSequenceNo,
        CancellationToken cancellationToken)
    {
        var normalizedDocumentSerie = NormalizeRequiredDocumentSerie(documentSerie);
        if (documentOrderNo <= 0)
        {
            throw new ArgumentException("Document order no must be greater than zero.", nameof(documentOrderNo));
        }

        var axataDocumentNo = FormatAxataDocumentNo(normalizedDocumentSerie, documentOrderNo);
        var statuses = ResolveOutboundDeliveryStatuses(status);
        var fetchedDocuments = new List<AxataOutboundDeliveryDocument>();

        foreach (var candidateStatus in statuses)
        {
            var documents = await FetchOutboundDeliveriesAsync(
                C01MovementType,
                candidateStatus,
                axataDocumentNo,
                cancellationToken);
            var matches = documents
                .Where(document => MatchesAxataDocument(document, normalizedDocumentSerie, documentOrderNo))
                .Where(document => !axataSequenceNo.HasValue || document.AxataSequenceNo == axataSequenceNo.Value)
                .ToArray();

            fetchedDocuments.AddRange(matches);

            if (matches.Length > 0)
            {
                break;
            }
        }

        var selectedDocument = fetchedDocuments
            .OrderBy(document => document.Status == PendingStatus ? 0 : 1)
            .ThenBy(document => document.AxataSequenceNo)
            .FirstOrDefault();

        if (selectedDocument is null)
        {
            var sequenceDetail = axataSequenceNo.HasValue
                ? $" and AXATA sequence {axataSequenceNo.Value}"
                : string.Empty;
            throw new KeyNotFoundException(
                $"AXATA C01 delivery was not found for document {axataDocumentNo}{sequenceDetail} with status {FormatStatuses(statuses)}.");
        }

        var analyses = await AnalyzeC01DocumentsAsync([selectedDocument], cancellationToken);
        return analyses.Single();
    }

    private async Task<IReadOnlyCollection<C01DeliveryAnalysis>> AnalyzeC01DocumentsAsync(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return Array.Empty<C01DeliveryAnalysis>();
        }

        var parsedDocuments = documents
            .Where(document => document.DocumentOrderNo.HasValue && !string.IsNullOrWhiteSpace(document.DocumentSerie))
            .ToArray();
        var orderLines = Array.Empty<DEPOLAR_ARASI_SIPARISLER>();

        if (parsedDocuments.Length > 0)
        {
            var documentSeries = parsedDocuments
                .Select(document => document.DocumentSerie)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var documentOrderNos = parsedDocuments
                .Select(document => document.DocumentOrderNo!.Value)
                .Distinct()
                .ToArray();

            orderLines = await mikroWriteDbContext.DEPOLAR_ARASI_SIPARISLERs
                .AsNoTracking()
                .Where(order =>
                    order.ssip_iptal != true &&
                    order.ssip_evrakno_seri != null &&
                    documentSeries.Contains(order.ssip_evrakno_seri) &&
                    order.ssip_evrakno_sira.HasValue &&
                    documentOrderNos.Contains(order.ssip_evrakno_sira.Value))
                .ToArrayAsync(cancellationToken);
        }

        var movementLinkCounts = await GetMovementLinkCountsAsync(orderLines, cancellationToken);
        var orderLinesByDocument = orderLines
            .GroupBy(order => new MikroDocumentKey(order.ssip_evrakno_seri ?? string.Empty, order.ssip_evrakno_sira ?? 0))
            .ToDictionary(
                group => group.Key,
                group => group.ToArray());
        var documentsWithoutMikroOrder = documents
            .Where(document =>
                !document.DocumentOrderNo.HasValue ||
                !orderLinesByDocument.ContainsKey(new MikroDocumentKey(
                    document.DocumentSerie,
                    document.DocumentOrderNo.Value)))
            .ToArray();
        var existingShipmentChecks = await GetExistingC01ShipmentChecksAsync(
            documentsWithoutMikroOrder,
            cancellationToken);

        return documents
            .Select(document =>
            {
                var documentOrderLines = document.DocumentOrderNo.HasValue
                    ? orderLinesByDocument.GetValueOrDefault(new MikroDocumentKey(document.DocumentSerie, document.DocumentOrderNo.Value))
                      ?? Array.Empty<DEPOLAR_ARASI_SIPARISLER>()
                    : Array.Empty<DEPOLAR_ARASI_SIPARISLER>();
                var positiveLines = document.Lines
                    .Where(line => line.Quantity > 0d)
                    .ToArray();
                var matchedLines = MatchC01Lines(document, documentOrderLines, positiveLines);
                var existingLinkedMovementLineCount = documentOrderLines
                    .Sum(order => movementLinkCounts.GetValueOrDefault(order.ssip_Guid));
                var existingShipmentCheck = existingShipmentChecks.GetValueOrDefault(
                    document.AxataSequenceNo,
                    C01ExistingShipmentCheck.None);
                var blockingWarning = BuildC01Warning(
                    document,
                    documentOrderLines,
                    positiveLines,
                    matchedLines,
                    existingLinkedMovementLineCount,
                    existingShipmentCheck);
                var canImport = string.IsNullOrWhiteSpace(blockingWarning);
                var warning = blockingWarning ?? BuildC01ImportNotice(documentOrderLines, matchedLines);
                var mikroCheckState = ResolveC01MikroCheckState(
                    document,
                    documentOrderLines,
                    positiveLines,
                    matchedLines,
                    existingLinkedMovementLineCount,
                    canImport,
                    existingShipmentCheck);
                var allowedAction = ResolveC01AllowedAction(
                    document,
                    documentOrderLines,
                    positiveLines,
                    matchedLines,
                    existingLinkedMovementLineCount,
                    canImport,
                    existingShipmentCheck);

                return new C01DeliveryAnalysis(
                    document,
                    new AxataOutboundDeliveryImportDocumentDto(
                        document.AxataSequenceNo,
                        document.AxataDeliveryNo,
                        document.DocumentSerie,
                        document.DocumentOrderNo ?? 0,
                        document.MovementType,
                        document.Status,
                        document.SourceWarehouseNo,
                        document.TargetWarehouseNo,
                        document.AxataDate,
                        document.Lines.Count,
                        document.Lines.Sum(line => line.Quantity),
                        documentOrderLines.Length,
                        documentOrderLines.Sum(order => order.ssip_miktar ?? 0d),
                        documentOrderLines.Sum(order => order.ssip_teslim_miktar ?? 0d),
                        existingLinkedMovementLineCount,
                        canImport,
                        warning,
                        mikroCheckState,
                        allowedAction),
                    matchedLines,
                    mikroCheckState,
                    existingShipmentCheck);
            })
            .ToArray();
    }

    private async Task<Dictionary<Guid, int>> GetWarehouseOrderMovementLinkCountsAsync(
        IReadOnlyCollection<Guid> orderLineGuids,
        CancellationToken cancellationToken)
    {
        var distinctOrderLineGuids = orderLineGuids
            .Where(guid => guid != Guid.Empty)
            .Distinct()
            .ToArray();

        if (distinctOrderLineGuids.Length == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var linkedOrderLineGuids = await mikroWriteDbContext.STOK_HAREKETLERI_EKs
            .AsNoTracking()
            .Where(extra =>
                extra.sth_subesip_uid.HasValue &&
                distinctOrderLineGuids.Contains(extra.sth_subesip_uid.Value))
            .Select(extra => extra.sth_subesip_uid!.Value)
            .ToListAsync(cancellationToken);

        return linkedOrderLineGuids
            .GroupBy(guid => guid)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    private async Task<Dictionary<Guid, int>> GetMovementLinkCountsAsync(
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        CancellationToken cancellationToken)
    {
        var orderLineGuids = orderLines
            .Select(order => order.ssip_Guid)
            .Distinct()
            .ToArray();

        if (orderLineGuids.Length == 0)
        {
            return new Dictionary<Guid, int>();
        }

        var linkedOrderLineGuids = await mikroWriteDbContext.STOK_HAREKETLERI_EKs
            .AsNoTracking()
            .Where(extra =>
                extra.sth_subesip_uid.HasValue &&
                orderLineGuids.Contains(extra.sth_subesip_uid.Value))
            .Select(extra => extra.sth_subesip_uid!.Value)
            .ToListAsync(cancellationToken);

        return linkedOrderLineGuids
            .GroupBy(guid => guid)
            .ToDictionary(group => group.Key, group => group.Count());
    }

    private async Task<Dictionary<long, C01ExistingShipmentCheck>> GetExistingC01ShipmentChecksAsync(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        CancellationToken cancellationToken)
    {
        var eligibleDocuments = documents
            .Where(document =>
                document.AxataSequenceNo > 0 &&
                document.AxataDate.HasValue &&
                document.SourceWarehouseNo > 0 &&
                document.TargetWarehouseNo > 0 &&
                HasPositiveAxataQuantity(document))
            .ToArray();

        if (eligibleDocuments.Length == 0)
        {
            return new Dictionary<long, C01ExistingShipmentCheck>();
        }

        var sourceWarehouseNos = eligibleDocuments
            .Select(document => document.SourceWarehouseNo)
            .Distinct()
            .ToArray();
        var targetWarehouseNos = eligibleDocuments
            .Select(document => document.TargetWarehouseNo)
            .Distinct()
            .ToArray();
        var stockCodes = eligibleDocuments
            .SelectMany(document => document.Lines)
            .Where(line => line.Quantity > QuantityTolerance)
            .Select(line => NormalizeCode(line.StockCode))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var axataDeliveryNos = eligibleDocuments
            .Select(document => NormalizeText(document.AxataDeliveryNo))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var transferDocumentNos = eligibleDocuments
            .Select(document => BuildC01TransferDocumentNo(document.AxataSequenceNo))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (stockCodes.Length == 0)
        {
            return new Dictionary<long, C01ExistingShipmentCheck>();
        }

        var minMovementDate = eligibleDocuments.Min(document => document.AxataDate!.Value).Date.AddDays(-1);
        var latestExpectedDate = eligibleDocuments
            .Max(document => document.AxataDate!.Value)
            .Date
            .AddDays(ExistingShipmentLookupLookAheadDays);
        var maxMovementDateExclusive = (latestExpectedDate > DateTime.Today
                ? latestExpectedDate
                : DateTime.Today)
            .AddDays(1);

        var rows = await mikroWriteDbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_tarih.HasValue &&
                movement.sth_tarih.Value >= minMovementDate &&
                movement.sth_tarih.Value < maxMovementDateExclusive &&
                movement.sth_iptal != true &&
                movement.sth_evraktip == InterWarehouseShipmentDocumentType &&
                movement.sth_tip == InterWarehouseShipmentMovementType &&
                movement.sth_cins == InterWarehouseShipmentMovementGenre &&
                movement.sth_normal_iade == NormalMovement &&
                movement.sth_stok_kod != null &&
                stockCodes.Contains(movement.sth_stok_kod) &&
                movement.sth_cikis_depo_no.HasValue &&
                sourceWarehouseNos.Contains(movement.sth_cikis_depo_no.Value) &&
                ((movement.sth_nakliyedurumu == DeliveredToTargetWarehouseState &&
                  movement.sth_giris_depo_no.HasValue &&
                  targetWarehouseNos.Contains(movement.sth_giris_depo_no.Value)) ||
                 (movement.sth_nakliyedurumu != DeliveredToTargetWarehouseState &&
                  movement.sth_nakliyedeposu.HasValue &&
                  targetWarehouseNos.Contains(movement.sth_nakliyedeposu.Value))) &&
                ((movement.sth_belge_no != null && transferDocumentNos.Contains(movement.sth_belge_no)) ||
                 (movement.sth_aciklama != null && axataDeliveryNos.Contains(movement.sth_aciklama))))
            .Select(movement => new ExistingC01ShipmentCandidateRow(
                movement.sth_evrakno_seri,
                movement.sth_evrakno_sira,
                movement.sth_belge_no,
                movement.sth_tarih,
                movement.sth_aciklama,
                movement.sth_cikis_depo_no ?? 0,
                movement.sth_nakliyedurumu == DeliveredToTargetWarehouseState
                    ? movement.sth_giris_depo_no ?? 0
                    : movement.sth_nakliyedeposu ?? 0,
                movement.sth_stok_kod,
                movement.sth_miktar ?? 0d))
            .ToListAsync(cancellationToken);
        var candidateDocuments = rows
            .GroupBy(row => new
            {
                row.MovementDocumentSerie,
                row.MovementDocumentOrderNo,
                row.MovementDocumentNo,
                MovementDate = row.MovementDate?.Date,
                row.Description,
                row.SourceWarehouseNo,
                row.TargetWarehouseNo
            })
            .Select(group => new ExistingC01ShipmentCandidateDocument(
                group.Key.MovementDocumentSerie,
                group.Key.MovementDocumentOrderNo,
                group.Key.MovementDocumentNo,
                group.Key.MovementDate,
                group.Key.Description,
                group.Key.SourceWarehouseNo,
                group.Key.TargetWarehouseNo,
                group.Count(),
                group.Sum(row => row.Quantity),
                group.Select(row => new ExistingC01ShipmentCandidateLine(
                        NormalizeCode(row.StockCode),
                        row.Quantity))
                    .ToArray()))
            .ToArray();
        var result = new Dictionary<long, C01ExistingShipmentCheck>();

        foreach (var document in eligibleDocuments)
        {
            var scopedCandidates = candidateDocuments
                .Where(candidate =>
                    candidate.SourceWarehouseNo == document.SourceWarehouseNo &&
                    candidate.TargetWarehouseNo == document.TargetWarehouseNo)
                .ToArray();
            var transferDocumentNo = BuildC01TransferDocumentNo(document.AxataSequenceNo);
            var markerCandidates = scopedCandidates
                .Where(candidate => TextEquals(candidate.MovementDocumentNo, transferDocumentNo))
                .ToArray();

            if (markerCandidates.Length > 0)
            {
                var markerMatches = markerCandidates
                    .Where(candidate => ShipmentFingerprintMatches(document, candidate))
                    .ToArray();
                result[document.AxataSequenceNo] = markerMatches.Length > 0
                    ? new C01ExistingShipmentCheck(
                        markerMatches[0],
                        false,
                        markerMatches.Length > 1
                            ? "Ayni AXATA sira kimligiyle birden fazla Mikro sevk fisi bulundu. Yeni fis uretilmeyecek."
                            : null)
                    : new C01ExistingShipmentCheck(
                        null,
                        true,
                        $"{transferDocumentNo} belge numarali Mikro sevki AXATA satir veya miktarlariyla uyusmuyor.");
                continue;
            }

            var legacyMatches = scopedCandidates
                .Where(candidate => TextEquals(candidate.Description, document.AxataDeliveryNo))
                .Where(candidate => ShipmentFingerprintMatches(document, candidate))
                .ToArray();

            if (legacyMatches.Length > 0)
            {
                result[document.AxataSequenceNo] = new C01ExistingShipmentCheck(
                    legacyMatches[0],
                    false,
                    legacyMatches.Length > 1
                        ? "Ayni AXATA evrak iziyle birden fazla Mikro sevk fisi bulundu. Yeni fis uretilmeyecek."
                        : null);
            }
        }

        return result;
    }

    private static IReadOnlyCollection<MatchedC01Line> MatchC01Lines(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines)
    {
        var result = new List<MatchedC01Line>(positiveLines.Count);
        var matchedQuantitiesByOrderLine = new Dictionary<Guid, double>();

        foreach (var axataLine in positiveLines)
        {
            var orderLine = FindC01OrderLine(
                orderLines,
                axataLine,
                matchedQuantitiesByOrderLine);

            if (orderLine is not null)
            {
                result.Add(new MatchedC01Line(document, axataLine, orderLine));
                matchedQuantitiesByOrderLine[orderLine.ssip_Guid] =
                    matchedQuantitiesByOrderLine.GetValueOrDefault(orderLine.ssip_Guid) + axataLine.Quantity;
            }
        }

        return result;
    }

    private static DEPOLAR_ARASI_SIPARISLER? FindC01OrderLine(
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        AxataOutboundDeliveryLine axataLine,
        IReadOnlyDictionary<Guid, double> matchedQuantitiesByOrderLine)
    {
        var sameStockLines = orderLines
            .Where(order => string.Equals(
                NormalizeCode(order.ssip_stok_kod),
                NormalizeCode(axataLine.StockCode),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var exactLineNoCandidate = sameStockLines.FirstOrDefault(order =>
            (order.ssip_satirno ?? -1) == axataLine.LineNo);

        if (exactLineNoCandidate is not null)
        {
            return exactLineNoCandidate;
        }

        var oneBasedLineNoCandidate = sameStockLines.FirstOrDefault(order =>
            (order.ssip_satirno ?? -1) + 1 == axataLine.LineNo);

        if (oneBasedLineNoCandidate is not null)
        {
            return oneBasedLineNoCandidate;
        }

        var safeStockCandidates = sameStockLines
            .Where(order =>
                order.ssip_kapat_fl != true &&
                GetRemainingOrderQuantity(order) -
                matchedQuantitiesByOrderLine.GetValueOrDefault(order.ssip_Guid) + QuantityTolerance >= axataLine.Quantity)
            .ToArray();

        if (safeStockCandidates.Length == 1)
        {
            return safeStockCandidates[0];
        }

        var exactQuantityCandidates = safeStockCandidates
            .Where(order =>
                !HasQuantityDifference(GetRemainingOrderQuantity(order), axataLine.Quantity) ||
                !HasQuantityDifference(order.ssip_miktar ?? 0d, axataLine.Quantity))
            .ToArray();

        return exactQuantityCandidates.Length == 1
            ? exactQuantityCandidates[0]
            : null;
    }

    private static string? BuildC01Warning(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines,
        IReadOnlyCollection<MatchedC01Line> matchedLines,
        int existingLinkedMovementLineCount,
        C01ExistingShipmentCheck existingShipmentCheck)
    {
        if (document.AxataSequenceNo <= 0)
        {
            return "AXATA S06SIRA bulunamadi; ENT006 ack guvenli degil.";
        }

        if (!document.DocumentOrderNo.HasValue || string.IsNullOrWhiteSpace(document.DocumentSerie))
        {
            return "AXATA S06TESL seri.sira formatinda degil.";
        }

        if (document.SourceWarehouseNo <= 0 || document.TargetWarehouseNo <= 0)
        {
            return "AXATA kaynak/hedef depo bilgisi okunamadi.";
        }

        if (IsCancelledOutboundDelivery(document))
        {
            return "AXATA sevki iptal/zero-quantity olarak gorunuyor; Mikro sevk fisi beklenmez.";
        }

        if (positiveLines.Count == 0)
        {
            return "AXATA teslimat satiri yok veya miktarlar sifir.";
        }

        if (orderLines.Count == 0)
        {
            if (existingShipmentCheck.HasConflict)
            {
                return existingShipmentCheck.Detail ??
                       "Ayni AXATA sira kimligiyle Mikro'da farkli satir veya miktarda sevk bulundu; otomatik islem durduruldu.";
            }

            if (existingShipmentCheck.Match is not null)
            {
                return IsCompletedStatus(document.Status)
                    ? "Mikro sevk fisi siparis linki olmadan mevcut ve AXATA status tamamlandi; islem gerekmiyor."
                    : "Mikro sevk fisi siparis linki olmadan mevcut; duplicate fis uretilmeden AXATA ack yapilabilir.";
            }

            if (!document.AxataDate.HasValue)
            {
                return "Mikro siparisi bulunamadi ve AXATA sevk tarihi okunamadi; duplicate kontrolu guvenli yapilamadi.";
            }

            return null;
        }

        if (matchedLines.Count != positiveLines.Count)
        {
            return "AXATA teslimat satirlari Mikro siparis satirlariyla guvenli eslesmedi.";
        }

        if (existingLinkedMovementLineCount > 0)
        {
            return IsCompletedStatus(document.Status)
                ? "Mikro sevk linki mevcut ve AXATA status tamamlandi; islem gerekmiyor."
                : "Mikro sevk linki zaten mevcut; duplicate fis uretilmeden AXATA ack yapilabilir.";
        }

        if (matchedLines.Any(line =>
                line.OrderLine.ssip_girdepo != document.TargetWarehouseNo ||
                line.OrderLine.ssip_cikdepo != document.SourceWarehouseNo))
        {
            return "Mikro siparis depo bilgisi AXATA teslimat deposuyla uyusmuyor.";
        }

        if (matchedLines.Any(line => line.OrderLine.ssip_kapat_fl == true))
        {
            return "Mikro siparis satiri kapali.";
        }

        return null;
    }

    private static string? BuildC01ImportNotice(
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<MatchedC01Line> matchedLines)
    {
        if (orderLines.Count == 0)
        {
            return "Mikro siparisi silinmis. AXATA fiziksel cikisi, siparis baglantisi ve teslim miktari guncellemesi olmadan dogrudan Mikro sevk fisine yazilabilir.";
        }

        return BuildC01OverDeliveryNotice(matchedLines);
    }

    private static string? BuildC01OverDeliveryNotice(
        IReadOnlyCollection<MatchedC01Line> matchedLines)
    {
        var excessQuantity = GetC01OverDeliveryQuantity(matchedLines);
        return excessQuantity <= QuantityTolerance
            ? null
            : $"AXATA fiziksel cikisi Mikro siparis kalanini {FormatQuantity(excessQuantity)} miktar asiyor. Tam AXATA miktari Mikro sevk fisine yazilacak; siparis teslim miktari siparis miktarinda kapatilacak.";
    }

    internal static double GetC01OverDeliveryQuantity(
        IReadOnlyCollection<MatchedC01Line> matchedLines) =>
        matchedLines
            .GroupBy(line => line.OrderLine.ssip_Guid)
            .Sum(group =>
            {
                var remainingQuantity = Math.Max(0d, GetRemainingOrderQuantity(group.First().OrderLine));
                return Math.Max(0d, group.Sum(line => line.AxataLine.Quantity) - remainingQuantity);
            });

    private static bool CanReconcileExistingC01Shipment(C01DeliveryAnalysis analysis) =>
        !IsCancelledOutboundDelivery(analysis.Document) &&
        HasPositiveAxataQuantity(analysis.Document) &&
        IsPendingStatus(analysis.Document.Status) &&
        analysis.ImportDto.ExistingLinkedMovementLineCount > 0 &&
        analysis.MatchedLines.Count > 0 &&
        analysis.MatchedLines.Count == analysis.Document.Lines.Count(line => line.Quantity > QuantityTolerance);

    private static bool CanAcknowledgeExistingUnlinkedC01Shipment(C01DeliveryAnalysis analysis) =>
        !IsCancelledOutboundDelivery(analysis.Document) &&
        HasPositiveAxataQuantity(analysis.Document) &&
        IsPendingStatus(analysis.Document.Status) &&
        !analysis.ExistingShipmentCheck.HasConflict &&
        analysis.ExistingShipmentCheck.Match is not null;

    private static string ResolveC01MikroCheckState(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines,
        IReadOnlyCollection<MatchedC01Line> matchedLines,
        int existingLinkedMovementLineCount,
        bool canImport,
        C01ExistingShipmentCheck existingShipmentCheck)
    {
        if (IsCancelledOutboundDelivery(document))
        {
            return "CancelledInAxata";
        }

        if (positiveLines.Count == 0)
        {
            return "EmptyAxataDelivery";
        }

        if (existingLinkedMovementLineCount > 0)
        {
            return IsCompletedStatus(document.Status)
                ? "Synchronized"
                : "MikroShipmentExistsPendingAck";
        }

        if (existingShipmentCheck.Match is not null)
        {
            return IsCompletedStatus(document.Status)
                ? "Synchronized"
                : "MikroShipmentExistsPendingAck";
        }

        if (existingShipmentCheck.HasConflict)
        {
            return "ExistingMikroShipmentConflict";
        }

        if (canImport)
        {
            return orderLines.Count == 0
                ? "OrderMissingReadyForImport"
                : "ReadyForImport";
        }

        if (orderLines.Count == 0)
        {
            return "OrderNotFound";
        }

        if (matchedLines.Count != positiveLines.Count)
        {
            return "OrderLineMismatch";
        }

        return "Blocked";
    }

    private static string ResolveC01AllowedAction(
        AxataOutboundDeliveryDocument document,
        IReadOnlyCollection<DEPOLAR_ARASI_SIPARISLER> orderLines,
        IReadOnlyCollection<AxataOutboundDeliveryLine> positiveLines,
        IReadOnlyCollection<MatchedC01Line> matchedLines,
        int existingLinkedMovementLineCount,
        bool canImport,
        C01ExistingShipmentCheck existingShipmentCheck)
    {
        if (canImport)
        {
            return orderLines.Count == 0
                ? "ImportWithoutOrder"
                : "ImportToMikro";
        }

        if (IsCompletedStatus(document.Status) && existingLinkedMovementLineCount > 0)
        {
            return "NoAction";
        }

        var canReconcile =
            !IsCancelledOutboundDelivery(document) &&
            HasPositiveAxataQuantity(document) &&
            IsPendingStatus(document.Status) &&
            existingLinkedMovementLineCount > 0 &&
            matchedLines.Count > 0 &&
            matchedLines.Count == positiveLines.Count;

        if (!IsCancelledOutboundDelivery(document) &&
            HasPositiveAxataQuantity(document) &&
            IsPendingStatus(document.Status) &&
            !existingShipmentCheck.HasConflict &&
            existingShipmentCheck.Match is not null)
        {
            return "ReconcileAndAcknowledge";
        }

        return canReconcile
            ? "ReconcileAndAcknowledge"
            : "InspectOnly";
    }

    private static AxataPendingOutboundDeliveryDto ToPendingOutboundDeliveryDto(C01DeliveryAnalysis analysis) =>
        new(
            analysis.Document.MovementType,
            analysis.Document.Status,
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo,
            analysis.Document.SourceWarehouseNo,
            analysis.Document.TargetWarehouseNo,
            analysis.Document.AxataDate,
            analysis.Document.Lines.Count,
            analysis.Document.Lines.Sum(line => line.Quantity),
            analysis.ImportDto.MikroOrderLineCount,
            analysis.ImportDto.MikroOrderQuantity,
            analysis.ImportDto.MikroDeliveredQuantity,
            analysis.ImportDto.ExistingLinkedMovementLineCount,
            analysis.MikroCheckState,
            analysis.ImportDto.CanImport ||
            CanReconcileExistingC01Shipment(analysis) ||
            CanAcknowledgeExistingUnlinkedC01Shipment(analysis),
            analysis.ImportDto.Warning,
            analysis.Document.ShipmentState,
            IsCancelledOutboundDelivery(analysis.Document),
            NormalizeNullableValue(analysis.Document.CancellationCode));

    private static AxataPendingOutboundDeliveryDto ToQueueOnlyPendingDto(AxataOutboundDeliveryDocument document) =>
        new(
            document.MovementType,
            document.Status,
            document.AxataSequenceNo,
            document.AxataDeliveryNo,
            document.DocumentSerie,
            document.DocumentOrderNo,
            document.SourceWarehouseNo,
            document.TargetWarehouseNo,
            document.AxataDate,
            document.Lines.Count,
            document.Lines.Sum(line => line.Quantity),
            0,
            0d,
            0d,
            0,
            "PendingInAxataQueue",
            false,
            "Bu hareket tipi icin Mikro fis eslesmesi bu endpointte kontrol edilmiyor; AXATA status 0 oldugu icin worker tamamlamamis kabul edilir.",
            document.ShipmentState,
            IsCancelledOutboundDelivery(document),
            NormalizeNullableValue(document.CancellationCode));

    private static AxataOutboundDeliveryQueueDocumentDto ToQueuePreviewDocumentDto(
        AxataOutboundDeliveryDocument document,
        bool hasLiveImport) =>
        new(
            document.AxataSequenceNo,
            document.AxataDeliveryNo,
            document.DocumentSerie,
            document.DocumentOrderNo,
            document.MovementType,
            document.Status,
            document.SourceWarehouseNo,
            document.TargetWarehouseNo,
            document.AxataDate,
            document.Lines.Count,
            document.Lines.Sum(line => line.Quantity),
            hasLiveImport,
            GetOutboundDeliveryImportHandling(document.MovementType, hasLiveImport),
            hasLiveImport
                ? $"Detayli import uygunlugu icin {GetOutboundDeliveryImportRouteCode(document.MovementType)} preview endpoint'i kullanilmalidir."
                : "Bu hareket tipi icin Mikro import/ack endpoint'i henuz acik degildir.");

    private static bool HasLiveOutboundDeliveryImport(string movementType) =>
        AuditMovementTypes.Any(type => type.Equals(movementType, StringComparison.OrdinalIgnoreCase));

    private static string GetOutboundDeliveryImportRouteCode(string movementType) =>
        movementType.Equals(C04LegacyMovementType, StringComparison.OrdinalIgnoreCase)
            ? "c04"
            : movementType.ToLowerInvariant();

    private static string GetOutboundDeliveryImportHandling(string movementType, bool hasLiveImport)
    {
        if (!hasLiveImport)
        {
            return "LiveQueuePreviewOnly";
        }

        return movementType.ToUpperInvariant() switch
        {
            C01MovementType => "LiveInterWarehouseShipmentImport",
            C02MovementType => "LiveCompanyShipmentImport",
            C03MovementType => "LiveLegacyCompanyReturnImport",
            C04LegacyMovementType => "LiveLegacyTransferImport",
            _ => "LiveImportAvailable"
        };
    }

    internal static CreateInterWarehouseShipmentRequest BuildCreateShipmentRequest(
        C01DeliveryAnalysis analysis,
        Guid requestedByUserId,
        string? dateMode = null,
        DateTime? movementDate = null,
        DateTime? documentDate = null)
    {
        var shipmentDates = ResolveC01ShipmentDates(
            analysis.Document.AxataDate,
            dateMode,
            movementDate,
            documentDate);
        var hasLinkedOrder = analysis.MatchedLines.Count > 0;
        var lines = hasLinkedOrder
            ? analysis.MatchedLines
                .OrderBy(line => line.AxataLine.LineNo)
                .Select(line => new CreateInterWarehouseShipmentLineRequest(
                    line.AxataLine.StockCode,
                    line.AxataLine.Quantity,
                    line.OrderLine.ssip_Guid,
                    line.OrderLine.ssip_b_fiyat ?? 0d,
                    line.OrderLine.ssip_birim_pntr ?? 1,
                    analysis.Document.AxataDeliveryNo,
                    null,
                    0,
                    line.OrderLine.ssip_projekodu,
                    null,
                    line.OrderLine.ssip_sormerkezi))
                .ToArray()
            : analysis.Document.Lines
                .Where(line => line.Quantity > QuantityTolerance)
                .OrderBy(line => line.LineNo)
                .Select(line => new CreateInterWarehouseShipmentLineRequest(
                    line.StockCode,
                    line.Quantity,
                    WarehouseOrderLineGuid: null,
                    UnitPrice: 0d,
                    UnitPointer: 1,
                    Description: analysis.Document.AxataDeliveryNo))
                .ToArray();

        return new(
            analysis.Document.SourceWarehouseNo,
            analysis.Document.TargetWarehouseNo,
            TransitWarehouseNo,
            shipmentDates.MovementDate,
            shipmentDates.DocumentDate,
            hasLinkedOrder ? "" : BuildC01TransferDocumentNo(analysis.Document.AxataSequenceNo),
            analysis.Document.AxataDeliveryNo,
            lines,
            hasLinkedOrder,
            ClientRequestId: BuildC01ClientRequestId(analysis.Document.AxataSequenceNo),
            RequestedByUserId: requestedByUserId,
            AllowLinkedOrderOverDelivery: hasLinkedOrder,
            DisableAutomaticWarehouseOrderCreation: !hasLinkedOrder);
    }

    internal static Guid BuildC01ClientRequestId(long axataSequenceNo)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"Furpa:Axata:C01:{axataSequenceNo}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    internal static string BuildC01TransferDocumentNo(long axataSequenceNo)
    {
        var value = $"C01-{axataSequenceNo}";
        if (value.Length <= 16)
        {
            return value;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(value));
        return $"C01-{Convert.ToHexString(hash.AsSpan(0, 6))}";
    }

    private static string BuildC01ShipmentCreatedMessage(
        C01DeliveryAnalysis analysis,
        bool acknowledged,
        bool documentScoped)
    {
        var prefix = documentScoped ? "Belge bazli Mikro sevk fisi" : "Mikro sevk fisi";
        var statusMessage = acknowledged
            ? "olusturuldu ve AXATA ENT006.S06STAT=1 yapildi."
            : "olusturuldu; AXATA ack istenmedigi icin status degistirilmedi.";
        if (analysis.MatchedLines.Count == 0)
        {
            return $"{prefix} siparis baglantisi olmadan tam AXATA fiziksel cikis miktariyla {statusMessage}";
        }

        var excessQuantity = GetC01OverDeliveryQuantity(analysis.MatchedLines);

        return excessQuantity <= QuantityTolerance
            ? $"{prefix} {statusMessage}"
            : $"{prefix} tam AXATA fiziksel cikis miktariyla {statusMessage} Siparis kalanini asan miktar: {FormatQuantity(excessQuantity)}.";
    }

    private static C01ShipmentDates ResolveC01ShipmentDates(
        DateTime? axataDate,
        string? dateMode,
        DateTime? movementDate,
        DateTime? documentDate)
    {
        var normalizedDateMode = NormalizeQueryValue(dateMode)?.ToLowerInvariant();

        var resolvedMovementDate = normalizedDateMode switch
        {
            null or "" or "today" or "bugun" or "current" or "api-date" =>
                DateTime.Today,
            "axata" or "axata-date" or "teslimat" or "teslimat-tarihi" =>
                (axataDate ?? DateTime.Today).Date,
            "custom" or "manual" or "elle" =>
                (movementDate ?? documentDate)?.Date
                    ?? throw new ArgumentException(
                        "MovementDate is required when C01 import DateMode is custom/manual/elle.",
                        nameof(movementDate)),
            _ => throw new ArgumentException(
                "DateMode must be one of: today/bugun, axata, custom/manual/elle.",
                nameof(dateMode))
        };

        return new C01ShipmentDates(
            resolvedMovementDate,
            (documentDate ?? resolvedMovementDate).Date);
    }

    private sealed record C01ShipmentDates(DateTime MovementDate, DateTime DocumentDate);

    private static CreateCompanyMovementRequest BuildCreateCompanyShipmentRequest(
        C02DeliveryAnalysis analysis,
        Guid requestedByUserId) =>
        new(
            analysis.WarehouseNo,
            analysis.CustomerCode,
            DateTime.Today,
            analysis.Document.AxataDate ?? DateTime.Today,
            analysis.Document.AxataDeliveryNo,
            FormatAxataDocumentNo(
                analysis.Document.DocumentSerie,
                analysis.Document.DocumentOrderNo ?? 0),
            analysis.MatchedLines
                .OrderBy(line => line.OrderLine.sip_satirno ?? line.AxataLine.LineNo)
                .Select(line => new CreateCompanyMovementLineRequest(
                    line.AxataLine.StockCode,
                    line.AxataLine.Quantity,
                    line.OrderLine.sip_b_fiyat ?? 0d,
                    line.OrderLine.sip_birim_pntr ?? 1,
                    null,
                    null,
                    0,
                    line.OrderLine.sip_projekodu,
                    null,
                    null,
                    line.OrderLine.sip_Guid))
                .ToArray(),
            RequestedByUserId: requestedByUserId);

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchPendingOutboundDeliveriesAsync(
        string movementType,
        CancellationToken cancellationToken) =>
        await FetchOutboundDeliveriesAsync(movementType, PendingStatus, null, cancellationToken);

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchPendingOutboundDeliveriesAsync(
        string movementType,
        DateTime? minimumAxataDate,
        CancellationToken cancellationToken)
    {
        if (minimumAxataDate.HasValue && axataDbContext is not null)
        {
            try
            {
                return await FetchOutboundDeliveriesFromAxataDbForAuditAsync(
                    movementType,
                    [PendingStatus],
                    minimumAxataDate.Value.Date,
                    DateTime.Today,
                    Array.Empty<int>(),
                    null,
                    null,
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(
                    exception,
                    "AXATA {MovementType} recent delivery SQL fetch failed; WCF fallback will be used.",
                    movementType);
            }
        }

        return await FetchPendingOutboundDeliveriesAsync(movementType, cancellationToken);
    }

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchPendingInboundDeliveriesAsync(
        string movementType,
        CancellationToken cancellationToken) =>
        await FetchInboundDeliveriesAsync(movementType, PendingStatus, null, cancellationToken);

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchPendingInboundDeliveriesAsync(
        string movementType,
        DateTime? minimumAxataDate,
        CancellationToken cancellationToken)
    {
        if (minimumAxataDate.HasValue && axataDbContext is not null)
        {
            try
            {
                return await FetchPendingInboundDeliveriesFromAxataDbAsync(
                    movementType,
                    minimumAxataDate.Value.Date,
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(
                    exception,
                    "AXATA {MovementType} recent inbound delivery SQL fetch failed; WCF fallback will be used.",
                    movementType);
            }
        }

        return await FetchPendingInboundDeliveriesAsync(movementType, cancellationToken);
    }

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchPendingInboundDeliveriesFromAxataDbAsync(
        string movementType,
        DateTime minimumAxataDate,
        CancellationToken cancellationToken)
    {
        if (axataDbContext is null)
        {
            return Array.Empty<AxataOutboundDeliveryDocument>();
        }

        var minimumDateKey = ToAxataDateKey(minimumAxataDate);
        var maximumDateKey = ToAxataDateKey(DateTime.Today);
        var headers = await axataDbContext.ENT016_MSTs
            .AsNoTracking()
            .Where(header =>
                header.S16HKOD == movementType &&
                header.S16STAT.HasValue &&
                header.S16STAT.Value == 0m &&
                header.S16ITAR.HasValue &&
                header.S16ITAR.Value >= minimumDateKey &&
                header.S16ITAR.Value <= maximumDateKey)
            .OrderBy(header => header.S16ID)
            .Select(header => new AxataInboundDeliveryHeaderRow(
                header.S16ID,
                header.S16STAT,
                header.S16HKOD,
                header.S16BNUM,
                header.S16FIRM,
                header.S16ITAR))
            .ToListAsync(cancellationToken);

        if (headers.Count == 0)
        {
            return Array.Empty<AxataOutboundDeliveryDocument>();
        }

        var deliveryNos = headers
            .Select(header => NormalizeQueryValue(header.AxataDeliveryNo))
            .Where(deliveryNo => !string.IsNullOrWhiteSpace(deliveryNo))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var lineRows = deliveryNos.Length == 0
            ? []
            : await axataDbContext.ENT016s
                .AsNoTracking()
                .Where(line =>
                    line.S16HKOD == movementType &&
                    line.S16BNUM != null &&
                    deliveryNos.Contains(line.S16BNUM.Trim()))
                .Select(line => new AxataInboundDeliveryLineRow(
                    line.S16BNUM ?? string.Empty,
                    line.S16KALN,
                    line.S16SKU,
                    line.S16FIRM,
                    line.S16MIKT,
                    line.S16ITAR))
                .ToListAsync(cancellationToken);

        var linesByDeliveryNo = lineRows
            .Where(line => !string.IsNullOrWhiteSpace(line.AxataDeliveryNo))
            .GroupBy(line => line.AxataDeliveryNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Where(line => !string.IsNullOrWhiteSpace(line.LineNo) && !string.IsNullOrWhiteSpace(line.StockCode))
                    .Select(line => new AxataOutboundDeliveryLine(
                        ParseInt(line.LineNo ?? string.Empty) ?? 0,
                        line.StockCode!.Trim(),
                        line.Quantity.HasValue ? (double)line.Quantity.Value : 0d))
                    .ToArray() as IReadOnlyCollection<AxataOutboundDeliveryLine>,
                StringComparer.OrdinalIgnoreCase);

        var firstLineByDeliveryNo = lineRows
            .Where(line => !string.IsNullOrWhiteSpace(line.AxataDeliveryNo))
            .GroupBy(line => line.AxataDeliveryNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        return headers
            .Where(header => !string.IsNullOrWhiteSpace(header.AxataDeliveryNo))
            .Select(header =>
            {
                var axataDeliveryNo = header.AxataDeliveryNo!.Trim();
                var firstLine = firstLineByDeliveryNo.GetValueOrDefault(axataDeliveryNo);
                var (documentSerie, documentOrderNo) = ParseAxataDeliveryNo(axataDeliveryNo);
                var sourceCode = FirstNonEmpty(header.SourceWarehouseNo, firstLine?.SourceWarehouseNo);

                return new AxataOutboundDeliveryDocument(
                    header.AxataSequenceNo,
                    axataDeliveryNo,
                    documentSerie,
                    documentOrderNo,
                    FirstNonEmpty(header.MovementType, movementType),
                    FirstNonEmpty(FormatDecimal(header.Status), PendingStatus),
                    string.Empty,
                    string.Empty,
                    ParseInt(sourceCode) ?? 0,
                    0,
                    ParseDate(FirstNonEmpty(
                        FormatDecimal(header.AxataDateKey),
                        FormatDecimal(firstLine?.AxataDateKey))),
                    linesByDeliveryNo.GetValueOrDefault(axataDeliveryNo) ?? Array.Empty<AxataOutboundDeliveryLine>())
                {
                    SourceCode = NormalizeQueryValue(sourceCode)
                };
            })
            .OrderBy(document => document.AxataSequenceNo)
            .ToArray();
    }

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchInboundDeliveriesAsync(
        string movementType,
        string status,
        string? orderNumber,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration(requireExtendedEndpoint: false);
        var client = CreateMainClient(configuration.MainEndpointUrl);
        AxataMain.getInboundDelivery_Res response;

        try
        {
            response = await client
                .getInboundDeliveryListAsync(
                    new AxataMain.getInboundDelivery_Req(
                        configuration.Username,
                        configuration.Password,
                        new AxataMain.InboundDeliveryQuery
                        {
                            CompanyCode = CompanyCode,
                            WarehouseCode = WarehouseCode,
                            OrderNumber = NormalizeQueryValue(orderNumber),
                            Firma = string.Empty,
                            MovementType = movementType,
                            Type = string.Empty,
                            Status = status
                        }))
                .WaitAsync(cancellationToken);

            CloseWcfClient(client);
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }

        var serviceResponse = ToAxataServiceResponse(response.state, response.message);

        if (!serviceResponse.IsSuccess)
        {
            throw new InvalidOperationException(
                $"AXATA {InboundDeliveryFetchOperationName} failed: {serviceResponse.Message}");
        }

        return MapInboundDeliveryDocuments(response.InboundDeliveryList, movementType);
    }

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchOutboundDeliveriesAsync(
        string movementType,
        string status,
        string? orderNumber,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration(requireExtendedEndpoint: false);
        var client = CreateMainClient(configuration.MainEndpointUrl);
        AxataMain.getOutboundDelivery_Res response;

        try
        {
            response = await client
                .getOutBoundDeliveryListAsync(
                    new AxataMain.getOutboundDelivery_Req(
                        configuration.Username,
                        configuration.Password,
                        new AxataMain.OutboundDeliveryQuery
                        {
                            CompanyCode = CompanyCode,
                            WarehouseCode = WarehouseCode,
                            OrderNumber = NormalizeQueryValue(orderNumber),
                            Firma = string.Empty,
                            MovementType = movementType,
                            Status = status,
                            YuklemeNo = string.Empty,
                            Type = string.Empty
                        }))
                .WaitAsync(cancellationToken);

            CloseWcfClient(client);
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }

        var serviceResponse = ToAxataServiceResponse(response.state, response.message);

        if (!serviceResponse.IsSuccess)
        {
            throw new InvalidOperationException(
                $"AXATA {FetchOperationName} failed: {serviceResponse.Message}");
        }

        return MapOutboundDeliveryDocuments(response.OutboundDeliveryList, movementType);
    }

    private async Task<OutboundDeliveryAuditFetchResult> TryFetchOutboundDeliveriesForAuditAsync(
        string movementType,
        IReadOnlyCollection<string> statuses,
        DateTime startDate,
        DateTime endDate,
        IReadOnlyCollection<int> sourceWarehouseNos,
        string? documentSerie,
        int? documentOrderNo,
        CancellationToken cancellationToken)
    {
        if (axataDbContext is not null)
        {
            try
            {
                return new OutboundDeliveryAuditFetchResult(
                    true,
                    await FetchOutboundDeliveriesFromAxataDbForAuditAsync(
                        movementType,
                        statuses,
                        startDate,
                        endDate,
                        sourceWarehouseNos,
                        documentSerie,
                        documentOrderNo,
                        cancellationToken),
                    null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var fallback = await TryFetchOutboundDeliveriesFromWcfForAuditAsync(
                    movementType,
                    statuses,
                    startDate,
                    endDate,
                    sourceWarehouseNos,
                    documentSerie,
                    documentOrderNo,
                    cancellationToken);

                return fallback with
                {
                    IsSuccess = false,
                    ErrorMessage = fallback.ErrorMessage is null
                        ? $"AXATA SQL fetch failed and WCF fallback was used: {exception.Message}"
                        : $"AXATA SQL fetch failed: {exception.Message}; WCF fallback also reported: {fallback.ErrorMessage}"
                };
            }
        }

        return await TryFetchOutboundDeliveriesFromWcfForAuditAsync(
            movementType,
            statuses,
            startDate,
            endDate,
            sourceWarehouseNos,
            documentSerie,
            documentOrderNo,
            cancellationToken);
    }

    private async Task<IReadOnlyCollection<AxataOutboundDeliveryDocument>> FetchOutboundDeliveriesFromAxataDbForAuditAsync(
        string movementType,
        IReadOnlyCollection<string> statuses,
        DateTime startDate,
        DateTime endDate,
        IReadOnlyCollection<int> sourceWarehouseNos,
        string? documentSerie,
        int? documentOrderNo,
        CancellationToken cancellationToken)
    {
        if (axataDbContext is null)
        {
            return Array.Empty<AxataOutboundDeliveryDocument>();
        }

        var statusValues = statuses
            .Select(status => decimal.Parse(status, NumberStyles.Integer, CultureInfo.InvariantCulture))
            .Distinct()
            .ToArray();
        var startDateKey = ToAxataDateKey(startDate);
        var endDateKey = ToAxataDateKey(endDate);
        var sourceWarehouseCodes = sourceWarehouseNos
            .Where(warehouseNo => warehouseNo > 0)
            .Select(warehouseNo => warehouseNo.ToString(CultureInfo.InvariantCulture))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var normalizedDocumentSerie = NormalizeQueryValue(documentSerie);
        var exactDocumentNo = !string.IsNullOrWhiteSpace(normalizedDocumentSerie) && documentOrderNo.HasValue
            ? FormatAxataDocumentNo(normalizedDocumentSerie, documentOrderNo.Value)
            : string.Empty;
        var documentSeriePrefix = string.IsNullOrWhiteSpace(normalizedDocumentSerie)
            ? string.Empty
            : $"{normalizedDocumentSerie}.";

        var query = axataDbContext.ENT006s
            .AsNoTracking()
            .Where(header =>
                header.S06SKOD == CompanyCode &&
                header.S06OHTP == movementType &&
                header.S06ITAR.HasValue &&
                header.S06ITAR.Value >= startDateKey &&
                header.S06ITAR.Value <= endDateKey &&
                header.S06STAT.HasValue &&
                statusValues.Contains(header.S06STAT.Value));

        if (sourceWarehouseCodes.Length > 0)
        {
            query = query.Where(header =>
                header.S06FIRM != null &&
                sourceWarehouseCodes.Contains(header.S06FIRM));
        }

        if (!string.IsNullOrWhiteSpace(exactDocumentNo))
        {
            query = query.Where(header => header.S06TESL != null && header.S06TESL == exactDocumentNo);
        }
        else if (!string.IsNullOrWhiteSpace(documentSeriePrefix))
        {
            query = query.Where(header => header.S06TESL != null && header.S06TESL.StartsWith(documentSeriePrefix));
        }

        var headers = await query
            .OrderBy(header => header.S06SIRA)
            .Select(header => new AxataAuditOutboundDeliveryHeaderRow(
                header.S06SIRA,
                header.S06TESL ?? string.Empty,
                header.S06OHTP ?? movementType,
                header.S06STAT,
                header.S06STTU,
                header.S06IPTKOD,
                header.S06FIRM,
                header.S06TFIR,
                header.S06ITAR))
            .ToListAsync(cancellationToken);

        if (headers.Count == 0)
        {
            return Array.Empty<AxataOutboundDeliveryDocument>();
        }

        var deliveryNos = headers
            .Select(header => header.AxataDeliveryNo.Trim())
            .Where(deliveryNo => !string.IsNullOrWhiteSpace(deliveryNo))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        List<AxataAuditOutboundDeliveryLineRow> lineRows;
        if (deliveryNos.Length == 0)
        {
            lineRows = [];
        }
        else
        {
            lineRows = await axataDbContext.ENT007s
                .AsNoTracking()
                .Where(line =>
                    line.S07SIRK == CompanyCode &&
                    line.S07TESL != null &&
                    deliveryNos.Contains(line.S07TESL))
                .Select(line => new AxataAuditOutboundDeliveryLineRow(
                    line.S07TESL ?? string.Empty,
                    line.S07KALN,
                    line.S07SKOD,
                    line.S07MIKT))
                .ToListAsync(cancellationToken);
        }

        var linesByDeliveryNo = lineRows
            .Where(line => !string.IsNullOrWhiteSpace(line.AxataDeliveryNo))
            .GroupBy(line => line.AxataDeliveryNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Where(line => !string.IsNullOrWhiteSpace(line.LineNo) && !string.IsNullOrWhiteSpace(line.StockCode))
                    .Select(line => new AxataOutboundDeliveryLine(
                        ParseInt(line.LineNo ?? string.Empty) ?? 0,
                        line.StockCode!.Trim(),
                        line.Quantity.HasValue ? (double)line.Quantity.Value : 0d))
                    .ToArray() as IReadOnlyCollection<AxataOutboundDeliveryLine>,
                StringComparer.OrdinalIgnoreCase);

        return headers
            .Select(header =>
            {
                var axataDeliveryNo = header.AxataDeliveryNo.Trim();
                var (serie, orderNo) = ParseAxataDeliveryNo(axataDeliveryNo);

                return new AxataOutboundDeliveryDocument(
                    header.AxataSequenceNo,
                    axataDeliveryNo,
                    serie,
                    orderNo,
                    FirstNonEmpty(header.MovementType, movementType),
                    FirstNonEmpty(FormatDecimal(header.Status), PendingStatus),
                    NormalizeQueryValue(header.ShipmentState),
                    NormalizeQueryValue(header.CancellationCode),
                    ParseInt(header.SourceWarehouseNo ?? string.Empty) ?? 0,
                    ParseInt(header.TargetWarehouseNo ?? string.Empty) ?? 0,
                    ParseDate(FormatDecimal(header.AxataDateKey)),
                    linesByDeliveryNo.GetValueOrDefault(axataDeliveryNo) ?? Array.Empty<AxataOutboundDeliveryLine>())
                {
                    SourceCode = NormalizeQueryValue(header.SourceWarehouseNo),
                    TargetCode = NormalizeQueryValue(header.TargetWarehouseNo)
                };
            })
            .OrderBy(document => document.AxataSequenceNo)
            .ToArray();
    }

    private async Task<OutboundDeliveryAuditFetchResult> TryFetchOutboundDeliveriesFromWcfForAuditAsync(
        string movementType,
        IReadOnlyCollection<string> statuses,
        DateTime startDate,
        DateTime endDate,
        IReadOnlyCollection<int> sourceWarehouseNos,
        string? documentSerie,
        int? documentOrderNo,
        CancellationToken cancellationToken)
    {
        if (sourceWarehouseNos.Count == 0)
        {
            return new OutboundDeliveryAuditFetchResult(
                true,
                Array.Empty<AxataOutboundDeliveryDocument>(),
                null);
        }

        var documents = new List<AxataOutboundDeliveryDocument>();
        var errors = new List<string>();
        var sourceWarehouseNoSet = sourceWarehouseNos
            .Where(warehouseNo => warehouseNo > 0)
            .ToHashSet();
        var normalizedDocumentSerie = NormalizeQueryValue(documentSerie);

        foreach (var status in statuses)
        {
            try
            {
                documents.AddRange(await FetchOutboundDeliveriesAsync(
                    movementType,
                    status,
                    null,
                    cancellationToken));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                errors.Add($"status {status}: {exception.Message}");
            }
        }

        return new OutboundDeliveryAuditFetchResult(
            errors.Count == 0,
            documents
                .Where(document => IsInsideDateRange(document.AxataDate, startDate, endDate))
                .Where(document => sourceWarehouseNoSet.Count == 0 || sourceWarehouseNoSet.Contains(document.SourceWarehouseNo))
                .Where(document => MatchesAuditDocumentFilter(document, normalizedDocumentSerie, documentOrderNo))
                .OrderBy(document => document.Status)
                .ThenBy(document => document.AxataSequenceNo)
                .ToArray(),
            errors.Count == 0 ? null : string.Join("; ", errors));
    }

    private async Task AcknowledgeOutboundDeliveryAsync(
        long axataSequenceNo,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration(requireExtendedEndpoint: true);
        var client = CreateExtClient(configuration.ExtendedEndpointUrl);
        AxataExt.updIntegrationTable_Res response;

        try
        {
            response = await client
                .updIntegrationTableAsync(
                    new AxataExt.updIntegrationTable_Req(
                        configuration.Username,
                        configuration.Password,
                        new AxataExt.IntegrationTable
                        {
                            TableName = "ENT006",
                            UpdateField = "S06STAT",
                            UpdateValue = CompletedStatus,
                            IDField = "S06SIRA",
                            IDValues = new AxataExt.IDList
                            {
                                axataSequenceNo.ToString(CultureInfo.InvariantCulture)
                            }
                        }))
                .WaitAsync(cancellationToken);

            CloseWcfClient(client);
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }

        var serviceResponse = ToAxataServiceResponse(response.state, response.message);

        if (!serviceResponse.IsSuccess)
        {
            throw new InvalidOperationException(
                $"AXATA {AckOperationName} failed: {serviceResponse.Message}");
        }
    }

    private async Task AcknowledgeInboundDeliveryAsync(
        long axataSequenceNo,
        CancellationToken cancellationToken)
    {
        var configuration = GetRequiredConfiguration(requireExtendedEndpoint: true);
        var client = CreateExtClient(configuration.ExtendedEndpointUrl);
        AxataExt.updIntegrationTable_Res response;

        try
        {
            response = await client
                .updIntegrationTableAsync(
                    new AxataExt.updIntegrationTable_Req(
                        configuration.Username,
                        configuration.Password,
                        new AxataExt.IntegrationTable
                        {
                            TableName = "ENT016_MST",
                            UpdateField = "S16STAT",
                            UpdateValue = CompletedStatus,
                            IDField = "S16ID",
                            IDValues = new AxataExt.IDList
                            {
                                axataSequenceNo.ToString(CultureInfo.InvariantCulture)
                            }
                        }))
                .WaitAsync(cancellationToken);

            CloseWcfClient(client);
        }
        catch
        {
            AbortWcfClient(client);
            throw;
        }

        var serviceResponse = ToAxataServiceResponse(response.state, response.message);

        if (!serviceResponse.IsSuccess)
        {
            throw new InvalidOperationException(
                $"AXATA {AckOperationName} failed: {serviceResponse.Message}");
        }
    }

    private AxataOutboundDeliveryConfiguration GetRequiredConfiguration(bool requireExtendedEndpoint)
    {
        var currentOptions = options.CurrentValue;

        if (string.IsNullOrWhiteSpace(currentOptions.MainEndpointUrl))
        {
            throw new InvalidOperationException("AXATA main endpoint url is not configured.");
        }

        if (requireExtendedEndpoint && string.IsNullOrWhiteSpace(currentOptions.ExtendedEndpointUrl))
        {
            throw new InvalidOperationException("AXATA extended endpoint url is not configured.");
        }

        if (string.IsNullOrWhiteSpace(currentOptions.Username))
        {
            throw new InvalidOperationException("AXATA username is not configured.");
        }

        if (string.IsNullOrWhiteSpace(currentOptions.Password))
        {
            throw new InvalidOperationException("AXATA password is not configured.");
        }

        return new AxataOutboundDeliveryConfiguration(
            currentOptions.MainEndpointUrl,
            currentOptions.ExtendedEndpointUrl,
            currentOptions.Username,
            currentOptions.Password);
    }

    private static AxataMain.AxataServicePoolClient CreateMainClient(string endpointUrl) =>
        new(
            AxataMain.AxataServicePoolClient.EndpointConfiguration.BasicHttpBinding_IAxataServicePool,
            endpointUrl);

    private static AxataExt.AxataServicePoolEXTClient CreateExtClient(string endpointUrl) =>
        new(
            AxataExt.AxataServicePoolEXTClient.EndpointConfiguration.BasicHttpBinding_IAxataServicePoolEXT,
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

    private static AxataWcfServiceResponse ToAxataServiceResponse(int? state, string? message)
    {
        var isSuccess = !state.HasValue || state.Value == 0;

        return new AxataWcfServiceResponse(
            isSuccess,
            state,
            string.IsNullOrWhiteSpace(message) ? "AXATA response received." : message.Trim());
    }

    private static IReadOnlyCollection<AxataOutboundDeliveryDocument> MapOutboundDeliveryDocuments(
        AxataMain.OutboundDelivery[]? deliveryList,
        string requestedMovementType)
    {
        if (deliveryList is null || deliveryList.Length == 0)
        {
            return Array.Empty<AxataOutboundDeliveryDocument>();
        }

        var result = new List<AxataOutboundDeliveryDocument>(deliveryList.Length);

        foreach (var delivery in deliveryList)
        {
            var header = delivery.ENT006;
            if (header is null)
            {
                continue;
            }

            var axataDeliveryNo = header.S06TESL?.Trim() ?? string.Empty;
            var (documentSerie, documentOrderNo) = ParseAxataDeliveryNo(axataDeliveryNo);
            var sourceWarehouseNo = ParseInt(header.S06FIRM ?? string.Empty) ?? 0;
            var targetWarehouseNo = ParseInt(header.S06TFIR ?? string.Empty) ?? 0;
            var status = FirstNonEmpty(FormatDecimal(header.S06STAT), PendingStatus);
            var axataDate = ParseDate(FormatDecimal(header.S06ITAR));
            var lines = MapOutboundDeliveryLines(delivery.ENT007_List);

            result.Add(new AxataOutboundDeliveryDocument(
                header.S06SIRA,
                axataDeliveryNo,
                documentSerie,
                documentOrderNo,
                requestedMovementType,
                status,
                NormalizeQueryValue(header.S06STTU),
                NormalizeQueryValue(header.S06IPTKOD),
                sourceWarehouseNo,
                targetWarehouseNo,
                axataDate,
                lines)
            {
                SourceCode = NormalizeQueryValue(header.S06FIRM),
                TargetCode = NormalizeQueryValue(header.S06TFIR)
            });
        }

        return result
            .OrderBy(item => item.AxataSequenceNo)
            .ToArray();
    }

    private static IReadOnlyCollection<AxataOutboundDeliveryLine> MapOutboundDeliveryLines(
        AxataMain.ENT007[]? lineList) =>
        lineList?
            .Where(line => !string.IsNullOrWhiteSpace(line.S07KALN) && !string.IsNullOrWhiteSpace(line.S07SKOD))
            .Select(line => new AxataOutboundDeliveryLine(
                ParseInt(line.S07KALN) ?? 0,
                line.S07SKOD.Trim(),
                line.S07MIKT.HasValue ? (double)line.S07MIKT.Value : 0d))
            .ToArray()
        ?? Array.Empty<AxataOutboundDeliveryLine>();

    private static IReadOnlyCollection<AxataOutboundDeliveryDocument> MapInboundDeliveryDocuments(
        AxataMain.InboundDelivery[]? deliveryList,
        string requestedMovementType)
    {
        if (deliveryList is null || deliveryList.Length == 0)
        {
            return Array.Empty<AxataOutboundDeliveryDocument>();
        }

        var result = new List<AxataOutboundDeliveryDocument>(deliveryList.Length);

        foreach (var delivery in deliveryList)
        {
            var header = delivery.ENT016_MST;
            var lines = MapInboundDeliveryLines(delivery.ENT016_List);
            var firstLine = delivery.ENT016_List?.FirstOrDefault();
            var axataDeliveryNo = FirstNonEmpty(
                header?.S16BNUM,
                firstLine?.S16BNUM);

            if (string.IsNullOrWhiteSpace(axataDeliveryNo))
            {
                continue;
            }

            var (documentSerie, documentOrderNo) = ParseAxataDeliveryNo(axataDeliveryNo);
            var sourceWarehouseNo = ParseInt(FirstNonEmpty(header?.S16FIRM, firstLine?.S16FIRM)) ?? 0;
            var status = FirstNonEmpty(
                FormatDecimal(header?.S16STAT),
                FormatDecimal(firstLine?.S16STAT),
                PendingStatus);
            var axataDate = ParseDate(FirstNonEmpty(
                FormatDecimal(header?.S16ITAR),
                FormatDecimal(firstLine?.S16ITAR)));
            var movementType = FirstNonEmpty(
                header?.S16HKOD,
                firstLine?.S16HKOD,
                requestedMovementType);

            result.Add(new AxataOutboundDeliveryDocument(
                header?.S16ID ?? firstLine?.S16SIRA ?? 0,
                axataDeliveryNo.Trim(),
                documentSerie,
                documentOrderNo,
                movementType,
                status,
                string.Empty,
                string.Empty,
                sourceWarehouseNo,
                0,
                axataDate,
                lines)
            {
                SourceCode = NormalizeQueryValue(FirstNonEmpty(header?.S16FIRM, firstLine?.S16FIRM))
            });
        }

        return result
            .OrderBy(item => item.AxataSequenceNo)
            .ToArray();
    }

    private static IReadOnlyCollection<AxataOutboundDeliveryLine> MapInboundDeliveryLines(
        AxataMain.ENT016[]? lineList) =>
        lineList?
            .Where(line => !string.IsNullOrWhiteSpace(line.S16KALN) && !string.IsNullOrWhiteSpace(line.S16SKU))
            .Select(line => new AxataOutboundDeliveryLine(
                ParseInt(line.S16KALN) ?? 0,
                line.S16SKU.Trim(),
                line.S16MIKT.HasValue ? (double)line.S16MIKT.Value : 0d))
            .ToArray()
        ?? Array.Empty<AxataOutboundDeliveryLine>();

    private async Task<int> GetNextMovementDocumentOrderNoAsync(
        byte documentType,
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.STOK_HAREKETLERIs
            .Where(movement =>
                movement.sth_evraktip == documentType &&
                movement.sth_evrakno_seri == documentSerie)
            .MaxAsync(movement => movement.sth_evrakno_sira, cancellationToken);

        return currentMax.HasValue ? currentMax.Value + 1 : 0;
    }

    private async Task<Dictionary<string, double>> GetStockUnitWeightsAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken)
    {
        var normalizedStockCodes = stockCodes
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedStockCodes.Length == 0)
        {
            return new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await mikroWriteDbContext.STOKLARs
            .AsNoTracking()
            .Where(stock => stock.sto_kod != null && normalizedStockCodes.Contains(stock.sto_kod))
            .Select(stock => new
            {
                StockCode = stock.sto_kod ?? string.Empty,
                UnitWeight = stock.sto_birim1_agirlik ?? 0d
            })
            .ToArrayAsync(cancellationToken);

        return rows.ToDictionary(
            row => row.StockCode,
            row => row.UnitWeight,
            StringComparer.OrdinalIgnoreCase);
    }

    private static STOK_HAREKETLERI CreateLegacyMovement(
        AxataOutboundDeliveryDocument document,
        AxataOutboundDeliveryLine line,
        string documentSerie,
        int documentOrderNo,
        int rowNo,
        DateTime now,
        DateTime movementDate,
        DateTime documentDate,
        byte movementType,
        byte movementGenre,
        byte normalReturn,
        byte documentType,
        string? customerCode,
        int inputWarehouseNo,
        int outputWarehouseNo,
        Guid orderGuid,
        string description,
        string movementGroupCode1,
        int priceListNo,
        double unitWeight)
    {
        var quantity2 = line.Quantity * unitWeight;

        return new STOK_HAREKETLERI
        {
            sth_Guid = Guid.NewGuid(),
            sth_DBCno = 0,
            sth_SpecRECno = 0,
            sth_iptal = false,
            sth_fileid = 16,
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
            sth_tip = movementType,
            sth_cins = movementGenre,
            sth_normal_iade = normalReturn,
            sth_evraktip = documentType,
            sth_evrakno_seri = documentSerie,
            sth_evrakno_sira = documentOrderNo,
            sth_satirno = rowNo,
            sth_belge_no = string.Empty,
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
            sth_cari_kodu = NormalizeText(customerCode),
            sth_cari_grup_no = 0,
            sth_isemri_gider_kodu = string.Empty,
            sth_plasiyer_kodu = string.Empty,
            sth_har_doviz_cinsi = 0,
            sth_har_doviz_kuru = 1d,
            sth_alt_doviz_kuru = 0d,
            sth_stok_doviz_cinsi = 0,
            sth_stok_doviz_kuru = 1d,
            sth_miktar = line.Quantity,
            sth_miktar2 = quantity2,
            sth_birim_pntr = 1,
            sth_tutar = 0d,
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
            sth_netagirlik = quantity2,
            sth_odeme_op = 0,
            sth_aciklama = NormalizeText(description),
            sth_sip_uid = orderGuid,
            sth_fat_uid = Guid.Empty,
            sth_giris_depo_no = inputWarehouseNo,
            sth_cikis_depo_no = outputWarehouseNo,
            sth_malkbl_sevk_tarihi = movementDate,
            sth_cari_srm_merkezi = string.Empty,
            sth_stok_srm_merkezi = string.Empty,
            sth_fis_tarihi = new DateTime(1899, 12, 30),
            sth_fis_sirano = 0,
            sth_vergisiz_fl = false,
            sth_maliyet_ana = 0d,
            sth_maliyet_alternatif = 0d,
            sth_maliyet_orjinal = 0d,
            sth_adres_no = 1,
            sth_parti_kodu = string.Empty,
            sth_lot_no = 0,
            sth_kons_uid = Guid.Empty,
            sth_proje_kodu = string.Empty,
            sth_exim_kodu = string.Empty,
            sth_otv_pntr = 0,
            sth_otv_vergi = 0d,
            sth_brutagirlik = quantity2,
            sth_disticaret_turu = 0,
            sth_otvtutari = 0d,
            sth_otvvergisiz_fl = false,
            sth_oiv_pntr = 0,
            sth_oiv_vergi = 0d,
            sth_oivvergisiz_fl = false,
            sth_fiyat_liste_no = priceListNo,
            sth_oivtutari = 0d,
            sth_Tevkifat_turu = 0,
            sth_nakliyedeposu = 0,
            sth_nakliyedurumu = 0,
            sth_yetkili_uid = Guid.Empty,
            sth_taxfree_fl = false,
            sth_ilave_edilecek_kdv = 0d,
            sth_ismerkezi_kodu = string.Empty,
            sth_HareketGrupKodu1 = NormalizeText(movementGroupCode1),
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
            sth_teslim_tarihi = document.AxataDate?.Date ?? movementDate,
            sth_matbu_fl = false,
            sth_satis_fiyat_doviz_cinsi = 0,
            sth_satis_fiyat_doviz_kuru = 1d,
            sth_eticaret_kanal_kodu = string.Empty,
            sth_bagli_ithalat_kodu = string.Empty,
            sth_tevkifat_sifirlandi_fl = false
        };
    }

    private static (DateTime StartDate, DateTime EndDate) ResolveDateRange(DateTime? startDate, DateTime? endDate)
    {
        var normalizedEndDate = (endDate ?? DateTime.Today).Date;
        var normalizedStartDate = (startDate ?? normalizedEndDate).Date;

        if (normalizedEndDate < normalizedStartDate)
        {
            throw new ArgumentException("End date can not be earlier than start date.");
        }

        return (normalizedStartDate, normalizedEndDate);
    }

    private static (DateTime? StartDate, DateTime EndDateExclusive) ResolveMovementLookupRange(
        DateTime? axataDate)
    {
        var today = DateTime.Today;
        if (!axataDate.HasValue)
        {
            return (null, today.AddDays(2));
        }

        var sourceDate = axataDate.Value.Date < today
            ? axataDate.Value.Date
            : today;
        return (sourceDate.AddDays(-1), today.AddDays(2));
    }

    private static int NormalizeTake(int? take) =>
        take is > 0 ? Math.Min(take.Value, MaxTake) : DefaultTake;

    private static string ResolveOutboundDeliveryMovementType(string? movementType)
    {
        var normalized = string.IsNullOrWhiteSpace(movementType)
            ? C01MovementType
            : movementType.Trim().ToUpperInvariant();

        if (normalized == "C04")
        {
            normalized = C04LegacyMovementType;
        }

        return AuditMovementTypes.Any(item => item.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            ? normalized
            : throw new ArgumentException(
                "Movement type must be one of C01, C02, C03, C4 or C04.",
                nameof(movementType));
    }

    private static IReadOnlyCollection<string> ResolveOutboundDeliveryStatuses(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return [PendingStatus, CompletedStatus];
        }

        var normalized = status.Trim();
        return normalized is PendingStatus or CompletedStatus
            ? [normalized]
            : throw new ArgumentException("Status must be 0 or 1.", nameof(status));
    }

    private static IReadOnlyCollection<string> ResolveAuditOutboundDeliveryStatuses(string? statuses)
    {
        if (string.IsNullOrWhiteSpace(statuses))
        {
            return [PendingStatus, CompletedStatus];
        }

        var normalizedStatuses = statuses
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedStatuses.Length == 0)
        {
            return [PendingStatus, CompletedStatus];
        }

        return normalizedStatuses.All(status => status is PendingStatus or CompletedStatus)
            ? normalizedStatuses
            : throw new ArgumentException("Statuses must contain only 0 and/or 1.", nameof(statuses));
    }

    private static string NormalizeRequiredDocumentSerie(string documentSerie)
    {
        if (string.IsNullOrWhiteSpace(documentSerie))
        {
            throw new ArgumentException("Document serie is required.", nameof(documentSerie));
        }

        return documentSerie.Trim();
    }

    private static string FormatAxataDocumentNo(string documentSerie, int documentOrderNo) =>
        $"{NormalizeRequiredDocumentSerie(documentSerie)}.{documentOrderNo.ToString(CultureInfo.InvariantCulture)}";

    private static string FormatMikroShipmentDocumentNo(
        string? documentSerie,
        int? documentOrderNo,
        string? documentNo)
    {
        var movementNo = string.IsNullOrWhiteSpace(documentSerie) || !documentOrderNo.HasValue
            ? string.Empty
            : $"{documentSerie.Trim()}-{documentOrderNo.Value.ToString(CultureInfo.InvariantCulture)}";
        var normalizedDocumentNo = NormalizeText(documentNo);

        if (string.IsNullOrWhiteSpace(movementNo))
        {
            return normalizedDocumentNo;
        }

        return string.IsNullOrWhiteSpace(normalizedDocumentNo)
            ? movementNo
            : $"{movementNo} / {normalizedDocumentNo}";
    }

    private static string FormatStatuses(IReadOnlyCollection<string> statuses) =>
        string.Join(", ", statuses.Select(status => status.Trim()));

    private static bool MatchesAxataDocument(
        AxataOutboundDeliveryDocument document,
        string documentSerie,
        int documentOrderNo) =>
        (document.DocumentOrderNo == documentOrderNo &&
         string.Equals(document.DocumentSerie, documentSerie, StringComparison.OrdinalIgnoreCase)) ||
        string.Equals(
            document.AxataDeliveryNo,
            FormatAxataDocumentNo(documentSerie, documentOrderNo),
            StringComparison.OrdinalIgnoreCase);

    private static bool MatchesAuditDocumentFilter(
        AxataOutboundDeliveryDocument document,
        string normalizedDocumentSerie,
        int? documentOrderNo)
    {
        if (string.IsNullOrWhiteSpace(normalizedDocumentSerie) && !documentOrderNo.HasValue)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(normalizedDocumentSerie) &&
            !string.Equals(document.DocumentSerie, normalizedDocumentSerie, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !documentOrderNo.HasValue || document.DocumentOrderNo == documentOrderNo.Value;
    }

    private static string NormalizeQueryValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static string? NormalizeNullableValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsInsideDateRange(DateTime? value, DateTime startDate, DateTime endDate) =>
        !value.HasValue || (value.Value.Date >= startDate.Date && value.Value.Date <= endDate.Date);

    private static bool IsPendingStatus(string status) =>
        string.Equals(status?.Trim(), PendingStatus, StringComparison.OrdinalIgnoreCase);

    private static bool IsCompletedStatus(string status) =>
        string.Equals(status?.Trim(), CompletedStatus, StringComparison.OrdinalIgnoreCase);

    private static bool HasPositiveAxataQuantity(AxataOutboundDeliveryDocument document) =>
        document.Lines.Sum(line => line.Quantity) > QuantityTolerance;

    private static bool IsCancelledOutboundDelivery(AxataOutboundDeliveryDocument document) =>
        !string.IsNullOrWhiteSpace(document.CancellationCode) ||
        (string.Equals(document.ShipmentState, "3", StringComparison.OrdinalIgnoreCase) &&
         !HasPositiveAxataQuantity(document));

    internal static bool IsOutboundDeliveryReadyForProcessing(AxataOutboundDeliveryDocument document) =>
        IsCancelledOutboundDelivery(document) || HasPositiveAxataQuantity(document);

    internal static bool RequiresC02MikroAnalysis(AxataOutboundDeliveryDocument document) =>
        !IsCancelledOutboundDelivery(document) &&
        document.DocumentOrderNo.HasValue &&
        !string.IsNullOrWhiteSpace(document.DocumentSerie);

    private static IReadOnlyCollection<AxataOutboundDeliveryDocument> ApplyMinimumAxataDate(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        DateTime? minimumAxataDate)
    {
        if (!minimumAxataDate.HasValue)
        {
            return documents;
        }

        var minimumDate = minimumAxataDate.Value.Date;
        var maximumDate = DateTime.Today;
        return documents
            .Where(document =>
                document.AxataDate.HasValue &&
                document.AxataDate.Value.Date >= minimumDate &&
                document.AxataDate.Value.Date <= maximumDate)
            .ToArray();
    }

    internal static IReadOnlyCollection<AxataOutboundDeliveryDocument> ApplyAxataDateFilter(
        IReadOnlyCollection<AxataOutboundDeliveryDocument> documents,
        DateTime? axataDate)
    {
        if (!axataDate.HasValue)
        {
            return documents;
        }

        var selectedDate = axataDate.Value.Date;
        return documents
            .Where(document => document.AxataDate?.Date == selectedDate)
            .ToArray();
    }

    private static IEnumerable<AxataOutboundDeliveryDocument> ExcludeDeferredDocuments(
        IEnumerable<AxataOutboundDeliveryDocument> documents,
        IReadOnlyCollection<long>? excludedAxataSequenceNos)
    {
        if (excludedAxataSequenceNos is null || excludedAxataSequenceNos.Count == 0)
        {
            return documents;
        }

        var excluded = excludedAxataSequenceNos.ToHashSet();
        return documents.Where(document => !excluded.Contains(document.AxataSequenceNo));
    }

    private static AxataOutboundDeliveryImportResultDto CreateTerminalOutboundAcknowledgementResult(
        AxataOutboundDeliveryDocument document,
        string message) =>
        new(
            document.AxataSequenceNo,
            document.AxataDeliveryNo,
            document.DocumentSerie,
            document.DocumentOrderNo ?? 0,
            string.Empty,
            0,
            0,
            0d,
            true,
            message,
            document.AxataDate);

    private static AxataOutboundDeliveryImportResultDto CreateExistingUnlinkedC01AcknowledgementResult(
        C01DeliveryAnalysis analysis)
    {
        var existing = analysis.ExistingShipmentCheck.Match!;
        return new AxataOutboundDeliveryImportResultDto(
            analysis.Document.AxataSequenceNo,
            analysis.Document.AxataDeliveryNo,
            analysis.Document.DocumentSerie,
            analysis.Document.DocumentOrderNo ?? 0,
            existing.MovementDocumentSerie ?? string.Empty,
            existing.MovementDocumentOrderNo ?? 0,
            0,
            0d,
            true,
            "Mikro sevk fisi depo, stok ve miktar iziyle dogrulandi; duplicate fis olusturulmadan AXATA ENT006.S06STAT=1 yapildi.",
            analysis.Document.AxataDate,
            existing.MovementDate,
            existing.MovementDate,
            existing.MovementDocumentNo);
    }

    private static bool IsAxataCompletedC01ShipmentMissingMikro(C01DeliveryAnalysis analysis) =>
        analysis.Document.MovementType.Equals(C01MovementType, StringComparison.OrdinalIgnoreCase) &&
        IsCompletedStatus(analysis.Document.Status) &&
        !IsCancelledOutboundDelivery(analysis.Document) &&
        HasPositiveAxataQuantity(analysis.Document) &&
        analysis.ImportDto.ExistingLinkedMovementLineCount == 0;

    private static bool HasMatchingAxataOutboundDelivery(
        AxataSentWarehouseOrderMissingShipmentDto document,
        IReadOnlyCollection<AxataPendingOutboundDeliveryDto> outboundDeliveries) =>
        outboundDeliveries.Any(outboundDelivery =>
            outboundDelivery.DocumentOrderNo == document.DocumentOrderNo &&
            string.Equals(outboundDelivery.DocumentSerie, document.DocumentSerie, StringComparison.OrdinalIgnoreCase));

    private static AxataSentWarehouseOrderMissingShipmentDto ToAxataSourceMissingShipmentDto(
        C01DeliveryAnalysis analysis)
    {
        var document = analysis.Document;
        var positiveLineCount = document.Lines.Count(line => line.Quantity > QuantityTolerance);
        var quantity = document.Lines.Sum(line => line.Quantity);
        var warning = analysis.MikroCheckState switch
        {
            "OrderMissingReadyForImport" => "Mikro siparisi silinmis; AXATA fiziksel cikisi siparis baglantisiz Mikro sevk fisi olarak guvenle aktarilabilir.",
            "OrderNotFound" => "AXATA C01 sevki var ancak Mikro depolar arasi siparis bulunamadi; guvenli aktarim kosullari saglanmadi.",
            "ExistingMikroShipmentConflict" => "Ayni AXATA sira kimligiyle Mikro'da farkli satir veya miktarda sevk bulundu; manuel inceleme gerekir.",
            "OrderLineMismatch" => "AXATA C01 sevki var ancak satirlar Mikro siparis satirlariyla guvenli eslesmedi; manuel inceleme gerekir.",
            "ReadyForImport" => "AXATA C01 sevki Mikro'ya dusmemis; belge bazli C01 rescue ile Mikro sevk fisi olusturulabilir.",
            _ => "AXATA C01 sevki var ancak Mikro sevk linki STOK_HAREKETLERI_EK.sth_subesip_uid uzerinden bulunamadi."
        };

        return new AxataSentWarehouseOrderMissingShipmentDto(
            document.DocumentSerie,
            document.DocumentOrderNo ?? 0,
            document.AxataDate?.Date ?? DateTime.MinValue,
            document.TargetWarehouseNo,
            document.SourceWarehouseNo,
            document.Lines.Count,
            positiveLineCount,
            positiveLineCount,
            quantity,
            quantity,
            quantity,
            analysis.ImportDto.MikroDeliveredQuantity,
            analysis.ImportDto.ExistingLinkedMovementLineCount,
            positiveLineCount,
            quantity,
            "MissingMovementLink",
            "AxataShipmentMissingMikroShipment",
            null,
            warning,
            true,
            document.Status,
            document.AxataDate,
            document.Lines.Count,
            quantity);
    }

    private static bool IsAxataSentFlag(string? value) =>
        string.Equals(value?.Trim(), CompletedStatus, StringComparison.OrdinalIgnoreCase);

    private static bool HasQuantityDifference(double expectedQuantity, double actualQuantity) =>
        Math.Abs(expectedQuantity - actualQuantity) > QuantityTolerance;

    private static bool ShipmentFingerprintMatches(
        OrderWorkflowMikroDocument document,
        ExistingC01ShipmentCandidateDocument candidate)
    {
        if (document.LineCount != candidate.LineCount ||
            HasQuantityDifference(document.Quantity, candidate.Quantity))
        {
            return false;
        }

        var orderQuantities = BuildStockQuantityMap(document.Rows);
        var shipmentQuantities = BuildStockQuantityMap(candidate.Lines);

        if (orderQuantities.Count != shipmentQuantities.Count)
        {
            return false;
        }

        foreach (var (stockCode, orderQuantity) in orderQuantities)
        {
            if (!shipmentQuantities.TryGetValue(stockCode, out var shipmentQuantity) ||
                HasQuantityDifference(orderQuantity, shipmentQuantity))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool ShipmentFingerprintMatches(
        AxataOutboundDeliveryDocument document,
        ExistingC01ShipmentCandidateDocument candidate)
    {
        var positiveLines = document.Lines
            .Where(line => line.Quantity > QuantityTolerance)
            .ToArray();
        var axataQuantity = positiveLines.Sum(line => line.Quantity);

        if (positiveLines.Length == 0 || HasQuantityDifference(axataQuantity, candidate.Quantity))
        {
            return false;
        }

        var axataQuantities = positiveLines
            .GroupBy(line => NormalizeCode(line.StockCode), StringComparer.OrdinalIgnoreCase)
            .Where(group => !string.IsNullOrWhiteSpace(group.Key))
            .ToDictionary(
                group => group.Key,
                group => group.Sum(line => line.Quantity),
                StringComparer.OrdinalIgnoreCase);
        var shipmentQuantities = BuildStockQuantityMap(candidate.Lines);

        if (axataQuantities.Count != shipmentQuantities.Count)
        {
            return false;
        }

        return axataQuantities.All(item =>
            shipmentQuantities.TryGetValue(item.Key, out var shipmentQuantity) &&
            !HasQuantityDifference(item.Value, shipmentQuantity));
    }

    private static bool CandidateDateMatches(
        OrderWorkflowMikroDocument document,
        ExistingC01ShipmentCandidateDocument candidate)
    {
        if (!candidate.MovementDate.HasValue)
        {
            return true;
        }

        var minDate = document.DocumentDate.Date.AddDays(-1);
        var maxDate = document.DocumentDate.Date.AddDays(ExistingShipmentLookupLookAheadDays);

        return candidate.MovementDate.Value.Date >= minDate &&
               candidate.MovementDate.Value.Date <= maxDate;
    }

    private static Dictionary<string, double> BuildStockQuantityMap(IEnumerable<OrderWorkflowMikroRow> rows) =>
        rows
            .GroupBy(row => NormalizeCode(row.StockCode), StringComparer.OrdinalIgnoreCase)
            .Where(group => !string.IsNullOrWhiteSpace(group.Key))
            .ToDictionary(
                group => group.Key,
                group => group.Sum(row => row.Quantity),
                StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, double> BuildStockQuantityMap(
        IEnumerable<ExistingC01ShipmentCandidateLine> rows) =>
        rows
            .GroupBy(row => NormalizeCode(row.StockCode), StringComparer.OrdinalIgnoreCase)
            .Where(group => !string.IsNullOrWhiteSpace(group.Key))
            .ToDictionary(
                group => group.Key,
                group => group.Sum(row => row.Quantity),
                StringComparer.OrdinalIgnoreCase);

    private static OrderWorkflowExistingMikroShipment BuildExistingMikroShipmentSummary(
        IReadOnlyCollection<ExistingC01ShipmentCandidateDocument> candidates) =>
        new(
            candidates.Count,
            candidates.Sum(candidate => candidate.LineCount),
            candidates.Sum(candidate => candidate.Quantity),
            string.Join(
                ", ",
                candidates
                    .Select(candidate => FormatMikroShipmentDocumentNo(
                        candidate.MovementDocumentSerie,
                        candidate.MovementDocumentOrderNo,
                        candidate.MovementDocumentNo))
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(3)));

    private static bool TextEquals(string? left, string? right) =>
        string.Equals(NormalizeText(left), NormalizeText(right), StringComparison.OrdinalIgnoreCase);

    private static string BuildShipmentDifferenceReason(
        bool hasMissingMovementLink,
        bool hasQuantityDifference) =>
        (hasMissingMovementLink, hasQuantityDifference) switch
        {
            (true, true) => "MissingMovementLinkAndQuantityDifference",
            (true, false) => "MissingMovementLink",
            (false, true) => "QuantityDifference",
            _ => "None"
        };

    private static double GetRemainingOrderQuantity(DEPOLAR_ARASI_SIPARISLER orderLine) =>
        (orderLine.ssip_miktar ?? 0d) - (orderLine.ssip_teslim_miktar ?? 0d);

    private static double GetRemainingCompanyOrderQuantity(SIPARISLER orderLine) =>
        (orderLine.sip_miktar ?? 0d) - (orderLine.sip_teslim_miktar ?? 0d);

    private static (string Serie, int? OrderNo) ParseAxataDeliveryNo(string deliveryNo)
    {
        var normalized = deliveryNo.Trim();
        var separatorIndex = normalized.LastIndexOf('.');

        if (separatorIndex <= 0 || separatorIndex >= normalized.Length - 1)
        {
            return (normalized, null);
        }

        var serie = normalized[..separatorIndex].Trim();
        var orderNoText = normalized[(separatorIndex + 1)..].Trim();

        return int.TryParse(orderNoText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var orderNo)
            ? (serie, orderNo)
            : (serie, null);
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static string NormalizeCode(string? value) =>
        value?.Trim() ?? string.Empty;

    private static string NormalizeText(string? value) =>
        value?.Trim() ?? string.Empty;

    private static int? ParseInt(string value) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    private static string FormatDecimal(decimal? value) =>
        value?.ToString("0.#############################", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string FormatQuantity(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    private static decimal ToAxataDateKey(DateTime value) =>
        decimal.Parse(value.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static DateTime? ParseDate(string value)
    {
        var trimmed = value.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        string[] formats =
        [
            "yyyyMMdd",
            "yyyyMMddHHmmss",
            "yyyy-MM-dd",
            "yyyy-MM-ddTHH:mm:ss",
            "dd.MM.yyyy",
            "dd.MM.yyyy HH:mm:ss",
            "dd/MM/yyyy",
            "dd/MM/yyyy HH:mm:ss"
        ];

        if (DateTime.TryParseExact(
                trimmed,
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var exactValue))
        {
            return exactValue;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.GetCultureInfo("tr-TR"), DateTimeStyles.AssumeLocal, out var trValue))
        {
            return trValue;
        }

        return DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedValue)
            ? parsedValue
            : null;
    }
}

internal sealed record AxataOutboundDeliveryConfiguration(
    string MainEndpointUrl,
    string ExtendedEndpointUrl,
    string Username,
    string Password);

internal sealed record AxataWcfServiceResponse(
    bool IsSuccess,
    int? State,
    string Message);

internal sealed record AxataAuditOutboundDeliveryHeaderRow(
    long AxataSequenceNo,
    string AxataDeliveryNo,
    string MovementType,
    decimal? Status,
    string? ShipmentState,
    string? CancellationCode,
    string? SourceWarehouseNo,
    string? TargetWarehouseNo,
    decimal? AxataDateKey);

internal sealed record AxataAuditOutboundDeliveryLineRow(
    string AxataDeliveryNo,
    string? LineNo,
    string? StockCode,
    decimal? Quantity);

internal sealed record AxataInboundDeliveryHeaderRow(
    long AxataSequenceNo,
    decimal? Status,
    string? MovementType,
    string? AxataDeliveryNo,
    string? SourceWarehouseNo,
    decimal? AxataDateKey);

internal sealed record AxataInboundDeliveryLineRow(
    string AxataDeliveryNo,
    string? LineNo,
    string? StockCode,
    string? SourceWarehouseNo,
    decimal? Quantity,
    decimal? AxataDateKey);

internal sealed record AxataOutboundDeliveryDocument(
    long AxataSequenceNo,
    string AxataDeliveryNo,
    string DocumentSerie,
    int? DocumentOrderNo,
    string MovementType,
    string Status,
    string ShipmentState,
    string CancellationCode,
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    DateTime? AxataDate,
    IReadOnlyCollection<AxataOutboundDeliveryLine> Lines)
{
    public string SourceCode { get; init; } = string.Empty;
    public string TargetCode { get; init; } = string.Empty;
}

internal sealed record AxataOutboundDeliveryLine(
    int LineNo,
    string StockCode,
    double Quantity);

internal sealed record MatchedC01Line(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryLine AxataLine,
    DEPOLAR_ARASI_SIPARISLER OrderLine);

internal sealed record MatchedC02Line(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryLine AxataLine,
    SIPARISLER OrderLine);

internal sealed record MatchedG02Line(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryLine AxataLine,
    DEPOLAR_ARASI_SIPARISLER OrderLine,
    LinkedWarehouseShipmentLine ShipmentLine);

internal sealed record LinkedWarehouseShipmentLine(
    Guid OrderLineGuid,
    Guid MovementGuid,
    string DocumentSerie,
    int DocumentOrderNo,
    int LineNo,
    string StockCode,
    double ShippedQuantity,
    double ReceivedQuantity,
    int SourceWarehouseNo,
    int CurrentWarehouseNo,
    int TransitWarehouseNo,
    byte ShippingState,
    byte NormalReturn,
    string? DocumentNo,
    string? Description);

internal sealed record OutboundDeliveryAuditFetchResult(
    bool IsSuccess,
    IReadOnlyCollection<AxataOutboundDeliveryDocument> Documents,
    string? ErrorMessage);

internal sealed record C01DeliveryAnalysis(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryImportDocumentDto ImportDto,
    IReadOnlyCollection<MatchedC01Line> MatchedLines,
    string MikroCheckState,
    C01ExistingShipmentCheck ExistingShipmentCheck);

internal sealed record C01ExistingShipmentCheck(
    ExistingC01ShipmentCandidateDocument? Match,
    bool HasConflict,
    string? Detail)
{
    public static C01ExistingShipmentCheck None { get; } = new(null, false, null);
}

internal sealed record C02DeliveryAnalysis(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryImportDocumentDto ImportDto,
    IReadOnlyCollection<MatchedC02Line> MatchedLines,
    string CustomerCode,
    int WarehouseNo);

internal sealed record LegacyOutboundDeliveryAnalysis(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryImportDocumentDto ImportDto,
    IReadOnlyCollection<AxataOutboundDeliveryLine> PositiveLines,
    string Description);

internal sealed record G02DeliveryAnalysis(
    AxataOutboundDeliveryDocument Document,
    AxataOutboundDeliveryImportDocumentDto ImportDto,
    IReadOnlyCollection<MatchedG02Line> MatchedLines,
    IReadOnlyCollection<LinkedWarehouseShipmentLine> ShipmentLines);

internal sealed record MikroDocumentKey(
    string DocumentSerie,
    int DocumentOrderNo);

internal sealed record MikroDocumentCreateResult(
    string DocumentSerie,
    int DocumentOrderNo,
    int LineCount,
    double TotalQuantity,
    bool ReconciledExisting = false,
    DateTime? MovementDate = null,
    DateTime? DocumentDate = null,
    string? DocumentNo = null);

internal sealed record ExistingC02MovementRow(
    Guid OrderLineGuid,
    string DocumentSerie,
    int DocumentOrderNo,
    int RowNo,
    double Quantity,
    string CustomerCode,
    int WarehouseNo,
    DateTime? MovementDate,
    DateTime? DocumentDate,
    string DocumentNo);

internal sealed record ExistingC02Shipment(
    string DocumentSerie,
    int DocumentOrderNo,
    int LineCount,
    double TotalQuantity,
    DateTime? MovementDate,
    DateTime? DocumentDate,
    string DocumentNo);

internal sealed record WarehouseOrderAuditRow(
    string DocumentSerie,
    int DocumentOrderNo,
    DateTime DocumentDate,
    int InWarehouseNo,
    int OutWarehouseNo,
    int LineNo,
    Guid OrderLineGuid,
    double Quantity,
    double DeliveredQuantity,
    string Special1,
    DateTime? LastUpdateDate);

internal sealed record WarehouseOrderAuditResult(
    int DocumentCount,
    int SentDocumentCount,
    int PartiallySentDocumentCount,
    int UnsentDocumentCount,
    int SentMissingMikroShipmentDocumentCount,
    int SentMissingMikroShipmentLineCount,
    double SentMissingMikroShipmentQuantity,
    IReadOnlyCollection<AxataSentWarehouseOrderMissingShipmentDto> SentMissingMikroShipmentDocuments,
    int SentShipmentDifferenceDocumentCount,
    int SentShipmentDifferenceLineCount,
    double SentShipmentDifferenceQuantity,
    IReadOnlyCollection<AxataSentWarehouseOrderMissingShipmentDto> SentShipmentDifferenceDocuments,
    IReadOnlyCollection<AxataUnsyncedWarehouseOrderDto> UnsyncedDocuments);

internal sealed record OrderWorkflowMikroRow(
    string DocumentSerie,
    int DocumentOrderNo,
    DateTime DocumentDate,
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    Guid OrderLineGuid,
    string StockCode,
    double Quantity,
    double DeliveredQuantity,
    string Special1);

internal sealed record OrderWorkflowMikroDocument(
    MikroDocumentKey Key,
    DateTime DocumentDate,
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    int LineCount,
    double Quantity,
    double DeliveredQuantity,
    int SentFlagLineCount,
    IReadOnlyCollection<OrderWorkflowMikroRow> Rows);

internal sealed record OrderWorkflowAxataOrder(
    int LineCount,
    double Quantity);

internal sealed record OrderWorkflowShipment(
    string DocumentNo,
    long AxataSequenceNo,
    string AxataDeliveryNo,
    string Status,
    DateTime? ShipmentDate,
    int LineCount,
    double Quantity,
    bool IsCancelled,
    string CancellationCode);

internal sealed record ExistingC01ShipmentCandidateRow(
    string? MovementDocumentSerie,
    int? MovementDocumentOrderNo,
    string? MovementDocumentNo,
    DateTime? MovementDate,
    string? Description,
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    string? StockCode,
    double Quantity);

internal sealed record ExistingC01ShipmentCandidateDocument(
    string? MovementDocumentSerie,
    int? MovementDocumentOrderNo,
    string? MovementDocumentNo,
    DateTime? MovementDate,
    string? Description,
    int SourceWarehouseNo,
    int TargetWarehouseNo,
    int LineCount,
    double Quantity,
    IReadOnlyCollection<ExistingC01ShipmentCandidateLine> Lines);

internal sealed record ExistingC01ShipmentCandidateLine(
    string StockCode,
    double Quantity);

internal sealed record OrderWorkflowExistingMikroShipment(
    int DocumentCount,
    int LineCount,
    double Quantity,
    string DocumentNo);

internal sealed record OrderWorkflowAuditResult(
    AxataOrderWorkflowSummaryDto Summary,
    IReadOnlyCollection<AxataOrderLifecycleDto> Documents,
    IReadOnlyCollection<AxataOrderLifecycleDto> AllDocuments)
{
    public static OrderWorkflowAuditResult Empty { get; } = new(
        new AxataOrderWorkflowSummaryDto(
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0),
        Array.Empty<AxataOrderLifecycleDto>(),
        Array.Empty<AxataOrderLifecycleDto>());
}
