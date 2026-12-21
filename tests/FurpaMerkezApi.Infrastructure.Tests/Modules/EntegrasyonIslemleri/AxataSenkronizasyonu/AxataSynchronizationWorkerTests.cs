using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

public sealed class AxataSynchronizationWorkerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisposedScope_IsTreatedAsShutdownOnlyWhenHostIsStopping(bool isStopping)
    {
        var clock = new Clock();
        var queue = new AxataSynchronizationQueue(clock);
        var job = queue.Enqueue(AxataSynchronizationCatalog.GetRequired("product-master-sync"),
            AxataSynchronizationJobExecutionMode.Live, AxataSynchronizationJobTriggerSource.Manual, null, Guid.Empty);
        using var cancellation = new CancellationTokenSource();
        var logger = new TestLogger();
        using var worker = new AxataSynchronizationWorker(queue,
            new DisposedScopeFactory(() => { if (isStopping) cancellation.Cancel(); }),
            new Monitor(new() { Enabled = true, WorkerEnabled = true, OrderDispatchWorkerCount = 1 }),
            new WorkerRuntimeMonitor(clock), logger);

        await worker.StartAsync(cancellation.Token);
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await worker.ExecuteTask!;

        var result = queue.Get(job.JobId);
        Assert.Equal(AxataSynchronizationJobStatus.Failed.ToString(), result.Status);
        if (isStopping)
        {
            Assert.Contains("Uygulama kapandigi", result.ErrorMessage);
            Assert.Empty(logger.Errors);
        }
        else
        {
            Assert.IsType<ObjectDisposedException>(Assert.Single(logger.Errors));
        }
    }

    [Fact]
    public async Task DisabledWorker_StopsWithoutFaultingItsExecutionTask()
    {
        var clock = new Clock();
        using var worker = new AxataSynchronizationWorker(new AxataSynchronizationQueue(clock),
            new DisposedScopeFactory(() => { }), new Monitor(new() { Enabled = false }),
            new WorkerRuntimeMonitor(clock), new TestLogger());
        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        await worker.ExecuteTask!;
        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
    }

    private sealed class Clock : IClock { public DateTime UtcNow => DateTime.UtcNow; }
    private sealed class Monitor(AxataSynchronizationOptions value) : IOptionsMonitor<AxataSynchronizationOptions>
    {
        public AxataSynchronizationOptions CurrentValue => value;
        public AxataSynchronizationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<AxataSynchronizationOptions, string?> listener) => null;
    }
    private sealed class DisposedScopeFactory(Action onCreate) : IServiceScopeFactory
    {
        public IServiceScope CreateScope()
        {
            onCreate();
            throw new ObjectDisposedException("LoggerFactory");
        }
    }
    private sealed class TestLogger : ILogger<AxataSynchronizationWorker>
    {
        public List<Exception?> Errors { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Errors.Add(exception);
        }
    }

    [Fact]
    public void ResolveJobTimeoutMinutesUsesTaskOverride()
    {
        var options = new AxataSynchronizationOptions
        {
            JobTimeoutMinutes = 10,
            Tasks = new Dictionary<string, AxataSynchronizationTaskOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["issued-warehouse-order-sync"] = new() { JobTimeoutMinutes = 30 }
            }
        };

        var result = AxataSynchronizationWorker.ResolveJobTimeoutMinutes(
            options,
            "ISSUED-WAREHOUSE-ORDER-SYNC");

        Assert.Equal(30, result);
    }

    [Fact]
    public void ResolveJobTimeoutMinutesFallsBackToGlobalTimeout()
    {
        var options = new AxataSynchronizationOptions { JobTimeoutMinutes = 12 };

        var result = AxataSynchronizationWorker.ResolveJobTimeoutMinutes(
            options,
            "product-master-sync");

        Assert.Equal(12, result);
    }
}
