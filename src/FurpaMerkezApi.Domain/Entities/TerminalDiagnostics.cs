namespace FurpaMerkezApi.Domain.Entities;

public sealed class TerminalDiagnostics
{
    public DateTime MeasuredAtUtc { get; init; }
    public int? ScreenWidthPx { get; init; }
    public int? ScreenHeightPx { get; init; }
    public int? ViewportWidthDp { get; init; }
    public int? ViewportHeightDp { get; init; }
    public int? UsableWidthDp { get; init; }
    public int? UsableHeightDp { get; init; }
    public int? DensityDpi { get; init; }
    public double? TextScale { get; init; }
    public long? TotalRamBytes { get; init; }
    public long? AppCacheBytes { get; init; }
    public int? BatteryPercent { get; init; }
    public bool? IsCharging { get; init; }
    public string? NetworkType { get; init; }
    public DateOnly? SecurityPatch { get; init; }
    public int? PendingOfflineCount { get; init; }
    public DateTimeOffset? OldestPendingAtUtc { get; init; }
    public DateTimeOffset? LastSuccessfulSyncAtUtc { get; init; }
    public string? LastUpdateErrorCode { get; init; }
    public DateTimeOffset? LastUpdateErrorAtUtc { get; init; }
}
