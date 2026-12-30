using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.Home.DepoOncelikleri;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Home.DepoOncelikleri;

public sealed class HomeWarehousePrioritiesServiceTests
{
    [Fact]
    public async Task Documents_UsesSameScopedRowsAsCardsAndSeparatesVerificationFromMissing()
    {
        using var auth = CreateAuthDbContext();
        using var mikro = CreateMikroDbContext();
        var end = new DateOnly(2026, 12, 30);
        var now = end.ToDateTime(TimeOnly.MinValue);
        auth.EDespatchSubmissions.Add(new EDespatchSubmission("InterWarehouseShipment:53:F53:4",
            "F53-4", Guid.NewGuid().ToString(), "{}", now));
        await auth.SaveChangesAsync();
        var reader = new StaticMikroSnapshotReader(new WarehouseMovementMikroSnapshot(true,
        [
            new("F50", 1, false, 50, 53, end, now, null, false, true),
            new("F50", 2, false, 50, 53, end.AddDays(-1), now, null, false, true),
            new("F50", 3, false, 50, 55, end, now, null, false, true),
            new("F53", 4, false, 53, 50, end, now, null, false, false),
            new("F53", 5, false, 53, 50, end, now, null, false, false),
            new("F50", 6, false, 50, 53, end, now, now, true, true)
        ]));
        var service = new HomeWarehousePrioritiesService(auth, mikro, reader,
            new StaticAxataOrderSnapshotReader(new AxataOrderMikroSnapshot(true,
            [
                new(DocumentFlowType.IssuedWarehouseOrder, 55, 53, "D55", 9, end, now, now, false, 1, 0, "issued-warehouse-order-sync")
            ])),
            new FixedClock(now), NullLogger<HomeWarehousePrioritiesService>.Instance);
        var request = new HomeWarehousePrioritiesRequest(end, null, null, Guid.NewGuid(), end.AddDays(-29), end)
        {
            ModuleScopes = new Dictionary<string, int?> { [HomePriorityModules.Receiving] = 53, [HomePriorityModules.Shipment] = 53, [HomePriorityModules.Order] = 53 }
        };
        Task<HomePriorityPageDto> Page(string code, int page = 1) =>
            service.GetDocumentsAsync(request, code, page, 1, CancellationToken.None);
        var board = await service.GetAsync(request, CancellationToken.None);
        var pending = await Page("pendingReceiving");
        Assert.Equal(2, pending.TotalCount);
        Assert.Equal(pending.TotalCount, board.Metrics.Single(m => m.Code == "pendingReceiving").Value);
        Assert.Equal(2, Assert.Single(pending.Items).DocumentOrderNo);
        Assert.Equal(1, Assert.Single((await Page("pendingReceiving", 2)).Items).DocumentOrderNo);
        Assert.Equal(4, Assert.Single((await Page("despatchVerification")).Items).DocumentOrderNo);
        Assert.Equal(5, Assert.Single((await Page("despatchMissing")).Items).DocumentOrderNo);
        Assert.Equal("none", Assert.Single((await Page("failedEDespatch")).Items).DespatchAction);
        Assert.Equal("send", Assert.Single((await Page("failedEDespatch", 2)).Items).DespatchAction);
        Assert.Equal("none", Assert.Single(pending.Items).DespatchAction);
        Assert.Empty((await Page("openOrder")).Items);
        Assert.Equal(4, (await Page("carryOver")).TotalCount);
        Assert.Equal(6, Assert.Single((await Page("todayReceiving")).Items).DocumentOrderNo);
        await Assert.ThrowsAsync<ArgumentException>(() => Page("unknown"));
        await Assert.ThrowsAsync<ArgumentException>(() => Page("openOrder", 0));
        var denied = await service.GetDocumentsAsync(request with { ModuleScopes = new Dictionary<string, int?>() },
            "pendingReceiving", 1, 50, CancellationToken.None);
        Assert.Empty(denied.Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAsync_CustomRangeIncludesBothDaysAndAlignsMetricsAndRoutes(bool mikroAvailable)
    {
        await using var auth = CreateAuthDbContext();
        await using var mikro = CreateMikroDbContext();
        var start = new DateOnly(2026, 12, 10);
        var end = start.AddDays(1);
        foreach (var offset in new[] { -1, 0, 1, 2 })
        {
            var date = start.AddDays(offset);
            var local = date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Local);
            auth.DocumentFlows.Add(CreatePendingReceivingFlow($"flow-{offset}", 53, 104, local.ToUniversalTime()));
            auth.StockAnomalies.Add(CreateAnomaly($"anomaly-{offset}", StockAnomalySeverity.Critical,
                53, null, local.ToUniversalTime()));
        }
        await auth.SaveChangesAsync();
        var reader = new StaticMikroSnapshotReader(new WarehouseMovementMikroSnapshot(mikroAvailable,
        [
            new("F53", 1, false, 53, 104, start, start.ToDateTime(TimeOnly.MinValue), null, false, true),
            new("F53", 2, false, 53, 104, end, end.ToDateTime(TimeOnly.MinValue), null, false, true),
            new("F50", 3, false, 50, 53, start, start.ToDateTime(TimeOnly.MinValue), start.ToDateTime(new TimeOnly(12, 0)), true, true),
            new("F50", 4, false, 50, 53, end, end.ToDateTime(TimeOnly.MinValue), end.ToDateTime(new TimeOnly(12, 0)), true, true)
        ]));
        var service = new HomeWarehousePrioritiesService(auth, mikro, reader,
            new UnavailableAxataOrderSnapshotReader(), new FixedClock(DateTime.UtcNow),
            NullLogger<HomeWarehousePrioritiesService>.Instance);

        var result = await service.GetAsync(new HomeWarehousePrioritiesRequest(
            end.AddDays(10), 53, "DEPO 53", Guid.NewGuid(), start, end), CancellationToken.None);

        Assert.True(result.IsDateRange);
        Assert.Equal(start, result.StartDate);
        Assert.Equal(end, result.EndDate);
        Assert.Equal(end, result.Date);
        Assert.Equal((start, end), reader.LastRange);
        Assert.Equal(2, result.Metrics.Single(metric => metric.Code == "todayShipment").Value);
        Assert.Equal("Donemdeki Sevk", result.Metrics.Single(metric => metric.Code == "todayShipment").Label);
        Assert.Equal(mikroAvailable ? 2 : 0, result.Metrics.Single(metric => metric.Code == "todayReceiving").Value);
        Assert.Equal(2, result.Metrics.Single(metric => metric.Code == "unacceptedOutgoing").Value);
        Assert.Equal(2, result.Metrics.Single(metric => metric.Code == "openStockAnomaly").Value);
        foreach (var route in result.Metrics.Select(metric => metric.Route)
                     .Concat(result.Priorities.Select(priority => priority.Route))
                     .Concat(result.QuickActions.Select(action => action.Route))
                     .Where(route => route is not null && !route.StartsWith("/home/", StringComparison.Ordinal)))
        {
            Assert.Contains("startDate=2026-12-10", route, StringComparison.Ordinal);
            Assert.Contains("endDate=2026-12-11", route, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("2026-12-10", null)]
    [InlineData(null, "2026-12-10")]
    [InlineData("2026-12-11", "2026-12-10")]
    [InlineData("9999-12-31", "9999-12-31")]
    public async Task GetAsync_RejectsInvalidRangeBeforeReadingData(string? start, string? end)
    {
        await using var auth = CreateAuthDbContext();
        await using var mikro = CreateMikroDbContext();
        var reader = new StaticMikroSnapshotReader(WarehouseMovementMikroSnapshot.Unavailable);
        var service = new HomeWarehousePrioritiesService(auth, mikro, reader,
            new UnavailableAxataOrderSnapshotReader(), new FixedClock(DateTime.UtcNow),
            NullLogger<HomeWarehousePrioritiesService>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => service.GetAsync(new HomeWarehousePrioritiesRequest(
            new DateOnly(2026, 12, 21), 53, "DEPO 53", Guid.NewGuid(),
            start is null ? null : DateOnly.Parse(start), end is null ? null : DateOnly.Parse(end)), CancellationToken.None));
        Assert.Null(reader.LastRange);
    }

    [Fact]
    public async Task GetAsync_UsesMikroSnapshotForWarehouseMovementMetrics()
    {
        await using var authDbContext = CreateAuthDbContext();
        await using var mikroDbContext = CreateMikroDbContext();
        var selectedDate = new DateOnly(2026, 11, 10);
        var createdAt = new DateTime(2026, 11, 10, 8, 0, 0);
        var snapshot = new WarehouseMovementMikroSnapshot(
            true,
            [
                new("F53", 1, false, 53, 104, selectedDate, createdAt, null, false, true),
                new("F50", 2, false, 50, 53, selectedDate.AddDays(-1), createdAt.AddDays(-1), null, false, true),
                new("F50", 3, false, 50, 53, selectedDate, createdAt, createdAt.AddMinutes(20), true, true),
                new("F53", 4, false, 53, 104, selectedDate, createdAt, null, false, false)
            ]);
        var staleFlow = new DocumentFlow(
            Guid.NewGuid(),
            "IssuedWarehouseOrder:53:D53:10",
            DocumentFlowType.IssuedWarehouseOrder,
            53,
            104,
            "D53",
            10,
            createdAt);
        staleFlow.Record(
            DocumentFlowStep.OrderCreated,
            DocumentFlowStatus.Succeeded,
            "Siparis olusturuldu.",
            null,
            null,
            createdAt);
        authDbContext.DocumentFlows.Add(staleFlow);
        await authDbContext.SaveChangesAsync();

        var axataSnapshot = new AxataOrderMikroSnapshot(
            true,
            [
                new(DocumentFlowType.IssuedWarehouseOrder, 53, 104, "D53", 10, selectedDate,
                    createdAt, createdAt, true, 10, 0, "issued-warehouse-order-sync"),
                new(DocumentFlowType.IssuedWarehouseOrder, 53, 105, "D53", 11, selectedDate,
                    createdAt, createdAt, false, 10, 0, "issued-warehouse-order-sync")
            ]);
        var service = new HomeWarehousePrioritiesService(
            authDbContext,
            mikroDbContext,
            new StaticMikroSnapshotReader(snapshot),
            new StaticAxataOrderSnapshotReader(axataSnapshot),
            new FixedClock(new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc)),
            NullLogger<HomeWarehousePrioritiesService>.Instance);

        var result = await service.GetAsync(
            new HomeWarehousePrioritiesRequest(
                selectedDate,
                WarehouseNo: 53,
                WarehouseName: "DEPO 53",
                UserId: Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(2, result.Metrics.Single(metric => metric.Code == "todayShipment").Value);
        Assert.False(result.IsDateRange);
        Assert.Equal(new DateOnly(2026, 11, 1), result.StartDate);
        Assert.Equal(selectedDate, result.EndDate);
        Assert.Equal("/operasyon-islemleri/belge-akis-takibi?warehouseNo=53",
            result.QuickActions.Single(action => action.Code == "documentFlow").Route);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "todayReceiving").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "pendingReceiving").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "unacceptedOutgoing").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "failedEDespatch").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "openOrder").Value);
        Assert.StartsWith(
            "/sevk-islemleri/giden-depolar-arasi-sevkler?",
            result.Metrics.Single(metric => metric.Code == "failedEDespatch").Route,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "/sevk-islemleri/giden-depolar-arasi-sevkler?",
            result.Metrics.Single(metric => metric.Code == "unacceptedOutgoing").Route,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "/siparis-islemleri/verilen-depo-siparisleri?",
            result.Metrics.Single(metric => metric.Code == "openOrder").Route,
            StringComparison.Ordinal);

        var eDespatchPriority = result.Priorities.Single(
            priority => priority.Code == "interWarehouseShipmentEDespatch");
        Assert.StartsWith(
            "/sevk-islemleri/giden-depolar-arasi-sevkler?",
            eDespatchPriority.Route,
            StringComparison.Ordinal);
        Assert.Contains("startDate=2026-11-01", eDespatchPriority.Route, StringComparison.Ordinal);
        Assert.Contains("endDate=2026-11-10", eDespatchPriority.Route, StringComparison.Ordinal);

        var unacceptedPriority = result.Priorities.Single(
            priority => priority.Code == "unacceptedInterWarehouseShipment");
        Assert.StartsWith(
            "/sevk-islemleri/giden-depolar-arasi-sevkler?",
            unacceptedPriority.Route,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetAsync_CountsOperationalDataWithinLookbackWindowAndExcludesDeletedFlows()
    {
        await using var authDbContext = CreateAuthDbContext();
        await using var mikroDbContext = CreateMikroDbContext();
        var now = new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);
        var withinThirtyDayLookback = new DateTime(2026, 10, 20, 8, 0, 0, DateTimeKind.Utc);
        var beforeThirtyDayLookback = new DateTime(2026, 10, 5, 20, 0, 0, DateTimeKind.Utc);
        var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");

        authDbContext.StockAnomalies.Add(CreateAnomaly(
            "critical-53",
            StockAnomalySeverity.Critical,
            warehouseNo: 53,
            relatedWarehouseNo: null,
            now));
        authDbContext.StockAnomalies.Add(CreateAnomaly(
            "high-53",
            StockAnomalySeverity.High,
            warehouseNo: 53,
            relatedWarehouseNo: 12,
            now));
        authDbContext.StockAnomalies.Add(CreateAnomaly(
            "related-53",
            StockAnomalySeverity.High,
            warehouseNo: 12,
            relatedWarehouseNo: 53,
            now));
        authDbContext.StockAnomalies.Add(CreateAnomaly(
            "acknowledged-53",
            StockAnomalySeverity.Critical,
            warehouseNo: 53,
            relatedWarehouseNo: null,
            now,
            StockAnomalyStatus.Acknowledged));
        authDbContext.StockAnomalies.Add(CreateAnomaly(
            "old-critical-53",
            StockAnomalySeverity.Critical,
            warehouseNo: 53,
            relatedWarehouseNo: null,
            beforeThirtyDayLookback));

        authDbContext.DocumentFlows.Add(CreatePendingReceivingFlow(
            "too-old-flow",
            sourceWarehouseNo: 50,
            targetWarehouseNo: 53,
            beforeThirtyDayLookback));
        authDbContext.DocumentFlows.Add(CreatePendingReceivingFlow(
            "october-pending-flow",
            sourceWarehouseNo: 50,
            targetWarehouseNo: 53,
            withinThirtyDayLookback));
        authDbContext.DocumentFlows.Add(CreatePendingReceivingFlow(
            "today-pending-flow",
            sourceWarehouseNo: 50,
            targetWarehouseNo: 53,
            now));

        var deletedFlow = CreatePendingReceivingFlow(
            "deleted-flow",
            sourceWarehouseNo: 50,
            targetWarehouseNo: 53,
            now);
        deletedFlow.Record(
            DocumentFlowStep.DocumentDeleted,
            DocumentFlowStatus.Succeeded,
            "Belge silindi.",
            error: null,
            changedByUserId: null,
            occurredAtUtc: now);
        authDbContext.DocumentFlows.Add(deletedFlow);

        var outgoingUnacceptedAndUnsubmittedFlow = CreatePendingReceivingFlow(
            "outgoing-from-53",
            sourceWarehouseNo: 53,
            targetWarehouseNo: 104,
            now);
        authDbContext.DocumentFlows.Add(outgoingUnacceptedAndUnsubmittedFlow);

        var unsubmittedFlow = new DocumentFlow(
            Guid.NewGuid(),
            "unsubmitted-53",
            DocumentFlowType.InterWarehouseShipment,
            sourceWarehouseNo: 53,
            targetWarehouseNo: 104,
            documentSerie: "F53",
            documentOrderNo: 2,
            createdAtUtc: now);
        authDbContext.DocumentFlows.Add(unsubmittedFlow);

        var openOrderFlow = new DocumentFlow(
            Guid.NewGuid(),
            "IssuedWarehouseOrder:53:D53:3",
            DocumentFlowType.IssuedWarehouseOrder,
            sourceWarehouseNo: 53,
            targetWarehouseNo: 104,
            documentSerie: "D53",
            documentOrderNo: 3,
            createdAtUtc: now);
        openOrderFlow.Record(
            DocumentFlowStep.OrderCreated,
            DocumentFlowStatus.Succeeded,
            "Siparis olusturuldu.",
            error: null,
            changedByUserId: null,
            occurredAtUtc: now);
        authDbContext.DocumentFlows.Add(openOrderFlow);

        var orderBeforeOperationalStart = new DocumentFlow(
            Guid.NewGuid(),
            "IssuedWarehouseOrder:53:D53:2",
            DocumentFlowType.IssuedWarehouseOrder,
            sourceWarehouseNo: 53,
            targetWarehouseNo: 104,
            documentSerie: "D53",
            documentOrderNo: 2,
            createdAtUtc: withinThirtyDayLookback);
        orderBeforeOperationalStart.Record(
            DocumentFlowStep.OrderCreated,
            DocumentFlowStatus.Succeeded,
            "Siparis olusturuldu.",
            error: null,
            changedByUserId: null,
            occurredAtUtc: withinThirtyDayLookback);
        authDbContext.DocumentFlows.Add(orderBeforeOperationalStart);

        await authDbContext.SaveChangesAsync();

        var service = new HomeWarehousePrioritiesService(
            authDbContext,
            mikroDbContext,
            new UnavailableMikroSnapshotReader(),
            new UnavailableAxataOrderSnapshotReader(),
            new FixedClock(now),
            NullLogger<HomeWarehousePrioritiesService>.Instance);

        var result = await service.GetAsync(
            new HomeWarehousePrioritiesRequest(
                new DateOnly(2026, 11, 10),
                WarehouseNo: 53,
                WarehouseName: "ET-SARKUTERI DEPO",
                UserId: userId),
            CancellationToken.None);

        Assert.Equal(2, result.Metrics.Single(metric => metric.Code == "openStockAnomaly").Value);
        Assert.Equal(1, result.Priorities.Single(priority => priority.Code == "criticalStockAnomaly").Count);
        Assert.Equal(1, result.Priorities.Single(priority => priority.Code == "highStockAnomaly").Count);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "pendingReceiving").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "unacceptedOutgoing").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "failedEDespatch").Value);
        Assert.Equal(1, result.Metrics.Single(metric => metric.Code == "openOrder").Value);

        var pendingReceivingPriority = result.Priorities.Single(priority => priority.Code == "pendingReceiving");
        Assert.Equal(1, pendingReceivingPriority.Count);
        Assert.StartsWith(
            "/mal-kabul-islemleri/depo-mal-kabulleri?",
            pendingReceivingPriority.Route,
            StringComparison.Ordinal);
        Assert.Contains("startDate=2026-11-01", pendingReceivingPriority.Route, StringComparison.Ordinal);
        Assert.Contains("endDate=2026-11-10", pendingReceivingPriority.Route, StringComparison.Ordinal);

        var openOrderPriority = result.Priorities.Single(priority => priority.Code == "openWarehouseOrder");
        Assert.Equal(1, openOrderPriority.Count);
        Assert.StartsWith(
            "/siparis-islemleri/verilen-depo-siparisleri?",
            openOrderPriority.Route,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReturnActions_FollowTheDocumentAcrossLists_AndBlockUncertainRetries()
    {
        using var auth = CreateAuthDbContext();
        using var mikro = CreateMikroDbContext();
        var end = new DateOnly(2026, 12, 30);
        var now = end.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        foreach (var number in new[] { 3648, 3649, 3650 })
        {
            var key = $"WarehouseReturn:120:F120:{number}";
            var flow = new DocumentFlow(Guid.NewGuid(), key, DocumentFlowType.WarehouseReturn, 120, 50, "F120", number, now);
            flow.Record(DocumentFlowStep.EDespatchSubmission, DocumentFlowStatus.Failed, "Hata", null, null, now,
                externalDocumentNo: number == 3650 ? "FRM2026000001" : null);
            auth.DocumentFlows.Add(flow);
            if (number == 3649)
                auth.EDespatchSubmissions.Add(new EDespatchSubmission(key, "F120-3649", Guid.NewGuid().ToString(), "{}", now));
        }
        await auth.SaveChangesAsync();
        var reader = new StaticMikroSnapshotReader(new WarehouseMovementMikroSnapshot(true,
        [
            new("F120", 3647, true, 120, 50, end, now, null, false, false),
            new("F120", 3648, true, 120, 50, end, now, null, false, false),
            new("F120", 3649, true, 120, 50, end, now, null, false, false),
            new("F120", 3650, true, 120, 50, end, now, null, false, false)
        ]));
        var service = new HomeWarehousePrioritiesService(auth, mikro, reader,
            new StaticAxataOrderSnapshotReader(new AxataOrderMikroSnapshot(true, [])),
            new FixedClock(now), NullLogger<HomeWarehousePrioritiesService>.Instance);
        var request = new HomeWarehousePrioritiesRequest(end, 120, null, Guid.NewGuid(), end.AddDays(-29), end);
        foreach (var code in new[] { "failedEDespatch", "warehouseReturnEDespatch", "carryOver" })
        {
            var page = await service.GetDocumentsAsync(request, code, 1, 50, CancellationToken.None);
            Assert.Equal(new[] { "send", "retry", "none", "none" }, page.Items.Select(row => row.DespatchAction));
        }
    }

    private static AuthDbContext CreateAuthDbContext()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"home-priorities-{Guid.NewGuid():N}")
            .Options;

        return new AuthDbContext(options);
    }

    private static MikroDbContext CreateMikroDbContext()
    {
        var options = new DbContextOptionsBuilder<MikroDbContext>()
            .UseInMemoryDatabase($"home-priorities-mikro-{Guid.NewGuid():N}")
            .Options;

        return new MikroDbContext(options);
    }

    private static StockAnomaly CreateAnomaly(
        string sourceKey,
        StockAnomalySeverity severity,
        int warehouseNo,
        int? relatedWarehouseNo,
        DateTime now,
        StockAnomalyStatus? status = null)
    {
        var anomaly = new StockAnomaly(
            Guid.NewGuid(),
            sourceKey,
            StockAnomalyType.PendingInterWarehouseTransfer,
            severity,
            warehouseNo,
            now);

        anomaly.Detect(
            severity,
            relatedWarehouseNo,
            warehouseName: $"Depo {warehouseNo}",
            relatedWarehouseName: relatedWarehouseNo.HasValue ? $"Depo {relatedWarehouseNo.Value}" : null,
            productCode: "STK001",
            productName: "Test stock",
            productManagerCode: null,
            productManagerName: null,
            documentSerie: "D53",
            documentOrderNo: 1,
            documentNo: null,
            movementGuid: null,
            quantity: 1d,
            expectedQuantity: null,
            actualQuantity: null,
            averageQuantity: null,
            occurredAtUtc: now,
            message: "Test anomaly",
            evidence: null,
            detectedAtUtc: now);

        if (status.HasValue)
        {
            anomaly.ChangeStatus(status.Value, note: null, changedByUserId: null, changedAtUtc: now);
        }

        return anomaly;
    }

    private static DocumentFlow CreatePendingReceivingFlow(
        string flowKey,
        int sourceWarehouseNo,
        int targetWarehouseNo,
        DateTime createdAtUtc)
    {
        var flow = new DocumentFlow(
            Guid.NewGuid(),
            flowKey,
            DocumentFlowType.InterWarehouseShipment,
            sourceWarehouseNo,
            targetWarehouseNo,
            documentSerie: "F53",
            documentOrderNo: 1,
            createdAtUtc);
        flow.Record(
            DocumentFlowStep.EDespatchSubmission,
            DocumentFlowStatus.Succeeded,
            "E-irsaliye gonderildi.",
            error: null,
            changedByUserId: null,
            occurredAtUtc: createdAtUtc,
            externalDocumentNo: "FRM2026000001",
            externalUuid: Guid.NewGuid().ToString());
        return flow;
    }

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }

    private sealed class UnavailableMikroSnapshotReader : IWarehouseMovementMikroSnapshotReader
    {
        public Task<WarehouseMovementMikroSnapshot> ReadAsync(
            DateOnly startDate,
            DateOnly endDate,
            CancellationToken cancellationToken) =>
            Task.FromResult(WarehouseMovementMikroSnapshot.Unavailable);
    }

    private sealed class StaticMikroSnapshotReader(WarehouseMovementMikroSnapshot snapshot)
        : IWarehouseMovementMikroSnapshotReader
    {
        public (DateOnly Start, DateOnly End)? LastRange { get; private set; }

        public Task<WarehouseMovementMikroSnapshot> ReadAsync(
            DateOnly startDate,
            DateOnly endDate,
            CancellationToken cancellationToken)
        {
            LastRange = (startDate, endDate);
            return Task.FromResult(snapshot);
        }
    }

    private sealed class UnavailableAxataOrderSnapshotReader : IAxataOrderMikroSnapshotReader
    {
        public Task<AxataOrderMikroSnapshot> ReadAsync(
            DateOnly startDate,
            DateOnly endDate,
            CancellationToken cancellationToken) =>
            Task.FromResult(AxataOrderMikroSnapshot.Unavailable);
    }

    private sealed class StaticAxataOrderSnapshotReader(AxataOrderMikroSnapshot snapshot)
        : IAxataOrderMikroSnapshotReader
    {
        public Task<AxataOrderMikroSnapshot> ReadAsync(
            DateOnly startDate,
            DateOnly endDate,
            CancellationToken cancellationToken) =>
            Task.FromResult(snapshot);
    }
}
