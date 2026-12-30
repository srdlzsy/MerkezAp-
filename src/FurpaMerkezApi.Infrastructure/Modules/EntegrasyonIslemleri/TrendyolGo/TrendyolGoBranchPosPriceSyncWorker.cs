using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBranchPosPriceSyncWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<TrendyolGoOptions> options,
    WorkerRuntimeMonitor monitor,
    ILogger<TrendyolGoBranchPosPriceSyncWorker> logger) : BackgroundService
{
    internal const string Code = "trendyol-branch-pos";
    private const int CycleLimit = 20;

    internal static TimeSpan NextDelay(bool fullCycle, int intervalSeconds) =>
        TimeSpan.FromSeconds(fullCycle ? 1 : Math.Clamp(intervalSeconds, 10, 3600));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Trendyol Sube Kasa Aktarimi", true, TimeSpan.FromMinutes(30),
            "Trendyol fiyatlarini sube PostgreSQL kasalarina yazar; farkli subeleri paralel isler.");
        while (!stoppingToken.IsCancellationRequested)
        {
            var sampling = false;
            var fullCycle = false;
            try
            {
                await monitor.RunAsync(Code, "Kasa aktarim kuyrugu isleniyor", async () =>
                {
                    var total = 0;
                    var parallelism = Math.Clamp(options.CurrentValue.BranchPosPriceSync.Parallelism, 1, 4);
                    for (var processed = 0; processed < CycleLimit; processed += parallelism)
                    {
                        var results = await Task.WhenAll(Enumerable.Range(0, Math.Min(parallelism, CycleLimit - processed))
                            .Select(_ => ProcessOneAsync(stoppingToken)));
                        var processedItems = results.Sum();
                        if (processedItems == 0) break;
                        total += processedItems;
                        fullCycle = processed + results.Length == CycleLimit;
                    }
                    return total;
                });
                sampling = true;
                await TrendyolGoWorkerQueueMonitoring.SampleAsync(scopeFactory, monitor, Code, true, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                fullCycle = false;
                if (sampling) monitor.ReportQueueReadFailure(Code, exception);
                logger.LogError(exception, "Branch POS price synchronization worker failed.");
            }

            try
            {
                await monitor.DelayAsync(Code, NextDelay(fullCycle, options.CurrentValue.BranchPosPriceSync.WorkerIntervalSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task<int> ProcessOneAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TrendyolGoBranchPosPriceSyncService>()
            .ProcessPendingAsync(cancellationToken);
    }
}
