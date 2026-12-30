using System.Text.Json;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.ApiAyarlari;

public sealed class TrendyolGoOperationalSettingsTests
{
    [Fact]
    public void Catalog_OnlyExposesOperationalValues_AndIncludesBranchHostEditor()
    {
        var baseline = Baseline();
        var definition = ApiRuntimeSettingsCatalog.Create(baseline).Require("TrendyolGo");
        var json = JsonSerializer.Serialize(definition.ReadEffectiveValue(baseline), ApiRuntimeSettingsCatalog.JsonOptions);
        Assert.DoesNotContain("server-secret", json);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", definition.DefaultJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(definition.Fields, field => field.Path == "branchPosPriceSync.warehouseHosts" && field.Type == "string-map");
        Assert.Contains(definition.Fields, field => field.Path == "managementStorageEnabled");
        Assert.Contains(definition.Fields, field => field.Path == "queueMaintenance.historyRetentionDays");
        Assert.True(definition.IsCritical);
    }

    [Theory]
    [InlineData("""{"apiKey":"not-allowed"}""")]
    [InlineData("""{"branchPosPriceSync":{"password":"not-allowed"}}""")]
    [InlineData("""{"branchPosPriceSync":{"writeBatchSize":0}}""")]
    [InlineData("""{"branchPosPriceSync":{"writeBatchSize":251}}""")]
    [InlineData("""{"branchPosPriceSync":{"parallelism":0}}""")]
    [InlineData("""{"branchPosPriceSync":{"parallelism":5}}""")]
    [InlineData("""{"branchPosPriceSync":{"warehouseHosts":{"103":"192.168.3.2;Password=test"}}}""")]
    [InlineData("""{"branchPosPriceSync":{"warehouseHosts":{"0103":"192.168.3.2"}}}""")]
    [InlineData("""{"branchPosPriceSync":{"warehouseHosts":null}}""")]
    [InlineData("""{"previewFetchPageSize":1000}""")]
    [InlineData("""{"bulkDispatchExcludedWarehouseNos":[0]}""")]
    public void Catalog_RejectsCredentialsOrInvalidOperatingLimits(string json) =>
        Assert.Throws<ArgumentException>(() => ApiRuntimeSettingsCatalog.Create(Baseline()).NormalizeAndValidate("TrendyolGo", json));

    [Fact]
    public void Override_HotReloadsAndResets_WithoutLosingCredentialsOrAppendingOldHosts()
    {
        var baseline = Baseline();
        var catalog = ApiRuntimeSettingsCatalog.Create(baseline);
        var provider = new DatabaseRuntimeConfigurationProvider("Server=.;Database=Unused;Connect Timeout=1;", catalog);
        var configuration = new ConfigurationBuilder().AddConfiguration(baseline)
            .Add(new ExistingProviderSource(provider)).Build();
        var services = new ServiceCollection();
        services.Configure<TrendyolGoOptions>(configuration.GetSection("TrendyolGo"));
        services.PostConfigure<TrendyolGoOptions>(value => TrendyolGoOperationalOptions.ApplyOverride(configuration, value));
        using var container = services.BuildServiceProvider();
        var monitor = container.GetRequiredService<IOptionsMonitor<TrendyolGoOptions>>();
        Assert.True(monitor.CurrentValue.ManagementStorageEnabled);
        Assert.Equal(100, monitor.CurrentValue.BranchPosPriceSync.WriteBatchSize);
        Assert.Equal(2, monitor.CurrentValue.BranchPosPriceSync.WarehouseHosts.Count);

        provider.ApplyOverridesForTesting(new Dictionary<string, string>
        {
            ["TrendyolGo"] = """
                {"enabled":true,"managementStorageEnabled":false,"queueMaintenance":{"enabled":false,"historyRetentionDays":7},"previewWarmupStoreIds":[],"bulkDispatchExcludedWarehouseNos":[],
                 "branchPosPriceSync":{"parallelism":1,"writeBatchSize":75,"warehouseHosts":{"116":"192.168.16.9"}}}
                """
        });
        var current = monitor.CurrentValue;
        Assert.True(current.Enabled);
        Assert.False(current.ManagementStorageEnabled);
        Assert.False(current.QueueMaintenance.Enabled);
        Assert.Equal(7, current.QueueMaintenance.HistoryRetentionDays);
        Assert.Equal(1, current.BranchPosPriceSync.Parallelism);
        Assert.Equal(75, current.BranchPosPriceSync.WriteBatchSize);
        Assert.Equal("192.168.16.9", Assert.Single(current.BranchPosPriceSync.WarehouseHosts).Value);
        Assert.Empty(current.PreviewWarmupStoreIds);
        Assert.Empty(current.BulkDispatchExcludedWarehouseNos);
        Assert.Equal("server-secret", current.ApiKey);
        Assert.Equal("server-secret", current.BranchPosPriceSync.Password);
        Assert.True(current.BranchPosPriceSync.Enabled);
        Assert.Single(current.Stores);
        Assert.Equal(17, current.Catalog.BrandMappings["LocalBrand"]);

        provider.ApplyOverridesForTesting(new Dictionary<string, string>
        {
            ["TrendyolGo"] = """{"branchPosPriceSync":{"warehouseHosts":{}}}"""
        });
        Assert.Empty(monitor.CurrentValue.BranchPosPriceSync.WarehouseHosts);
        Assert.Equal("server-secret", monitor.CurrentValue.BranchPosPriceSync.Password);
        provider.ApplyOverridesForTesting(new Dictionary<string, string>());
        Assert.False(monitor.CurrentValue.Enabled);
        Assert.True(monitor.CurrentValue.ManagementStorageEnabled);
        Assert.True(monitor.CurrentValue.QueueMaintenance.Enabled);
        Assert.Equal(2, monitor.CurrentValue.BranchPosPriceSync.WarehouseHosts.Count);
        Assert.Equal([402529, 426716], monitor.CurrentValue.PreviewWarmupStoreIds);
        Assert.Equal([50, 51], monitor.CurrentValue.BulkDispatchExcludedWarehouseNos);
    }

    private static IConfigurationRoot Baseline() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["TrendyolGo:Enabled"] = "false",
        ["TrendyolGo:ApiKey"] = "server-secret",
        ["TrendyolGo:BranchPosPriceSync:Enabled"] = "true",
        ["TrendyolGo:BranchPosPriceSync:Password"] = "server-secret",
        ["TrendyolGo:BranchPosPriceSync:WarehouseHosts:103"] = "192.168.3.2",
        ["TrendyolGo:BranchPosPriceSync:WarehouseHosts:116"] = "192.168.16.2",
        ["TrendyolGo:PreviewWarmupStoreIds:0"] = "402529",
        ["TrendyolGo:PreviewWarmupStoreIds:1"] = "426716",
        ["TrendyolGo:BulkDispatchExcludedWarehouseNos:0"] = "50",
        ["TrendyolGo:BulkDispatchExcludedWarehouseNos:1"] = "51",
        ["TrendyolGo:Stores:0:StoreId"] = "402529",
        ["TrendyolGo:Stores:0:WarehouseNo"] = "103",
        ["TrendyolGo:Catalog:BrandMappings:LocalBrand"] = "17"
    }).Build();

    private sealed class ExistingProviderSource(IConfigurationProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }
}
