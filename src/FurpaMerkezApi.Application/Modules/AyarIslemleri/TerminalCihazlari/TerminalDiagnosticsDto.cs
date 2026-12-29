using System.ComponentModel.DataAnnotations;

namespace FurpaMerkezApi.Application.Modules.AyarIslemleri.TerminalCihazlari;

public sealed record TerminalDiagnosticsDto
{
    [Range(1, 100000)]
    public int? ScreenWidthPx { get; init; }
    [Range(1, 100000)]
    public int? ScreenHeightPx { get; init; }
    [Range(1, 100000)]
    public int? ViewportWidthDp { get; init; }
    [Range(1, 100000)]
    public int? ViewportHeightDp { get; init; }
    [Range(1, 100000)]
    public int? UsableWidthDp { get; init; }
    [Range(1, 100000)]
    public int? UsableHeightDp { get; init; }
    [Range(1, 100000)]
    public int? DensityDpi { get; init; }
    [Range(0.01, 20.0)]
    public double? TextScale { get; init; }
    [Range(typeof(long), "1", "9223372036854775807")]
    public long? TotalRamBytes { get; init; }
    [Range(typeof(long), "0", "9223372036854775807")]
    public long? AppCacheBytes { get; init; }
    [Range(0, 100)]
    public int? BatteryPercent { get; init; }
    public bool? IsCharging { get; init; }
    [RegularExpression("^(wifi|cellular|ethernet|vpn|offline|other)$")]
    public string? NetworkType { get; init; }
    public DateOnly? SecurityPatch { get; init; }
    [Range(0, int.MaxValue)]
    public int? PendingOfflineCount { get; init; }
    public DateTimeOffset? OldestPendingAtUtc { get; init; }
    public DateTimeOffset? LastSuccessfulSyncAtUtc { get; init; }
    [RegularExpression("^(INSUFFICIENT_STORAGE|INVALID_APK|INSTALL_FAILED|DOWNLOAD_FAILED|INVALID_URL|UPDATE_FAILED)$")]
    public string? LastUpdateErrorCode { get; init; }
    public DateTimeOffset? LastUpdateErrorAtUtc { get; init; }
}
