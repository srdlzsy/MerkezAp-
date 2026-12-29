namespace FurpaMerkezApi.Application.Modules.AyarIslemleri.TerminalCihazlari;

public sealed record TerminalHeartbeatRequest(
    string AppVersion,
    int BuildNumber,
    string? Manufacturer,
    string? DeviceModel,
    string? AndroidVersion,
    int? AndroidSdk,
    IReadOnlyCollection<string>? SupportedAbis,
    long? TotalStorageBytes = null,
    long? AvailableStorageBytes = null,
    long? AllocatableStorageBytes = null,
    TerminalDiagnosticsDto? Diagnostics = null);

public sealed record TerminalHeartbeatContext(
    string DeviceId,
    Guid UserId,
    int WarehouseNo,
    string? IpAddress);

public sealed record TerminalInstallationListRequest(
    int? WarehouseNo,
    string? Search,
    string? AppVersion,
    bool? IsCurrentVersion,
    int? ActiveWithinDays,
    int Take = 200,
    long? AvailableStorageBelowBytes = null,
    string? Attention = null);

public sealed record TerminalInstallationDto(
    Guid Id,
    string DeviceId,
    string AppVersion,
    int BuildNumber,
    int WarehouseNo,
    Guid UserId,
    string? Username,
    string? UserFullName,
    string? Manufacturer,
    string? DeviceModel,
    string? AndroidVersion,
    int? AndroidSdk,
    IReadOnlyCollection<string> SupportedAbis,
    DateTime FirstSeenAtUtc,
    DateTime LastSeenAtUtc,
    string? LastIpAddress,
    int? PreviousWarehouseNo,
    DateTime? WarehouseChangedAtUtc,
    int WarehouseChangeCount,
    DateTime? VersionChangedAtUtc,
    bool IsActiveLast24Hours,
    bool IsActiveLast7Days,
    bool? IsCurrentVersion,
    long? TotalStorageBytes = null,
    long? AvailableStorageBytes = null,
    long? AllocatableStorageBytes = null,
    DateTime? StorageMeasuredAtUtc = null,
    TerminalDiagnosticsDto? Diagnostics = null,
    DateTime? DiagnosticsMeasuredAtUtc = null);

public sealed record TerminalVersionDistributionDto(
    string AppVersion,
    int BuildNumber,
    int InstallationCount,
    int ActiveLast7DaysCount,
    bool? IsCurrentVersion);

public sealed record TerminalWarehouseDistributionDto(
    int WarehouseNo,
    int InstallationCount,
    int ActiveLast7DaysCount,
    int? OutdatedCount);

public sealed record TerminalInstallationSummaryDto(
    DateTime GeneratedAtUtc,
    string? CurrentAppVersion,
    int? CurrentBuildNumber,
    DateTime? VersionManifestCheckedAtUtc,
    bool IsVersionManifestAvailable,
    int RegisteredInstallationCount,
    int ActiveLast24HoursCount,
    int ActiveLast7DaysCount,
    int ActiveLast30DaysCount,
    int? OutdatedInstallationCount,
    int WarehouseChangedInstallationCount,
    IReadOnlyCollection<TerminalVersionDistributionDto> Versions,
    IReadOnlyCollection<TerminalWarehouseDistributionDto> Warehouses,
    int DiagnosedCount = 0,
    int LowStorageCount = 0,
    int UpdateErrorCount = 0,
    int PendingDeviceCount = 0,
    long PendingOfflineTotal = 0,
    int AttentionCount = 0);

public interface ITerminalInstallationService
{
    Task<TerminalInstallationDto> RecordHeartbeatAsync(
        TerminalHeartbeatRequest request,
        TerminalHeartbeatContext context,
        CancellationToken cancellationToken);

    Task<IReadOnlyCollection<TerminalInstallationDto>> ListAsync(
        TerminalInstallationListRequest request,
        CancellationToken cancellationToken);

    Task<TerminalInstallationDto> GetAsync(Guid id, int? warehouseNo, CancellationToken cancellationToken);

    Task<TerminalInstallationSummaryDto> GetSummaryAsync(int? warehouseNo, CancellationToken cancellationToken);
}
