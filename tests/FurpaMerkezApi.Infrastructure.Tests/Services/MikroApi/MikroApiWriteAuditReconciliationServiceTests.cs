using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.OfflineSync;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Services.MikroApi;

public sealed class MikroApiWriteAuditReconciliationServiceTests
{
    private static readonly DateTime Now = new(2026, 9, 10, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ReconcileAsync_ReclassifiesOnlyStalePendingAndHistoricalTimeoutSuccess()
    {
        await using var dbContext = CreateAuthDbContext();
        var stalePending = CreateAudit(Now.AddMinutes(-20));
        var recentPending = CreateAudit(Now.AddMinutes(-5));
        var historicalTimeoutSuccess = CreateAudit(Now.AddDays(-2));
        historicalTimeoutSuccess.Complete(
            isError: false,
            isUnknown: false,
            httpStatusCode: 200,
            mikroStatusCode: 200,
            response: "{\"result\":[{\"success\":false,\"errorText\":\"MikroAPI - TimeOut\"}]}",
            error: null,
            attemptCount: 1,
            elapsedMilliseconds: 130_000,
            completedAtUtc: Now.AddDays(-2).AddSeconds(130));
        var recoveredTimeout = CreateAudit(Now.AddDays(-2));
        recoveredTimeout.Complete(
            isError: true,
            isUnknown: true,
            httpStatusCode: 200,
            mikroStatusCode: 200,
            response: "{\"result\":[{\"success\":false,\"errorText\":\"MikroAPI - TimeOut\"}]}",
            error: "MikroAPI - TimeOut",
            attemptCount: 1,
            elapsedMilliseconds: 130_000,
            completedAtUtc: Now.AddDays(-2).AddSeconds(130));
        recoveredTimeout.MarkRecovered("F120/5502", Guid.NewGuid(), null, Now.AddDays(-2).AddMinutes(3));

        dbContext.MikroApiWriteAudits.AddRange(
            stalePending,
            recentPending,
            historicalTimeoutSuccess,
            recoveredTimeout);
        await dbContext.SaveChangesAsync();

        var service = new MikroApiWriteAuditReconciliationService(
            dbContext,
            new FixedClock(Now),
            new MikroApiWriteAuditReconciliationCursor(),
            new StaticOptionsMonitor<MikroApiWriteAuditOptions>(new MikroApiWriteAuditOptions()),
            NullLogger<MikroApiWriteAuditReconciliationService>.Instance);

        var reconciledCount = await service.ReconcileAsync(CancellationToken.None);

        Assert.Equal(2, reconciledCount);
        Assert.Equal(MikroApiWriteAuditStatus.Unknown, stalePending.Status);
        Assert.Equal(MikroApiWriteAuditResultSource.BackgroundReconciliation, stalePending.ResultSource);
        Assert.NotNull(stalePending.CompletedAtUtc);
        Assert.Equal(MikroApiWriteAuditStatus.Pending, recentPending.Status);
        Assert.Equal(MikroApiWriteAuditStatus.Unknown, historicalTimeoutSuccess.Status);
        Assert.Equal(
            MikroApiWriteAuditResultSource.BackgroundReconciliation,
            historicalTimeoutSuccess.ResultSource);
        Assert.Equal(MikroApiWriteAuditStatus.RecoveredAfterUnknown, recoveredTimeout.Status);
    }

    [Fact]
    public async Task ReconcileAsync_DoesNothingWhenReconciliationIsDisabled()
    {
        await using var dbContext = CreateAuthDbContext();
        var stalePending = CreateAudit(Now.AddHours(-1));
        dbContext.MikroApiWriteAudits.Add(stalePending);
        await dbContext.SaveChangesAsync();

        var service = new MikroApiWriteAuditReconciliationService(
            dbContext,
            new FixedClock(Now),
            new MikroApiWriteAuditReconciliationCursor(),
            new StaticOptionsMonitor<MikroApiWriteAuditOptions>(new MikroApiWriteAuditOptions
            {
                ReconciliationEnabled = false
            }),
            NullLogger<MikroApiWriteAuditReconciliationService>.Instance);

        var reconciledCount = await service.ReconcileAsync(CancellationToken.None);

        Assert.Equal(0, reconciledCount);
        Assert.Equal(MikroApiWriteAuditStatus.Pending, stalePending.Status);
    }

    [Fact]
    public async Task ReconcileAsync_MarksTraceMatchedCompletedSafeWriteAsRecoveredAfterUnknown()
    {
        await using var dbContext = CreateAuthDbContext();
        var userId = Guid.NewGuid();
        var clientRequestId = Guid.NewGuid();
        var traceKey = MobileOfflineSyncService.ToTraceKey(clientRequestId);
        var audit = new MikroApiWriteAudit(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid().ToString("N"),
            "/Api/apiMethods/SiparisKaydetV2",
            new string('A', 64),
            Now.AddMinutes(-10),
            documentSerie: "F120",
            documentOrderNo: 2514,
            warehouseNo: 120,
            lineCount: 6,
            traceKey: traceKey);
        audit.Complete(
            isError: true,
            isUnknown: true,
            httpStatusCode: null,
            mikroStatusCode: null,
            response: null,
            error: "Mikro API request was canceled before its write outcome could be confirmed.",
            attemptCount: 1,
            elapsedMilliseconds: 25_000,
            completedAtUtc: Now.AddMinutes(-9));

        var safeWrite = new MobileOfflineSyncRequest(
            Guid.NewGuid(),
            "siparis-islemleri.verilen-firma-siparisleri.create",
            userId,
            120,
            clientRequestId.ToString("D"),
            new string('B', 64),
            "{\"warehouseNo\":120,\"lines\":[{},{},{},{},{},{}]}",
            Now.AddMinutes(-10));
        safeWrite.MarkCompleted(
            "{\"documentSerie\":\"F120\",\"documentOrderNo\":2514,\"warehouseNo\":120,\"lineCount\":6}",
            Now.AddMinutes(-7));

        dbContext.MikroApiWriteAudits.Add(audit);
        dbContext.MobileOfflineSyncRequests.Add(safeWrite);
        await dbContext.SaveChangesAsync();

        var service = new MikroApiWriteAuditReconciliationService(
            dbContext,
            new FixedClock(Now),
            new MikroApiWriteAuditReconciliationCursor(),
            new StaticOptionsMonitor<MikroApiWriteAuditOptions>(new MikroApiWriteAuditOptions()),
            NullLogger<MikroApiWriteAuditReconciliationService>.Instance);

        var reconciledCount = await service.ReconcileAsync(CancellationToken.None);

        Assert.Equal(1, reconciledCount);
        Assert.Equal(MikroApiWriteAuditStatus.RecoveredAfterUnknown, audit.Status);
        Assert.Equal(MikroApiWriteAuditResultSource.MikroDatabaseReadback, audit.ResultSource);
        Assert.Equal("F120/2514", audit.RecoveredDocumentNo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconcileAsync_RotatesPastUnresolvedAuditsAndRevisitsThem(bool sameCreatedTime)
    {
        await using var db = CreateAuthDbContext();
        var oldRequestId = Guid.NewGuid();
        var newRequestId = Guid.NewGuid();
        var old = CreateAudit(Now.AddHours(-2), oldRequestId, Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var recent = CreateAudit(sameCreatedTime ? old.CreatedAtUtc : Now.AddHours(-1), newRequestId,
            Guid.Parse("00000000-0000-0000-0000-000000000002"));
        old.MarkOutcomeUnknown("Not yet matched", Now.AddMinutes(-10));
        recent.MarkOutcomeUnknown("Not yet matched", Now.AddMinutes(-10));
        db.MikroApiWriteAudits.AddRange(old, recent);
        db.MobileOfflineSyncRequests.Add(CompletedRequest(newRequestId));
        await db.SaveChangesAsync();
        var cursor = new MikroApiWriteAuditReconciliationCursor();
        MikroApiWriteAuditReconciliationService Service() => new(db, new FixedClock(Now), cursor,
            new StaticOptionsMonitor<MikroApiWriteAuditOptions>(new MikroApiWriteAuditOptions { ReconciliationBatchSize = 1 }),
            NullLogger<MikroApiWriteAuditReconciliationService>.Instance);

        Assert.Equal(0, await Service().ReconcileAsync(CancellationToken.None));
        Assert.Equal(1, await Service().ReconcileAsync(CancellationToken.None));
        Assert.Equal(MikroApiWriteAuditStatus.Unknown, old.Status);
        Assert.Equal(MikroApiWriteAuditStatus.RecoveredAfterUnknown, recent.Status);

        db.MobileOfflineSyncRequests.Add(CompletedRequest(oldRequestId));
        await db.SaveChangesAsync();
        Assert.Equal(1, await Service().ReconcileAsync(CancellationToken.None));
        Assert.Equal(MikroApiWriteAuditStatus.RecoveredAfterUnknown, old.Status);
        Assert.Equal(2, await db.MikroApiWriteAudits.CountAsync());
    }

    [Fact]
    public void UnknownAuditQuery_TranslatesStableKeysetPagingToSqlServer()
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=localhost;Database=AuditSqlShape;Integrated Security=true;TrustServerCertificate=true").Options);
        var sql = MikroApiWriteAuditReconciliationService.BuildUnknownAuditQuery(db, (Now, Guid.NewGuid()))
            .Take(10).ToQueryString();
        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("created_at_utc", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static MobileOfflineSyncRequest CompletedRequest(Guid requestId)
    {
        var request = new MobileOfflineSyncRequest(Guid.NewGuid(), "stok-islemleri.virmanlar.create",
            Guid.NewGuid(), 116, requestId.ToString("D"), new string('B', 64), "{}", Now.AddHours(-2));
        request.MarkCompleted("""{"documentSerie":"F116","documentOrderNo":1}""", Now.AddMinutes(-5));
        return request;
    }

    private static MikroApiWriteAudit CreateAudit(DateTime createdAtUtc, Guid? requestId = null, Guid? id = null) =>
        new(
            id ?? Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid().ToString("N"),
            "/Api/apiMethods/IrsaliyeKaydetV2",
            new string('A', 64),
            createdAtUtc,
            traceKey: requestId.HasValue ? MobileOfflineSyncService.ToTraceKey(requestId.Value) : null);

    private static AuthDbContext CreateAuthDbContext()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"mikro-api-audit-reconciliation-{Guid.NewGuid():N}")
            .Options;

        return new AuthDbContext(options);
    }

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
