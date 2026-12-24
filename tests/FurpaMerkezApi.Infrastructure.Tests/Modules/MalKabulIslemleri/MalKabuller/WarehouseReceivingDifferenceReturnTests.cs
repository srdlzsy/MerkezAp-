using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.IadeIslemleri.DepoIadeleri.Create;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.Accept;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.MalKabulIslemleri.MalKabuller;

public sealed class WarehouseReceivingDifferenceReturnTests
{
    [Theory]
    [InlineData(10, 0)]
    [InlineData(8, 2)]
    [InlineData(0, 10)]
    public void Prepare_UsesOfficialQuantityMinusKeptQuantity(double kept, double returned)
    {
        var row = Movement();
        var plan = WarehouseReceivingDifferenceReturnService.Prepare(Request(row, kept), [row]);
        Assert.Equal(returned == 0 ? 0 : 1, plan.ReturnRequest.Lines.Count);
        if (returned == 0) return;
        var line = Assert.Single(plan.ReturnRequest.Lines);
        Assert.Equal(returned, line.Quantity);
        Assert.Equal(120, plan.ReturnRequest.SourceWarehouseNo);
        Assert.Equal(50, plan.ReturnRequest.TargetWarehouseNo);
        Assert.Equal(60, plan.ReturnRequest.TransitWarehouseNo);
        Assert.Equal("LOT-A", line.PartyCode);
        Assert.Equal(7, line.LotNo);
        Assert.Equal(5, line.UnitPrice);
        Assert.Equal(10, row.sth_miktar);
    }

    [Fact]
    public void Prepare_PreservesSeparateLinesForTheSameStock()
    {
        var first = Movement();
        var second = Movement();
        second.sth_parti_kodu = "LOT-B";
        var request = Request(first, 8) with { Lines = [new(first.sth_Guid, 8), new(second.sth_Guid, 7)] };
        var lines = WarehouseReceivingDifferenceReturnService.Prepare(request, [first, second]).ReturnRequest.Lines.ToArray();
        Assert.Equal(new[] { 2d, 3d }, lines.Select(line => line.Quantity));
        Assert.Equal(new[] { "LOT-A", "LOT-B" }, lines.Select(line => line.PartyCode));
    }

    [Theory]
    [InlineData(11, false, 0, 1)]
    [InlineData(8, false, 1, 1)]
    [InlineData(8, false, 0, 2)]
    [InlineData(8, true, 0, 1)]
    public void Prepare_RejectsExcessReturnsSecondaryUnitsAndUnconfirmedDifference(double kept, bool noApproval, byte isReturn, byte unit)
    {
        var row = Movement();
        row.sth_normal_iade = isReturn;
        row.sth_birim_pntr = unit;
        Assert.Throws<ArgumentException>(() => WarehouseReceivingDifferenceReturnService.Prepare(
            Request(row, kept) with { AllowDiscrepancy = !noApproval }, [row]));
    }

    [Fact]
    public void Prepare_RejectsForeignAndOmittedMovementIds()
    {
        var row = Movement();
        Assert.Throws<ArgumentException>(() => WarehouseReceivingDifferenceReturnService.Prepare(
            Request(row, 8) with { Lines = [new(Guid.NewGuid(), 8)] }, [row]));
        Assert.Throws<ArgumentException>(() => WarehouseReceivingDifferenceReturnService.Prepare(
            Request(row, 8), [row, Movement()]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(120)]
    public void Prepare_RejectsInvalidTransitWarehouse(int transit)
    {
        var row = Movement();
        row.sth_giris_depo_no = transit;
        Assert.Throws<ArgumentException>(() => WarehouseReceivingDifferenceReturnService.Prepare(Request(row, 8), [row]));
    }

    [Fact]
    public void Prepare_RejectsMixedTransitWarehousesInsteadOfReturningThroughAnArbitraryOne()
    {
        var first = Movement();
        var second = Movement();
        second.sth_giris_depo_no = 90;
        var request = Request(first, 8) with { Lines = [new(first.sth_Guid, 8), new(second.sth_Guid, 8)] };
        Assert.Throws<ArgumentException>(() => WarehouseReceivingDifferenceReturnService.Prepare(request, [first, second]));
    }

    [Fact]
    public void Identity_IsIndependentOfCasingAndDistinctAcrossWarehousesAndDocuments()
    {
        var id = WarehouseReceivingDifferenceReturnService.GetSettlementId(120, " f50 ", 123);
        Assert.Equal(id, WarehouseReceivingDifferenceReturnService.GetSettlementId(120, "F50", 123));
        Assert.NotEqual(id, WarehouseReceivingDifferenceReturnService.GetSettlementId(121, "F50", 123));
        Assert.NotEqual(id, WarehouseReceivingDifferenceReturnService.GetSettlementId(120, "F50", 124));
    }

    [Fact]
    public async Task FullAcceptance_DoesNotCreateReturnOrSettlement()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        var request = Request(row, 10);
        var response = await fixture.Service.ExecuteAsync(request, fixture.Accept(request), default);
        Assert.Null(response.DifferenceReturn);
        Assert.Empty(fixture.Returns.Requests);
        Assert.Empty(await fixture.Auth.MobileOfflineSyncRequests.ToArrayAsync());
    }

    [Fact]
    public async Task RejectedExcess_CanBeCorrectedWithoutLeavingALockedSettlement()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        var invalid = Request(row, 11);
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Service.ExecuteAsync(
            invalid, fixture.Accept(invalid), default));
        Assert.Equal(0, fixture.AcceptCalls);
        Assert.Empty(await fixture.Auth.MobileOfflineSyncRequests.ToArrayAsync());
        Assert.Empty(fixture.Returns.Requests);

