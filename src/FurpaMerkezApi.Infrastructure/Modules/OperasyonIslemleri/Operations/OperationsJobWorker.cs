using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;

namespace FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Operations;

internal sealed class OperationsJobWorker(
    OperationsJobQueue queue,
    IServiceScopeFactory scopeFactory,
    WorkerRuntimeMonitor monitor,
    ILogger<OperationsJobWorker> logger) : BackgroundService
{
    private const string Code = "operations-file-generation";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        monitor.Register(Code, "Operasyon Dosya Hazirlama", false, TimeSpan.FromMinutes(30),
            "Depo operasyon dosyalarini arka planda hazirlar ve belge akisina sonucunu kaydeder.");
        while (!stoppingToken.IsCancellationRequested)
        {
            OperationsJobWorkItem workItem;

            try
            {
                monitor.ReportHeartbeat(Code, "Operasyon dosya istekleri bekleniyor");
                workItem = await monitor.WaitAsync(Code, queue.DequeueAsync, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            queue.MarkRunning(workItem.JobId);

            try
            {
                await monitor.RunAsync(Code, $"Depo {workItem.WarehouseNo}: {workItem.Kind} ({workItem.JobId})", async () =>
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var generationService = scope.ServiceProvider.GetRequiredService<OperationsFileGenerationService>();
                    var result = await generationService.GenerateAsync(
                        workItem.Kind,
                        workItem.WarehouseNo,
                        workItem.JobId,
                        stoppingToken);

                    queue.MarkSucceeded(workItem.JobId, result.Message, result.Files);
                    await TryRecordDocumentFlowAsync(
                        scope.ServiceProvider,
                        OperationsDocumentFlowHelper.CreateFileJobRecord(
                            workItem.Kind,
                            workItem.WarehouseNo,
                            workItem.JobId,
                            workItem.RequestedByUserId,
                            DocumentFlowStatus.Succeeded,
                            result.Message,
                            result.Files),
                        stoppingToken);
                    return result.Files.Count;
                });
            }
            catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogInformation(
                    exception,
                    "Operations job {JobId} for warehouse {WarehouseNo} was canceled because the application is stopping.",
                    workItem.JobId,
                    workItem.WarehouseNo);
                queue.MarkFailed(workItem.JobId, "Uygulama yeniden baslatildigi icin islem iptal edildi.");
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Operations job {JobId} failed for warehouse {WarehouseNo}.",
                    workItem.JobId,
                    workItem.WarehouseNo);
                queue.MarkFailed(workItem.JobId, exception.Message);
                await TryRecordFailureInNewScopeAsync(workItem, exception.Message, stoppingToken);
            }
        }
    }

    private async Task TryRecordFailureInNewScopeAsync(
        OperationsJobWorkItem workItem,
        string errorMessage,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await TryRecordDocumentFlowAsync(
                scope.ServiceProvider,
                OperationsDocumentFlowHelper.CreateFileJobRecord(
                    workItem.Kind,
                    workItem.WarehouseNo,
                    workItem.JobId,
                    workItem.RequestedByUserId,
                    DocumentFlowStatus.Failed,
                    "Operasyon dosyasi olusturulamadi.",
                    files: null,
                    error: errorMessage),
                cancellationToken);
        }
        catch (Exception recordingException)
        {
            logger.LogWarning(recordingException, "Operations job failure document flow recording skipped.");
        }
    }

    private async Task TryRecordDocumentFlowAsync(
        IServiceProvider serviceProvider,
        RecordDocumentFlowRequest recordRequest,
        CancellationToken cancellationToken)
    {
        try
        {
            var documentFlowService = serviceProvider.GetService<IDocumentFlowService>();
            if (documentFlowService is not null)
            {
                await documentFlowService.RecordAsync(recordRequest, cancellationToken);
            }
        }
        catch (Exception recordingException)
        {
            logger.LogWarning(
                recordingException,
                "Document flow recording failed for operation job {FlowKey}.",
                recordRequest.FlowKey);
        }
    }
}
