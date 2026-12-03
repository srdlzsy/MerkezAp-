using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.ApiAyarlari;

public sealed class ApiRuntimeSettingsServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc);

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
        public string? LastRefreshError => null;

        public Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
        {
            RefreshCount++;
            return Task.FromResult(true);
        }
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Now;
    }
}
