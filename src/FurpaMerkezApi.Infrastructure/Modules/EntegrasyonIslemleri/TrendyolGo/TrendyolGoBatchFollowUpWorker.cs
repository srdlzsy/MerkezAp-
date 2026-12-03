using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBatchFollowUpWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<TrendyolGoBatchFollowUpWorker> logger,
    IOptionsMonitor<TrendyolGoOptions> options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var settings = options.CurrentValue;
                var parallelism = Math.Clamp(settings.BatchFollowUpParallelism, 1, 16);
                var cycleSize = Math.Clamp(settings.BatchFollowUpCycleSize, parallelism, 1000);

                for (var processed = 0; processed < cycleSize; processed += parallelism)
                {
                    var roundSize = Math.Min(parallelism, cycleSize - processed);
                    var results = await Task.WhenAll(
                        Enumerable.Range(0, roundSize)
                            .Select(_ => ProcessOneAsync(stoppingToken)));
                    if (results.Sum() < roundSize)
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
                logger.LogError(exception, "Trendyol Go batch follow-up worker failed.");
            }

            try
            {
                var delaySeconds = Math.Clamp(
                    options.CurrentValue.BatchFollowUpWorkerIntervalSeconds,
                    1,
                    60);
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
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
        return await scope.ServiceProvider
            .GetRequiredService<TrendyolGoBatchFollowUpProcessor>()
            .ProcessPendingAsync(cancellationToken);
    }
}