        var corrected = Request(row, 8);
        var response = await fixture.Service.ExecuteAsync(corrected, fixture.Accept(corrected), default);
        Assert.Equal("return-created", response.DifferenceResolutionStatus);
        Assert.Equal(2, Assert.Single(fixture.Returns.Requests).Lines.Single().Quantity);
        Assert.Equal(1, fixture.AcceptCalls);
    }

    [Fact]
    public async Task MissingQuantity_CreatesReturnThroughExistingServiceAndCompletesCheckpoint()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        var request = Request(row, 8);
        var response = await fixture.Service.ExecuteAsync(request, fixture.Accept(request), default);
        Assert.Equal("return-created", response.DifferenceResolutionStatus);
        Assert.Equal("F120", response.DifferenceReturn!.DocumentSerie);
        Assert.Equal(2, Assert.Single(fixture.Returns.Requests).Lines.Single().Quantity);
        Assert.Equal(MobileOfflineSyncRequestStatus.Completed, (await fixture.Auth.MobileOfflineSyncRequests.SingleAsync()).Status);
    }

    [Fact]
    public async Task RestartAfterAcceptance_UsesStoredReturnOwnerIdentityAndQuantities()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        var request = Request(row, 8);
        fixture.Returns.Fail = true;
        var pending = await fixture.Service.ExecuteAsync(request, fixture.Accept(request), default);
        Assert.Equal("pending", pending.DifferenceReturn!.Status);
        Assert.Equal("return-pending", pending.DifferenceResolutionStatus);
        var storedReturn = Assert.Single(fixture.Returns.Requests);

        fixture.Auth.ChangeTracker.Clear();
        fixture.Mikro.ChangeTracker.Clear();
        fixture.Returns.Fail = false;
        var response = await fixture.Service.ExecuteAsync(request with { RequestedByUserId = Guid.NewGuid() }, fixture.Accept(request), default);
        Assert.Equal("completed", response.DifferenceReturn!.Status);
        var retried = fixture.Returns.Requests.Last();
        Assert.Equal(storedReturn.ClientRequestId, retried.ClientRequestId);
        Assert.Equal(storedReturn.RequestedByUserId, retried.RequestedByUserId);
        Assert.Equal(storedReturn.MovementDate, retried.MovementDate);
        Assert.Equal(storedReturn.Description, retried.Description);
        Assert.Single(await fixture.Auth.MobileOfflineSyncRequests.ToArrayAsync());
    }

    [Fact]
    public async Task Retry_RejectsChangedQuantitiesAndDoesNotCreateAnotherReturn()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        var request = Request(row, 8);
        fixture.Returns.Fail = true;
        await fixture.Service.ExecuteAsync(request, fixture.Accept(request), default);
        var conflict = await Assert.ThrowsAsync<OperationConflictException>(() => fixture.Service.ExecuteAsync(
            Request(row, 7), fixture.Accept(request), default));
        Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, conflict.ErrorCode);
        Assert.Single(fixture.Returns.Requests);
    }

    [Fact]
    public async Task LegacyAcceptedDocument_CannotGenerateRetroactiveReturn()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        row.sth_giris_depo_no = 120;
        row.sth_nakliyedeposu = 60;
        row.sth_nakliyedurumu = 1;
        await fixture.Mikro.SaveChangesAsync();
        var request = Request(row, 8);
        await Assert.ThrowsAsync<OperationConflictException>(() => fixture.Service.ExecuteAsync(request, fixture.Accept(request), default));
        Assert.Empty(fixture.Returns.Requests);
        Assert.Empty(await fixture.Auth.MobileOfflineSyncRequests.ToArrayAsync());
    }

    [Fact]
    public async Task Warehouse50_RequiresExistingOrderAutomationBeforeAcceptance()
    {
        await using var fixture = new Fixture(false);
        var row = await fixture.SeedAsync();
        var request = Request(row, 8);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Service.ExecuteAsync(request, fixture.Accept(request), default));
        Assert.Equal(0, fixture.AcceptCalls);
        Assert.Empty(await fixture.Auth.MobileOfflineSyncRequests.ToArrayAsync());
    }

    [Fact]
    public async Task RetryLookup_IsBoundToTargetWarehouseAndWorksAfterAcceptance()
    {
        await using var fixture = new Fixture();
        var row = await fixture.SeedAsync();
        var request = Request(row, 8);
        fixture.Returns.Fail = true;
        await fixture.Service.ExecuteAsync(request, fixture.Accept(request), default);
        var stored = await fixture.Service.GetRetryRequestAsync(120, "F50", 123, default);
        Assert.Equal(request.Lines, stored.Lines);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Service.GetRetryRequestAsync(121, "F50", 123, default));
    }

    private static STOK_HAREKETLERI Movement() => new() {
        sth_Guid = Guid.NewGuid(), sth_evraktip = 17, sth_evrakno_seri = "F50", sth_evrakno_sira = 123,
        sth_normal_iade = 0, sth_cikis_depo_no = 50, sth_giris_depo_no = 60, sth_nakliyedeposu = 120,
        sth_nakliyedurumu = 0, sth_miktar = 10, sth_tutar = 50, sth_birim_pntr = 1,
        sth_stok_kod = "PRODUCT", sth_parti_kodu = "LOT-A", sth_lot_no = 7
    };

    private static AcceptWarehouseReceivingRequest Request(STOK_HAREKETLERI row, double kept) =>
        new(120, "F50", 123, true, [new(row.sth_Guid, kept)], true, Guid.NewGuid());

    private sealed class Fixture : IAsyncDisposable
    {
        public AuthDbContext Auth { get; } = new(new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public MikroWriteDbContext Mikro { get; } = new(new DbContextOptionsBuilder<MikroWriteDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public ReturnStub Returns { get; } = new();
        public AxataSynchronizationOptions Options { get; }
        public WarehouseReceivingDifferenceReturnService Service { get; }
        public int AcceptCalls { get; private set; }

        public Fixture(bool orderAutomation = true)
        {
            Options = new() { WarehouseOrderAutomation = new() {
                Enabled = orderAutomation, CreateForWarehouseReturns = true, WarehouseNos = [50]
            } };
            Service = new(Auth, Mikro, Returns, NullLogger<WarehouseReceivingDifferenceReturnService>.Instance, Microsoft.Extensions.Options.Options.Create(Options));
        }

        public async Task<STOK_HAREKETLERI> SeedAsync()
        {
            var row = Movement();
            Mikro.STOK_HAREKETLERIs.Add(row);
            await Mikro.SaveChangesAsync();
            return row;
        }

        public Func<CancellationToken, Task<AcceptWarehouseReceivingResponse>> Accept(AcceptWarehouseReceivingRequest request) => async token => {
            AcceptCalls++;
            var rows = await Mikro.STOK_HAREKETLERIs.ToArrayAsync(token);
            foreach (var row in rows) {
                row.sth_giris_depo_no = 120;
                row.sth_nakliyedeposu = 60;
                row.sth_nakliyedurumu = 1;
                row.sth_FormulMiktar = request.Lines.Single(line => line.MovementGuid == row.sth_Guid).ReceivedQuantity;
            }
            await Mikro.SaveChangesAsync(token);
            return new("F50", 123, 120, 50, 60, 1, false, 1, 10, request.Lines.Sum(line => line.ReceivedQuantity),
                0, 0, true, "recorded-on-formula-quantity", "test", []);
        };

        public async ValueTask DisposeAsync() { await Auth.DisposeAsync(); await Mikro.DisposeAsync(); }
    }

    private sealed class ReturnStub : ICreateWarehouseReturnUseCase
    {
        public bool Fail { get; set; }
        public List<CreateWarehouseReturnRequest> Requests { get; } = [];
        public Task<CreateWarehouseReturnResponse> ExecuteAsync(CreateWarehouseReturnRequest request, CancellationToken cancellationToken) {
            Requests.Add(request);
            if (Fail) throw new TimeoutException("test upstream failure");
            return Task.FromResult(new CreateWarehouseReturnResponse("F120", 7, DateTime.Today, DateTime.Today, "",
                request.SourceWarehouseNo, request.TargetWarehouseNo, request.TransitWarehouseNo, request.Lines.Count,
                request.Lines.Sum(line => line.Quantity), 0, "test"));
        }
        public Task<OfflineSyncStatusDto<CreateWarehouseReturnResponse>> GetOfflineSyncStatusAsync(Guid clientRequestId, Guid requestedByUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
