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
        var refreshFailed = false;
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            var refreshed = await refresher.RefreshAsync(stoppingToken);
            if (!string.IsNullOrWhiteSpace(refresher.LastRefreshError))
            {
                if (!refreshFailed)
                {
                    logger.LogWarning("API runtime settings refresh failed; the last active settings remain in use. Error={Error}", refresher.LastRefreshError);
                }
                refreshFailed = true;
                continue;
            }

            refreshFailed = false;
            if (refreshed)
            {
                logger.LogInformation("API runtime settings were reloaded from Auth DB.");
            }
        }
    }
}
