using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBranchPosPriceSyncWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<TrendyolGoOptions> options,
    ILogger<TrendyolGoBranchPosPriceSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var parallelism = Math.Clamp(options.CurrentValue.BranchPosPriceSync.Parallelism, 1, 4);
                for (var processed = 0; processed < 20; processed += parallelism)
                {
                    var results = await Task.WhenAll(Enumerable.Range(0, Math.Min(parallelism, 20 - processed))
                        .Select(_ => ProcessOneAsync(stoppingToken)));
                    if (results.Sum() == 0)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Branch POS price synchronization worker failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.BranchPosPriceSync.WorkerIntervalSeconds, 10, 3600)), stoppingToken);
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
