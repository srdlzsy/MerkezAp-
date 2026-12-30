using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.Home.DepoOncelikleri;

public sealed partial class HomeWarehousePrioritiesService(
    AuthDbContext authDbContext,
    MikroDbContext mikroDbContext,
    IWarehouseMovementMikroSnapshotReader warehouseMovementSnapshotReader,
    IAxataOrderMikroSnapshotReader axataOrderSnapshotReader,
    IClock clock,
    ILogger<HomeWarehousePrioritiesService> logger) : IHomeWarehousePrioritiesService
{
    private const string Critical = "critical";
    private const string Warning = "warning";
    private const string Info = "info";
    private const string Healthy = "healthy";
    private static readonly DateOnly MinimumOperationalStartDate = new(2026, 11, 1);

    public async Task<HomeWarehousePrioritiesDto> GetAsync(
        HomeWarehousePrioritiesRequest request,
        CancellationToken cancellationToken)
    {
        var (lookbackStartDate, selectedDate, activityStartDate) = ResolveDates(request);
        var isDateRange = request.StartDate.HasValue;
        var index = await LoadIndexAsync(request, lookbackStartDate, selectedDate, activityStartDate, cancellationToken);
        var flowSummary = index.Summary(selectedDate);
        var warehouseName = await ResolveWarehouseNameAsync(request, cancellationToken);
        var stockScope = request.WarehouseNo;
        var canViewStock = request.ModuleScopes == null ||
            request.ModuleScopes.TryGetValue(HomePriorityModules.Anomaly, out stockScope);
        var stockAnomalySummary = canViewStock
            ? await LoadStockAnomalySummaryAsync(stockScope, ToUtc(lookbackStartDate), ToUtc(selectedDate.AddDays(1)),
                index, cancellationToken)
            : new StockAnomalySummary(0, 0, 0);
        var myOpenFeedbackCount = await LoadMyOpenFeedbackCountAsync(request.UserId, index, cancellationToken);

        var priorities = BuildPriorities(
            request.WarehouseNo,
            lookbackStartDate,
            selectedDate,
            flowSummary,
            stockAnomalySummary.CriticalCount,
            stockAnomalySummary.HighCount,
            myOpenFeedbackCount);
        if (isDateRange)
        {
            var list = priorities.Where(item => !DespatchCodes.Contains(item.Code)).ToList();
            foreach (var code in new[] { "despatchMissing", "despatchVerification", "despatchMetadata", "despatchReview", "despatchFailed" })
            {
                if (!index.Groups.TryGetValue(code, out var documents)) continue;
                var urgent = code is "despatchFailed" or "despatchReview" or "despatchMetadata";
                list.Insert(0, new HomePriorityItemDto(code, urgent ? Critical : Warning,
                    code == "despatchReview" ? "Manuel inceleme gerekiyor" : documents[0].Status, $"{documents.Count} evrak · Sevk ve iadeler", documents.Count,
                    BuildOperationRoute("/operasyon-islemleri/depo-operasyon-paneli", request.WarehouseNo, lookbackStartDate, selectedDate)));
            }
            priorities = list;
        }
        var metrics = BuildMetrics(
            request.WarehouseNo,
            lookbackStartDate,
            selectedDate,
            activityStartDate,
            isDateRange,
            flowSummary,
            stockAnomalySummary.OpenCount,
            myOpenFeedbackCount);
        var overallStatus = ResolveOverallStatus(
            flowSummary,
            stockAnomalySummary.CriticalCount,
            stockAnomalySummary.HighCount,
            stockAnomalySummary.OpenCount,
            myOpenFeedbackCount);

        if (index.Count("despatchReview") + index.Count("despatchMetadata") > 0) overallStatus = Critical;
        if (index.Warnings.Count > 0 && overallStatus != Critical) overallStatus = Warning;
        if (request.ModuleScopes != null)
        {
            metrics = metrics.Where(metric => metric.Code switch
            {
                "myOpenFeedback" => true,
                "openStockAnomaly" => canViewStock,
                "pendingReceiving" or "todayReceiving" => request.ModuleScopes.ContainsKey(HomePriorityModules.Receiving),
                "openOrder" => request.ModuleScopes.ContainsKey(HomePriorityModules.Order) || request.ModuleScopes.ContainsKey(HomePriorityModules.CompanyOrder),
                "unacceptedOutgoing" => request.ModuleScopes.ContainsKey(HomePriorityModules.Shipment) || request.ModuleScopes.ContainsKey(HomePriorityModules.Return),
                "todayShipment" => request.ModuleScopes.ContainsKey(HomePriorityModules.Shipment) || request.ModuleScopes.ContainsKey(HomePriorityModules.CompanyShipment),
                _ => request.ModuleScopes.Keys.Any(key => key.StartsWith("sevk-") || key.StartsWith("iade-"))
            }).ToArray();
        }

        return new HomeWarehousePrioritiesDto(
            selectedDate,
            clock.UtcNow,
            request.WarehouseNo,
            warehouseName,
            overallStatus,
            index.Warnings.Count > 0 ? "Veri eksik · Kaynakları kontrol edin" : CreateHeadline(priorities.Count),
            metrics,
            priorities,
            BuildQuickActions(request.WarehouseNo, lookbackStartDate, selectedDate, isDateRange))
        {
            StartDate = lookbackStartDate,
            EndDate = selectedDate,
            IsDateRange = isDateRange,
            FromCache = index.FromCache,
            SnapshotAtUtc = index.ReadAtUtc,
            Warnings = index.Warnings,
            DocumentCodes = metrics.Select(x => x.Code).Concat(priorities.Select(x => x.Code))
                .Where(index.Groups.ContainsKey).Distinct().ToArray()
        };
    }

    private static (DateOnly Start, DateOnly End, DateOnly ActivityStart) ResolveDates(HomeWarehousePrioritiesRequest request)
    {
        if (request.UserId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("User information was not found on the current user.");
        }

        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.StartDate.HasValue != request.EndDate.HasValue)
        {
            throw new ArgumentException("Baslangic ve bitis tarihlerini birlikte girin.");
        }

        var selectedDate = request.EndDate ?? request.Date;
        var lookbackStartDate = request.StartDate ?? ResolveLookbackStartDate(selectedDate);
        if (lookbackStartDate > selectedDate)
        {
            throw new ArgumentException("Start date cannot be later than end date.");
        }

        if (selectedDate == DateOnly.MaxValue)
        {
            throw new ArgumentException("Bitis tarihi 31.12.9999 tarihinden once olmalidir.");
        }

        var isDateRange = request.StartDate.HasValue;
        var activityStartDate = isDateRange ? lookbackStartDate : selectedDate;
        return (lookbackStartDate, selectedDate, activityStartDate);
    }

    private async Task<IReadOnlyCollection<FlowRow>> LoadFlowsAsync(
        int? warehouseNo, DateTime operationalDataStartUtc, DateTime startUtc, DateTime endUtc,
        bool failuresOnly, DocumentIndex index, CancellationToken cancellationToken)
    {
        var hasWarehouseNo = warehouseNo.HasValue;
        var scopedWarehouseNo = warehouseNo ?? 0;

        var query = authDbContext.DocumentFlows
            .AsNoTracking()
            .Where(flow =>
                flow.CurrentStep != DocumentFlowStep.DocumentDeleted &&
                ((flow.CreatedAtUtc >= operationalDataStartUtc && flow.CreatedAtUtc < endUtc) ||
                 (flow.CurrentStep == DocumentFlowStep.WarehouseReceivingAccepted &&
                  flow.UpdatedAtUtc >= startUtc &&
                  flow.UpdatedAtUtc < endUtc)));

        if (hasWarehouseNo)
        {
            query = query.Where(flow =>
                flow.SourceWarehouseNo == scopedWarehouseNo ||
                flow.TargetWarehouseNo == scopedWarehouseNo);
        }

        if (failuresOnly)
            query = query.Where(flow => flow.Status == DocumentFlowStatus.Failed);

        IReadOnlyCollection<FlowRow> rows;
        try
        {
            rows = await query
                .Select(flow => new FlowRow(
                    flow.Id, flow.FlowKey, flow.DocumentSerie, flow.DocumentOrderNo,
                    flow.DocumentType,
                    flow.SourceWarehouseNo,
                    flow.TargetWarehouseNo,
                    flow.Status,
                    flow.CurrentStep,
                    flow.ExternalUuid, flow.ExternalDocumentNo,
                    flow.CreatedAtUtc,
                    flow.UpdatedAtUtc))
                .ToListAsync(cancellationToken);
        }
        catch (Exception exception) when (OptionalAuthTableExceptionClassifier.IsMissingTable(exception))
        {
            logger.LogWarning(
                exception,
                "Home warehouse priorities will continue without document flow audit data because the optional table is unavailable.");
            index.Warnings.Add("Belge akışı kayıtlarına erişilemiyor.");
            rows = [];
        }
        return rows;
    }

    private async Task<StockAnomalySummary> LoadStockAnomalySummaryAsync(
        int? warehouseNo,
        DateTime operationalDataStartUtc,
        DateTime? endUtc, DocumentIndex index,
        CancellationToken cancellationToken)
    {
        var hasWarehouseNo = warehouseNo.HasValue;
        var scopedWarehouseNo = warehouseNo ?? 0;

        var query = authDbContext.StockAnomalies
            .AsNoTracking()
            .Where(anomaly =>
                anomaly.Status == StockAnomalyStatus.Open &&
                anomaly.FirstDetectedAtUtc >= operationalDataStartUtc);

        if (endUtc.HasValue)
        {
            query = query.Where(anomaly => anomaly.FirstDetectedAtUtc < endUtc.Value);
        }

        if (hasWarehouseNo)
        {
            query = query.Where(anomaly => anomaly.WarehouseNo == scopedWarehouseNo);
        }

        try
        {
            return await query
                .GroupBy(_ => 1)
                .Select(group => new StockAnomalySummary(
                    group.Count(),
                    group.Count(anomaly => anomaly.Severity == StockAnomalySeverity.Critical),
                    group.Count(anomaly => anomaly.Severity == StockAnomalySeverity.High)))
                .SingleOrDefaultAsync(cancellationToken)
                ?? new StockAnomalySummary(0, 0, 0);
        }
        catch (Exception exception) when (OptionalAuthTableExceptionClassifier.IsMissingTable(exception))
        {
            logger.LogWarning(
                exception,
                "Home warehouse priorities will continue without stock anomaly data because the optional table is unavailable.");
            index.Warnings.Add("Stok anomalileri okunamadı.");
            return new StockAnomalySummary(0, 0, 0);
        }
    }

    private async Task<int> LoadMyOpenFeedbackCountAsync(
        Guid userId, DocumentIndex index,
        CancellationToken cancellationToken)
    {
        try
        {
            return await authDbContext.FeedbackItems
                .AsNoTracking()
                .Where(item => item.CreatedByUserId == userId)
                .CountAsync(
                    item => item.Status != FeedbackItemStatus.Resolved &&
                            item.Status != FeedbackItemStatus.Closed &&
                            item.Status != FeedbackItemStatus.Rejected,
                    cancellationToken);
        }
        catch (Exception exception) when (OptionalAuthTableExceptionClassifier.IsMissingTable(exception))
        {
            logger.LogWarning(
                exception,
                "Home warehouse priorities will continue without feedback data because the optional table is unavailable.");
            index.Warnings.Add("Açık talepler okunamadı.");
            return 0;
        }
    }

    private async Task<string> ResolveWarehouseNameAsync(
        HomeWarehousePrioritiesRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.WarehouseNo.HasValue)
        {
            return "Tum Depolar";
        }

        if (!string.IsNullOrWhiteSpace(request.WarehouseName))
        {
            return request.WarehouseName.Trim();
        }

        var warehouseNo = request.WarehouseNo.Value;
        string? warehouseName;
        try
        {
            warehouseName = await mikroDbContext.DEPOLARs
                .AsNoTracking()
                .Where(warehouse => warehouse.dep_no == warehouseNo)
                .Select(warehouse => warehouse.dep_adi)
                .FirstOrDefaultAsync(cancellationToken);
        }
        catch (System.Data.Common.DbException error)
        {
            logger.LogWarning(error, "Could not resolve home warehouse name for {WarehouseNo}", warehouseNo);
            return $"Depo {warehouseNo}";
        }

        return string.IsNullOrWhiteSpace(warehouseName)
            ? $"Depo {warehouseNo}"
            : warehouseName.Trim();
    }

    private static IReadOnlyCollection<HomePriorityMetricDto> BuildMetrics(
        int? warehouseNo,
        DateOnly lookbackStartDate,
        DateOnly selectedDate,
        DateOnly activityStartDate,
        bool isDateRange,
        FlowSummary flowSummary,
        int openStockAnomalyCount,
        int myOpenFeedbackCount)
    {
        var pendingEDespatchTotal = flowSummary.FailedEDespatchCount + flowSummary.UnsubmittedEDespatchCount;

        return
        [
            new(
                "failedEDespatch",
                "E-Irsaliye Eksik / Hata",
                pendingEDespatchTotal,
                flowSummary.FailedEDespatchCount > 0
                    ? Critical
                    : pendingEDespatchTotal > 0
                        ? Warning
                        : Healthy,
                BuildAggregateOperationRoute(
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate,
                    (flowSummary.FailedInterWarehouseShipmentEDespatchCount +
                     flowSummary.UnsubmittedInterWarehouseShipmentEDespatchCount,
                     "/sevk-islemleri/giden-depolar-arasi-sevkler"),
                    (flowSummary.FailedWarehouseReturnEDespatchCount +
                     flowSummary.UnsubmittedWarehouseReturnEDespatchCount,
                     "/iade-islemleri/giden-depo-iadeleri"),
                    (flowSummary.FailedCompanyShipmentEDespatchCount +
                     flowSummary.UnsubmittedCompanyShipmentEDespatchCount,
                     "/sevk-islemleri/giden-firma-sevkleri"),
                    (flowSummary.FailedCompanyReturnEDespatchCount +
                     flowSummary.UnsubmittedCompanyReturnEDespatchCount,
                     "/iade-islemleri/firma-iadeleri"))),
            new(
                "pendingReceiving",
                "Bekleyen Kabul",
                flowSummary.PendingReceivingCount,
                flowSummary.PendingReceivingCount > 0 ? Warning : Healthy,
                BuildOperationRoute(
                    "/mal-kabul-islemleri/depo-mal-kabulleri",
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate)),
            new(
                "unacceptedOutgoing",
                "Kabul Bekleyen Cikis",
                flowSummary.UnacceptedOutgoingCount,
                flowSummary.UnacceptedOutgoingCount > 0 ? Info : Healthy,
                BuildAggregateOperationRoute(
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate,
                    (flowSummary.UnacceptedInterWarehouseShipmentCount,
                     "/sevk-islemleri/giden-depolar-arasi-sevkler"),
                    (flowSummary.UnacceptedWarehouseReturnCount,
                     "/iade-islemleri/giden-depo-iadeleri"))),
            new(
                "openOrder",
                "AXATA Bekleyen Siparis",
                flowSummary.OpenOrderCount,
                flowSummary.OpenOrderCount > 0 ? Warning : Healthy,
                BuildAggregateOperationRoute(
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate,
                    (flowSummary.OpenWarehouseOrderCount,
                     "/siparis-islemleri/verilen-depo-siparisleri"),
                    (flowSummary.OpenCompanyOrderCount,
                     "/siparis-islemleri/verilen-firma-siparisleri"))),
            new(
                "openStockAnomaly",
                "Acik Stok Anomalisi",
                openStockAnomalyCount,
                openStockAnomalyCount > 0 ? Warning : Healthy,
                BuildOperationRoute("/stok-islemleri/stok-anomali-merkezi?status=Open", warehouseNo, lookbackStartDate, selectedDate)),
            new(
                "myOpenFeedback",
                "Acik Talebim",
                myOpenFeedbackCount,
                myOpenFeedbackCount > 0 ? Info : Healthy,
                "/home/sikayet-oneri/benim"),
            new(
                "todayShipment",
                isDateRange ? "Donemdeki Sevk" : "Bugunku Sevk",
                flowSummary.TodayShipmentCount,
                Info,
                BuildAggregateOperationRoute(
                    warehouseNo,
                    activityStartDate,
                    selectedDate,
                    (flowSummary.TodayInterWarehouseShipmentCount,
                     "/sevk-islemleri/giden-depolar-arasi-sevkler"),
                    (flowSummary.TodayCompanyShipmentCount,
                     "/sevk-islemleri/giden-firma-sevkleri"))),
            new(
                "todayReceiving",
                isDateRange ? "Donemdeki Kabul" : "Bugunku Kabul",
                flowSummary.TodayReceivingCount,
                Info,
                BuildOperationRoute(
                    "/mal-kabul-islemleri/depo-mal-kabulleri",
                    warehouseNo,
                    activityStartDate,
                    selectedDate))
        ];
    }

    private static IReadOnlyCollection<HomePriorityItemDto> BuildPriorities(
        int? warehouseNo,
        DateOnly lookbackStartDate,
        DateOnly selectedDate,
        FlowSummary flowSummary,
        int criticalStockAnomalyCount,
        int highStockAnomalyCount,
        int myOpenFeedbackCount)
    {
        var items = new List<HomePriorityItemDto>();

        AddEDespatchPriority(
            items,
            "interWarehouseShipmentEDespatch",
            "Depolar arasi sevk e-irsaliyesi bekliyor",
            "/sevk-islemleri/giden-depolar-arasi-sevkler",
            warehouseNo,
            lookbackStartDate,
            selectedDate,
            flowSummary.FailedInterWarehouseShipmentEDespatchCount,
            flowSummary.UnsubmittedInterWarehouseShipmentEDespatchCount);
        AddEDespatchPriority(
            items,
            "warehouseReturnEDespatch",
            "Depo iadesi e-irsaliyesi bekliyor",
            "/iade-islemleri/giden-depo-iadeleri",
            warehouseNo,
            lookbackStartDate,
            selectedDate,
            flowSummary.FailedWarehouseReturnEDespatchCount,
            flowSummary.UnsubmittedWarehouseReturnEDespatchCount);
        AddEDespatchPriority(
            items,
            "companyShipmentEDespatch",
            "Firma sevki e-irsaliyesi bekliyor",
            "/sevk-islemleri/giden-firma-sevkleri",
            warehouseNo,
            lookbackStartDate,
            selectedDate,
            flowSummary.FailedCompanyShipmentEDespatchCount,
            flowSummary.UnsubmittedCompanyShipmentEDespatchCount);
        AddEDespatchPriority(
            items,
            "companyReturnEDespatch",
            "Firma iadesi e-irsaliyesi bekliyor",
            "/iade-islemleri/firma-iadeleri",
            warehouseNo,
            lookbackStartDate,
            selectedDate,
            flowSummary.FailedCompanyReturnEDespatchCount,
            flowSummary.UnsubmittedCompanyReturnEDespatchCount);

        if (flowSummary.OtherFailedOperationCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "otherFailedFlows",
                Critical,
                "Hatali belge akisi var",
                $"Toplam {flowSummary.OtherFailedOperationCount} belge akisi hata almis durumda.",
                flowSummary.OtherFailedOperationCount,
                BuildFlowRoute(
                    warehouseNo,
                    preset: "other-failed",
                    direction: null,
                    startDate: lookbackStartDate,
                    endDate: selectedDate)));
        }

        if (criticalStockAnomalyCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "criticalStockAnomaly",
                Critical,
                "Kritik stok anomalisi var",
                $"{criticalStockAnomalyCount} kritik anomali acik durumda.",
                criticalStockAnomalyCount,
                BuildOperationRoute("/stok-islemleri/stok-anomali-merkezi?status=Open&severity=Critical", warehouseNo, lookbackStartDate, selectedDate)));
        }

        if (flowSummary.PendingReceivingCount > 0)
        {
            var description = flowSummary.OverduePendingReceivingCount > 0
                ? $"{flowSummary.PendingReceivingCount} depo hareketi kabul bekliyor ({flowSummary.OverduePendingReceivingCount} tanesi gecmis gunlerden)."
                : $"{flowSummary.PendingReceivingCount} depo hareketi henuz kabul edilmemis.";

            items.Add(new HomePriorityItemDto(
                "pendingReceiving",
                Warning,
                "Depo kabul bekliyor",
                description,
                flowSummary.PendingReceivingCount,
                BuildOperationRoute(
                    "/mal-kabul-islemleri/depo-mal-kabulleri",
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate)));
        }

        if (flowSummary.UnacceptedInterWarehouseShipmentCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "unacceptedInterWarehouseShipment",
                Info,
                "Depolar arasi sevk karsi depoda kabul bekliyor",
                $"{flowSummary.UnacceptedInterWarehouseShipmentCount} sevk karsi depo tarafindan henuz kabul edilmemis.",
                flowSummary.UnacceptedInterWarehouseShipmentCount,
                BuildOperationRoute(
                    "/sevk-islemleri/giden-depolar-arasi-sevkler",
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate)));
        }

        if (flowSummary.UnacceptedWarehouseReturnCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "unacceptedWarehouseReturn",
                Info,
                "Depo iadesi karsi depoda kabul bekliyor",
                $"{flowSummary.UnacceptedWarehouseReturnCount} iade karsi depo tarafindan henuz kabul edilmemis.",
                flowSummary.UnacceptedWarehouseReturnCount,
                BuildOperationRoute(
                    "/iade-islemleri/giden-depo-iadeleri",
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate)));
        }

        if (flowSummary.OpenWarehouseOrderCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "openWarehouseOrder",
                Warning,
                "AXATA gonderimi bekleyen depo siparisi var",
                $"{flowSummary.OpenWarehouseOrderCount} depo siparisinin AXATA gonderim adimi tamamlanmamis.",
                flowSummary.OpenWarehouseOrderCount,
                BuildOperationRoute(
                    "/siparis-islemleri/verilen-depo-siparisleri",
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate)));
        }

        if (flowSummary.OpenCompanyOrderCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "openCompanyOrder",
                Warning,
                "AXATA gonderimi bekleyen firma siparisi var",
                $"{flowSummary.OpenCompanyOrderCount} firma siparisinin AXATA gonderim adimi tamamlanmamis.",
                flowSummary.OpenCompanyOrderCount,
                BuildOperationRoute(
                    "/siparis-islemleri/verilen-firma-siparisleri",
                    warehouseNo,
                    lookbackStartDate,
                    selectedDate)));
        }

        if (highStockAnomalyCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "highStockAnomaly",
                Warning,
                "Yuksek onemli stok anomalisi var",
                $"{highStockAnomalyCount} yuksek onemli anomali takip bekliyor.",
                highStockAnomalyCount,
                BuildOperationRoute("/stok-islemleri/stok-anomali-merkezi?status=Open&severity=High", warehouseNo, lookbackStartDate, selectedDate)));
        }

        if (myOpenFeedbackCount > 0)
        {
            items.Add(new HomePriorityItemDto(
                "myOpenFeedback",
                Info,
                "Acik sikayet/onerin var",
                $"{myOpenFeedbackCount} talep henuz kapanmamis.",
                myOpenFeedbackCount,
                "/home/sikayet-oneri/benim"));
        }

        return items;
    }

    private static void AddEDespatchPriority(
        ICollection<HomePriorityItemDto> items,
        string code,
        string title,
        string route,
        int? warehouseNo,
        DateOnly startDate,
        DateOnly endDate,
        int failedCount,
        int unsubmittedCount)
    {
        var totalCount = failedCount + unsubmittedCount;
        if (totalCount == 0)
        {
            return;
        }

        var description = failedCount > 0 && unsubmittedCount > 0
            ? $"{failedCount} evrak hata aldi, {unsubmittedCount} evrak henuz gonderilmedi."
            : failedCount > 0
                ? $"{failedCount} evrak e-irsaliye gonderiminde hata aldi."
                : $"{unsubmittedCount} evrak olusturuldu ancak e-irsaliyesi henuz gonderilmedi.";

        items.Add(new HomePriorityItemDto(
            code,
            failedCount > 0 ? Critical : Warning,
            title,
            description,
            totalCount,
            BuildOperationRoute(route, warehouseNo, startDate, endDate)));
    }

    private static IReadOnlyCollection<HomeQuickActionDto> BuildQuickActions(
        int? warehouseNo,
        DateOnly lookbackStartDate,
        DateOnly selectedDate,
        bool isDateRange) =>
        [
            new(
                "actionRequiredFlows",
                "Bekleyen Eksik Islemleri Ac",
                BuildFlowRoute(
                    warehouseNo,
                    preset: "action-required",
                    direction: null,
                    startDate: lookbackStartDate,
                    endDate: selectedDate),
                "operasyon-islemleri.belge-akis-takibi.list"),
            new(
                "documentFlow",
                "Belge Akisina Git",
                isDateRange
                    ? BuildOperationRoute("/operasyon-islemleri/belge-akis-takibi", warehouseNo, lookbackStartDate, selectedDate)
                    : AppendWarehouseQuery("/operasyon-islemleri/belge-akis-takibi", warehouseNo),
                "operasyon-islemleri.belge-akis-takibi.list"),
            new(
                "stockAnomaly",
                "Stok Anomalilerini Ac",
                BuildOperationRoute("/stok-islemleri/stok-anomali-merkezi?status=Open", warehouseNo, lookbackStartDate, selectedDate),
                "stok-islemleri.stok-anomali-merkezi.list"),
            new(
                "feedback",
                "Sikayet/Oneri Gonder",
                "/home/sikayet-oneri",
                null)
        ];

    private static string ResolveOverallStatus(
        FlowSummary flowSummary,
        int criticalStockAnomalyCount,
        int highStockAnomalyCount,
        int openStockAnomalyCount,
        int myOpenFeedbackCount)
    {
        if (flowSummary.FailedEDespatchCount > 0 ||
            flowSummary.OtherFailedOperationCount > 0 ||
            criticalStockAnomalyCount > 0)
        {
            return Critical;
        }

        if (flowSummary.PendingReceivingCount > 0 ||
            flowSummary.UnsubmittedEDespatchCount > 0 ||
            flowSummary.OpenOrderCount > 0 ||
            highStockAnomalyCount > 0 ||
            openStockAnomalyCount > 0)
        {
            return Warning;
        }

        return flowSummary.UnacceptedOutgoingCount > 0 || myOpenFeedbackCount > 0
            ? Info
            : Healthy;
    }

    private static string CreateHeadline(int priorityCount) =>
        priorityCount == 0
            ? "Acil oncelik yok"
            : $"{priorityCount} oncelikli konu var";

    private static DateOnly ResolveLookbackStartDate(DateOnly date)
    {
        if (date < MinimumOperationalStartDate)
        {
            return date;
        }

        return MinimumOperationalStartDate;
    }

    private static bool IsShipment(DocumentFlowType documentType) =>
        documentType is DocumentFlowType.CompanyShipment or DocumentFlowType.InterWarehouseShipment;

    private static bool IsReturn(DocumentFlowType documentType) =>
        documentType is DocumentFlowType.CompanyReturn or DocumentFlowType.WarehouseReturn;

    private static bool IsDespatchDocument(DocumentFlowType documentType) =>
        IsShipment(documentType) || IsReturn(documentType);

    private static bool IsWarehouseMovement(DocumentFlowType documentType) =>
        documentType is DocumentFlowType.InterWarehouseShipment or DocumentFlowType.WarehouseReturn;

    private static bool IsFailedCreation(FlowRow flow) =>
        flow.CurrentStep == DocumentFlowStep.DocumentCreated &&
        flow.Status == DocumentFlowStatus.Failed;

    private static bool IsPendingReceiving(FlowRow flow) =>
        flow.TargetWarehouseNo.HasValue &&
        IsWarehouseMovement(flow.DocumentType) &&
        flow.CurrentStep == DocumentFlowStep.EDespatchSubmission &&
        flow.Status == DocumentFlowStatus.Succeeded;

    private static string BuildFlowRoute(
        int? warehouseNo,
        string? preset,
        string? direction,
        DateOnly startDate,
        DateOnly endDate)
    {
        var parameters = new List<string>();
        if (warehouseNo.HasValue)
        {
            parameters.Add($"warehouseNo={warehouseNo.Value}");
        }

        if (!string.IsNullOrWhiteSpace(preset))
        {
            parameters.Add($"preset={preset}");
        }

        if (!string.IsNullOrWhiteSpace(direction))
        {
            parameters.Add($"direction={direction}");
        }

        parameters.Add($"startDate={startDate:yyyy-MM-dd}");
        parameters.Add($"endDate={endDate:yyyy-MM-dd}");

        return $"/operasyon-islemleri/belge-akis-takibi?{string.Join("&", parameters)}";
    }

    private static string BuildOperationRoute(
        string route,
        int? warehouseNo,
        DateOnly startDate,
        DateOnly endDate)
    {
        var parameters = new List<string>();
        if (warehouseNo.HasValue)
        {
            parameters.Add($"warehouseNo={warehouseNo.Value}");
        }

        parameters.Add($"startDate={startDate:yyyy-MM-dd}");
        parameters.Add($"endDate={endDate:yyyy-MM-dd}");
        var separator = route.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{route}{separator}{string.Join("&", parameters)}";
    }

    private static string BuildAggregateOperationRoute(
        int? warehouseNo,
        DateOnly startDate,
        DateOnly endDate,
        params (int Count, string Route)[] operations)
    {
        var activeOperations = operations
            .Where(operation => operation.Count > 0)
            .ToArray();
        var route = activeOperations.Length == 1
            ? activeOperations[0].Route
            : "/operasyon-islemleri/depo-operasyon-paneli";

        return BuildOperationRoute(route, warehouseNo, startDate, endDate);
    }

    private static string AppendWarehouseQuery(string route, int? warehouseNo)
    {
        if (!warehouseNo.HasValue)
        {
            return route;
        }

        var separator = route.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{route}{separator}warehouseNo={warehouseNo.Value}";
    }

    private static DateTime ToUtc(DateOnly date)
    {
        var localStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local);
        return localStart.ToUniversalTime();
    }

    private static bool IsOpenOrder(FlowRow flow) =>
        flow.Status == DocumentFlowStatus.Succeeded &&
        flow.CurrentStep == DocumentFlowStep.OrderCreated &&
        flow.DocumentType is DocumentFlowType.IssuedWarehouseOrder or DocumentFlowType.IssuedCompanyOrder;

    private sealed record FlowRow(
        Guid Id, string FlowKey, string DocumentSerie, int DocumentOrderNo,
        DocumentFlowType DocumentType,
        int SourceWarehouseNo,
        int? TargetWarehouseNo,
        DocumentFlowStatus Status,
        DocumentFlowStep CurrentStep,
        string? ExternalUuid, string? ExternalDocumentNo,
        DateTime CreatedAtUtc,
        DateTime UpdatedAtUtc);

    private sealed record FlowSummary(
        int TodayShipmentCount,
        int TodayInterWarehouseShipmentCount,
        int TodayCompanyShipmentCount,
        int TodayReceivingCount,
        int PendingReceivingCount,
        int OverduePendingReceivingCount,
        int UnacceptedOutgoingCount,
        int UnacceptedInterWarehouseShipmentCount,
        int UnacceptedWarehouseReturnCount,
        int FailedEDespatchCount,
        int UnsubmittedEDespatchCount,
        int FailedInterWarehouseShipmentEDespatchCount,
        int UnsubmittedInterWarehouseShipmentEDespatchCount,
        int FailedWarehouseReturnEDespatchCount,
        int UnsubmittedWarehouseReturnEDespatchCount,
        int FailedCompanyShipmentEDespatchCount,
        int UnsubmittedCompanyShipmentEDespatchCount,
        int FailedCompanyReturnEDespatchCount,
        int UnsubmittedCompanyReturnEDespatchCount,
        int OtherFailedOperationCount,
        int OpenOrderCount,
        int OpenWarehouseOrderCount,
        int OpenCompanyOrderCount);

    private sealed record StockAnomalySummary(
        int OpenCount,
        int CriticalCount,
        int HighCount);
}
