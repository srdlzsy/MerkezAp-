using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.FaturaIslemleri.FaturaGoruntuleme;

public sealed class InvoiceViewingSchedulerShutdownTests
{
    [Fact]
    public async Task StopDuringPollDelay_CompletesWithoutFaulting()
    {
        var store = new InvoiceViewingSynchronizationProgressStore();
        using var worker = new InvoiceViewingAutomaticSynchronizationScheduler(
            new InvoiceViewingSynchronizationJobQueue(store), store, new Clock(), new Monitor(),
            new WorkerRuntimeMonitor(new Clock()),
            NullLogger<InvoiceViewingAutomaticSynchronizationScheduler>.Instance);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        await worker.ExecuteTask!;
        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
    }

    private sealed class Clock : IClock { public DateTime UtcNow => new(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc); }
    private sealed class Monitor : IOptionsMonitor<InvoiceViewingAutomaticSynchronizationOptions>
    {
        public InvoiceViewingAutomaticSynchronizationOptions CurrentValue { get; } = new() { Enabled = false };
        public InvoiceViewingAutomaticSynchronizationOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<InvoiceViewingAutomaticSynchronizationOptions, string?> listener) => null;
    }
}
