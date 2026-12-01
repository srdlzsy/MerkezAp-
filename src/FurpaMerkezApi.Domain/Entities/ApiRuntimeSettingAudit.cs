namespace FurpaMerkezApi.Domain.Entities;

public sealed class ApiRuntimeSettingAudit
{
    private ApiRuntimeSettingAudit()
    {
        SectionName = string.Empty;
        Action = string.Empty;
        ChangedBy = string.Empty;
        ChangeReason = string.Empty;
    }

    public ApiRuntimeSettingAudit(
        string sectionName,
        string action,
        string? previousValueJson,
        string? newValueJson,
        int? previousVersion,
        int? newVersion,
        string changedBy,
        string changeReason,
        DateTime changedAtUtc)
    {
        Id = Guid.NewGuid();
        SectionName = sectionName.Trim();
        Action = action.Trim();
        PreviousValueJson = previousValueJson;
        NewValueJson = newValueJson;
        PreviousVersion = previousVersion;
        NewVersion = newVersion;
        ChangedBy = string.IsNullOrWhiteSpace(changedBy) ? "system" : changedBy.Trim();
        ChangeReason = changeReason.Trim();
        ChangedAtUtc = changedAtUtc.Kind == DateTimeKind.Utc ? changedAtUtc : changedAtUtc.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public string SectionName { get; private set; }
    public string Action { get; private set; }
    public string? PreviousValueJson { get; private set; }
    public string? NewValueJson { get; private set; }
    public int? PreviousVersion { get; private set; }
    public int? NewVersion { get; private set; }
    public string ChangedBy { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }
    public string ChangeReason { get; private set; }
}
