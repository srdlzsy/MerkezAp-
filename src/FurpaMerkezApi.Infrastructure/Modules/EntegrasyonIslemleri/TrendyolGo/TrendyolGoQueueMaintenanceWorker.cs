using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoQueueMaintenanceWorker(
    IServiceScopeFactory scopes, IOptionsMonitor<TrendyolGoOptions> options,
    WorkerRuntimeMonitor monitor,
    ILogger<TrendyolGoQueueMaintenanceWorker> logger) : BackgroundService
{
    private const string Code = "trendyol-queue-maintenance";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Trendyol Kuyruk Bakimi", false, TimeSpan.FromMinutes(5),
            "Tamamlanan kuyruk payloadlarini kucultur ve saklama suresi dolan basarili kayitlari temizler.");
        monitor.ReportHeartbeat(Code, "Ilk bakim icin bekleniyor");
        try
        {
            await monitor.DelayAsync(Code, TimeSpan.FromMinutes(1), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (options.CurrentValue.QueueMaintenance.Enabled)
                    {
                        await monitor.RunAsync(Code, "Kuyruk bakimi", async () =>
                        {
                            await using var scope = scopes.CreateAsyncScope();
                            var result = await scope.ServiceProvider.GetRequiredService<TrendyolGoQueueMaintenance>().RunAsync(stoppingToken);
                            if (result.CompactedBatches + result.CompactedPosTasks + result.DeletedBatches + result.DeletedPosTasks > 0)
                                logger.LogInformation("Trendyol queue maintenance completed. CompactedBatches={CompactedBatches}, CompactedPosTasks={CompactedPosTasks}, DeletedBatches={DeletedBatches}, DeletedPosTasks={DeletedPosTasks}",
                                    result.CompactedBatches, result.CompactedPosTasks, result.DeletedBatches, result.DeletedPosTasks);
                            return result.CompactedBatches + result.CompactedPosTasks + result.DeletedBatches + result.DeletedPosTasks;
                        });
                    }
                    else monitor.ReportDisabled(Code, "Kuyruk bakimi ayarlardan kapali");
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) { logger.LogWarning(error, "Trendyol queue maintenance failed; delivery workers continue independently."); }
                await monitor.DelayAsync(Code, TimeSpan.FromMinutes(Math.Clamp(options.CurrentValue.QueueMaintenance.IntervalMinutes, 1, 1440)), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
