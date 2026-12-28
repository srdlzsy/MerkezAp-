using System.Collections.Concurrent;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

public sealed class WorkerRuntimeMonitor(IClock clock) : IWorkerMonitoringService
{
    internal const string AxataWorkerCode = "axata-synchronization-worker";
    internal const string AxataSchedulerCode = "axata-synchronization-scheduler";

    private static readonly TimeSpan BacklogWarningAge = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BacklogCriticalAge = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<string, WorkerRuntimeState> states =
        new(StringComparer.OrdinalIgnoreCase);

    internal void Register(
        string code,
        string name,
        bool isCritical,
        TimeSpan staleAfter,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("Worker code is required.", nameof(code));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Worker name is required.", nameof(name));
        if (staleAfter <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(staleAfter));

        states.GetOrAdd(
            code,
            _ => new WorkerRuntimeState(
                code.Trim(),
                name.Trim(),
                isCritical,
                staleAfter,
                clock.UtcNow)
            { Description = description });
    }

    internal async Task<T> RunAsync<T>(string code, string activity, Func<Task<T>> operation)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        Update(code, state =>
        {
            state.IsEnabled = true;
            state.Activity = activity;
            state.LastHeartbeatAtUtc = state.LastStartedAtUtc = clock.UtcNow;
            state.RunningCount++;
        });
        try
        {
            var result = await operation();
            ReportSuccess(code, activity + " tamamlandi");
            Update(code, state =>
            {
                state.LastAffectedRecordCount = result is int count ? count : null;
            });
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            ReportFailure(code, activity + " basarisiz", error);
            throw;
        }
        finally
        {
            Update(code, state =>
            {
                state.RunningCount = Math.Max(0, state.RunningCount - 1);
                state.LastCompletedAtUtc = clock.UtcNow;
                state.LastDurationMilliseconds = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            });
        }
    }

    // Only idle waits emit synthetic heartbeats; a stuck operation must still become stale.
    internal async Task DelayAsync(string code, TimeSpan delay, CancellationToken cancellationToken)
    {
        Update(code, state => state.PollIntervalSeconds = (int)delay.TotalSeconds);
        var remaining = delay;
        while (remaining > TimeSpan.Zero)
        {
            var slice = remaining > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : remaining;
            Update(code, state => state.LastHeartbeatAtUtc = clock.UtcNow);
            await Task.Delay(slice, cancellationToken);
            remaining -= slice;
        }
    }

    internal async Task<T> WaitAsync<T>(string code, Func<CancellationToken, ValueTask<T>> dequeue,
        CancellationToken cancellationToken)
    {
        using var heartbeatCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var work = dequeue(cancellationToken).AsTask();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        try
        {
            while (!work.IsCompleted)
            {
                var tick = timer.WaitForNextTickAsync(heartbeatCancellation.Token).AsTask();
                if (await Task.WhenAny(work, tick) == work) break;
                await tick;
                Update(code, state => state.LastHeartbeatAtUtc = clock.UtcNow);
            }
            return await work;
        }
        finally { heartbeatCancellation.Cancel(); }
    }

    internal void ReportDisabled(string code, string activity, WorkerBacklogSnapshot? backlog = null) =>
        Update(code, state =>
        {
            state.IsEnabled = false;
            state.Activity = activity;
            state.LastHeartbeatAtUtc = clock.UtcNow;
            ApplyBacklog(state, backlog);
        });

    internal void ReportHeartbeat(string code, string activity, WorkerBacklogSnapshot? backlog = null) =>
        Update(code, state =>
        {
            state.IsEnabled = true;
            state.Activity = activity;
            state.LastHeartbeatAtUtc = clock.UtcNow;
            ApplyBacklog(state, backlog);
        });

    internal void ReportSuccess(string code, string activity, WorkerBacklogSnapshot? backlog = null) =>
        Update(code, state =>
        {
            var now = clock.UtcNow;
            state.IsEnabled = true;
            state.Activity = activity;
            state.LastHeartbeatAtUtc = now;
            state.LastSuccessAtUtc = now;
            state.LastError = null;
            state.CompletedCycleCount++;
            state.LastCompletedAtUtc = now;
            ApplyBacklog(state, backlog);
        });

    internal void ReportFailure(
        string code,
        string activity,
        Exception exception,
        WorkerBacklogSnapshot? backlog = null) =>
        Update(code, state =>
        {
            var now = clock.UtcNow;
            state.IsEnabled = true;
            state.Activity = activity;
            state.LastHeartbeatAtUtc = now;
            state.LastFailureAtUtc = now;
            state.LastError = Limit(exception.Message, 2000);
            state.LastFailureBelongsToInventory = backlog is not null;
            state.FailedCycleCount++;
            state.LastCompletedAtUtc = now;
            ApplyBacklog(state, backlog);
        });

    public WorkerMonitoringSnapshotDto GetSnapshot()
    {
        var now = clock.UtcNow;
        var workers = states.Values
            .Select(state => ToDto(state, now))
            .OrderByDescending(item => item.IsCritical)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var overallStatus = workers.Any(item => item.Status == "Unhealthy")
            ? "critical"
            : workers.Any(item => item.Status == "Degraded")
                ? "warning"
                : workers.Length == 0 ? "warning" : "healthy";

        return new WorkerMonitoringSnapshotDto(now, overallStatus, workers);
    }

    private void Update(string code, Action<WorkerRuntimeState> update)
    {
        if (!states.TryGetValue(code, out var state))
        {
            throw new InvalidOperationException($"Worker '{code}' must be registered before reporting runtime state.");
        }

        lock (state.SyncRoot)
        {
            update(state);
        }
    }

    internal bool ShouldSampleQueue(string code)
    {
        var shouldSample = false;
        Update(code, state =>
        {
            if (state.LastQueueSampleAttemptAtUtc is null || clock.UtcNow - state.LastQueueSampleAttemptAtUtc >= TimeSpan.FromSeconds(30))
            {
                state.LastQueueSampleAttemptAtUtc = clock.UtcNow;
                shouldSample = true;
            }
        });
        return shouldSample;
    }

    internal void ReportBacklog(string code, WorkerBacklogSnapshot backlog) =>
        Update(code, state =>
        {
            ApplyBacklog(state, backlog);
            state.QueueReadError = null;
        });

    internal void ReportQueueReadFailure(string code, Exception exception)
    {
        ReportFailure(code, "Kuyruk ozeti okunamadi; onceki sayaclar guncel degil", exception);
        Update(code, state => state.QueueReadError = Limit(exception.Message, 2000));
    }

    internal void ReportConfiguredEnabled(string code, bool enabled) =>
        Update(code, state => state.ConfiguredEnabled = enabled);

    internal void ReportStarted(string code) => Update(code, state => state.LastStartedAtUtc = clock.UtcNow);

    private static void ApplyBacklog(WorkerRuntimeState state, WorkerBacklogSnapshot? backlog)
    {
        if (backlog is null)
        {
            return;
        }

        state.QueuedCount = Math.Max(0, backlog.QueuedCount);
        state.RunningCount = Math.Max(0, backlog.RunningCount);
        state.OldestQueuedAtUtc = backlog.OldestQueuedAtUtc;
        state.CurrentJob = backlog.CurrentJob;
        state.LastJob = backlog.LastJob;
        state.HasJobFailureInventory = true;
        state.UnresolvedFailureCount = Math.Max(0, backlog.UnresolvedFailureCount);
        state.LastFailedJob = backlog.LastFailedJob;
        state.HistoricalFailureCount = backlog.HistoricalFailureCount;
        state.ProductRejectionCount = backlog.ProductRejectionCount;
    }

    private static WorkerMonitoringItemDto ToDto(WorkerRuntimeState state, DateTime now)
    {
        lock (state.SyncRoot)
        {
            var oldestAge = state.OldestQueuedAtUtc.HasValue
                ? MaxZero(now - state.OldestQueuedAtUtc.Value)
                : (TimeSpan?)null;
            var heartbeatAge = state.LastHeartbeatAtUtc.HasValue
                ? MaxZero(now - state.LastHeartbeatAtUtc.Value)
                : (TimeSpan?)null;
            var cycleError = state.LastFailureBelongsToInventory ? null : state.LastError;
            var hasUnresolvedFailure = state.UnresolvedFailureCount > 0 || cycleError is not null || state.QueueReadError is not null;
            var heartbeatIsStale = !heartbeatAge.HasValue || heartbeatAge > state.StaleAfter;
            var backlogIsCritical = state.QueuedCount > 0 && oldestAge >= BacklogCriticalAge;
            var backlogIsWarning = state.QueuedCount > 0 && oldestAge >= BacklogWarningAge;

            var enabled = state.IsEnabled && state.ConfiguredEnabled != false;
            var status = !enabled
                ? "Disabled"
                : heartbeatIsStale || backlogIsCritical
                    ? state.IsCritical ? "Unhealthy" : "Degraded"
                    : hasUnresolvedFailure || backlogIsWarning
                        ? "Degraded"
                        : "Healthy";
            var recommendation = BuildRecommendation(
                status,
                heartbeatIsStale,
                backlogIsCritical,
                backlogIsWarning,
                hasUnresolvedFailure);

            return new WorkerMonitoringItemDto(
                state.Code,
                state.Name,
                state.IsCritical,
                enabled,
                status,
                StatusName(status),
                state.Activity,
                state.RegisteredAtUtc,
                state.LastHeartbeatAtUtc,
                heartbeatAge.HasValue ? (long)heartbeatAge.Value.TotalSeconds : null,
                state.LastSuccessAtUtc,
                state.LastFailureAtUtc > state.LastFailedJob?.CompletedAtUtc ? state.LastFailureAtUtc : state.LastFailedJob?.CompletedAtUtc ?? state.LastFailureAtUtc,
                state.QueueReadError ?? cycleError ?? state.LastFailedJob?.ErrorMessage,
                hasUnresolvedFailure,
                status is "Degraded" or "Unhealthy",
                recommendation,
                state.QueuedCount,
                state.RunningCount,
                state.OldestQueuedAtUtc,
                oldestAge.HasValue ? (long)oldestAge.Value.TotalSeconds : null,
                (int)state.StaleAfter.TotalSeconds,
                ToJobDto(state.CurrentJob, now),
                ToJobDto(state.LastJob, now),
                Math.Max(state.UnresolvedFailureCount, cycleError is null && state.QueueReadError is null ? 0 : 1),
                ToJobDto(state.LastFailedJob, now),
                state.Description,
                state.HasJobFailureInventory && state.QueueReadError is null,
                state.LastStartedAtUtc,
                state.LastCompletedAtUtc,
                state.LastDurationMilliseconds,
                state.CompletedCycleCount,
                state.FailedCycleCount,
                state.LastAffectedRecordCount,
                state.PollIntervalSeconds,
                state.HistoricalFailureCount,
                state.ProductRejectionCount);
        }
    }

    private static WorkerJobMonitoringDto? ToJobDto(WorkerJobRuntimeSnapshot? job, DateTime now)
    {
        if (job is null)
        {
            return null;
        }

        var durationStart = job.StartedAtUtc ?? job.CreatedAtUtc;
        var durationEnd = job.CompletedAtUtc ?? now;
        var duration = MaxZero(durationEnd - durationStart);

        return new WorkerJobMonitoringDto(
            job.JobId,
            job.TaskCode,
            job.TaskName,
            job.Status,
            job.ExecutionMode,
            job.TriggerSource,
            job.WarehouseNo,
            job.CreatedAtUtc,
            job.StartedAtUtc,
            job.CompletedAtUtc,
            (long)duration.TotalSeconds,
            job.AffectedRecordCount,
            job.Message,
            job.ErrorMessage);
    }

    private static string StatusName(string status) => status switch
    {
        "Healthy" => "Saglikli",
        "Degraded" => "Dikkat Gerekiyor",
        "Unhealthy" => "Sagliksiz",
        "Disabled" => "Kapali",
        _ => status
    };

    private static string BuildRecommendation(
        string status,
        bool heartbeatIsStale,
        bool backlogIsCritical,
        bool backlogIsWarning,
        bool hasUnresolvedFailure)
    {
        if (status == "Disabled")
            return "Worker konfigurasyonla kapali; calismasi bekleniyorsa ortam ayarini kontrol edin.";
        if (heartbeatIsStale)
            return "Heartbeat gecikmis; IIS uygulama havuzunu, loglari ve worker dongusunu kontrol edin.";
        if (backlogIsCritical)
            return "Kuyruk 30 dakikadan uzun bekliyor; worker ve bagimli servisleri acil inceleyin.";
        if (backlogIsWarning)
            return "Kuyruk 5 dakikadan uzun bekliyor; backlog artis hizini ve son gorevleri izleyin.";
        if (hasUnresolvedFailure)
            return "Worker calisiyor; son basarisiz gorevin detayini inceleyin. Eski worker'i yeniden acmayin.";
        return "Mudahale gerekmiyor.";
    }

    private static TimeSpan MaxZero(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    private static string Limit(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}

internal sealed class WorkerRuntimeState(
    string code,
    string name,
    bool isCritical,
    TimeSpan staleAfter,
    DateTime registeredAtUtc)
{
    public object SyncRoot { get; } = new();
    public string Code { get; } = code;
    public string Name { get; } = name;
    public bool IsCritical { get; } = isCritical;
    public TimeSpan StaleAfter { get; } = staleAfter;
    public DateTime RegisteredAtUtc { get; } = registeredAtUtc;
    public bool IsEnabled { get; set; } = true;
    public bool? ConfiguredEnabled { get; set; }
    public string Activity { get; set; } = "Starting";
    public DateTime? LastHeartbeatAtUtc { get; set; }
    public DateTime? LastSuccessAtUtc { get; set; }
    public DateTime? LastFailureAtUtc { get; set; }
    public string? LastError { get; set; }
    public bool LastFailureBelongsToInventory { get; set; }
    public string? QueueReadError { get; set; }
    public string? Description { get; set; }
    public DateTime? LastQueueSampleAttemptAtUtc { get; set; }
    public DateTime? LastStartedAtUtc { get; set; }
    public DateTime? LastCompletedAtUtc { get; set; }
    public long? LastDurationMilliseconds { get; set; }
    public long CompletedCycleCount { get; set; }
    public long FailedCycleCount { get; set; }
    public int? LastAffectedRecordCount { get; set; }
    public int? PollIntervalSeconds { get; set; }
    public int QueuedCount { get; set; }
    public int RunningCount { get; set; }
    public DateTime? OldestQueuedAtUtc { get; set; }
    public WorkerJobRuntimeSnapshot? CurrentJob { get; set; }
    public WorkerJobRuntimeSnapshot? LastJob { get; set; }
    public bool HasJobFailureInventory { get; set; }
    public int UnresolvedFailureCount { get; set; }
    public int HistoricalFailureCount { get; set; }
    public int ProductRejectionCount { get; set; }
    public WorkerJobRuntimeSnapshot? LastFailedJob { get; set; }
}

internal sealed record WorkerBacklogSnapshot(
    int QueuedCount,
    int RunningCount,
    DateTime? OldestQueuedAtUtc,
    WorkerJobRuntimeSnapshot? CurrentJob = null,
    WorkerJobRuntimeSnapshot? LastJob = null,
    int UnresolvedFailureCount = 0,
    WorkerJobRuntimeSnapshot? LastFailedJob = null,
    int HistoricalFailureCount = 0,
    int ProductRejectionCount = 0);

internal sealed record WorkerJobRuntimeSnapshot(
    Guid JobId,
    string TaskCode,
    string TaskName,
    string Status,
    string ExecutionMode,
    string TriggerSource,
    int? WarehouseNo,
    DateTime CreatedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    int AffectedRecordCount,
    string? Message,
    string? ErrorMessage);
