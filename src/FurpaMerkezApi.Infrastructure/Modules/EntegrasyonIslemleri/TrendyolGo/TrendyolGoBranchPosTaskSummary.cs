using FurpaMerkezApi.Domain.Entities;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBranchPosTaskSummary
{
    public Guid Id { get; set; }
    public long StoreId { get; set; }
    public int WarehouseNo { get; set; }
    public TrendyolGoBranchPosPriceSyncStatus Status { get; set; }
    public int AttemptCount { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public int ItemCount { get; set; }
    public int BlockedItemCount { get; set; }
    public string? PayloadJson { get; set; }

    // Summaries stay in SQL; polling never transfers product payloads to the API.
    internal const string Query = """
        SELECT t.Id, t.store_id AS StoreId, t.warehouse_no AS WarehouseNo,
            t.status AS Status, t.attempt_count AS AttemptCount, t.next_attempt_at_utc AS NextAttemptAtUtc,
            t.last_error AS LastError, t.created_at_utc AS CreatedAtUtc, t.completed_at_utc AS CompletedAtUtc,
            CASE WHEN LEFT(LTRIM(t.payload_json), 1) = NCHAR(123) AND ISJSON(t.payload_json) = 1
                THEN ISNULL(TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(t.payload_json) = 1 THEN t.payload_json ELSE NCHAR(123) + NCHAR(125) END, '$.ItemCount')), 0) ELSE counts.ItemCount END AS ItemCount,
            CASE WHEN LEFT(LTRIM(t.payload_json), 1) = NCHAR(123) AND ISJSON(t.payload_json) = 1
                THEN ISNULL(TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(t.payload_json) = 1 THEN t.payload_json ELSE NCHAR(123) + NCHAR(125) END, '$.BlockedItemCount')), 0) ELSE counts.BlockedItemCount END AS BlockedItemCount,
            CAST(NULL AS nvarchar(max)) AS PayloadJson
        FROM dbo.trendyol_go_branch_pos_price_sync_tasks AS t
        OUTER APPLY (
            SELECT COUNT(*) AS ItemCount,
                ISNULL(SUM(CASE WHEN TRY_CONVERT(int, JSON_VALUE(CASE WHEN ISJSON(j.value) = 1 THEN j.value ELSE NCHAR(123) + NCHAR(125) END, '$.SalesBlocked')) <> 0 THEN 1 ELSE 0 END), 0) AS BlockedItemCount
            FROM OPENJSON(CASE WHEN ISJSON(t.payload_json) = 1 AND LEFT(LTRIM(t.payload_json), 1) = N'[' THEN t.payload_json ELSE N'[]' END) AS j
        ) AS counts
        """;
}
