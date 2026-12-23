using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

internal sealed class SafeWriteReconciliationWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<DatabaseMonitoringOptions> options,
    WorkerRuntimeMonitor monitor,
    ILogger<SafeWriteReconciliationWorker> logger) : BackgroundService
{
    private const string Code = "safe-write-reconciliation";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Guvenli Yazma Dogrulama", true, TimeSpan.FromMinutes(30),
            "Sonucu belirsiz kayitlari Mikro'dan salt-okuma ile dogrular; yeni create istegi gondermez.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (options.CurrentValue.Enabled && options.CurrentValue.SafeWriteReconciliationEnabled)
                {
                    await monitor.RunAsync(Code, "Guvenli yazma dogrulama", async () =>
                    {
                        await using var scope = scopeFactory.CreateAsyncScope();
                        var service = scope.ServiceProvider.GetRequiredService<SafeWriteReconciliationService>();
                        return await service.ReconcileAsync(stoppingToken);
                    });
                }
                else monitor.ReportDisabled(Code, "Guvenli yazma otomatik dogrulamasi kapali");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Safe write reconciliation cycle failed.");
            }

            var intervalSeconds = Math.Clamp(
                options.CurrentValue.SafeWriteReconciliationIntervalSeconds,
                30,
                3600);

            try
            {
                await monitor.DelayAsync(Code, TimeSpan.FromSeconds(intervalSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
