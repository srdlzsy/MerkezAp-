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

public sealed class HomeWarehousePrioritiesService(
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
        var startUtc = ToUtc(activityStartDate);
        var endUtc = ToUtc(selectedDate.AddDays(1));
        var operationalDataStartUtc = ToUtc(lookbackStartDate);
        var warehouseName = await ResolveWarehouseNameAsync(request, cancellationToken);
        var movementSnapshot = await warehouseMovementSnapshotReader.ReadAsync(
            lookbackStartDate,
            selectedDate,
            cancellationToken);
        var axataOrderSnapshot = await axataOrderSnapshotReader.ReadAsync(
            lookbackStartDate,
            selectedDate,
            cancellationToken);
        var flowSummary = await LoadFlowSummaryAsync(
            request.WarehouseNo,
            selectedDate,
            activityStartDate,
            movementSnapshot,
            axataOrderSnapshot,
            startUtc,
            endUtc,
            operationalDataStartUtc,
            cancellationToken);
        var stockAnomalySummary = await LoadStockAnomalySummaryAsync(
            request.WarehouseNo,
            operationalDataStartUtc,
            isDateRange ? endUtc : null,
            cancellationToken);
        var myOpenFeedbackCount = await LoadMyOpenFeedbackCountAsync(
            request.UserId,
            cancellationToken);

        var priorities = BuildPriorities(
            request.WarehouseNo,
            lookbackStartDate,
            selectedDate,
            flowSummary,
            stockAnomalySummary.CriticalCount,
            stockAnomalySummary.HighCount,
            myOpenFeedbackCount);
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

        return new HomeWarehousePrioritiesDto(
            selectedDate,
            clock.UtcNow,
            request.WarehouseNo,
            warehouseName,
            overallStatus,
            CreateHeadline(priorities.Count),
            metrics,
            priorities,
            BuildQuickActions(request.WarehouseNo, lookbackStartDate, selectedDate, isDateRange))
        {
            StartDate = lookbackStartDate,
            EndDate = selectedDate,
            IsDateRange = isDateRange
        };
    }

    private async Task<FlowSummary> LoadFlowSummaryAsync(
        int? warehouseNo,
        DateOnly selectedDate,
        DateOnly activityStartDate,
        WarehouseMovementMikroSnapshot movementSnapshot,
        AxataOrderMikroSnapshot axataOrderSnapshot,
        DateTime startUtc,
        DateTime endUtc,
        DateTime operationalDataStartUtc,
        CancellationToken cancellationToken)
    {
        var hasWarehouseNo = warehouseNo.HasValue;
        var scopedWarehouseNo = warehouseNo ?? 0;
        var selectedDayStartUtc = ToUtc(selectedDate);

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

        IReadOnlyCollection<FlowRow> rows;
        try
        {
            rows = await query
                .Select(flow => new FlowRow(
                    flow.FlowKey,
                    flow.DocumentType,
                    flow.SourceWarehouseNo,
                    flow.TargetWarehouseNo,
                    flow.Status,
                    flow.CurrentStep,
                    flow.ExternalUuid,
                    flow.CreatedAtUtc,
                    flow.UpdatedAtUtc))
                .ToListAsync(cancellationToken);
        }
        catch (Exception exception) when (OptionalAuthTableExceptionClassifier.IsMissingTable(exception))
        {
            logger.LogWarning(
                exception,
                "Home warehouse priorities will continue without document flow audit data because the optional table is unavailable.");
            rows = [];
        }

        var operationalRows = rows
            .Where(flow => flow.CreatedAtUtc >= operationalDataStartUtc && flow.CreatedAtUtc < endUtc)
            .ToArray();

        var todayShipmentCount = rows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            IsShipment(flow.DocumentType) &&
            flow.CreatedAtUtc >= startUtc &&
            flow.CreatedAtUtc < endUtc &&
            !IsFailedCreation(flow));
        var todayInterWarehouseShipmentCount = rows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            flow.DocumentType == DocumentFlowType.InterWarehouseShipment &&
            flow.CreatedAtUtc >= startUtc &&
            flow.CreatedAtUtc < endUtc &&
            !IsFailedCreation(flow));
        var todayCompanyShipmentCount = rows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            flow.DocumentType == DocumentFlowType.CompanyShipment &&
            flow.CreatedAtUtc >= startUtc &&
            flow.CreatedAtUtc < endUtc &&
            !IsFailedCreation(flow));

        var todayReceivingCount = rows.Count(flow =>
            (!hasWarehouseNo || flow.TargetWarehouseNo == scopedWarehouseNo) &&
            flow.CurrentStep == DocumentFlowStep.WarehouseReceivingAccepted &&
            flow.UpdatedAtUtc >= startUtc &&
            flow.UpdatedAtUtc < endUtc);

        var pendingReceivingCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.TargetWarehouseNo == scopedWarehouseNo) &&
            IsPendingReceiving(flow));

        var overduePendingReceivingCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.TargetWarehouseNo == scopedWarehouseNo) &&
            IsPendingReceiving(flow) &&
            flow.CreatedAtUtc < selectedDayStartUtc);

        var unacceptedOutgoingCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            IsPendingReceiving(flow));
        var unacceptedInterWarehouseShipmentCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            flow.DocumentType == DocumentFlowType.InterWarehouseShipment &&
            IsPendingReceiving(flow));
        var unacceptedWarehouseReturnCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            flow.DocumentType == DocumentFlowType.WarehouseReturn &&
            IsPendingReceiving(flow));

        var failedEDespatchCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            flow.CurrentStep == DocumentFlowStep.EDespatchSubmission &&
            flow.Status == DocumentFlowStatus.Failed);
        var failedInterWarehouseShipmentEDespatchCount = CountFailedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.InterWarehouseShipment);
        var failedWarehouseReturnEDespatchCount = CountFailedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.WarehouseReturn);
        var failedCompanyShipmentEDespatchCount = CountFailedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.CompanyShipment);
        var failedCompanyReturnEDespatchCount = CountFailedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.CompanyReturn);

        var unsubmittedEDespatchCount = operationalRows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
            flow.CurrentStep != DocumentFlowStep.DocumentDeleted &&
            flow.CurrentStep != DocumentFlowStep.WarehouseReceivingAccepted &&
            flow.Status == DocumentFlowStatus.Succeeded &&
            flow.ExternalUuid == null &&
            IsDespatchDocument(flow.DocumentType) &&
            (flow.CurrentStep == DocumentFlowStep.DocumentCreated ||
             flow.CurrentStep == DocumentFlowStep.AxataDocumentImported ||
             flow.CurrentStep == DocumentFlowStep.DocumentUpdated));
        var unsubmittedInterWarehouseShipmentEDespatchCount = CountUnsubmittedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.InterWarehouseShipment);
        var unsubmittedWarehouseReturnEDespatchCount = CountUnsubmittedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.WarehouseReturn);
        var unsubmittedCompanyShipmentEDespatchCount = CountUnsubmittedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.CompanyShipment);
        var unsubmittedCompanyReturnEDespatchCount = CountUnsubmittedEDespatch(
            operationalRows,
            hasWarehouseNo,
            scopedWarehouseNo,
            DocumentFlowType.CompanyReturn);

        if (movementSnapshot.IsAvailable)
        {
            var movements = movementSnapshot.Rows;
            var companyMovements = movementSnapshot.CompanyRows ?? [];
            todayShipmentCount = movements.Count(row =>
                                     (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                                     row.DocumentDate >= activityStartDate && row.DocumentDate <= selectedDate &&
                                     !row.IsReturn) +
                                 companyMovements.Count(row =>
                                     (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                                     row.DocumentDate >= activityStartDate && row.DocumentDate <= selectedDate &&
                                     !row.IsReturn);
            todayInterWarehouseShipmentCount = movements.Count(row =>
                (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                row.DocumentDate >= activityStartDate && row.DocumentDate <= selectedDate &&
                !row.IsReturn);
            todayCompanyShipmentCount = companyMovements.Count(row =>
                (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                row.DocumentDate >= activityStartDate && row.DocumentDate <= selectedDate &&
                !row.IsReturn);
            todayReceivingCount = movements.Count(row =>
                (!hasWarehouseNo || row.TargetWarehouseNo == scopedWarehouseNo) &&
                row.IsAccepted &&
                row.UpdatedAt.HasValue &&
                DateOnly.FromDateTime(row.UpdatedAt.Value) >= activityStartDate &&
                DateOnly.FromDateTime(row.UpdatedAt.Value) <= selectedDate);
            pendingReceivingCount = movements.Count(row =>
                (!hasWarehouseNo || row.TargetWarehouseNo == scopedWarehouseNo) &&
                !row.IsAccepted &&
                row.IsEDespatchSent);
            overduePendingReceivingCount = movements.Count(row =>
                (!hasWarehouseNo || row.TargetWarehouseNo == scopedWarehouseNo) &&
                !row.IsAccepted &&
                row.IsEDespatchSent &&
                row.DocumentDate < selectedDate);
            unacceptedOutgoingCount = movements.Count(row =>
                (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                !row.IsAccepted &&
                row.IsEDespatchSent);
            unacceptedInterWarehouseShipmentCount = movements.Count(row =>
                (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                !row.IsReturn &&
                !row.IsAccepted &&
                row.IsEDespatchSent);
            unacceptedWarehouseReturnCount = movements.Count(row =>
                (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                row.IsReturn &&
                !row.IsAccepted &&
                row.IsEDespatchSent);

            var failedEDespatchKeys = operationalRows
                .Where(flow =>
                    (!hasWarehouseNo || flow.SourceWarehouseNo == scopedWarehouseNo) &&
                    flow.CurrentStep == DocumentFlowStep.EDespatchSubmission &&
                    flow.Status == DocumentFlowStatus.Failed)
                .Select(flow => flow.FlowKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pendingInterWarehouseShipmentEDespatchKeys = movements
                .Where(row =>
                    (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                    !row.IsReturn &&
                    !row.IsAccepted &&
                    !row.IsEDespatchSent)
                .Select(row => DocumentFlowKeys.Create(
                    DocumentFlowType.InterWarehouseShipment,
                    row.SourceWarehouseNo,
                    row.DocumentSerie,
                    row.DocumentOrderNo))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pendingWarehouseReturnEDespatchKeys = movements
                .Where(row =>
                    (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                    row.IsReturn &&
                    !row.IsAccepted &&
                    !row.IsEDespatchSent)
                .Select(row => DocumentFlowKeys.Create(
                    DocumentFlowType.WarehouseReturn,
                    row.SourceWarehouseNo,
                    row.DocumentSerie,
                    row.DocumentOrderNo))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pendingCompanyShipmentEDespatchKeys = companyMovements
                .Where(row =>
                    (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                    !row.IsReturn &&
                    row.IsEDespatchRequired &&
                    !row.IsEDespatchSent)
                .Select(row => DocumentFlowKeys.Create(
                    DocumentFlowType.CompanyShipment,
                    row.SourceWarehouseNo,
                    row.DocumentSerie,
                    row.DocumentOrderNo))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pendingCompanyReturnEDespatchKeys = companyMovements
                .Where(row =>
                    (!hasWarehouseNo || row.SourceWarehouseNo == scopedWarehouseNo) &&
                    row.IsReturn &&
                    row.IsEDespatchRequired &&
                    !row.IsEDespatchSent)
                .Select(row => DocumentFlowKeys.Create(
                    DocumentFlowType.CompanyReturn,
                    row.SourceWarehouseNo,
                    row.DocumentSerie,
                    row.DocumentOrderNo))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            failedInterWarehouseShipmentEDespatchCount =
                pendingInterWarehouseShipmentEDespatchKeys.Count(failedEDespatchKeys.Contains);
            failedWarehouseReturnEDespatchCount =
                pendingWarehouseReturnEDespatchKeys.Count(failedEDespatchKeys.Contains);
            failedCompanyShipmentEDespatchCount =
                pendingCompanyShipmentEDespatchKeys.Count(failedEDespatchKeys.Contains);
            failedCompanyReturnEDespatchCount =
                pendingCompanyReturnEDespatchKeys.Count(failedEDespatchKeys.Contains);
            unsubmittedInterWarehouseShipmentEDespatchCount =
                pendingInterWarehouseShipmentEDespatchKeys.Count(key => !failedEDespatchKeys.Contains(key));
            unsubmittedWarehouseReturnEDespatchCount =
                pendingWarehouseReturnEDespatchKeys.Count(key => !failedEDespatchKeys.Contains(key));
            unsubmittedCompanyShipmentEDespatchCount =
                pendingCompanyShipmentEDespatchKeys.Count(key => !failedEDespatchKeys.Contains(key));
            unsubmittedCompanyReturnEDespatchCount =
                pendingCompanyReturnEDespatchKeys.Count(key => !failedEDespatchKeys.Contains(key));
            failedEDespatchCount =
                failedInterWarehouseShipmentEDespatchCount +
                failedWarehouseReturnEDespatchCount +
                failedCompanyShipmentEDespatchCount +
                failedCompanyReturnEDespatchCount;
            unsubmittedEDespatchCount =
                unsubmittedInterWarehouseShipmentEDespatchCount +
                unsubmittedWarehouseReturnEDespatchCount +
                unsubmittedCompanyShipmentEDespatchCount +
                unsubmittedCompanyReturnEDespatchCount;
        }

        var otherFailedOperationCount = operationalRows.Count(flow =>
            (!hasWarehouseNo ||
             flow.SourceWarehouseNo == scopedWarehouseNo ||
             flow.TargetWarehouseNo == scopedWarehouseNo) &&
            flow.CurrentStep != DocumentFlowStep.EDespatchSubmission &&
            flow.Status == DocumentFlowStatus.Failed);

        var openWarehouseOrderCount = axataOrderSnapshot.IsAvailable
            ? axataOrderSnapshot.Rows.Count(row =>
                row.DocumentType == DocumentFlowType.IssuedWarehouseOrder &&
                !row.IsSent &&
                (!hasWarehouseNo ||
                 row.SourceWarehouseNo == scopedWarehouseNo ||
                 row.TargetWarehouseNo == scopedWarehouseNo))
            : operationalRows.Count(flow =>
                (!hasWarehouseNo ||
                 flow.SourceWarehouseNo == scopedWarehouseNo ||
                 flow.TargetWarehouseNo == scopedWarehouseNo) &&
                flow.DocumentType == DocumentFlowType.IssuedWarehouseOrder &&
                IsOpenOrder(flow));
        var openCompanyOrderCount = axataOrderSnapshot.IsAvailable
            ? axataOrderSnapshot.Rows.Count(row =>
                row.DocumentType == DocumentFlowType.IssuedCompanyOrder &&
                !row.IsSent &&
                (!hasWarehouseNo ||
                 row.SourceWarehouseNo == scopedWarehouseNo ||
                 row.TargetWarehouseNo == scopedWarehouseNo))
            : operationalRows.Count(flow =>
                (!hasWarehouseNo ||
                 flow.SourceWarehouseNo == scopedWarehouseNo ||
                 flow.TargetWarehouseNo == scopedWarehouseNo) &&
                flow.DocumentType == DocumentFlowType.IssuedCompanyOrder &&
                IsOpenOrder(flow));
        var openOrderCount = openWarehouseOrderCount + openCompanyOrderCount;

        return new FlowSummary(
            todayShipmentCount,
            todayInterWarehouseShipmentCount,
            todayCompanyShipmentCount,
            todayReceivingCount,
            pendingReceivingCount,
            overduePendingReceivingCount,
            unacceptedOutgoingCount,
            unacceptedInterWarehouseShipmentCount,
            unacceptedWarehouseReturnCount,
            failedEDespatchCount,
            unsubmittedEDespatchCount,
            failedInterWarehouseShipmentEDespatchCount,
            unsubmittedInterWarehouseShipmentEDespatchCount,
            failedWarehouseReturnEDespatchCount,
            unsubmittedWarehouseReturnEDespatchCount,
            failedCompanyShipmentEDespatchCount,
            unsubmittedCompanyShipmentEDespatchCount,
            failedCompanyReturnEDespatchCount,
            unsubmittedCompanyReturnEDespatchCount,
            otherFailedOperationCount,
            openOrderCount,
            openWarehouseOrderCount,
            openCompanyOrderCount);
    }

    private async Task<StockAnomalySummary> LoadStockAnomalySummaryAsync(
        int? warehouseNo,
        DateTime operationalDataStartUtc,
        DateTime? endUtc,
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
            return new StockAnomalySummary(0, 0, 0);
        }
    }

    private async Task<int> LoadMyOpenFeedbackCountAsync(
        Guid userId,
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
        var warehouseName = await mikroDbContext.DEPOLARs
            .AsNoTracking()
            .Where(warehouse => warehouse.dep_no == warehouseNo)
            .Select(warehouse => warehouse.dep_adi)
            .FirstOrDefaultAsync(cancellationToken);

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
                    preset: "failed-only",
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

    private static bool IsOrder(DocumentFlowType documentType) =>
        documentType is DocumentFlowType.IssuedCompanyOrder
            or DocumentFlowType.ReceivedCompanyOrder
            or DocumentFlowType.IssuedWarehouseOrder
            or DocumentFlowType.ReceivedWarehouseOrder;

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

    private static int CountFailedEDespatch(
        IEnumerable<FlowRow> flows,
        bool hasWarehouseNo,
        int warehouseNo,
        DocumentFlowType documentType) =>
        flows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == warehouseNo) &&
            flow.DocumentType == documentType &&
            flow.CurrentStep == DocumentFlowStep.EDespatchSubmission &&
            flow.Status == DocumentFlowStatus.Failed);

    private static int CountUnsubmittedEDespatch(
        IEnumerable<FlowRow> flows,
        bool hasWarehouseNo,
        int warehouseNo,
        DocumentFlowType documentType) =>
        flows.Count(flow =>
            (!hasWarehouseNo || flow.SourceWarehouseNo == warehouseNo) &&
            flow.DocumentType == documentType &&
            flow.CurrentStep != DocumentFlowStep.DocumentDeleted &&
            flow.CurrentStep != DocumentFlowStep.WarehouseReceivingAccepted &&
            flow.Status == DocumentFlowStatus.Succeeded &&
            flow.ExternalUuid == null &&
            (flow.CurrentStep == DocumentFlowStep.DocumentCreated ||
             flow.CurrentStep == DocumentFlowStep.AxataDocumentImported ||
             flow.CurrentStep == DocumentFlowStep.DocumentUpdated));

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
        string FlowKey,
        DocumentFlowType DocumentType,
        int SourceWarehouseNo,
        int? TargetWarehouseNo,
        DocumentFlowStatus Status,
        DocumentFlowStep CurrentStep,
        string? ExternalUuid,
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
