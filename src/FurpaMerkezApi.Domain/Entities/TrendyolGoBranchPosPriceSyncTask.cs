using System.Text.Json;

namespace FurpaMerkezApi.Domain.Entities;

public sealed class TrendyolGoBranchPosPriceSyncTask
{
    private TrendyolGoBranchPosPriceSyncTask()
    {
        PayloadJson = "[]";
    }

    public TrendyolGoBranchPosPriceSyncTask(Guid id, long storeId, int warehouseNo, string payloadJson, DateTime createdAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Task id can not be empty.", nameof(id));
        if (storeId <= 0) throw new ArgumentOutOfRangeException(nameof(storeId));
        if (warehouseNo <= 0) throw new ArgumentOutOfRangeException(nameof(warehouseNo));
        if (string.IsNullOrWhiteSpace(payloadJson)) throw new ArgumentException("Payload is required.", nameof(payloadJson));

        Id = id;
        StoreId = storeId;
        WarehouseNo = warehouseNo;
        PayloadJson = payloadJson;
        Status = TrendyolGoBranchPosPriceSyncStatus.Pending;
        NextAttemptAtUtc = NormalizeUtc(createdAtUtc);
        CreatedAtUtc = NormalizeUtc(createdAtUtc);
    }

    public Guid Id { get; private set; }
    public long StoreId { get; private set; }
    public int WarehouseNo { get; private set; }
    public string PayloadJson { get; private set; }
    public TrendyolGoBranchPosPriceSyncStatus Status { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    public void MarkSucceeded(DateTime completedAtUtc, string? measuredPayload = null)
    {
        if (measuredPayload is not null) PayloadJson = measuredPayload;
        Status = TrendyolGoBranchPosPriceSyncStatus.Succeeded;
        CompletedAtUtc = NormalizeUtc(completedAtUtc);
        LastError = null;
    }

    public void MarkProcessing(DateTime leaseExpiresAtUtc)
    {
        Status = TrendyolGoBranchPosPriceSyncStatus.Processing;
        NextAttemptAtUtc = NormalizeUtc(leaseExpiresAtUtc);
    }

    public void CompactSucceededPayload(int itemCount, int blockedItemCount, int? writtenItemCount = null)
    {
        if (Status != TrendyolGoBranchPosPriceSyncStatus.Succeeded)
            throw new InvalidOperationException("Only successful POS payloads can be compacted.");
        if (itemCount < 0 || blockedItemCount < 0 || blockedItemCount > itemCount)
            throw new ArgumentOutOfRangeException(nameof(itemCount));
        if (writtenItemCount < 0 || writtenItemCount > itemCount)
            throw new ArgumentOutOfRangeException(nameof(writtenItemCount));
        PayloadJson = JsonSerializer.Serialize(new
        {
            ItemCount = itemCount, BlockedItemCount = blockedItemCount, WrittenItemCount = writtenItemCount
        });
    }

    public void Supersede(Guid replacementId, DateTime completedAtUtc, int count, int blocked)
    {
        if (Status != TrendyolGoBranchPosPriceSyncStatus.Pending || replacementId == Guid.Empty ||
            replacementId == Id || count <= 0 || blocked < 0 || blocked > count)
            throw new InvalidOperationException("Only a pending POS task with a replacement can be superseded.");
        Status = TrendyolGoBranchPosPriceSyncStatus.Superseded;
        CompletedAtUtc = NormalizeUtc(completedAtUtc);
        LastError = null;
        PayloadJson = JsonSerializer.Serialize(new { ItemCount = count, BlockedItemCount = blocked, ReplacementId = replacementId });
    }

    public void ScheduleRetry(string error, DateTime nextAttemptAtUtc)
    {
        AttemptCount++;
        Status = TrendyolGoBranchPosPriceSyncStatus.Pending;
        LastError = string.IsNullOrWhiteSpace(error) ? "Branch POS price synchronization failed." : error[..Math.Min(error.Length, 2000)];
        NextAttemptAtUtc = NormalizeUtc(nextAttemptAtUtc);
    }

    public void MarkFailed(string error, DateTime completedAtUtc)
    {
        AttemptCount++;
        Status = TrendyolGoBranchPosPriceSyncStatus.Failed;
        LastError = string.IsNullOrWhiteSpace(error)
            ? "Branch POS price synchronization failed."
            : error[..Math.Min(error.Length, 2000)];
        CompletedAtUtc = NormalizeUtc(completedAtUtc);
        NextAttemptAtUtc = CompletedAtUtc.Value;
    }

    public void Retry(DateTime retryAtUtc)
    {
        if (Status != TrendyolGoBranchPosPriceSyncStatus.Failed)
        {
            throw new InvalidOperationException("Yalnizca durdurulmus kasa aktarim gorevleri yeniden denenebilir.");
        }

        Status = TrendyolGoBranchPosPriceSyncStatus.Pending;
        AttemptCount = 0;
        NextAttemptAtUtc = NormalizeUtc(retryAtUtc);
        LastError = null;
        CompletedAtUtc = null;
    }

    public void PostponeUntil(DateTime retryAtUtc)
    {
        if (Status is not (TrendyolGoBranchPosPriceSyncStatus.Pending or TrendyolGoBranchPosPriceSyncStatus.Failed)) return;
        var normalized = NormalizeUtc(retryAtUtc);
        if (normalized > NextAttemptAtUtc) NextAttemptAtUtc = normalized;
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}

public enum TrendyolGoBranchPosPriceSyncStatus
{
    Pending = 1,
    Processing = 2,
    Succeeded = 3,
    Failed = 4,
    Superseded = 5
}
