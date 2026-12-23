using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public sealed class ApiRuntimeSettingsRefreshWorker(
    IApiRuntimeConfigurationRefresher refresher,
    WorkerRuntimeMonitor monitor,
    ILogger<ApiRuntimeSettingsRefreshWorker> logger) : BackgroundService
{
    private const string Code = "api-runtime-settings-refresh";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "API Ayarlari Yenileme", true, TimeSpan.FromSeconds(90),
            "Auth DB ayar surumunu denetler; degisiklik varsa aktif konfigurasyonu yeniler. Hatalarda son ayarlar korunur.");
        monitor.ReportHeartbeat(Code, "Ayar degisiklikleri bekleniyor");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        var refreshFailed = false;
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            monitor.ReportStarted(Code);
            var refreshed = await refresher.RefreshAsync(stoppingToken);
            monitor.ReportHeartbeat(Code, "API ayar surumu kontrol edildi");
            if (!string.IsNullOrWhiteSpace(refresher.LastRefreshError))
            {
                monitor.ReportFailure(Code, "Ayarlar yenilenemedi; onceki ayarlar kullaniliyor",
                    new InvalidOperationException(refresher.LastRefreshError));
                if (!refreshFailed)
                {
                    logger.LogWarning("API runtime settings refresh failed; the last active settings remain in use. Error={Error}", refresher.LastRefreshError);
                }
                refreshFailed = true;
                continue;
            }

            refreshFailed = false;
            monitor.ReportSuccess(Code, refreshed ? "API ayarlari yenilendi" : "API ayarlari guncel");
            if (refreshed)
            {
                logger.LogInformation("API runtime settings were reloaded from Auth DB.");
            }
        }
    }
}
