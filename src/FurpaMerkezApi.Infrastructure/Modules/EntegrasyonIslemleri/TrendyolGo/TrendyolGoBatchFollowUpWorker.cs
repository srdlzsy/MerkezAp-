using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBatchFollowUpWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<TrendyolGoBatchFollowUpWorker> logger,
    WorkerRuntimeMonitor monitor,
    IOptionsMonitor<TrendyolGoOptions> options) : BackgroundService
{
    internal const string Code = "trendyol-batch-follow-up";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Trendyol Toplu Islem Takibi", true, TimeSpan.FromMinutes(30),
            "Gonderilen katalog/fiyat/stok paketlerinin sonucunu takip eder ve siradaki aktarimi baslatir.");
        while (!stoppingToken.IsCancellationRequested)
        {
            var sampling = false;
            try
            {
                await monitor.RunAsync(Code, "Trendyol paket sonuclari kontrol ediliyor", async () =>
                {
                    var total = 0;
                    var settings = options.CurrentValue;
                    var parallelism = Math.Clamp(settings.BatchFollowUpParallelism, 1, 16);
                    var cycleSize = Math.Clamp(settings.BatchFollowUpCycleSize, parallelism, 1000);

                    for (var processed = 0; processed < cycleSize; processed += parallelism)
                    {
                        // Finish the one ordered read before starting any claims. Each worker still
                        // uses its own scope, distributed lease and conditional database update.
                        await using var reader = scopeFactory.CreateAsyncScope();
                        var round = await reader.ServiceProvider.GetRequiredService<TrendyolGoBatchFollowUpProcessor>()
                            .ReadRoundAsync(stoppingToken);
                        if (round.IsEmpty) break;
                        var roundSize = Math.Min(round.Count, Math.Min(parallelism, cycleSize - processed));
                        var results = await Task.WhenAll(
                            Enumerable.Range(0, roundSize)
                                .Select(_ => ProcessOneAsync(round, stoppingToken)));
                        var processedThisRound = results.Sum();
                        total += processedThisRound;
                        if (processedThisRound == 0)
                        {
                            break;
                        }
                    }
                    return total;
                });
                sampling = true;
                await TrendyolGoWorkerQueueMonitoring.SampleAsync(scopeFactory, monitor, Code, false, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                if (sampling) monitor.ReportQueueReadFailure(Code, exception);
                logger.LogError(exception, "Trendyol Go batch follow-up worker failed.");
            }

            try
            {
                var delaySeconds = Math.Clamp(
                    options.CurrentValue.BatchFollowUpWorkerIntervalSeconds,
                    1,
                    60);
                await monitor.DelayAsync(Code, TimeSpan.FromSeconds(delaySeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task<int> ProcessOneAsync(
        System.Collections.Concurrent.ConcurrentQueue<TrendyolGoBatchFollowUpProcessor.Candidate> round,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider
            .GetRequiredService<TrendyolGoBatchFollowUpProcessor>()
            .ProcessPendingAsync(cancellationToken, round);
    }
}
