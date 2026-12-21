using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.PurchasePricing;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenFirmaSiparisleri.Create;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.OfflineSync;

public sealed class PurchaseCreateIdempotencyTests
{
    private const string Operation = "siparis-islemleri.verilen-firma-siparisleri.create";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedRetry_PreservesFirstServerPrice_WhenPurchaseConditionChanges(bool legacyRecord)
    {
        await using var db = CreateDb();
        var service = new MobileOfflineSyncService(db, new Clock());
        var raw = Request();
        var first = Priced(raw, 12);
        await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId!.Value,
            116, raw.ClientRequestId!.Value, first, (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
            logicalRequestPayload: legacyRecord ? null : raw);
        await service.CompleteAsync(Operation, raw.RequestedByUserId.Value, raw.ClientRequestId.Value, "F116/1", CancellationToken.None);

        var result = await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId.Value,
            116, raw.ClientRequestId.Value, Priced(raw, 20), (stored, _) =>
            {
                Assert.Equal(12, MobileOfflineSyncService.DeserializeRequest<CreateIssuedCompanyOrderRequest>(stored).Lines.Single().UnitPrice);
                return Task.FromResult<string?>("F116/1");
            }, CancellationToken.None, verifyCompletedWithRecovery: true, logicalRequestPayload: raw);

        Assert.Equal(MobileOfflineSyncAcquireState.Completed, result.State);
    }

    [Fact]
    public async Task RetryAfterConfirmedFailure_RestoresReservedFinancialSnapshot()
    {
        await using var db = CreateDb();
        var service = new MobileOfflineSyncService(db, new Clock());
        var raw = Request();
        await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId!.Value,
            116, raw.ClientRequestId!.Value, Priced(raw, 12), (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
            logicalRequestPayload: raw);
        await service.MarkFailedAsync(Operation, raw.RequestedByUserId.Value, raw.ClientRequestId.Value,
            "Yazim kuyrugu mesgul.", CancellationToken.None, OperationConflictErrorCodes.MikroWriteQueueBusy, true);

        CreateIssuedCompanyOrderRequest? restored = null;
        var result = await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId.Value,
            116, raw.ClientRequestId.Value, Priced(raw, 20), (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
            preventReexecutionAfterUncertainOutcome: true, logicalRequestPayload: raw,
            restoreRequestPayload: stored => restored = MobileOfflineSyncService.DeserializeRequest<CreateIssuedCompanyOrderRequest>(stored));

        Assert.Equal(MobileOfflineSyncAcquireState.Proceed, result.State);
        Assert.Equal(12, restored!.Lines.Single().UnitPrice);
        Assert.Equal(12, MobileOfflineSyncService.DeserializeRequest<CreateIssuedCompanyOrderRequest>(
            (await db.MobileOfflineSyncRequests.SingleAsync()).RequestPayload).Lines.Single().UnitPrice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedClientQuantity_IsRejected_EvenWhenServerPriceAlsoChanges(bool legacyRecord)
    {
        await using var db = CreateDb();
        var service = new MobileOfflineSyncService(db, new Clock());
        var raw = Request();
        await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId!.Value,
            116, raw.ClientRequestId!.Value, Priced(raw, 12), (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
            logicalRequestPayload: legacyRecord ? null : raw);
        var changed = raw with { Lines = [raw.Lines.Single() with { Quantity = 9 }] };

        var error = await Assert.ThrowsAsync<OperationConflictException>(() =>
            service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId.Value,
                116, raw.ClientRequestId.Value, Priced(changed, 20), (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
                logicalRequestPayload: changed));

        Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, error.ErrorCode);
    }

    [Fact]
    public async Task DuplicateWithNewIdentity_KeepsOriginalTraceInAliasForLaterVerification()
    {
        await using var db = CreateDb();
        var service = new MobileOfflineSyncService(db, new Clock());
        var raw = Request();
        await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId!.Value,
            116, raw.ClientRequestId!.Value, Priced(raw, 12), (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
            logicalRequestPayload: raw);
        await service.CompleteAsync(Operation, raw.RequestedByUserId.Value, raw.ClientRequestId.Value, "F116/1", CancellationToken.None);
        var duplicate = raw with { ClientRequestId = Guid.NewGuid() };
        var result = await service.AcquireAsync<CreateIssuedCompanyOrderRequest, string>(Operation, raw.RequestedByUserId.Value,
            116, duplicate.ClientRequestId!.Value, Priced(duplicate, 20), VerifyOriginal, CancellationToken.None,
            verifyCompletedWithRecovery: true, recentCompletedDuplicateWindow: TimeSpan.FromHours(6), logicalRequestPayload: duplicate);
        Assert.Equal(MobileOfflineSyncAcquireState.Completed, result.State);

        var status = await service.GetStatusAsync(Operation, raw.RequestedByUserId.Value, duplicate.ClientRequestId.Value,
            VerifyOriginal, CancellationToken.None, verifyCompletedWithRecovery: true);
        Assert.Equal("Completed", status.Status);
        Assert.Equal(2, await db.MobileOfflineSyncRequests.CountAsync());

        Task<string?> VerifyOriginal(string? stored, CancellationToken _)
        {
            Assert.Equal(raw.ClientRequestId, MobileOfflineSyncService.DeserializeRequest<CreateIssuedCompanyOrderRequest>(stored).ClientRequestId);
            return Task.FromResult<string?>("F116/1");
        }
    }

    [Fact]
    public void LegacyComparison_DoesNotIgnoreManuallyPricedLineChanges()
    {
        var raw = Request();
        var manual = Priced(raw, 12);
        manual = manual with { Lines = [manual.Lines.Single() with { PurchaseFinancial = manual.Lines.Single().PurchaseFinancial! with { Source = "input-net" } }] };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.False(PurchaseCreateRequestIdentity.MatchesLegacyRequest(Operation,
            JsonSerializer.Serialize(manual, options), JsonSerializer.Serialize(raw, options)));
    }

    private static CreateIssuedCompanyOrderRequest Request() => new(116, "32003207", new DateTime(2026, 12, 21),
        new DateTime(2026, 12, 22), null, null, null, null,
        [new CreateIssuedCompanyOrderLineRequest("000219", 2, UnitPrice: 10)], Guid.NewGuid(), Guid.NewGuid());

    private static CreateIssuedCompanyOrderRequest Priced(CreateIssuedCompanyOrderRequest request, decimal price) => request with
    {
        Lines = [request.Lines.Single() with { UnitPrice = (double)price, PurchaseFinancial = new PurchaseFinancialSnapshot(
            null, "purchase-requirement", price, price, [], [], [], [], 0, 0) }]
    };

    private static AuthDbContext CreateDb() => new(new DbContextOptionsBuilder<AuthDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private sealed class Clock : IClock { public DateTime UtcNow => new(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc); }
}
