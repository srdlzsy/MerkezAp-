using System.Text.Json;

namespace FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;

public interface IApiRuntimeSettingsService
{
    Task<IReadOnlyCollection<ApiRuntimeSettingSectionDto>> ListAsync(CancellationToken cancellationToken);
    Task<ApiRuntimeSettingSectionDto> GetAsync(string sectionName, CancellationToken cancellationToken);
    Task<ApiRuntimeSettingSectionDto> UpdateAsync(
        string sectionName,
        ApiRuntimeSettingUpdateRequest request,
        string actor,
        CancellationToken cancellationToken);
    Task<ApiRuntimeSettingSectionDto> ResetAsync(
        string sectionName,
        ApiRuntimeSettingResetRequest request,
        string actor,
        CancellationToken cancellationToken);
    Task<IReadOnlyCollection<ApiRuntimeSettingAuditDto>> GetHistoryAsync(
        string sectionName,
        int take,
        CancellationToken cancellationToken);
}

public sealed record ApiRuntimeSettingSectionDto(
    string SectionName,
    string DisplayName,
    string Description,
    string Category,
    string RiskLevel,
    bool IsCritical,
    string Source,
    int? Version,
    JsonElement EffectiveValue,
    JsonElement DefaultValue,
    IReadOnlyCollection<ApiRuntimeSettingFieldDto> Fields,
    string? UpdatedBy,
    DateTime? UpdatedAtUtc,
    string? ChangeReason);

public sealed record ApiRuntimeSettingFieldDto(
    string Path,
    string Label,
    string Type,
    string? Description = null,
    double? Minimum = null,
    double? Maximum = null,
    IReadOnlyCollection<ApiRuntimeSettingOptionDto>? Options = null,
    bool IsCritical = false);

public sealed record ApiRuntimeSettingOptionDto(string Value, string Label);

public sealed record ApiRuntimeSettingUpdateRequest(
    JsonElement Value,
    int? ExpectedVersion,
    string ChangeReason);

public sealed record ApiRuntimeSettingResetRequest(
    int? ExpectedVersion,
    string ChangeReason);

public sealed record ApiRuntimeSettingAuditDto(
    Guid Id,
    string SectionName,
    string Action,
    JsonElement? PreviousValue,
    JsonElement? NewValue,
    int? PreviousVersion,
    int? NewVersion,
    string ChangedBy,
    DateTime ChangedAtUtc,
    string ChangeReason);
