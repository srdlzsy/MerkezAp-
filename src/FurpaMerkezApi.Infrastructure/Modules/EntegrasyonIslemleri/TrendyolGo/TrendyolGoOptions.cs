namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoOptions
{
    public const string SectionName = "TrendyolGo";

    public bool Enabled { get; init; }

    public const string DurableQueue = "DurableQueue";
    public const string Direct = "Direct";
    public string ExecutionMode { get; set; } = DurableQueue;
    internal bool IsDirect => ExecutionMode == Direct;

    private bool managementStorageEnabled = true;
    public bool ManagementStorageEnabled
    {
        get => !IsDirect && managementStorageEnabled;
        init => managementStorageEnabled = value;
    }

    public TrendyolGoQueueMaintenanceOptions QueueMaintenance { get; init; } = new();

    public string Environment { get; init; } = "Production";

    public string BaseUrl { get; init; } = "https://api.tgoapis.com";

    public long SupplierId { get; init; }

    public string IntegrationReferenceCode { get; init; } = string.Empty;

    public string ApiKey { get; init; } = string.Empty;

    public string ApiSecret { get; init; } = string.Empty;

    public string AuthorizationToken { get; init; } = string.Empty;

    public string AgentName { get; init; } = "FurpaMerkezApi";

    public string ExecutorUser { get; init; } = string.Empty;

    public int TimeoutSeconds { get; init; } = 30;

    // Trendyol Go prices are maintained separately from the standard retail price list.
    public int PriceListNo { get; init; } = 3;

    public int PaymentPlanNo { get; init; }

    // Stock threshold: quantities at or below this value are sent as zero; higher quantities are sent in full.
    public int StockReserveQuantity { get; init; } = 2;

    // When true, reads warehouse stock from STOK_HAREKETLERI_OZET (fast set-based join) instead of scalar fn_DepodakiMiktar.
    public bool UseStockSummaryTable { get; init; } = true;

    // Issue verification reuses only post-failure catalogs for up to 120 seconds. Zero disables reuse.
    public int PreviewCacheSeconds { get; init; } = 120;

    // Ready snapshots stay visible while a newer catalog is prepared in the background.
    public int PreviewRefreshIntervalSeconds { get; init; } = 21600;

    // Only frequently used stores should be warmed at startup to avoid unnecessary TGO traffic.
    public long[] PreviewWarmupStoreIds { get; set; } = [];

    // Limits all-catalog preview fan-out so a store scan does not overload Trendyol Go.
    public int PreviewPageParallelism { get; init; } = 3;

    // Internal TGO read-page size. This is not exposed to the UI.
    public int PreviewFetchPageSize { get; init; } = 100;

    // Batch result reads are parallelized in isolated scopes. This does not change TGO's 1000-item write chunks.
    public int BatchFollowUpParallelism { get; init; } = 4;

    public int BatchFollowUpCycleSize { get; init; } = 100;

    public int BatchFollowUpWorkerIntervalSeconds { get; init; } = 2;

    public TrendyolGoBranchPosPriceSyncOptions BranchPosPriceSync { get; init; } = new();

    public bool BulkDispatchOnlineBranchesOnly { get; init; } = true;
    public int[] BulkDispatchExcludedWarehouseNos { get; set; } = [50];

    public TrendyolGoCatalogOptions Catalog { get; init; } = new();

    public TrendyolGoStoreMappingOptions[] Stores { get; init; } = [];
}

public sealed class TrendyolGoQueueMaintenanceOptions
{
    public bool Enabled { get; set; } = true;
    public int HistoryRetentionDays { get; set; } = 7;
    public int FailureRetentionDays { get; set; } = 7;
    public int FailureDetailHours { get; set; } = 24;
    public int TimeBudgetSeconds { get; set; } = 20;
    public int BatchSize { get; set; } = 100;
    public int IntervalMinutes { get; set; } = 10;
}

public sealed class TrendyolGoCatalogOptions
{
    public long DefaultBrandId { get; init; }
    public long DefaultCategoryId { get; init; }

    // Explicit mappings override mappings inferred from products already accepted by TGO.
    public Dictionary<string, long> BrandMappings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, long> CategoryMappings { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TrendyolGoBranchPosPriceSyncOptions
{
    public bool Enabled { get; init; }
    public int Parallelism { get; init; } = 2;
    public int WriteBatchSize { get; init; } = 100;
    public bool BranchFailureCooldownEnabled { get; init; } = true;
    public int BranchFailureCooldownSeconds { get; init; } = 300;
    public string Host { get; init; } = string.Empty;
    public Dictionary<string, string> WarehouseHosts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string Database { get; init; } = "market";
    public string Username { get; init; } = "market";
    public string Password { get; init; } = string.Empty;
    public int Port { get; init; } = 5432;
    public int ConnectionTimeoutSeconds { get; init; } = 10;
    public int CommandTimeoutSeconds { get; init; } = 30;
    public int WorkerIntervalSeconds { get; init; } = 30;
    public int RetryDelaySeconds { get; init; } = 300;
    public int MaxAttempts { get; init; } = 5;
}

public sealed class TrendyolGoStoreMappingOptions
{
    public long StoreId { get; init; }

    public int WarehouseNo { get; init; }

    public string StoreName { get; init; } = string.Empty;

    // Optional store override. Null uses TrendyolGo.StockReserveQuantity.
    public int? StockReserveQuantity { get; init; }
}
