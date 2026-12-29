using System.Net.Http.Json;
using System.Text.Json.Serialization;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.TerminalCihazlari;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.TerminalCihazlari;

public sealed class TerminalInstallationService(
    AuthDbContext dbContext,
    IClock clock,
    TerminalVersionManifestProvider manifestProvider) : ITerminalInstallationService
{
    private const int MaxTake = 1000;
    private const long LowStorageBytes = 500L * 1024 * 1024;

    private static void RecordMeasurements(TerminalInstallation installation, TerminalHeartbeatRequest request, DateTime now)
    {
        installation.RecordStorage(request.TotalStorageBytes, request.AvailableStorageBytes,
            request.AllocatableStorageBytes, now);
        if (request.Diagnostics is not { } d || d == new TerminalDiagnosticsDto()) return;
        installation.RecordDiagnostics(new TerminalDiagnostics
        {
            MeasuredAtUtc = DateTime.SpecifyKind(now, DateTimeKind.Utc),
            ScreenWidthPx = d.ScreenWidthPx,
            ScreenHeightPx = d.ScreenHeightPx,
            ViewportWidthDp = d.ViewportWidthDp,
            ViewportHeightDp = d.ViewportHeightDp,
            UsableWidthDp = d.UsableWidthDp,
            UsableHeightDp = d.UsableHeightDp,
            DensityDpi = d.DensityDpi,
            TextScale = d.TextScale,
            TotalRamBytes = d.TotalRamBytes,
            AppCacheBytes = d.AppCacheBytes,
            BatteryPercent = d.BatteryPercent,
            IsCharging = d.IsCharging,
            NetworkType = d.NetworkType,
            SecurityPatch = d.SecurityPatch,
            PendingOfflineCount = d.PendingOfflineCount,
            OldestPendingAtUtc = d.PendingOfflineCount > 0 ? d.OldestPendingAtUtc?.ToUniversalTime() : null,
            LastSuccessfulSyncAtUtc = d.LastSuccessfulSyncAtUtc?.ToUniversalTime(),
            LastUpdateErrorCode = d.LastUpdateErrorCode,
            LastUpdateErrorAtUtc = d.LastUpdateErrorCode != null ? d.LastUpdateErrorAtUtc?.ToUniversalTime() : null,
        });
    }

    private static TerminalDiagnosticsDto? ToDiagnostics(TerminalDiagnostics? d) =>
        d == null ? null : new TerminalDiagnosticsDto
        {
            ScreenWidthPx = d.ScreenWidthPx,
            ScreenHeightPx = d.ScreenHeightPx,
            ViewportWidthDp = d.ViewportWidthDp,
            ViewportHeightDp = d.ViewportHeightDp,
            UsableWidthDp = d.UsableWidthDp,
            UsableHeightDp = d.UsableHeightDp,
            DensityDpi = d.DensityDpi,
            TextScale = d.TextScale,
            TotalRamBytes = d.TotalRamBytes,
            AppCacheBytes = d.AppCacheBytes,
            BatteryPercent = d.BatteryPercent,
            IsCharging = d.IsCharging,
            NetworkType = d.NetworkType,
            SecurityPatch = d.SecurityPatch,
            PendingOfflineCount = d.PendingOfflineCount,
            OldestPendingAtUtc = d.OldestPendingAtUtc,
            LastSuccessfulSyncAtUtc = d.LastSuccessfulSyncAtUtc,
            LastUpdateErrorCode = d.LastUpdateErrorCode,
            LastUpdateErrorAtUtc = d.LastUpdateErrorAtUtc,
        };

    public async Task<TerminalInstallationDto> RecordHeartbeatAsync(
        TerminalHeartbeatRequest request,
        TerminalHeartbeatContext context,
        CancellationToken cancellationToken)
    {
        var deviceId = NormalizeRequired(context.DeviceId, nameof(context.DeviceId), 100);
        var supportedAbis = NormalizeAbis(request.SupportedAbis);
        var now = clock.UtcNow;

        var installation = await dbContext.TerminalInstallations
            .SingleOrDefaultAsync(item => item.DeviceId == deviceId, cancellationToken);
        var isNewInstallation = installation is null;

        if (installation is null)
        {
            installation = new TerminalInstallation(
                Guid.NewGuid(),
                deviceId,
                request.AppVersion,
                request.BuildNumber,
                context.WarehouseNo,
                context.UserId,
                request.Manufacturer,
                request.DeviceModel,
                request.AndroidVersion,
                request.AndroidSdk,
                supportedAbis,
                context.IpAddress,
                now);
            dbContext.TerminalInstallations.Add(installation);
        }
        else
        {
            installation.RecordHeartbeat(
                request.AppVersion,
                request.BuildNumber,
                context.WarehouseNo,
                context.UserId,
                request.Manufacturer,
                request.DeviceModel,
                request.AndroidVersion,
                request.AndroidSdk,
                supportedAbis,
                context.IpAddress,
                now);
        }

        RecordMeasurements(installation, request, now);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (isNewInstallation)
        {
            // Two first heartbeats may race. The unique device id remains the source of truth.
            dbContext.ChangeTracker.Clear();
            installation = await dbContext.TerminalInstallations
                .SingleOrDefaultAsync(item => item.DeviceId == deviceId, cancellationToken)
                ?? throw new InvalidOperationException("Terminal installation could not be recovered after a concurrent heartbeat.", exception);
            installation.RecordHeartbeat(
                request.AppVersion,
                request.BuildNumber,
                context.WarehouseNo,
                context.UserId,
                request.Manufacturer,
                request.DeviceModel,
                request.AndroidVersion,
                request.AndroidSdk,
                supportedAbis,
                context.IpAddress,
                now);
            RecordMeasurements(installation, request, now);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var user = await dbContext.Users.AsNoTracking()
            .Where(item => item.Id == installation.UserId)
            .Select(item => new UserProjection(item.Username, item.FirstName, item.LastName))
            .SingleOrDefaultAsync(cancellationToken);
        return Map(installation, user, isCurrent: null, now);
    }

    public async Task<IReadOnlyCollection<TerminalInstallationDto>> ListAsync(
        TerminalInstallationListRequest request,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var comparison = new TerminalVersionComparison(await manifestProvider.GetAsync(cancellationToken));
        if (request.IsCurrentVersion.HasValue && !comparison.CanCompare) return [];

        var take = Math.Clamp(request.Take, 1, MaxTake);
        var query = BuildListQuery(dbContext, request, now);
        if (!request.IsCurrentVersion.HasValue) query = query.Take(take);

        // Numeric version comparison runs in memory. Stop after the requested number of matches.
        var installations = new List<(TerminalInstallation Item, bool? IsCurrent)>();
        await foreach (var item in query.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var isCurrent = comparison.IsCurrent(item.AppVersion, item.BuildNumber);
            if (request.IsCurrentVersion.HasValue && isCurrent != request.IsCurrentVersion) continue;
            installations.Add((item, isCurrent));
            if (installations.Count == take) break;
        }

        var users = await LoadUsersAsync(installations.Select(row => row.Item.UserId), cancellationToken);
        return installations.Select(row => Map(
                row.Item,
                users.GetValueOrDefault(row.Item.UserId),
                row.IsCurrent,
                now))
            .ToArray();
    }

    internal static IQueryable<TerminalInstallation> BuildListQuery(
        AuthDbContext dbContext,
        TerminalInstallationListRequest request,
        DateTime now)
    {
        var query = dbContext.TerminalInstallations.AsNoTracking()
            .Where(item => !request.WarehouseNo.HasValue || item.WarehouseNo == request.WarehouseNo.Value);
        var search = request.Search?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(item =>
                item.DeviceId.Contains(search) ||
                (item.DeviceModel != null && item.DeviceModel.Contains(search)) ||
                (item.Manufacturer != null && item.Manufacturer.Contains(search)) ||
                dbContext.Users.Any(user =>
                    user.Id == item.UserId &&
                    (user.Username.Contains(search) ||
                     user.FirstName.Contains(search) ||
                     user.LastName.Contains(search))));
        }
        if (!string.IsNullOrWhiteSpace(request.AppVersion))
        {
            var version = request.AppVersion.Trim();
            query = query.Where(item => item.AppVersion == version);
        }
        if (request.ActiveWithinDays is > 0)
        {
            var activeSince = now.AddDays(-Math.Clamp(request.ActiveWithinDays.Value, 1, 3650));
            query = query.Where(item => item.LastSeenAtUtc >= activeSince);
        }

        if (request.AvailableStorageBelowBytes is long limit)
            query = query.Where(item => item.AvailableStorageBytes.HasValue && item.AvailableStorageBytes < limit);
        query = request.Attention switch
        {
            "pending" => query.Where(x => x.Diagnostics!.PendingOfflineCount > 0),
            "update" => query.Where(x => x.Diagnostics!.LastUpdateErrorCode != null),
            "storage" => query.Where(x => x.AvailableStorageBytes < LowStorageBytes),
            "any" => query.Where(x => x.AvailableStorageBytes < LowStorageBytes ||
                x.Diagnostics!.PendingOfflineCount > 0 || x.Diagnostics.LastUpdateErrorCode != null),
            _ => query
        };
        return query.OrderByDescending(item => item.LastSeenAtUtc).ThenBy(item => item.Id);
    }

    public async Task<TerminalInstallationDto> GetAsync(
        Guid id,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var installation = await dbContext.TerminalInstallations.AsNoTracking()
            .Where(item => !warehouseNo.HasValue || item.WarehouseNo == warehouseNo.Value)
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Terminal installation was not found.");
        var users = await LoadUsersAsync([installation.UserId], cancellationToken);
        var comparison = new TerminalVersionComparison(await manifestProvider.GetAsync(cancellationToken));
        return Map(
            installation,
            users.GetValueOrDefault(installation.UserId),
            comparison.IsCurrent(installation.AppVersion, installation.BuildNumber),
            clock.UtcNow);
    }

    public async Task<TerminalInstallationSummaryDto> GetSummaryAsync(
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var installations = await dbContext.TerminalInstallations.AsNoTracking()
            .Where(item => !warehouseNo.HasValue || item.WarehouseNo == warehouseNo.Value)
            .Select(item => new
            {
                item.AppVersion, item.BuildNumber, item.WarehouseNo, item.LastSeenAtUtc, item.WarehouseChangeCount,
                Low = item.AvailableStorageBytes < LowStorageBytes,
                Measured = item.Diagnostics != null,
                Error = item.Diagnostics!.LastUpdateErrorCode != null,
                Pending = item.Diagnostics == null ? null : item.Diagnostics.PendingOfflineCount
            })
            .ToListAsync(cancellationToken);
        var manifest = await manifestProvider.GetAsync(cancellationToken);
        var comparison = new TerminalVersionComparison(manifest);
        var statuses = installations.Select(item => new
        {
            item.AppVersion, item.BuildNumber, item.WarehouseNo, item.LastSeenAtUtc,
            IsCurrent = comparison.IsCurrent(item.AppVersion, item.BuildNumber)
        }).ToArray();

        var versions = statuses
            .GroupBy(item => new { item.AppVersion, item.BuildNumber, item.IsCurrent })
            .Select(group => new TerminalVersionDistributionDto(
                group.Key.AppVersion,
                group.Key.BuildNumber,
                group.Count(),
                group.Count(item => item.LastSeenAtUtc >= now.AddDays(-7)),
                group.Key.IsCurrent))
            .OrderByDescending(item => item.BuildNumber)
            .ToArray();
        var warehouses = statuses
            .GroupBy(item => item.WarehouseNo)
            .Select(group => new TerminalWarehouseDistributionDto(
                group.Key,
                group.Count(),
                group.Count(item => item.LastSeenAtUtc >= now.AddDays(-7)),
                comparison.CountOutdated(group.Select(item => item.IsCurrent))))
            .OrderBy(item => item.WarehouseNo)
            .ToArray();

        return new TerminalInstallationSummaryDto(
            now,
            manifest?.Version,
            manifest?.BuildNumber,
            manifest?.CheckedAtUtc,
            manifest is not null,
            installations.Count,
            installations.Count(item => item.LastSeenAtUtc >= now.AddHours(-24)),
            installations.Count(item => item.LastSeenAtUtc >= now.AddDays(-7)),
            installations.Count(item => item.LastSeenAtUtc >= now.AddDays(-30)),
            comparison.CountOutdated(statuses.Select(item => item.IsCurrent)),
            installations.Count(item => item.WarehouseChangeCount > 0),
            versions,
            warehouses,
            installations.Count(x => x.Measured),
            installations.Count(x => x.Low),
            installations.Count(x => x.Error),
            installations.Count(x => x.Pending > 0),
            installations.Sum(x => (long?)x.Pending) ?? 0,
            installations.Count(x => x.Low || x.Error || x.Pending > 0));
    }

    private async Task<IReadOnlyDictionary<Guid, UserProjection>> LoadUsersAsync(
        IEnumerable<Guid> userIds,
        CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, UserProjection>();

        return await dbContext.Users.AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .Select(item => new { item.Id, item.Username, item.FirstName, item.LastName })
            .ToDictionaryAsync(
                item => item.Id,
                item => new UserProjection(item.Username, item.FirstName, item.LastName),
                cancellationToken);
    }

    private static TerminalInstallationDto Map(
        TerminalInstallation item,
        UserProjection? user,
        bool? isCurrent,
        DateTime now) =>
        new(
            item.Id,
            item.DeviceId,
            item.AppVersion,
            item.BuildNumber,
            item.WarehouseNo,
            item.UserId,
            user?.Username,
            user is null ? null : string.Join(' ', new[] { user.FirstName, user.LastName }.Where(value => !string.IsNullOrWhiteSpace(value))),
            item.Manufacturer,
            item.DeviceModel,
            item.AndroidVersion,
            item.AndroidSdk,
            SplitAbis(item.SupportedAbis),
            item.FirstSeenAtUtc,
            item.LastSeenAtUtc,
            item.LastIpAddress,
            item.PreviousWarehouseNo,
            item.WarehouseChangedAtUtc,
            item.WarehouseChangeCount,
            item.VersionChangedAtUtc,
            item.LastSeenAtUtc >= now.AddHours(-24),
            item.LastSeenAtUtc >= now.AddDays(-7),
            isCurrent,
            item.TotalStorageBytes,
            item.AvailableStorageBytes,
            item.AllocatableStorageBytes,
            item.StorageMeasuredAtUtc.HasValue
                ? DateTime.SpecifyKind(item.StorageMeasuredAtUtc.Value, DateTimeKind.Utc) : null,
            ToDiagnostics(item.Diagnostics),
            item.Diagnostics is { } diagnostics
                ? DateTime.SpecifyKind(diagnostics.MeasuredAtUtc, DateTimeKind.Utc) : null);

    private static string NormalizeAbis(IReadOnlyCollection<string>? values) =>
        string.Join(',', values?.Select(item => item.Trim().ToLowerInvariant())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Take(20) ?? []);

    private static IReadOnlyCollection<string> SplitAbis(string value) =>
        value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string NormalizeRequired(string value, string parameterName, int maxLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length == 0 || normalized.Length > maxLength)
        {
            throw new ArgumentException($"{parameterName} is required and can not exceed {maxLength} characters.", parameterName);
        }
        return normalized;
    }

    private sealed record UserProjection(string Username, string FirstName, string LastName);
}

