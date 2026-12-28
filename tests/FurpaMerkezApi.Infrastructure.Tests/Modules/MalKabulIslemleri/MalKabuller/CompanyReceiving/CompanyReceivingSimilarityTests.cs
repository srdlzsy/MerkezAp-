using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;

public sealed class CompanyReceivingSimilarityTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 11, 26, 34, DateTimeKind.Utc);
    private sealed class Clock : IClock { public DateTime UtcNow => Now; }
    private static AuthDbContext Context() => new(new DbContextOptionsBuilder<AuthDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static CreateCompanyReceivingRequest Receipt() =>
        new(154, Guid.NewGuid(), Guid.NewGuid(), "F1", Now.Date, Now.Date, "UZ82", 8738,
            null, null, null, null, false, true, [new("015805", 125), new("015806", 22)]);

    private static async Task AddAsync(AuthDbContext db, CreateCompanyReceivingRequest request,
        int secondsAgo = 112, bool completed = true)
    {
        var time = Now.AddSeconds(-secondsAgo);
        var row = new MobileOfflineSyncRequest(Guid.NewGuid(), CreateCompanyReceivingUseCase.OfflineOperationCode,
            request.RequestedByUserId, request.WarehouseNo, request.ClientRequestId!.Value.ToString("D"),
            "other", JsonSerializer.Serialize(request, JsonSerializerOptions.Web), time);
        if (completed) row.MarkCompleted("{}", time);
        db.MobileOfflineSyncRequests.Add(row);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ChangedSeries_WarnsBeforeReservation_ConfirmationCanReuseRequestId()
    {
        await using var db = Context();
        var clock = new Clock();
        var check = new CompanyReceivingSimilarityCheck(db, clock);
        var service = new MobileOfflineSyncService(db, clock);
        var previous = Receipt();
        await AddAsync(db, previous);
        var request = previous with { DocumentSerie = "UZ820", ClientRequestId = Guid.NewGuid(),
            Lines = previous.Lines.Reverse().ToArray(), CheckSimilarReceipt = true };

        async Task Acquire(CreateCompanyReceivingRequest current)
        {
            await service.AcquireAsync<CreateCompanyReceivingRequest, string>(
                CreateCompanyReceivingUseCase.OfflineOperationCode, current.RequestedByUserId,
                current.WarehouseNo, current.ClientRequestId!.Value, current,
                (_, _) => Task.FromResult<string?>(null), CancellationToken.None,
                validateBeforeReservation: token => current.CheckSimilarReceipt
                    ? check.CheckAsync(current, token) : Task.CompletedTask);
        }

        var error = await Assert.ThrowsAsync<OperationConflictException>(() => Acquire(request));
        Assert.Equal(OperationConflictErrorCodes.CompanyReceivingSimilarReceipt, error.ErrorCode);
        Assert.Contains("UZ82/8738", error.Message);
        Assert.Equal(("NotStarted", "EditAndRetry"), SafeWriteClientContract.Resolve("Failed", error.ErrorCode, false));
        Assert.Single(db.MobileOfflineSyncRequests);
        var confirmed = request with { CheckSimilarReceipt = false };
        Assert.Equal(JsonSerializer.Serialize(request), JsonSerializer.Serialize(confirmed));
        await Acquire(confirmed);
        Assert.Single(db.MobileOfflineSyncRequests.Where(r => r.Status == MobileOfflineSyncRequestStatus.Processing));
    }

    [Fact]
    public async Task DistinctDeliveriesAndStaleOrUnconfirmedReceipts_DoNotPrompt()
    {
        await using var db = Context();
        var check = new CompanyReceivingSimilarityCheck(db, new Clock());
        var previous = Receipt() with { OfficialDocumentNo = "OF1" };
        var changed = previous with { DocumentSerie = "UZ820", ClientRequestId = Guid.NewGuid() };
        await AddAsync(db, previous, 601);
        await AddAsync(db, previous with { ClientRequestId = Guid.NewGuid() }, completed: false);
        await check.CheckAsync(changed, default);
        await AddAsync(db, previous with { ClientRequestId = Guid.NewGuid() });
        await check.CheckAsync(changed with { DocumentOrderNo = 8739 }, default);
        await check.CheckAsync(changed with { CustomerCode = "F2" }, default);
        await check.CheckAsync(changed with { WarehouseNo = 155 }, default);
        await check.CheckAsync(changed with { OfficialDocumentNo = "OF2" }, default);
        await check.CheckAsync(changed with { DocumentDate = Now.AddDays(-1) }, default);
        await check.CheckAsync(changed with { Lines = [new("015805", 125), new("015806", 23)] }, default);
        await check.CheckAsync(changed with { Lines = [new("015805", 125), new("015806", 22, AcceptedQuantity: 21)] }, default);
    }
}
