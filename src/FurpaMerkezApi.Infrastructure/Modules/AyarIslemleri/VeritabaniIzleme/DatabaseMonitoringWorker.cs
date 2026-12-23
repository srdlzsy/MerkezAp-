using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

internal sealed class DatabaseMonitoringWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<DatabaseMonitoringOptions> options,
    WorkerRuntimeMonitor monitor,
    ILogger<DatabaseMonitoringWorker> logger) : BackgroundService
{
    internal const string Code = "database-incident-collector";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "SQL Olay Toplayici", false, TimeSpan.FromMinutes(2),
            "Uzun SQL, blokaj ve acik transaction olaylarini periyodik olarak kaydeder; tum uygulama loglarini toplamaz.");
        while (!stoppingToken.IsCancellationRequested)
        {
            var settings = options.CurrentValue;
            if (settings.Enabled)
            {
                try
                {
                    await monitor.RunAsync(Code, "SQL olay toplama", async () =>
                    {
                        await using var scope = scopeFactory.CreateAsyncScope();
                        var service = scope.ServiceProvider.GetRequiredService<DatabaseMonitoringService>();
                        await service.CollectIncidentsAsync(stoppingToken);
                        return true;
                    });
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Database monitoring incident collection failed.");
                }
            }
            else monitor.ReportDisabled(Code, "SQL olay toplama ayarlardan kapali");

            try
            {
                await monitor.DelayAsync(Code,
                    TimeSpan.FromSeconds(Math.Clamp(settings.CollectionIntervalSeconds, 15, 3600)),
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
