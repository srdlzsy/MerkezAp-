using FurpaMerkezApi.Application.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.WebApi.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.HealthChecks;

public sealed class BackgroundWorkersHealthCheckTests
{
    [Fact]
    public async Task AnonymousReadiness_DoesNotExposeWorkerErrorsOrJobDetails()
    {
        var worker = new WorkerMonitoringItemDto(
            Code: "test", Name: "Test", IsCritical: false, IsEnabled: true,
            Status: "Degraded", StatusName: "Dikkat", Activity: "private-activity",
            RegisteredAtUtc: DateTime.UtcNow, LastHeartbeatAtUtc: DateTime.UtcNow,
            HeartbeatAgeSeconds: 0, LastSuccessAtUtc: null, LastFailureAtUtc: DateTime.UtcNow,
            LastError: "private-error", HasUnresolvedFailure: true, RequiresAttention: true,
            Recommendation: "private-recommendation", QueuedCount: 1, RunningCount: 0,
            OldestQueuedAtUtc: null, OldestQueuedAgeSeconds: null, StaleAfterSeconds: 60);
        var check = new BackgroundWorkersHealthCheck(new StubWorkerMonitoringService(
            new WorkerMonitoringSnapshotDto(DateTime.UtcNow, "warning", new[] { worker })));
        var result = await check.CheckHealthAsync(new HealthCheckContext());
        var json = System.Text.Json.JsonSerializer.Serialize(result.Data);
        Assert.DoesNotContain("private-", json, StringComparison.Ordinal);
        Assert.Contains("Degraded", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("healthy", HealthStatus.Healthy)]
    [InlineData("warning", HealthStatus.Degraded)]
    [InlineData("critical", HealthStatus.Unhealthy)]
    public async Task CheckHealthAsync_MapsMonitoringStatus(
        string overallStatus,
        HealthStatus expectedStatus)
    {
        var snapshot = new WorkerMonitoringSnapshotDto(
            DateTime.UtcNow,
            overallStatus,
            Array.Empty<WorkerMonitoringItemDto>());
        var healthCheck = new BackgroundWorkersHealthCheck(
            new StubWorkerMonitoringService(snapshot));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(overallStatus, result.Data["overallStatus"]);
    }

    private sealed class StubWorkerMonitoringService(WorkerMonitoringSnapshotDto snapshot)
        : IWorkerMonitoringService
    {
        public WorkerMonitoringSnapshotDto GetSnapshot() => snapshot;
    }
}
