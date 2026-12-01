using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public sealed class ApiRuntimeSettingsRefreshWorker(
    IApiRuntimeConfigurationRefresher refresher,
    ILogger<ApiRuntimeSettingsRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            var refreshed = await refresher.RefreshAsync(stoppingToken);
            if (refreshed)
            {
                logger.LogInformation("API runtime settings were reloaded from Auth DB.");
            }
        }
    }
}
