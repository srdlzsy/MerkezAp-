using System.Text.Json;
using FurpaMerkezApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed partial class TrendyolGoIntegrationService
{
    // Workers need the live item results before they can queue POS updates.
    public Task<JsonElement> GetProductBatchResultAsync(string batchRequestId, CancellationToken cancellationToken) =>
        ReadBatchAsync(batchRequestId, allowHistory: false, cancellationToken);

    public Task<JsonElement> GetTrackedProductBatchResultAsync(string batchRequestId, CancellationToken cancellationToken) =>
        ReadBatchAsync(batchRequestId, allowHistory: true, cancellationToken);

    private async Task<JsonElement> ReadBatchAsync(string id, bool allowHistory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        id = RequireIdentifier(id, "batchRequestId");
        var config = options.CurrentValue;
        var canReadHistory = allowHistory && config.Enabled && config.ManagementStorageEnabled && history != null;
        var key = ("TrendyolGo:expired-batch", config.BaseUrl, config.Environment, config.SupplierId, id);
        if (canReadHistory && cache != null && cache.TryGetValue(key, out JsonElement cached))
            return cached;

        var response = await apiClient.GetAsync(
            $"{ProductRootPath()}/batch-requests/{Uri.EscapeDataString(id)}", token);
        if (allowHistory && response.StatusCode == 404)
        {
            if (canReadHistory && await ReadStoredBatchAsync(id, token) is { } stored)
            {
                cache?.Set(key, stored, TimeSpan.FromMinutes(5));
                return stored;
            }
            throw new KeyNotFoundException("Trendyol Go paket detayı bulunamadı. Kayıtlı sonuç özeti de yok.");
        }
        return TrendyolGoBatchReporting.Append(ReadRequiredJson(response, "Product batch result"));
    }

    private async Task<JsonElement?> ReadStoredBatchAsync(string id, CancellationToken token)
    {
        var task = await history!.TrendyolGoBatchFollowUpTasks.AsNoTracking()
            .Where(x => x.BatchRequestId == id)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
            .Select(x => new { x.Status, x.CompletedAtUtc, x.ResultSummary, x.LastError })
            .FirstOrDefaultAsync(token);
        if (task?.CompletedAtUtc == null || task.Status is not (TrendyolGoBatchFollowUpStatus.Succeeded
            or TrendyolGoBatchFollowUpStatus.PartiallySucceeded or TrendyolGoBatchFollowUpStatus.Failed))
            return null;

        var reporting = TrendyolGoBatchFollowUpQueue.ReadReporting(task.Status, task.ResultSummary, task.LastError);
        if (reporting.PendingItemCount != 0 || reporting.ItemCount is not > 0)
            return null;

        return JsonSerializer.SerializeToElement(new
        {
            batchRequestId = id,
            status = task.Status == TrendyolGoBatchFollowUpStatus.Failed ? "FAILED" : "COMPLETED",
            reporting.ItemCount,
            reporting.SucceededItemCount,
            reporting.FailedItemCount,
            reporting,
            detailAvailable = false,
            message = "Trendyol ürün satırlarını artık döndürmüyor. Kayıtlı paket özeti gösteriliyor.",
            items = Array.Empty<object>()
        }, JsonSerializerOptions.Web);
    }
}
