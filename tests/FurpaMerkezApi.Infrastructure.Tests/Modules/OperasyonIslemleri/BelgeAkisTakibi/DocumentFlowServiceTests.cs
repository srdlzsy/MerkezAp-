using System.Security.Claims;
using FurpaMerkezApi.Application.Abstractions.Time;
using Microsoft.AspNetCore.Http;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.OperasyonIslemleri.BelgeAkisTakibi;

public sealed class DocumentFlowServiceTests
{
    [Fact]
    public async Task RecordAsync_PersistsEventWhenRequestCancellationIsAlreadyRequested()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);
        using var requestCancellation = new CancellationTokenSource();
        requestCancellation.Cancel();

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyReturn:150:F150:5111",
                DocumentFlowType.CompanyReturn,
                150,
                null,
                "F150",
                5111,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Succeeded,
                "E-irsaliye gonderildi."),
            requestCancellation.Token);

        dbContext.ChangeTracker.Clear();
        var flow = await dbContext.DocumentFlows
            .Include(item => item.Events)
            .SingleAsync(item => item.FlowKey == "CompanyReturn:150:F150:5111");

        Assert.Single(flow.Events);
        Assert.Equal(DocumentFlowStatus.Succeeded, flow.Events.Single().Status);
    }

    [Theory]
    [InlineData(DocumentFlowStep.DocumentCreated)]
    [InlineData(DocumentFlowStep.OrderCreated)]
    public async Task RecordAsync_DoesNotAppendDuplicateSuccessfulCreateEvent(DocumentFlowStep step)
    {
        await using var dbContext = CreateDbContext();
        var initialTime = new DateTime(2026, 10, 14, 6, 30, 0, DateTimeKind.Utc);
        var clock = new MutableClock(initialTime);
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);
        const string flowKey = "CompanyReceiving:56:CX56:101";
        var request = new RecordDocumentFlowRequest(
            flowKey,
            DocumentFlowType.CompanyReceiving,
            56,
            null,
            "CX56",
            101,
            step,
            DocumentFlowStatus.Succeeded,
            "Firma mal kabul olusturuldu.");

        await service.RecordAsync(request, CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordAsync(request, CancellationToken.None);

        dbContext.ChangeTracker.Clear();
        var flow = await dbContext.DocumentFlows
            .Include(item => item.Events)
            .SingleAsync(item => item.FlowKey == flowKey);

        Assert.Equal(initialTime, flow.UpdatedAtUtc);
        Assert.Collection(
            flow.Events,
            item =>
            {
                Assert.Equal(step, item.Step);
                Assert.Equal(DocumentFlowStatus.Succeeded, item.Status);
                Assert.Equal(initialTime, item.OccurredAtUtc);
            });
    }

    [Fact]
    public async Task RecordAsync_AppendsEventWhenExistingFlowIsUpdated()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 9, 30, 7, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);
        const string flowKey = "InterWarehouseShipment:56:F56:88029";

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                flowKey,
                DocumentFlowType.InterWarehouseShipment,
                56,
                102,
                "F56",
                88029,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Depolar arasi sevk olusturuldu."),
            CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                flowKey,
                DocumentFlowType.InterWarehouseShipment,
                56,
                102,
                "F56",
                88029,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Succeeded,
                "E-irsaliye Uyumsoft'a basariyla gonderildi.",
                ExternalDocumentNo: "FRM2026600132100",
                ExternalUuid: "73e31507-3b9a-4ae2-b21d-83291b70e517"),
            CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                flowKey,
                DocumentFlowType.InterWarehouseShipment,
                56,
                102,
                "F56",
                88029,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Depolar arasi sevk olusturuldu."),
            CancellationToken.None);

        dbContext.ChangeTracker.Clear();
        var flow = await dbContext.DocumentFlows
            .Include(item => item.Events)
            .SingleAsync(item => item.FlowKey == flowKey);

        Assert.Equal(DocumentFlowStep.EDespatchSubmission, flow.CurrentStep);
        Assert.Equal(DocumentFlowStatus.Succeeded, flow.Status);
        Assert.Equal("FRM2026600132100", flow.ExternalDocumentNo);
        Assert.Equal("73e31507-3b9a-4ae2-b21d-83291b70e517", flow.ExternalUuid);
        Assert.Collection(
            flow.Events.OrderBy(item => item.OccurredAtUtc),
            item => Assert.Equal(DocumentFlowStep.DocumentCreated, item.Step),
            item => Assert.Equal(DocumentFlowStep.EDespatchSubmission, item.Step));
    }

    [Fact]
    public async Task RecordManyAsync_AppendsCreatedEventAfterDocumentWasDeleted()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 11, 3, 7, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);
        const string flowKey = "StockMovementDocument:116:POS:20261103:X:410";

        RecordDocumentFlowRequest CreateRequest(DocumentFlowStep step, string message) => new(
            flowKey,
            DocumentFlowType.StockMovementDocument,
            116,
            null,
            "X",
            410,
            step,
            DocumentFlowStatus.Succeeded,
            message);

        await service.RecordManyAsync(
            [CreateRequest(DocumentFlowStep.DocumentCreated, "POS evragi olusturuldu.")],
            CancellationToken.None);
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordManyAsync(
            [CreateRequest(DocumentFlowStep.DocumentDeleted, "POS evragi silindi.")],
            CancellationToken.None);
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordManyAsync(
            [CreateRequest(DocumentFlowStep.DocumentCreated, "POS evragi yeniden olusturuldu.")],
            CancellationToken.None);

        dbContext.ChangeTracker.Clear();
        var flow = await dbContext.DocumentFlows
            .Include(item => item.Events)
            .SingleAsync(item => item.FlowKey == flowKey);

        Assert.Equal(DocumentFlowStep.DocumentCreated, flow.CurrentStep);
        Assert.Equal(
            [
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStep.DocumentDeleted,
                DocumentFlowStep.DocumentCreated
            ],
            flow.Events.OrderBy(item => item.OccurredAtUtc).Select(item => item.Step));
    }

    [Fact]
    public async Task SuccessfulDocumentCreatedIndex_AllowsMultipleLifecycleEvents()
    {
        await using var dbContext = CreateDbContext();

        var eventType = dbContext.Model.FindEntityType(typeof(DocumentFlowEvent));
        var index = Assert.Single(
            eventType!.GetIndexes(),
            item => item.GetDatabaseName() == "ix_document_flow_events_successful_creation");

        Assert.False(index.IsUnique);
        Assert.Equal(
            "[step] = N'DocumentCreated' AND [status] = N'Succeeded'",
            index.GetFilter());
    }

    [Fact]
    public async Task RecordAsync_DoesNotAppendDuplicateSuccessfulWarehouseReceivingAcceptedEvent()
    {
        await using var dbContext = CreateDbContext();
        var initialTime = new DateTime(2026, 10, 15, 7, 30, 0, DateTimeKind.Utc);
        var clock = new MutableClock(initialTime);
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);
        const string flowKey = "InterWarehouseShipment:56:F56:88730";
        var request = new RecordDocumentFlowRequest(
            flowKey,
            DocumentFlowType.InterWarehouseShipment,
            56,
            110,
            "F56",
            88730,
            DocumentFlowStep.WarehouseReceivingAccepted,
            DocumentFlowStatus.Succeeded,
            "AXATA G02 worker ile depo mal kabulu tamamlandi.");

        await service.RecordAsync(request, CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordAsync(request, CancellationToken.None);

        dbContext.ChangeTracker.Clear();
        var flow = await dbContext.DocumentFlows
            .Include(item => item.Events)
            .SingleAsync(item => item.FlowKey == flowKey);

        Assert.Equal(initialTime, flow.UpdatedAtUtc);
        Assert.Collection(
            flow.Events,
            item =>
            {
                Assert.Equal(DocumentFlowStep.WarehouseReceivingAccepted, item.Step);
                Assert.Equal(DocumentFlowStatus.Succeeded, item.Status);
                Assert.Equal(initialTime, item.OccurredAtUtc);
            });
    }

    [Fact]
    public async Task RecordAsync_DeduplicatesAxataOrderSentPerMovementType()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 10, 15, 8, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);
        const string flowKey = "IssuedWarehouseOrder:56:F56:88731";

        RecordDocumentFlowRequest CreateRequest(string movementType) => new(
            flowKey,
            DocumentFlowType.IssuedWarehouseOrder,
            56,
            110,
            "F56",
            88731,
            DocumentFlowStep.AxataOrderSent,
            DocumentFlowStatus.Succeeded,
            $"Siparis AXATA'ya {movementType} olarak gonderildi ve Mikro gonderim isareti dogrulandi.");

        await service.RecordAsync(CreateRequest("C01"), CancellationToken.None);
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordAsync(CreateRequest("C01"), CancellationToken.None);
        clock.UtcNow = clock.UtcNow.AddMinutes(1);
        await service.RecordAsync(CreateRequest("G02"), CancellationToken.None);

        dbContext.ChangeTracker.Clear();
        var flow = await dbContext.DocumentFlows
            .Include(item => item.Events)
            .SingleAsync(item => item.FlowKey == flowKey);

        Assert.Collection(
            flow.Events.OrderBy(item => item.OccurredAtUtc),
            item => Assert.Contains("C01", item.Message, StringComparison.Ordinal),
            item => Assert.Contains("G02", item.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListAsync_ReturnsStablePagesWithoutHidingTotalCount()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 10, 27, 8, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        for (var orderNo = 1; orderNo <= 3; orderNo++)
        {
            await service.RecordAsync(
                new RecordDocumentFlowRequest(
                    $"IssuedWarehouseOrder:50:F50:{orderNo}",
                    DocumentFlowType.IssuedWarehouseOrder,
                    50,
                    100 + orderNo,
                    "F50",
                    orderNo,
                    DocumentFlowStep.AxataOrderSent,
                    DocumentFlowStatus.Succeeded,
                    "AXATA siparisi gonderildi."),
                CancellationToken.None);
            clock.UtcNow = clock.UtcNow.AddMinutes(1);
        }

        var firstPage = await service.ListAsync(
            new DocumentFlowListRequest(null, null, null, null, null, null, Skip: 0, Take: 2),
            CancellationToken.None);
        var secondPage = await service.ListAsync(
            new DocumentFlowListRequest(null, null, null, null, null, null, Skip: 2, Take: 2),
            CancellationToken.None);

        Assert.Equal(3, firstPage.TotalCount);
        Assert.Equal(3, secondPage.TotalCount);
        Assert.Equal([3, 2], firstPage.Items.Select(item => item.DocumentOrderNo));
        Assert.Equal([1], secondPage.Items.Select(item => item.DocumentOrderNo));
    }

    [Fact]
    public async Task ListAsync_FiltersByPresetDirectionAndComputesSummaryCounts()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "InterWarehouseShipment:50:F50:1",
                DocumentFlowType.InterWarehouseShipment,
                50,
                104,
                "F50",
                1,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Succeeded,
                "E-irsaliye gonderildi."),
            CancellationToken.None);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "InterWarehouseShipment:104:F104:2",
                DocumentFlowType.InterWarehouseShipment,
                104,
                105,
                "F104",
                2,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Sevk olusturuldu ama e-irsaliye gonderilmedi."),
            CancellationToken.None);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "IssuedWarehouseOrder:104:D104:4",
                DocumentFlowType.IssuedWarehouseOrder,
                104,
                50,
                "D104",
                4,
                DocumentFlowStep.OrderCreated,
                DocumentFlowStatus.Succeeded,
                "Siparis olusturuldu."),
            CancellationToken.None);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "InterWarehouseShipment:50:F50:3",
                DocumentFlowType.InterWarehouseShipment,
                50,
                104,
                "F50",
                3,
                DocumentFlowStep.DocumentDeleted,
                DocumentFlowStatus.Succeeded,
                "Silinen sevk."),
            CancellationToken.None);

        var pendingReceivingFor104 = await service.ListAsync(
            new DocumentFlowListRequest(
                WarehouseNo: 104,
                StartDate: new DateTime(2026, 10, 11),
                EndDate: new DateTime(2026, 11, 10),
                DocumentType: null,
                Status: null,
                Search: null,
                Direction: DocumentFlowDirection.Incoming,
                Preset: DocumentFlowPreset.PendingReceiving),
            CancellationToken.None);

        Assert.Equal(1, pendingReceivingFor104.TotalCount);
        Assert.Single(pendingReceivingFor104.Items);
        Assert.Equal(1, pendingReceivingFor104.Items.Single().DocumentOrderNo);
        Assert.NotNull(pendingReceivingFor104.Summary);
        Assert.Equal(1, pendingReceivingFor104.Summary.PendingReceivingCount);
        Assert.Equal(0, pendingReceivingFor104.Summary.UnacceptedOutgoingCount);
        Assert.Equal(1, pendingReceivingFor104.Summary.PendingEDespatchCount);
        Assert.Equal(3, pendingReceivingFor104.Summary.ActionRequiredCount);
        Assert.Equal(1, pendingReceivingFor104.Summary.OpenOrderCount);

        var actionRequiredFor104 = await service.ListAsync(
            new DocumentFlowListRequest(
                WarehouseNo: 104,
                StartDate: new DateTime(2026, 10, 11),
                EndDate: new DateTime(2026, 11, 10),
                DocumentType: null,
                Status: null,
                Search: null,
                Direction: DocumentFlowDirection.All,
                Preset: DocumentFlowPreset.ActionRequired),
            CancellationToken.None);

        Assert.Equal(3, actionRequiredFor104.TotalCount);
        Assert.Contains(
            actionRequiredFor104.Items,
            item => item.DocumentType == nameof(DocumentFlowType.IssuedWarehouseOrder) &&
                    item.DocumentOrderNo == 4);
    }

    [Fact]
    public async Task ListAsync_OtherFailedOperations_ExcludesEDespatchFailures()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyReceiving:104:FK104:1",
                DocumentFlowType.CompanyReceiving,
                104,
                null,
                "FK104",
                1,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Failed,
                "Mal kabul yazilamadi."),
            CancellationToken.None);
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyShipment:104:F104:2",
                DocumentFlowType.CompanyShipment,
                104,
                null,
                "F104",
                2,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Failed,
                "E-irsaliye gonderilemedi."),
            CancellationToken.None);

        var result = await service.ListAsync(
            new DocumentFlowListRequest(
                WarehouseNo: 104,
                StartDate: new DateTime(2026, 11, 1),
                EndDate: new DateTime(2026, 11, 10),
                DocumentType: null,
                Status: null,
                Search: null,
                Preset: DocumentFlowPreset.OtherFailedOperations),
            CancellationToken.None);

        var item = Assert.Single(result.Items);
        Assert.Equal(nameof(DocumentFlowType.CompanyReceiving), item.DocumentType);
        Assert.Equal(1, item.DocumentOrderNo);
    }

    [Fact]
    public async Task ListAndDetail_FiltersOperationFilesCategoryAndResolvesUserName()
    {
        await using var dbContext = CreateDbContext();
        var userId = Guid.NewGuid();
        var clock = new MutableClock(new DateTime(2026, 12, 7, 14, 0, 0, DateTimeKind.Utc));
        dbContext.Users.Add(new AppUser(
            userId,
            "serdal",
            "serdal@furpa.local",
            "Serdal",
            "Ozsoy",
            "116",
            "Sube 116",
            "hash",
            true,
            clock.UtcNow));
        await dbContext.SaveChangesAsync();

        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                $"ProductFileExport:116:{Guid.NewGuid():N}",
                DocumentFlowType.ProductFileExport,
                116,
                null,
                "URUN",
                0,
                DocumentFlowStep.OperationFileGenerated,
                DocumentFlowStatus.Succeeded,
                "URUN.DAT, BARKOD.IDX ve PLUNO.IDX dosyalari olusturuldu.",
                ChangedByUserId: userId,
                DocumentNo: "URUN.DAT, BARKOD.IDX, PLUNO.IDX"),
            CancellationToken.None);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyShipment:116:F116:1",
                DocumentFlowType.CompanyShipment,
                116,
                null,
                "F116",
                1,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Sevk olusturuldu."),
            CancellationToken.None);

        var list = await service.ListAsync(
            new DocumentFlowListRequest(
                WarehouseNo: 116,
                StartDate: null,
                EndDate: null,
                DocumentType: null,
                Status: null,
                Search: "URUN.DAT",
                Category: DocumentFlowCategory.OperationFiles),
            CancellationToken.None);

        var row = Assert.Single(list.Items);
        Assert.Equal(nameof(DocumentFlowType.ProductFileExport), row.DocumentType);
        Assert.Equal("Serdal Ozsoy (serdal)", row.LastChangedByUserName);

        var detail = await service.GetAsync(row.Id, 116, CancellationToken.None);
        Assert.Equal("Serdal Ozsoy (serdal)", detail.LastChangedByUserName);
        Assert.Equal("Serdal Ozsoy (serdal)", Assert.Single(detail.Events).ChangedByUserName);
    }

    [Fact]
    public async Task RecordAsync_UsesHttpContextUserIdWhenCallerOmitsChangedByUserId()
    {
        await using var dbContext = CreateDbContext();
        var userId = Guid.NewGuid();
        var clock = new MutableClock(new DateTime(2026, 12, 8, 5, 20, 0, DateTimeKind.Utc));
        dbContext.Users.Add(new AppUser(
            userId,
            "depo50",
            "depo50@furpa.local",
            "Ahmet",
            "Yilmaz",
            "50",
            "Merkez Depo",
            "hash",
            true,
            clock.UtcNow));
        await dbContext.SaveChangesAsync();

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "TestAuth"))
        };
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance,
            new HttpContextAccessor { HttpContext = httpContext });

        const string flowKey = "InterWarehouseShipment:50:F50:905995730";
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                flowKey,
                DocumentFlowType.InterWarehouseShipment,
                50,
                133,
                "F50",
                905995730,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Succeeded,
                "E-irsaliye gonderildi.",
                ExternalDocumentNo: "FRM2026600166922",
                ExternalUuid: "a5cbf81f-483f-47cf-817a-06038c7bc8fd"),
            CancellationToken.None);

        var list = await service.ListAsync(
            new DocumentFlowListRequest(50, null, null, null, null, "FRM2026600166922"),
            CancellationToken.None);
        var row = Assert.Single(list.Items);
        Assert.Equal(userId, row.LastChangedByUserId);
        Assert.Equal("Ahmet Yilmaz (depo50)", row.LastChangedByUserName);

        var detail = await service.GetAsync(row.Id, 50, CancellationToken.None);
        Assert.Equal(userId, detail.LastChangedByUserId);
        Assert.Equal("Ahmet Yilmaz (depo50)", detail.LastChangedByUserName);
        var ev = Assert.Single(detail.Events);
        Assert.Equal(userId, ev.ChangedByUserId);
        Assert.Equal("Ahmet Yilmaz (depo50)", ev.ChangedByUserName);
    }

    [Fact]
    public async Task RecordAsync_PreservesLastChangedByUserIdWhenSubsequentBackgroundEventHasNoUser()
    {
        await using var dbContext = CreateDbContext();
        var userId = Guid.NewGuid();
        var clock = new MutableClock(new DateTime(2026, 12, 8, 2, 9, 0, DateTimeKind.Utc));
        dbContext.Users.Add(new AppUser(
            userId,
            "axatauser",
            "axata@furpa.local",
            "Ayse",
            "Demir",
            "50",
            "Merkez Depo",
            "hash",
            true,
            clock.UtcNow));
        await dbContext.SaveChangesAsync();

        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        const string flowKey = "InterWarehouseShipment:50:F50:905995731";
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                flowKey,
                DocumentFlowType.InterWarehouseShipment,
                50,
                133,
                "F50",
                905995731,
                DocumentFlowStep.AxataDocumentImported,
                DocumentFlowStatus.Succeeded,
                "AXATA belge aktarildi.",
                ChangedByUserId: userId),
            CancellationToken.None);

        clock.UtcNow = clock.UtcNow.AddHours(3);
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                flowKey,
                DocumentFlowType.InterWarehouseShipment,
                50,
                133,
                "F50",
                905995731,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Succeeded,
                "Arka plan e-irsaliye senkronu."),
            CancellationToken.None);

        var list = await service.ListAsync(
            new DocumentFlowListRequest(50, null, null, null, null, null),
            CancellationToken.None);
        var row = Assert.Single(list.Items);
        Assert.Equal(userId, row.LastChangedByUserId);
        Assert.Equal("Ayse Demir (axatauser)", row.LastChangedByUserName);
    }

    [Fact]
    public async Task ListAndDetail_FallbackToLatestEventUserWhenHistoricalFlowHasNullLastChangedByUserId()
    {
        await using var dbContext = CreateDbContext();
        var userId = Guid.NewGuid();
        var clock = new MutableClock(new DateTime(2026, 12, 8, 2, 9, 0, DateTimeKind.Utc));
        dbContext.Users.Add(new AppUser(
            userId,
            "operator1",
            "op1@furpa.local",
            "Mehmet",
            "Kaya",
            "50",
            "Merkez Depo",
            "hash",
            true,
            clock.UtcNow));

        var flowId = Guid.NewGuid();
        var historicalFlow = new DocumentFlow(
            flowId,
            "InterWarehouseShipment:50:F50:905995732",
            DocumentFlowType.InterWarehouseShipment,
            50,
            133,
            "F50",
            905995732,
            clock.UtcNow);
        var importEvent = historicalFlow.Record(
            DocumentFlowStep.AxataDocumentImported,
            DocumentFlowStatus.Succeeded,
            "AXATA belge aktarildi.",
            null,
            userId,
            clock.UtcNow);
        var despatchEvent = historicalFlow.Record(
            DocumentFlowStep.EDespatchSubmission,
            DocumentFlowStatus.Succeeded,
            "E-irsaliye gonderildi.",
            null,
            null,
            clock.UtcNow.AddHours(3));
        dbContext.DocumentFlows.Add(historicalFlow);
        dbContext.DocumentFlowEvents.AddRange(importEvent, despatchEvent);
        dbContext.Entry(historicalFlow).Property(item => item.LastChangedByUserId).CurrentValue = null;
        await dbContext.SaveChangesAsync();

        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        var list = await service.ListAsync(
            new DocumentFlowListRequest(50, null, null, null, null, null),
            CancellationToken.None);
        var row = Assert.Single(list.Items);
        Assert.Equal(userId, row.LastChangedByUserId);
        Assert.Equal("Mehmet Kaya (operator1)", row.LastChangedByUserName);

        var detail = await service.GetAsync(flowId, 50, CancellationToken.None);
        Assert.Equal(userId, detail.LastChangedByUserId);
        Assert.Equal("Mehmet Kaya (operator1)", detail.LastChangedByUserName);
    }

    [Fact]
    public async Task ListAsync_SearchMatchesOrderNoSerieSlashOrderAndLastError()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyReturn:126:F126:4718",
                DocumentFlowType.CompanyReturn,
                126,
                null,
                "F126",
                4718,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Failed,
                "E-irsaliye gonderilemedi.",
                Error: "Uyumsoft VKN dogrulama hatasi"),
            CancellationToken.None);

        var byOrderNo = await service.ListAsync(
            new DocumentFlowListRequest(null, null, null, null, null, "4718"),
            CancellationToken.None);
        Assert.Single(byOrderNo.Items);

        var bySerieOrder = await service.ListAsync(
            new DocumentFlowListRequest(null, null, null, null, null, "F126 / 4718"),
            CancellationToken.None);
        Assert.Single(bySerieOrder.Items);

        var byError = await service.ListAsync(
            new DocumentFlowListRequest(null, null, null, null, null, "VKN dogrulama"),
            CancellationToken.None);
        Assert.Single(byError.Items);
    }

    [Fact]
    public async Task ListAsync_IncludesYesterdayDocumentThatFailedTodayInTodayFailedAndActionRequired()
    {
        await using var dbContext = CreateDbContext();
        var clock = new MutableClock(new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc));
        var service = new DocumentFlowService(
            dbContext,
            clock,
            new StaticOptionsMonitor<DocumentFlowTrackingOptions>(new DocumentFlowTrackingOptions { Enabled = true }),
            NullLogger<DocumentFlowService>.Instance);

        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyReturn:126:F126:9001",
                DocumentFlowType.CompanyReturn,
                126,
                null,
                "F126",
                9001,
                DocumentFlowStep.DocumentCreated,
                DocumentFlowStatus.Succeeded,
                "Iade olusturuldu."),
            CancellationToken.None);

        clock.UtcNow = new DateTime(2026, 12, 15, 8, 30, 0, DateTimeKind.Utc);
        await service.RecordAsync(
            new RecordDocumentFlowRequest(
                "CompanyReturn:126:F126:9001",
                DocumentFlowType.CompanyReturn,
                126,
                null,
                "F126",
                9001,
                DocumentFlowStep.EDespatchSubmission,
                DocumentFlowStatus.Failed,
                "E-irsaliye basarisiz.",
                Error: "Baglanti hatasi"),
            CancellationToken.None);

        var today = new DateTime(2026, 12, 15);
        var failedToday = await service.ListAsync(
            new DocumentFlowListRequest(
                126,
                today,
                today,
                null,
                null,
                null,
                Preset: DocumentFlowPreset.FailedOnly),
            CancellationToken.None);

        Assert.Equal(1, failedToday.TotalCount);
        Assert.Single(failedToday.Items);
        Assert.NotNull(failedToday.Summary);
        Assert.Equal(1, failedToday.Summary.FailedCount);
        Assert.Equal(1, failedToday.Summary.FailedEDespatchCount);
        Assert.Equal(1, failedToday.Summary.ActionRequiredCount);

        var actionRequiredToday = await service.ListAsync(
            new DocumentFlowListRequest(
                126,
                today,
                today,
                null,
                null,
                null,
                Preset: DocumentFlowPreset.ActionRequired),
            CancellationToken.None);

        Assert.Equal(1, actionRequiredToday.TotalCount);
        Assert.Single(actionRequiredToday.Items);
    }

    private static AuthDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"document-flow-service-{Guid.NewGuid():N}")
            .Options;
        return new AuthDbContext(options);
    }

    private sealed class MutableClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; set; } = utcNow;
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
