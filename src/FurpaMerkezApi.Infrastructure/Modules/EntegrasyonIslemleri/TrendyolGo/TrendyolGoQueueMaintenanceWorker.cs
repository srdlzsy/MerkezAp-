using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoQueueMaintenanceWorker(
    IServiceScopeFactory scopes, IOptionsMonitor<TrendyolGoOptions> options,
    ILogger<TrendyolGoQueueMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (options.CurrentValue.QueueMaintenance.Enabled)
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var result = await scope.ServiceProvider.GetRequiredService<TrendyolGoQueueMaintenance>().RunAsync(stoppingToken);
                        if (result.CompactedBatches + result.CompactedPosTasks + result.DeletedBatches + result.DeletedPosTasks > 0)
                            logger.LogInformation("Trendyol queue maintenance completed. CompactedBatches={CompactedBatches}, CompactedPosTasks={CompactedPosTasks}, DeletedBatches={DeletedBatches}, DeletedPosTasks={DeletedPosTasks}",
                                result.CompactedBatches, result.CompactedPosTasks, result.DeletedBatches, result.DeletedPosTasks);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) { logger.LogWarning(error, "Trendyol queue maintenance failed; delivery workers continue independently."); }
                await Task.Delay(TimeSpan.FromMinutes(Math.Clamp(options.CurrentValue.QueueMaintenance.IntervalMinutes, 1, 1440)), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
