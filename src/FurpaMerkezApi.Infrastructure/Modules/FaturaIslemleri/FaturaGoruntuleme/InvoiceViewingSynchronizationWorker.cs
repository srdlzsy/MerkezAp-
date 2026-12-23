using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;

internal sealed class InvoiceViewingSynchronizationWorker(
    InvoiceViewingSynchronizationJobQueue queue,
    IServiceScopeFactory scopeFactory,
    InvoiceViewingSynchronizationProgressStore progressStore,
    WorkerRuntimeMonitor monitor,
    ILogger<InvoiceViewingSynchronizationWorker> logger) : BackgroundService
{
    private const string Code = "invoice-viewing-synchronization";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Fatura Goruntuleme Senkronizasyonu", false, TimeSpan.FromMinutes(60),
            "Uyumsoft fatura listesini secilen tarih araliginda senkronize eder; yeni fatura olusturmaz.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                monitor.ReportHeartbeat(Code, "Fatura senkronizasyon istegi bekleniyor");
                var request = await monitor.WaitAsync(Code, queue.DequeueAsync, stoppingToken);

                try
                {
                    await monitor.RunAsync(Code, $"Faturalar senkronize ediliyor: {request.StartDate:yyyy-MM-dd} / {request.EndDate:yyyy-MM-dd}", async () =>
                    {
                        await using var scope = scopeFactory.CreateAsyncScope();
                        var invoiceViewingService = scope.ServiceProvider.GetRequiredService<InvoiceViewingService>();

                        await invoiceViewingService.SynchronizeAsync(request, stoppingToken);
                        return true;
                    });
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    progressStore.Fail("Senkronizasyon uygulama kapanirken iptal edildi.");
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogError(
                        exception,
                        "Invoice viewing synchronization failed for {StartDate} - {EndDate}.",
                        request.StartDate,
                        request.EndDate);

                    if (progressStore.Get().IsRunning)
                    {
                        progressStore.Fail(exception.Message);
                    }
                }
                finally
                {
                    queue.MarkCompleted();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
