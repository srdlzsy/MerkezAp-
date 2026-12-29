using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenFirmaSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.ApiAyarlari;

public sealed class ApiRuntimeSettingsServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MovementExtras_CatalogExposesSwitchAndValidatesThreshold()
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher());
        const string section = "MikroWriteBatching";
        var initial = Assert.Single(await service.ListAsync(default), item => item.SectionName == section);
        Assert.Contains(initial.Fields, field => field.Path == "movementExtraBulkEnabled");
        Assert.Contains(initial.Fields, field => field.Path == "movementExtraBulkThreshold");
        Assert.False(initial.EffectiveValue.GetProperty("movementExtraBulkEnabled").GetBoolean());
        Assert.Equal(30, initial.EffectiveValue.GetProperty("movementExtraBulkThreshold").GetInt32());

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(section,
            new ApiRuntimeSettingUpdateRequest(Json("""{"movementExtraBulkThreshold":0}"""),
                null, "Geçersiz ek satır sınırı"), "admin", default));
        Assert.Empty(await db.ApiRuntimeSettings.ToArrayAsync());

        var updated = await service.UpdateAsync(section,
            new ApiRuntimeSettingUpdateRequest(
                Json("""{"movementExtraBulkEnabled":true,"movementExtraBulkThreshold":50}"""),
                null, "Ek satırlarda toplu yazımı aç"), "admin", default);
        Assert.True(updated.EffectiveValue.GetProperty("movementExtraBulkEnabled").GetBoolean());
        Assert.Equal(50, updated.EffectiveValue.GetProperty("movementExtraBulkThreshold").GetInt32());
    }

    [Fact]
    public async Task UnwrittenExpiry_DefaultsTo24Hours_AndCanBeDisabledOrExtended()
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher());
        var initial = Assert.Single(await service.ListAsync(CancellationToken.None),
            section => section.SectionName == "DatabaseMonitoring");
        Assert.True(initial.EffectiveValue.GetProperty("safeWriteUnwrittenExpiryEnabled").GetBoolean());
        Assert.Equal(24, initial.EffectiveValue.GetProperty("safeWriteUnwrittenExpiryHours").GetInt32());
        Assert.Contains(initial.Fields, field => field.Path == "safeWriteUnwrittenExpiryEnabled");
        Assert.Contains(initial.Fields, field => field.Path == "safeWriteUnwrittenExpiryHours");

        var updated = await service.UpdateAsync("DatabaseMonitoring",
            new ApiRuntimeSettingUpdateRequest(
                Json("""{"safeWriteUnwrittenExpiryEnabled":false,"safeWriteUnwrittenExpiryHours":48}"""),
                null, "Yazilmamis istek kapatma testi."), "admin", CancellationToken.None);
        Assert.False(updated.EffectiveValue.GetProperty("safeWriteUnwrittenExpiryEnabled").GetBoolean());
        Assert.Equal(48, updated.EffectiveValue.GetProperty("safeWriteUnwrittenExpiryHours").GetInt32());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(721)]
    public async Task UnwrittenExpiry_RejectsInvalidWaitingHours(int hours)
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher());
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync("DatabaseMonitoring",
            new ApiRuntimeSettingUpdateRequest(
                Json($$"""{"safeWriteUnwrittenExpiryHours":{{hours}}}"""),
                null, "Gecersiz bekleme suresi."), "admin", CancellationToken.None));
        Assert.Empty(await db.ApiRuntimeSettings.ToArrayAsync());
    }

    [Fact]
    public async Task List_UsesConfiguration_WhenDatabaseOverrideDoesNotExist()
    {
        await using var db = CreateDbContext();
        var configuration = CreateConfiguration();
        var service = CreateService(db, configuration, new FakeRefresher());

        var result = await service.ListAsync(CancellationToken.None);

        var greenGrocer = Assert.Single(result, item => item.SectionName == "GreenGrocerProductCases");
        Assert.Equal("Configuration", greenGrocer.Source);
        Assert.Null(greenGrocer.Version);
        Assert.Equal("Disabled", greenGrocer.EffectiveValue.GetProperty("workflowMode").GetString());
        var workflowMode = Assert.Single(greenGrocer.Fields, item => item.Path == "workflowMode");
        Assert.False(string.IsNullOrWhiteSpace(workflowMode.Description));
        var eDespatch = Assert.Single(result, item => item.SectionName == "EDespatchRuntime");
        Assert.Equal("Durable", eDespatch.EffectiveValue.GetProperty("submissionMode").GetString());
        var submissionMode = Assert.Single(eDespatch.Fields, item => item.Path == "submissionMode");
        Assert.Contains(submissionMode.Options!, item => item.Value == "Direct");
        Assert.DoesNotContain(result, item => item.SectionName.Contains("Connection", StringComparison.OrdinalIgnoreCase));
        var hks = Assert.Single(result, item => item.SectionName == "Hks");
        Assert.True(hks.EffectiveValue.GetProperty("enabled").GetBoolean());
        Assert.False(hks.EffectiveValue.GetProperty("enableNotifications").GetBoolean());
        Assert.DoesNotContain("Password", hks.EffectiveValue.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Update_PersistsValidatedOverrideAndAudit_ThenRefreshesProvider()
    {
        await using var db = CreateDbContext();
        var configuration = CreateConfiguration();
        var refresher = new FakeRefresher();
        var service = CreateService(db, configuration, refresher);

        var result = await service.UpdateAsync(
            "GreenGrocerProductCases",
            new ApiRuntimeSettingUpdateRequest(
                Json("""
                    {
                      "enabled": true,
                      "workflowMode": "CaseRequestReference",
                      "orderLinkingEnabled": false,
                      "requireOrderUserManualApproval": false,
                      "authDbProfileStorageEnabled": false,
                      "authDbTrackingEnabled": false,
                      "sourceWarehouseNo": 56,
                      "defaultOverDeliveryTolerancePercent": 20,
                      "severeOverDeliveryMultiplier": 1.5
                    }
                    """),
                null,
                "Manav kasa referans akisi acildi."),
            "admin",
            CancellationToken.None);

        Assert.Equal("Database", result.Source);
        Assert.Equal(1, result.Version);
        Assert.Equal(1, refresher.RefreshCount);
        Assert.Single(await db.ApiRuntimeSettings.ToArrayAsync());
        var audit = Assert.Single(await db.ApiRuntimeSettingAudits.ToArrayAsync());
        Assert.Equal("Updated", audit.Action);
        Assert.Equal("admin", audit.ChangedBy);
    }

    [Fact]
    public async Task Update_RejectsUnknownFieldsAndInvalidCriticalCombination()
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher());

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(
            "GreenGrocerProductCases",
            new ApiRuntimeSettingUpdateRequest(
                Json("""{"enabled":true,"unknownSecret":"x"}"""),
                null,
                "Bilinmeyen alan testi."),
            "admin",
            CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(
            "GreenGrocerProductCases",
            new ApiRuntimeSettingUpdateRequest(
                Json("""
                    {
                      "enabled": true,
                      "workflowMode": "CaseRequestReference",
                      "orderLinkingEnabled": true,
                      "requireOrderUserManualApproval": false,
                      "authDbProfileStorageEnabled": false,
                      "authDbTrackingEnabled": false,
                      "sourceWarehouseNo": 56,
                      "defaultOverDeliveryTolerancePercent": 20,
                      "severeOverDeliveryMultiplier": 1.5
                    }
                    """),
                null,
                "Baglanti modu testi."),
            "admin",
            CancellationToken.None));
    }

    [Fact]
    public async Task Update_ReportsPendingApplication_WhenSavedOverrideCannotBeReloaded()
    {
        await using var db = CreateDbContext();
        var refresher = new FakeRefresher { LastRefreshError = "Simulated database outage", RefreshResult = false };
        var service = CreateService(db, CreateConfiguration(), refresher);
        var error = await Assert.ThrowsAsync<OperationConflictException>(() => service.UpdateAsync(
            "DocumentFlowTracking", new ApiRuntimeSettingUpdateRequest(Json("""{"enabled":false}"""), null, "Test ayar degisikligi."),
            "admin", CancellationToken.None));

        Assert.Equal("API_RUNTIME_SETTING_REFRESH_PENDING", error.ErrorCode);
        Assert.Contains("veritabanina kaydedildi", error.Message);
        Assert.Single(await db.ApiRuntimeSettings.ToArrayAsync());
        Assert.Single(await db.ApiRuntimeSettingAudits.ToArrayAsync());
    }

    [Fact]
    public async Task Update_AcceptsUnchangedRefresh_WhenProviderHasNoError()
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher { RefreshResult = false });
        var response = await service.UpdateAsync("DocumentFlowTracking",
            new ApiRuntimeSettingUpdateRequest(Json("""{"enabled":true}"""), null, "Ayni etkin ayar testi."), "admin", CancellationToken.None);
        Assert.Equal(1, response.Version);
    }

    [Fact]
    public async Task Update_RequiresCurrentVersionForExistingOverride()
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher());
        var initial = await service.UpdateAsync(
            "DocumentFlowTracking",
            new ApiRuntimeSettingUpdateRequest(Json("""{"enabled":true}"""), null, "Ilk ayar kaydi."),
            "admin",
            CancellationToken.None);

        var exception = await Assert.ThrowsAsync<OperationConflictException>(() => service.UpdateAsync(
            "DocumentFlowTracking",
            new ApiRuntimeSettingUpdateRequest(Json("""{"enabled":false}"""), initial.Version - 1, "Eski ekran testi."),
            "admin",
            CancellationToken.None));

        Assert.Equal("API_RUNTIME_SETTING_CHANGED", exception.ErrorCode);
    }

    [Fact]
    public async Task Update_EDespatchRuntime_AcceptsDirectAndRejectsUnknownMode()
    {
        await using var db = CreateDbContext();
        var service = CreateService(db, CreateConfiguration(), new FakeRefresher());

        var updated = await service.UpdateAsync(
            "EDespatchRuntime",
            new ApiRuntimeSettingUpdateRequest(
                Json("""{"submissionMode":"Direct"}"""),
                null,
                "Auth DB bakimi icin dogrudan moda gecildi."),
            "admin",
            CancellationToken.None);

        Assert.Equal("Direct", updated.EffectiveValue.GetProperty("submissionMode").GetString());
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(
            "EDespatchRuntime",
            new ApiRuntimeSettingUpdateRequest(
                Json("""{"submissionMode":"Unknown"}"""),
                updated.Version,
                "Gecersiz mod testi."),
            "admin",
            CancellationToken.None));
    }

    [Fact]
    public async Task Reset_RemovesOnlyOverride_AndKeepsAuditHistory()
    {
        await using var db = CreateDbContext();
        var refresher = new FakeRefresher();
        var service = CreateService(db, CreateConfiguration(), refresher);
        var updated = await service.UpdateAsync(
            "DocumentFlowTracking",
            new ApiRuntimeSettingUpdateRequest(Json("""{"enabled":false}"""), null, "Takip gecici kapatildi."),
            "admin",
            CancellationToken.None);

        var reset = await service.ResetAsync(
            "DocumentFlowTracking",
            new ApiRuntimeSettingResetRequest(updated.Version, "Dosya ayarina geri donuldu."),
            "admin",
            CancellationToken.None);

        Assert.Equal("Configuration", reset.Source);
        Assert.Empty(await db.ApiRuntimeSettings.ToArrayAsync());
        var audits = await db.ApiRuntimeSettingAudits.OrderBy(item => item.ChangedAtUtc).ToArrayAsync();
        Assert.Equal(2, audits.Length);
        Assert.Equal("Reset", audits[1].Action);
        Assert.Equal(2, refresher.RefreshCount);
    }

    [Fact]
    public void DatabaseOverride_ReplacesArrayValuesWithoutAppendingBaselineOrDefaultElements()
    {
        var baseline = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SuggestedWarehouseOrders:OpenIncomingOrderDeduction:Enabled"] = "true",
                ["SuggestedWarehouseOrders:OpenIncomingOrderDeduction:TrustedSourceWarehouseNos:0"] = "50",
                ["SuggestedWarehouseOrders:OpenIncomingOrderDeduction:TrustedSourceWarehouseNos:1"] = "53",
                ["SuggestedCompanyOrders:OpenIssuedOrderDeduction:Enabled"] = "true",
                ["SuggestedCompanyOrders:OpenIssuedOrderDeduction:TrustedSupplierCodes:0"] = "C01",
                ["SuggestedCompanyOrders:OpenIssuedOrderDeduction:TrustedSupplierCodes:1"] = "C02"
            })
            .Build();
        var catalog = ApiRuntimeSettingsCatalog.Create(baseline);
        var dbProvider = new DatabaseRuntimeConfigurationProvider("Server=.;Database=Unused;", catalog);
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(baseline)
            .Add(new ExistingProviderConfigurationSource(dbProvider))
            .Build();

        var services = new ServiceCollection();
        services.AddOptions();
        services.AddSingleton<IOptionsChangeTokenSource<SuggestedWarehouseOrderOptions>>(
            new ConfigurationChangeTokenSource<SuggestedWarehouseOrderOptions>(
                Options.DefaultName,
                configuration.GetSection(SuggestedWarehouseOrderOptions.SectionName)));
        services.AddSingleton<IConfigureOptions<SuggestedWarehouseOrderOptions>>(
            new ApiRuntimeSectionConfigureOptions<SuggestedWarehouseOrderOptions>(
                configuration,
                SuggestedWarehouseOrderOptions.SectionName));
        using var serviceProvider = services.BuildServiceProvider();
        var monitor = serviceProvider.GetRequiredService<IOptionsMonitor<SuggestedWarehouseOrderOptions>>();

        // 1. Baseline only (no DB override): exact baseline array, no duplicate 50
        Assert.Equal([50, 53], monitor.CurrentValue.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos);

        // 2. Shorter DB override [1]: replaces [50, 53] completely
        dbProvider.ApplyOverridesForTesting(new Dictionary<string, string>
        {
            [SuggestedWarehouseOrderOptions.SectionName] =
                """{"openIncomingOrderDeduction":{"enabled":true,"trustedSourceWarehouseNos":[1]}}"""
        });
        Assert.Equal([1], monitor.CurrentValue.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos);
        var effectiveShort = ApiRuntimeConfigurationBinder.Read<SuggestedWarehouseOrderOptions>(
            configuration,
            SuggestedWarehouseOrderOptions.SectionName);
        Assert.Equal([1], effectiveShort.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos);

        // 3. Empty DB override []: clears array completely without leaking appsettings values
        dbProvider.ApplyOverridesForTesting(new Dictionary<string, string>
        {
            [SuggestedWarehouseOrderOptions.SectionName] =
                """{"openIncomingOrderDeduction":{"enabled":true,"trustedSourceWarehouseNos":[]}}""",
            [SuggestedCompanyOrderOptions.SectionName] =
                """{"openIssuedOrderDeduction":{"enabled":true,"trustedSupplierCodes":[]}}"""
        });
        Assert.Empty(monitor.CurrentValue.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos);
        var effectiveEmptyWarehouse = ApiRuntimeConfigurationBinder.Read<SuggestedWarehouseOrderOptions>(
            configuration,
            SuggestedWarehouseOrderOptions.SectionName);
        Assert.Empty(effectiveEmptyWarehouse.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos);
        var effectiveEmptyCompany = ApiRuntimeConfigurationBinder.Read<SuggestedCompanyOrderOptions>(
            configuration,
            SuggestedCompanyOrderOptions.SectionName);
        Assert.Empty(effectiveEmptyCompany.OpenIssuedOrderDeduction.TrustedSupplierCodes);

        // 4. Reset (no DB override): falls back cleanly to baseline [50, 53]
        dbProvider.ApplyOverridesForTesting(new Dictionary<string, string>());
        Assert.Equal([50, 53], monitor.CurrentValue.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos);
    }

    private sealed class ExistingProviderConfigurationSource(IConfigurationProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private static ApiRuntimeSettingsService CreateService(
        AuthDbContext db,
        IConfiguration configuration,
        FakeRefresher refresher) =>
        new(db, ApiRuntimeSettingsCatalog.Create(configuration), configuration, refresher, new FixedClock());

    private static AuthDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase($"api-runtime-settings-{Guid.NewGuid():N}")
            .Options);

    private static IConfiguration CreateConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GreenGrocerProductCases:Enabled"] = "false",
                ["GreenGrocerProductCases:WorkflowMode"] = "Disabled",
                ["DocumentFlowTracking:Enabled"] = "true",
                ["EDespatchRuntime:SubmissionMode"] = "Durable"
            })
            .Build();

    private static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private sealed class FakeRefresher : IApiRuntimeConfigurationRefresher
    {
        public int RefreshCount { get; private set; }
        public DateTime? LastSuccessfulRefreshUtc => Now;
        public string? LastRefreshError { get; init; }
        public bool RefreshResult { get; init; } = true;

        public Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
        {
            RefreshCount++;
            return Task.FromResult(RefreshResult);
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Now;
    }
}
