using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.StokIslemleri.Virmanlar;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.OfflineSync;

public sealed class VirmanRequestIdentityTests
{
    private const string Operation = "stok-islemleri.virmanlar.create";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyRequest_WithMissingOrExplicitZeroAmount_ReplaysWithTheSameIdentity(bool hasAmount)
    {
        await using var db = Database();
        var request = Request();
        SeedLegacy(db, request, hasAmount);
        await db.SaveChangesAsync();
        var result = await new MobileOfflineSyncService(db, new Clock()).AcquireAsync<CreateVirmanRequest, string>(
            Operation, request.RequestedByUserId!.Value, request.WarehouseNo, request.ClientRequestId!.Value,
            request, (_, _) => throw new InvalidOperationException("Replay should not execute a new write."), default);
        Assert.Equal(MobileOfflineSyncAcquireState.Completed, result.State);
        Assert.Equal("saved", result.Response);
        Assert.Single(await db.MobileOfflineSyncRequests.ToArrayAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyRequest_DoesNotTreatANewNonZeroAmountAsTheSameRequest(bool hasAmount)
    {
        await using var db = Database();
        var original = Request();
        SeedLegacy(db, original, hasAmount);
        await db.SaveChangesAsync();
        var changed = original with { Lines = [original.Lines.Single() with { Amount = 5d }] };
        var error = await Assert.ThrowsAsync<OperationConflictException>(() =>
            new MobileOfflineSyncService(db, new Clock()).AcquireAsync<CreateVirmanRequest, string>(
                Operation, original.RequestedByUserId!.Value, 116, original.ClientRequestId!.Value,
                changed, (_, _) => Task.FromResult<string?>(null), default));
        Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, error.ErrorCode);
    }

    private static CreateVirmanRequest Request() => new(116, new DateTime(2026, 12, 25), null,
        "TEST", null, [new("STOCK", 1, 2)], Guid.NewGuid(), Guid.NewGuid());

    private static void SeedLegacy(AuthDbContext db, CreateVirmanRequest request, bool hasAmount)
    {
        var node = JsonSerializer.SerializeToNode(request, JsonOptions)!.AsObject();
        if (!hasAmount) node["lines"]![0]!.AsObject().Remove("amount");
        var payload = node.ToJsonString(JsonOptions);
        foreach (var key in new[] { "clientRequestId", "requestedByUserId", "createdByUserId", "forceCreateNew" })
            node.Remove(key);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node.ToJsonString(JsonOptions))));
        var record = new MobileOfflineSyncRequest(Guid.NewGuid(), Operation, request.RequestedByUserId!.Value,
            request.WarehouseNo, request.ClientRequestId!.Value.ToString("D"), fingerprint, payload, DateTime.UtcNow);
        record.MarkCompleted(JsonSerializer.Serialize("saved", JsonOptions), DateTime.UtcNow);
        db.MobileOfflineSyncRequests.Add(record);
    }

    private static AuthDbContext Database() => new(new DbContextOptionsBuilder<AuthDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private sealed class Clock : IClock { public DateTime UtcNow => DateTime.UtcNow; }
}