public sealed record TerminalVersionManifest(string Version, int? BuildNumber, DateTime CheckedAtUtc);

public sealed class TerminalVersionManifestProvider(
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    IClock clock,
    IOptionsMonitor<TerminalInstallationOptions> options)
{
    private const string CacheKey = "terminal-installations:version-manifest";
    private const string LastKnownCacheKey = "terminal-installations:version-manifest:last-known";

    public async Task<TerminalVersionManifest?> GetAsync(CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(CacheKey, out TerminalVersionManifest? cached) && cached is not null)
        {
            return cached;
        }

        var settings = options.CurrentValue;
        if (!Uri.TryCreate(settings.VersionManifestUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return LastKnown();
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await httpClientFactory.CreateClient().GetAsync(uri, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return LastKnown();
            }
            var payload = await response.Content.ReadFromJsonAsync<ManifestPayload>(cancellationToken: timeout.Token);
            if (string.IsNullOrWhiteSpace(payload?.Version))
            {
                return LastKnown();
            }

            var result = new TerminalVersionManifest(payload.Version.Trim(), payload.BuildNumber, clock.UtcNow);
            cache.Set(CacheKey, result, TimeSpan.FromMinutes(Math.Clamp(settings.ManifestCacheMinutes, 1, 60)));
            cache.Set(LastKnownCacheKey, result);
            return result;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return LastKnown();
        }
    }

    private TerminalVersionManifest? LastKnown() =>
        cache.TryGetValue(LastKnownCacheKey, out TerminalVersionManifest? lastKnown)
            ? lastKnown
            : null;

    private sealed record ManifestPayload(
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("buildNumber")] int? BuildNumber);
}
