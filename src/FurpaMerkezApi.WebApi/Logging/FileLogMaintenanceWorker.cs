using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.WebApi.Logging;

public sealed class FileLogMaintenanceWorker(
    IOptionsMonitor<FileLoggingOptions> settings,
    IHostEnvironment environment,
    WorkerRuntimeMonitor monitor,
    ILogger<FileLogMaintenanceWorker> logger) : BackgroundService
{
    private const string Code = "api-file-log-maintenance";

    private long reportedFailures;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "API Log Bakımı", false, TimeSpan.FromMinutes(90),
            "Saatlik dosya boyutu, saklama süresi, sıkıştırma ve disk alanı kontrolü.");
        // Başlatma ve istek iş parçacıklarında dosya taraması yapma.
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var options = settings.CurrentValue;
                monitor.ReportConfiguredEnabled(Code, options.Enabled && options.MaintenanceEnabled);
                if (options.Enabled && options.MaintenanceEnabled)
                {
                    await monitor.RunAsync(Code, "API log bakımı", () => Task.FromResult(Maintain(options, stoppingToken)));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "API log bakımı tamamlanamadı. Bir sonraki kontrolde tekrar denenecek.");
            }
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }

    private int Maintain(FileLoggingOptions options, CancellationToken token)
    {
        var skipped = FileLogDiagnostics.TakeSkippedReads();
        if (skipped > 0)
            logger.LogInformation("Son kontrolden beri ayrıntısı yazılmayan hızlı ve başarılı HTTP okumaları. Adet={SkippedReads}", skipped);

        var root = options.ResolveRoot(environment);
        var result = FileLogMaintenance.Run(options, root, DateTimeOffset.Now, token);
        if (result.Deleted + result.Compressed > 0)
            logger.LogInformation("Log bakımı. Silinen={Deleted} Sıkıştırılan={Compressed} KalanBayt={Bytes}",
                result.Deleted, result.Compressed, result.Bytes);
        if (result.OverLimit || result.Failed != 0)
            throw new IOException($"Log bakımında {result.Failed} dosya işlenemedi. Boyut {result.Bytes} bayt, kota aşıldı {result.OverLimit}.");

        if (options.DiskWarningPercent is > 0 and <= 100 && Path.GetPathRoot(root) is string driveRoot)
        {
            var drive = new DriveInfo(driveRoot);
            if (drive.IsReady && drive.TotalSize > 0)
            {
                var percent = 100d * (1 - (double)drive.AvailableFreeSpace / drive.TotalSize);
                if (percent >= options.DiskWarningPercent)
                    logger.LogWarning(
                        "API log diski doluluk eşiği aşıldı. Disk={Drive} Kullanım=%{Usage:F1} Eşik=%{Threshold} BoşBayt={AvailableBytes} LogBayt={LogBytes}",
                        driveRoot, percent, options.DiskWarningPercent, drive.AvailableFreeSpace, result.Bytes);
            }
        }
        var failures = FileLogDiagnostics.FailedCount;
        if (failures > reportedFailures)
        {
            var count = failures - reportedFailures;
            reportedFailures = failures;
            throw new IOException($"Son kontrolden beri {count} log kaydının dosyaya yazıldığı doğrulanamadı.");
        }
        return result.Deleted + result.Compressed;
    }
}
