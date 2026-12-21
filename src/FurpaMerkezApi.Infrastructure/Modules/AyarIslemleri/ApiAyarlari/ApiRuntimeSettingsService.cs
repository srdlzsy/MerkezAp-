using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public sealed class ApiRuntimeSettingsService(
    AuthDbContext authDbContext,
    ApiRuntimeSettingsCatalog catalog,
    IConfiguration configuration,
    IApiRuntimeConfigurationRefresher refresher,
    IClock clock) : IApiRuntimeSettingsService
{
    public async Task<IReadOnlyCollection<ApiRuntimeSettingSectionDto>> ListAsync(
        CancellationToken cancellationToken)
    {
        var entities = await authDbContext.ApiRuntimeSettings
            .AsNoTracking()
            .ToDictionaryAsync(item => item.SectionName, StringComparer.OrdinalIgnoreCase, cancellationToken);

        return catalog.Definitions
            .OrderBy(item => item.Category)
            .ThenBy(item => item.DisplayName)
            .Select(item => ToDto(item, entities.GetValueOrDefault(item.SectionName)))
            .ToArray();
    }

    public async Task<ApiRuntimeSettingSectionDto> GetAsync(
        string sectionName,
        CancellationToken cancellationToken)
    {
        var definition = catalog.Require(sectionName);
        var entity = await authDbContext.ApiRuntimeSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.SectionName == definition.SectionName, cancellationToken);
        return ToDto(definition, entity);
    }

    public async Task<ApiRuntimeSettingSectionDto> UpdateAsync(
        string sectionName,
        ApiRuntimeSettingUpdateRequest request,
        string actor,
        CancellationToken cancellationToken)
    {
        ValidateReason(request.ChangeReason);
        if (request.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Ayar degeri bir JSON nesnesi olmalidir.", nameof(request.Value));
        }
        var definition = catalog.Require(sectionName);
        var normalizedJson = definition.NormalizeAndValidate(request.Value.GetRawText());
        var entity = await authDbContext.ApiRuntimeSettings
            .SingleOrDefaultAsync(item => item.SectionName == definition.SectionName, cancellationToken);
        var previousJson = entity?.ValueJson;
        var previousVersion = entity?.Version;

        if (entity is null)
        {
            if (request.ExpectedVersion.HasValue)
            {
                throw VersionConflict(request.ExpectedVersion, null);
            }

            entity = new ApiRuntimeSetting(
                definition.SectionName,
                normalizedJson,
                actor,
                request.ChangeReason,
                clock.UtcNow);
            authDbContext.ApiRuntimeSettings.Add(entity);
        }
        else
        {
            if (!request.ExpectedVersion.HasValue || request.ExpectedVersion.Value != entity.Version)
            {
                throw VersionConflict(request.ExpectedVersion, entity.Version);
            }

            entity.Update(normalizedJson, actor, request.ChangeReason, clock.UtcNow, request.ExpectedVersion);
        }

        authDbContext.ApiRuntimeSettingAudits.Add(new ApiRuntimeSettingAudit(
            definition.SectionName,
            "Updated",
            previousJson,
            normalizedJson,
            previousVersion,
            entity.Version,
            actor,
            request.ChangeReason,
            clock.UtcNow));

        await SaveChangesAsync(request.ExpectedVersion, cancellationToken);
        await RefreshConfigurationAsync(cancellationToken);
        return ToDto(definition, entity, normalizedJson);
    }

    public async Task<ApiRuntimeSettingSectionDto> ResetAsync(
        string sectionName,
        ApiRuntimeSettingResetRequest request,
        string actor,
        CancellationToken cancellationToken)
    {
        ValidateReason(request.ChangeReason);
        var definition = catalog.Require(sectionName);
        var entity = await authDbContext.ApiRuntimeSettings
            .SingleOrDefaultAsync(item => item.SectionName == definition.SectionName, cancellationToken);

        if (entity is null)
        {
            await RefreshConfigurationAsync(cancellationToken);
            return ToDto(definition, null);
        }

        if (!request.ExpectedVersion.HasValue || request.ExpectedVersion.Value != entity.Version)
        {
            throw VersionConflict(request.ExpectedVersion, entity.Version);
        }

        authDbContext.ApiRuntimeSettingAudits.Add(new ApiRuntimeSettingAudit(
            definition.SectionName,
            "Reset",
            entity.ValueJson,
            null,
            entity.Version,
            null,
            actor,
            request.ChangeReason,
            clock.UtcNow));
        authDbContext.ApiRuntimeSettings.Remove(entity);
        await SaveChangesAsync(request.ExpectedVersion, cancellationToken);
        await RefreshConfigurationAsync(cancellationToken);
        return ToDto(definition, null);
    }

    public async Task<IReadOnlyCollection<ApiRuntimeSettingAuditDto>> GetHistoryAsync(
        string sectionName,
        int take,
        CancellationToken cancellationToken)
    {
        var definition = catalog.Require(sectionName);
        var entities = await authDbContext.ApiRuntimeSettingAudits
            .AsNoTracking()
            .Where(item => item.SectionName == definition.SectionName)
            .OrderByDescending(item => item.ChangedAtUtc)
            .Take(Math.Clamp(take, 1, 200))
            .ToArrayAsync(cancellationToken);

        return entities.Select(item => new ApiRuntimeSettingAuditDto(
            item.Id,
            item.SectionName,
            item.Action,
            ParseNullable(item.PreviousValueJson),
            ParseNullable(item.NewValueJson),
            item.PreviousVersion,
            item.NewVersion,
            item.ChangedBy,
            item.ChangedAtUtc,
            item.ChangeReason)).ToArray();
    }

    private ApiRuntimeSettingSectionDto ToDto(
        ApiRuntimeSettingDefinition definition,
        ApiRuntimeSetting? entity,
        string? effectiveOverrideJson = null)
    {
        var effectiveValue = definition.ReadEffectiveValue(configuration);
        var effectiveJson = effectiveOverrideJson ?? JsonSerializer.Serialize(
            effectiveValue,
            effectiveValue.GetType(),
            ApiRuntimeSettingsCatalog.JsonOptions);

        return new ApiRuntimeSettingSectionDto(
            definition.SectionName,
            definition.DisplayName,
            definition.Description,
            definition.Category,
            definition.RiskLevel,
            definition.IsCritical,
            entity is null ? "Configuration" : "Database",
            entity?.Version,
            Parse(effectiveJson),
            Parse(definition.DefaultJson),
            definition.Fields,
            entity?.UpdatedBy,
            entity?.UpdatedAtUtc,
            entity?.ChangeReason);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement? ParseNullable(string? json) => string.IsNullOrWhiteSpace(json) ? null : Parse(json);

    private static void ValidateReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5 || reason.Trim().Length > 500)
        {
            throw new ArgumentException("Degisiklik nedeni 5-500 karakter arasinda olmalidir.", nameof(reason));
        }
    }

    private static OperationConflictException VersionConflict(int? expected, int? current) =>
        new(
            "API_RUNTIME_SETTING_CHANGED",
            $"Ayar baska bir kullanici tarafindan guncellendi. Beklenen surum={expected?.ToString() ?? "-"}, mevcut surum={current?.ToString() ?? "-"}. Ekrani yenileyip tekrar deneyin.",
            retryable: false);

    private async Task SaveChangesAsync(int? expectedVersion, CancellationToken cancellationToken)
    {
        try
        {
            await authDbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw VersionConflict(expectedVersion, null);
        }
    }

    private async Task RefreshConfigurationAsync(CancellationToken cancellationToken)
    {
        await refresher.RefreshAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(refresher.LastRefreshError))
        {
            throw new OperationConflictException(
                "API_RUNTIME_SETTING_REFRESH_PENDING",
                "Ayar veritabanina kaydedildi ancak calisan API'ye henuz uygulanamadi. " +
                "Ayni degisikligi tekrar kaydetmeyin; otomatik yenilemeden sonra ekrani yenileyip etkin degeri kontrol edin.",
                retryable: false);
        }
    }
}
