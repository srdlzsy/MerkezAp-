using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;
using Microsoft.Extensions.Configuration;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

// This allowlist deliberately excludes credentials, supplier identity and store overrides.
public sealed class TrendyolGoOperationalOptions
{
    public bool Enabled { get; set; }
    public string ExecutionMode { get; set; } = TrendyolGoOptions.DurableQueue;
    public bool ManagementStorageEnabled { get; set; } = true;
    public TrendyolGoQueueMaintenanceOptions QueueMaintenance { get; set; } = new();
    public int TimeoutSeconds { get; set; } = 30;
    public int PreviewRefreshIntervalSeconds { get; set; } = 21600;
    public long[] PreviewWarmupStoreIds { get; set; } = [];
    public int PreviewPageParallelism { get; set; } = 3;
    public int PreviewFetchPageSize { get; set; } = 100;
    public int BatchFollowUpParallelism { get; set; } = 4;
    public int BatchFollowUpCycleSize { get; set; } = 100;
    public int BatchFollowUpWorkerIntervalSeconds { get; set; } = 2;
    public bool BulkDispatchOnlineBranchesOnly { get; set; } = true;
    public int[] BulkDispatchExcludedWarehouseNos { get; set; } = [50];
    public TrendyolGoBranchPosOperationalOptions BranchPosPriceSync { get; set; } = new();
    public TrendyolGoCatalogDefaults Catalog { get; set; } = new();

    internal static TrendyolGoOperationalOptions Read(IConfiguration configuration)
    {
        var value = ApiRuntimeConfigurationBinder.Read<TrendyolGoOperationalOptions>(configuration, TrendyolGoOptions.SectionName);
        if (!HasDatabaseOverride(configuration))
            value.BulkDispatchExcludedWarehouseNos = configuration.GetSection("TrendyolGo:BulkDispatchExcludedWarehouseNos").Get<int[]>() ?? [50];
        return value;
    }

    private static bool HasDatabaseOverride(IConfiguration configuration) => configuration is IConfigurationRoot root && root.Providers
        .OfType<DatabaseRuntimeConfigurationProvider>()
        .Any(provider => provider.TryGetSectionOverrideJson(TrendyolGoOptions.SectionName, out _));

    internal static void ApplyOverride(IConfiguration configuration, TrendyolGoOptions target)
    {
        if (!HasDatabaseOverride(configuration))
        {
            target.BulkDispatchExcludedWarehouseNos = configuration.GetSection("TrendyolGo:BulkDispatchExcludedWarehouseNos").Get<int[]>() ?? [50];
            return;
        }

        // Configuration merges array/dictionary children. Replace these collections so
        // removing a host or shortening a list cannot leave old file entries active.
        target.PreviewWarmupStoreIds = [];
        target.BulkDispatchExcludedWarehouseNos = [];
        target.BranchPosPriceSync.WarehouseHosts.Clear();
        ApiRuntimeConfigurationBinder.Bind(configuration, TrendyolGoOptions.SectionName, target);
    }
}

public sealed class TrendyolGoBranchPosOperationalOptions
{
    // The existing Trendyol management screen remains the owner of Enabled.
    public int Parallelism { get; set; } = 2;
    public int WriteBatchSize { get; set; } = 100;
    public bool BranchFailureCooldownEnabled { get; set; } = true;
    public int BranchFailureCooldownSeconds { get; set; } = 300;
    public string Host { get; set; } = string.Empty;
    public Dictionary<string, string> WarehouseHosts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Database { get; set; } = "market";
    public string Username { get; set; } = "market";
    public int Port { get; set; } = 5432;
    public int ConnectionTimeoutSeconds { get; set; } = 10;
    public int CommandTimeoutSeconds { get; set; } = 30;
    public int WorkerIntervalSeconds { get; set; } = 30;
    public int RetryDelaySeconds { get; set; } = 300;
    public int MaxAttempts { get; set; } = 5;
}

public sealed class TrendyolGoCatalogDefaults
{
    public long DefaultBrandId { get; set; }
    public long DefaultCategoryId { get; set; }
}
