namespace FurpaMerkezApi.Domain.Entities;

public sealed class ApiRuntimeSetting
{
    private ApiRuntimeSetting()
    {
        SectionName = string.Empty;
        ValueJson = string.Empty;
        UpdatedBy = string.Empty;
        ChangeReason = string.Empty;
    }

    public ApiRuntimeSetting(
        string sectionName,
        string valueJson,
        string updatedBy,
        string changeReason,
        DateTime updatedAtUtc)
    {
        SectionName = NormalizeSectionName(sectionName);
        Version = 1;
        UpdateCore(valueJson, updatedBy, changeReason, updatedAtUtc);
    }

    public string SectionName { get; private set; } = string.Empty;
    public string ValueJson { get; private set; } = string.Empty;
    public int Version { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string UpdatedBy { get; private set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; private set; }
    public string ChangeReason { get; private set; } = string.Empty;

    public void Update(
        string valueJson,
        string updatedBy,
        string changeReason,
        DateTime updatedAtUtc,
        int? expectedVersion)
    {
        if (expectedVersion.HasValue && expectedVersion.Value != Version)
        {
            throw new InvalidOperationException(
                $"Ayar baska bir kullanici tarafindan guncellendi. Beklenen surum={expectedVersion.Value}, mevcut surum={Version}.");
        }

        Version++;
        IsActive = true;
        UpdateCore(valueJson, updatedBy, changeReason, updatedAtUtc);
    }

    private void UpdateCore(string valueJson, string updatedBy, string changeReason, DateTime updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(valueJson))
        {
            throw new ArgumentException("Ayar degeri bos olamaz.", nameof(valueJson));
        }

        if (string.IsNullOrWhiteSpace(changeReason) || changeReason.Trim().Length < 5)
        {
            throw new ArgumentException("Degisiklik nedeni en az 5 karakter olmalidir.", nameof(changeReason));
        }

        ValueJson = valueJson.Trim();
        UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? "system" : updatedBy.Trim();
        ChangeReason = changeReason.Trim();
        UpdatedAtUtc = updatedAtUtc.Kind == DateTimeKind.Utc ? updatedAtUtc : updatedAtUtc.ToUniversalTime();
    }

    private static string NormalizeSectionName(string sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            throw new ArgumentException("Ayar bolumu bos olamaz.", nameof(sectionName));
        }

        return sectionName.Trim();
    }
}
