using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Services.MikroApi;

internal sealed class MikroApiWriteAuditReconciliationWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<MikroApiWriteAuditOptions> options,
    WorkerRuntimeMonitor monitor,
    ILogger<MikroApiWriteAuditReconciliationWorker> logger) : BackgroundService
{
    private const string Code = "mikro-write-audit-reconciliation";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Mikro API Yazma Kaydi Dogrulama", false, TimeSpan.FromMinutes(30),
            "Bekleyen veya yanlis basarili audit kayitlarini dogrulanmis sonucla esler; evragi tekrar yazmaz.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (options.CurrentValue.Enabled && options.CurrentValue.ReconciliationEnabled)
                {
                    await monitor.RunAsync(Code, "Mikro yazma kaydi dogrulama", async () =>
                    {
                        await using var scope = scopeFactory.CreateAsyncScope();
                        var reconciliationService = scope.ServiceProvider
                        .GetRequiredService<MikroApiWriteAuditReconciliationService>();
                        return await reconciliationService.ReconcileAsync(stoppingToken);
                    });
                }
                else monitor.ReportDisabled(Code, "Mikro yazma kaydi dogrulamasi kapali");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Mikro API write audit reconciliation failed.");
            }

            var intervalSeconds = Math.Clamp(
                options.CurrentValue.ReconciliationIntervalSeconds,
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
