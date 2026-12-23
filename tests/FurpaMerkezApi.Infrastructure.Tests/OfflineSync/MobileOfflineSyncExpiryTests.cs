using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.OfflineSync;

public sealed class MobileOfflineSyncExpiryTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1439, false)]
    [InlineData(1440, true)]
    [InlineData(4320, true)]
    public async Task Status_ExpiresOnlyAfter24HoursFromCreation(int ageMinutes, bool expires)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromMinutes(ageMinutes));
        var payload = fixture.Record.RequestPayload;
        var createdAt = fixture.Record.CreatedAtUtc;
        var result = await fixture.StatusAsync();

        Assert.Equal(expires ? "Cancelled" : "Failed", result.Status);
        Assert.Equal(expires ? "ClearCancelled" : "RetrySameRequest", result.RecommendedAction);
        Assert.Equal(expires ? false : true, result.Retryable);
        Assert.Equal(createdAt, fixture.Record.CreatedAtUtc);
        Assert.Equal(payload, fixture.Record.RequestPayload);
        if (expires)
        {
            Assert.Null(result.RetryAfterSeconds);
            Assert.Equal(OperationConflictErrorCodes.SafeWriteUnwrittenExpired, result.ErrorCode);
            Assert.Equal(OperationConflictMessages.SafeWriteUnwrittenExpired, result.ErrorMessage);
            var audit = Assert.Single(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
            Assert.Equal("AutoExpireUnwritten", audit.Action);
            Assert.Equal(fixture.Record.Id, audit.SafeWriteId);
            Assert.Equal("Failed", audit.PreviousStatus);
            Assert.Equal("Cancelled", audit.ResultStatus);
            Assert.Equal(OperationConflictErrorCodes.SafeWriteRetryAllowed, audit.PreviousErrorCode);

            var repeated = await fixture.StatusAsync((_, _) => throw new Exception("Must not recheck cancellation"));
            Assert.Equal("Cancelled", repeated.Status);
            Assert.Single(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
        }
        else
        {
            Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
        }
    }

    [Fact]
    public async Task Status_UsesCurrentRuntimeOptions_AndRechecksAfterReadback()
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromHours(30));
        fixture.Options.CurrentValue.SafeWriteUnwrittenExpiryEnabled = false;
        Assert.Equal("Failed", (await fixture.StatusAsync()).Status);
        fixture.Options.CurrentValue = new DatabaseMonitoringOptions { SafeWriteUnwrittenExpiryHours = 48 };
        Assert.Equal("Failed", (await fixture.StatusAsync()).Status);
        fixture.Options.CurrentValue.SafeWriteUnwrittenExpiryHours = 24;
        var result = await fixture.StatusAsync((_, _) =>
        {
            fixture.Options.CurrentValue.SafeWriteUnwrittenExpiryEnabled = false;
            return Task.FromResult<string?>(null);
        });
        Assert.Equal("Failed", result.Status);
        fixture.Options.CurrentValue.SafeWriteUnwrittenExpiryEnabled = true;
        Assert.Equal("Cancelled", (await fixture.StatusAsync()).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(721)]
    public async Task Status_InvalidFileConfigurationDoesNotExpireRequests(int hours)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(60));
        fixture.Options.CurrentValue.SafeWriteUnwrittenExpiryHours = hours;
        Assert.Equal("Failed", (await fixture.StatusAsync()).Status);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Fact]
    public async Task Status_RecoveredDocumentWinsOverAge()
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        var result = await fixture.StatusAsync((_, _) => Task.FromResult<string?>("F56/123"));
        Assert.Equal("Completed", result.Status);
        Assert.Equal("F56/123", result.Result);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Fact]
    public async Task Status_CompletedRecordIsNeverExpired()
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        fixture.Record.MarkCompleted("\"F56/123\"", Now);
        await fixture.Db.SaveChangesAsync();
        var result = await fixture.StatusAsync((_, _) => throw new Exception("No readback needed"));
        Assert.Equal("Completed", result.Status);
        Assert.Equal("F56/123", result.Result);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Status_FailedReadbackKeepsUncertainRequest(bool cancellation)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        var result = await fixture.StatusAsync((_, _) => cancellation
            ? throw new OperationCanceledException()
            : throw new TimeoutException("Mikro readback timed out"));
        Assert.Equal("Failed", result.Status);
        Assert.Equal(OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed, result.ErrorCode);
        Assert.Equal("WaitAndCheck", result.RecommendedAction);
        Assert.True(result.Retryable);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Theory]
    [InlineData(OperationConflictErrorCodes.MikroDocumentIncomplete, true)]
    [InlineData(OperationConflictErrorCodes.MikroDocumentContentMismatch, false)]
    [InlineData(OperationConflictErrorCodes.MikroDocumentIdentityConflict, false)]
    public async Task Status_ConflictingReadbackNeverExpiresRequest(string code, bool retryable)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        var exception = await Assert.ThrowsAsync<OperationConflictException>(() => fixture.StatusAsync(
            (_, _) => throw new OperationConflictException(code, "Review readback", retryable)));
        Assert.Equal(code, exception.ErrorCode);
        Assert.Equal(MobileOfflineSyncRequestStatus.Failed, fixture.Record.Status);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Theory]
    [InlineData(OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed, true)]
    [InlineData(OperationConflictErrorCodes.MikroDocumentIncomplete, true)]
    [InlineData(OperationConflictErrorCodes.SafeWriteRetryAllowed, false)]
    [InlineData(null, null)]
    public async Task Status_OtherFailedStatesAreNeverExpired(string? code, bool? retryable)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30), code, retryable);
        var result = await fixture.StatusAsync();
        Assert.Equal("Failed", result.Status);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Fact]
    public async Task Status_ExpiredProcessingLeaseIsUncertain_NotCancelled()
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        fixture.Record.RestartProcessing(fixture.Record.RequestFingerprint, fixture.Record.RequestPayload, Now.AddDays(-3));
        await fixture.Db.SaveChangesAsync();
        var result = await fixture.StatusAsync();
        Assert.Equal("Failed", result.Status);
        Assert.Equal(OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed, result.ErrorCode);
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Fact]
    public async Task Status_UnsubmittedOrOtherUsersRequestIsNotTouched()
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Service.GetStatusAsync<string>(
            "shipment.create", Guid.NewGuid(), fixture.ClientId,
            (_, _) => throw new Exception("Must not read another user's request"), CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Service.GetStatusAsync<string>(
            "shipment.create", fixture.UserId, Guid.NewGuid(),
            (_, _) => throw new Exception("Must not read an unsent draft"), CancellationToken.None));
        Assert.Single(await fixture.Db.MobileOfflineSyncRequests.ToArrayAsync());
        Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
    }

    [Theory]
    [InlineData(23, false)]
    [InlineData(24, true)]
    public async Task Acquire_OldRequestCannotRestart_YoungerRetryIsUnchanged(int ageHours, bool expires)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromHours(ageHours));
        if (expires)
        {
            var error = await Assert.ThrowsAsync<OperationConflictException>(fixture.AcquireAsync);
            Assert.Equal(OperationConflictErrorCodes.SafeWriteUnwrittenExpired, error.ErrorCode);
            Assert.False(error.Retryable);
            Assert.Equal("ClearCancelled", SafeWriteClientContract.Resolve("Failed", error.ErrorCode, error.Retryable).RecommendedAction);
            Assert.Equal(MobileOfflineSyncRequestStatus.Cancelled, fixture.Record.Status);
        }
        else
        {
            Assert.Equal(MobileOfflineSyncAcquireState.Proceed, (await fixture.AcquireAsync()).State);
            Assert.Equal(MobileOfflineSyncRequestStatus.Processing, fixture.Record.Status);
            Assert.Empty(await fixture.Db.SafeWriteReviewAudits.ToArrayAsync());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Status_ConcurrentRestartOrCompletionIsNotOverwritten(bool completes)
    {
        await using var fixture = await Fixture.CreateAsync(TimeSpan.FromDays(30));
        await using var concurrentDb = new AuthDbContext(fixture.DbOptions);
        var error = await Assert.ThrowsAsync<OperationConflictException>(() => fixture.StatusAsync(async (_, _) =>
        {
            var concurrent = await concurrentDb.MobileOfflineSyncRequests.SingleAsync();
            if (completes) concurrent.MarkCompleted("\"F56/123\"", Now);
            else concurrent.RestartProcessing(concurrent.RequestFingerprint, concurrent.RequestPayload, Now);
            await concurrentDb.SaveChangesAsync();
            return null;
        }));
        Assert.Equal(OperationConflictErrorCodes.MikroWriteInProgress, error.ErrorCode);
        Assert.Equal(completes ? MobileOfflineSyncRequestStatus.Completed : MobileOfflineSyncRequestStatus.Processing,
            fixture.Record.Status);
        Assert.DoesNotContain(fixture.Db.ChangeTracker.Entries<SafeWriteReviewAudit>(),
            entry => entry.State == EntityState.Added);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public DbContextOptions<AuthDbContext> DbOptions { get; } = new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"offline-expiry-{Guid.NewGuid():N}").Options;
        public AuthDbContext Db { get; }
        public MutableClock Clock { get; } = new(Now);
        public MutableOptionsMonitor Options { get; } = new();
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid ClientId { get; } = Guid.NewGuid();
        public MobileOfflineSyncService Service { get; }
        public MobileOfflineSyncRequest Record { get; private set; } = null!;

        private Fixture()
        {
            Db = new AuthDbContext(DbOptions);
            Service = new MobileOfflineSyncService(Db, Clock, monitoringOptions: Options);
        }

        public static async Task<Fixture> CreateAsync(TimeSpan age,
            string? code = OperationConflictErrorCodes.SafeWriteRetryAllowed, bool? retryable = true)
        {
            var fixture = new Fixture();
            fixture.Clock.UtcNow = Now - age;
            await fixture.AcquireAsync();
            fixture.Clock.UtcNow = Now;
            fixture.Record = await fixture.Db.MobileOfflineSyncRequests.SingleAsync();
            // A recent status update must not restart the original waiting period.
            fixture.Record.MarkFailed("Not written", Now, code, retryable);
            await fixture.Db.SaveChangesAsync();
            return fixture;
        }

        public Task<MobileOfflineSyncAcquireResult<string>> AcquireAsync() =>
            Service.AcquireAsync<object, string>("shipment.create", UserId, 56, ClientId,
                new { WarehouseNo = 56, LineCount = 2 }, (_, _) => Task.FromResult<string?>(null), CancellationToken.None);

        public Task<OfflineSyncStatusDto<string>> StatusAsync(
            Func<string?, CancellationToken, Task<string?>>? recover = null) =>
            Service.GetStatusAsync("shipment.create", UserId, ClientId,
                recover ?? ((_, _) => Task.FromResult<string?>(null)), CancellationToken.None);

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class MutableClock(DateTime now) : IClock
    {
        public DateTime UtcNow { get; set; } = now;
    }

    private sealed class MutableOptionsMonitor : IOptionsMonitor<DatabaseMonitoringOptions>
    {
        public DatabaseMonitoringOptions CurrentValue { get; set; } = new();
        public DatabaseMonitoringOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<DatabaseMonitoringOptions, string?> listener) => null;
    }
}
