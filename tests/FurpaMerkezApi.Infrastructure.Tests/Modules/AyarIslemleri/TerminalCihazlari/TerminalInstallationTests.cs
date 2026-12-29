using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.TerminalCihazlari;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.TerminalCihazlari;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.TerminalCihazlari;

public sealed class TerminalInstallationTests
{
    [Theory]
    [InlineData("1.1.120", null, "1.1.120", 2120, true)]
    [InlineData("1.1.120", null, "1.1.120", 4120, true)]
    [InlineData("1.1.120", null, "1.1.99", 5099, false)]
    [InlineData("1.1.120", null, "1.2.0", 1, true)]
    [InlineData("1.9.120", null, "1.10.0", 1, true)]
    [InlineData("1.1.120", null, "v1.1.120+4120", 4120, true)]
    [InlineData("1.1.120", null, "1.1.120-rc.2", 4120, false)]
    [InlineData("1.1.120-rc.2", null, "1.1.120-rc.10", 2120, true)]
    [InlineData("1.1.120", 4120, "1.1.120", 2120, true)]
    [InlineData("1.1.120", 2120, "1.1.120", 4120, true)]
    [InlineData("1.1.120", 2120, "1.1.119", 4119, false)]
    [InlineData("1.1.120", 4120, "1.1.121", 2121, true)]
    [InlineData("1.1.120", 2120, "1.1.120", 2119, false)]
    [InlineData("1.1.120", 2120, "1.1.120", 2121, true)]
    [InlineData("legacy", 92, "legacy", 91, false)]
    [InlineData("legacy", 92, "legacy", 92, true)]
    [InlineData("unknown", null, "1.1.120", 2120, null)]
    [InlineData("1.1.120", null, "unknown", 4120, null)]
    [InlineData("1.1.120", 2120, "unknown", 4119, null)]
    public void VersionStatus_UsesNumericReleaseBeforeApkBuild(
        string target, int? targetBuild, string installed, int installedBuild, bool? expected)
    {
        var comparison = new TerminalVersionComparison(new TerminalVersionManifest(target, targetBuild, DateTime.UtcNow));
        Assert.Equal(expected, comparison.IsCurrent(installed, installedBuild));
    }

    [Theory]
    [InlineData("{\"version\":\"1.1.120\"}", null)]
    [InlineData("{\"version\":\"1.1.120\",\"buildNumber\":2120}", 2120)]
    public async Task Monitoring_UsesSameStatusForListBeforeTakeDetailAndSummary(string json, int? expectedBuild)
    {
        await using var services = CreateServices(json);
        var db = services.GetRequiredService<AuthDbContext>();
        var service = services.GetRequiredService<TerminalInstallationService>();
        var older = Installation("1.1.99", 4099, 110, 4);
        var universal = Installation("1.1.120", 2120, 110, 3);
        var split = Installation("1.1.120", 4120, 110, 2);
        var newer = Installation("1.2.0", 1, 110, 1);
        var unknown = Installation("unknown", 4121, 120, 0);
        db.TerminalInstallations.AddRange(older, universal, split, newer, unknown);
        await db.SaveChangesAsync();

        var request = new TerminalInstallationListRequest(null, null, null, null, null);
        var list = await service.ListAsync(request, default);
        Assert.Equal(new bool?[] { null, true, true, true, false }, list.Select(item => item.IsCurrentVersion));
        var outdated = await service.ListAsync(request with { IsCurrentVersion = false, Take = 1 }, default);
        Assert.Equal(older.Id, Assert.Single(outdated).Id);
        var current = await service.ListAsync(request with { IsCurrentVersion = true, Take = 1 }, default);
        Assert.Equal(newer.Id, Assert.Single(current).Id);
        Assert.False((await service.GetAsync(older.Id, 110, default)).IsCurrentVersion);
        Assert.True((await service.GetAsync(split.Id, 110, default)).IsCurrentVersion);
        Assert.Null((await service.GetAsync(unknown.Id, 120, default)).IsCurrentVersion);

        var summary = await service.GetSummaryAsync(null, default);
        Assert.True(summary.IsVersionManifestAvailable);
        Assert.Equal("1.1.120", summary.CurrentAppVersion);
        Assert.Equal(expectedBuild, summary.CurrentBuildNumber);
        Assert.Equal(1, summary.OutdatedInstallationCount);
        Assert.Equal(1, summary.Warehouses.Single(item => item.WarehouseNo == 110).OutdatedCount);
        Assert.Null(summary.Warehouses.Single(item => item.WarehouseNo == 120).OutdatedCount);
        Assert.Equal(5, summary.Versions.Count);
        foreach (var item in list)
        {
            var distribution = summary.Versions.Single(row => row.BuildNumber == item.BuildNumber);
            Assert.Equal(item.IsCurrentVersion, distribution.IsCurrentVersion);
        }
    }

    [Fact]
    public async Task Monitoring_WithoutManifestLeavesStatusesAndCountsUnknown()
    {
        await using var services = CreateServices("{}");
        var db = services.GetRequiredService<AuthDbContext>();
        var service = services.GetRequiredService<TerminalInstallationService>();
        db.TerminalInstallations.Add(Installation("1.1.120", 2120, 110, 0));
        await db.SaveChangesAsync();

        var request = new TerminalInstallationListRequest(110, null, null, null, null);
        Assert.Null(Assert.Single(await service.ListAsync(request, default)).IsCurrentVersion);
        Assert.Empty(await service.ListAsync(request with { IsCurrentVersion = true }, default));
        Assert.Empty(await service.ListAsync(request with { IsCurrentVersion = false }, default));
        var summary = await service.GetSummaryAsync(110, default);
        Assert.False(summary.IsVersionManifestAvailable);
        Assert.Null(summary.OutdatedInstallationCount);
        Assert.Null(Assert.Single(summary.Versions).IsCurrentVersion);
        Assert.Null(Assert.Single(summary.Warehouses).OutdatedCount);
    }

    [Fact]
    public async Task Diagnostics_KeepLegacySnapshot_ScopeAndFilterBeforeLimit_ReplaceOnNextMeasurement()
    {
        using var services = CreateServices("{}");
        using var scope = services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<TerminalInstallationService>();
        var context = new TerminalHeartbeatContext("a", Guid.NewGuid(), 110, null);
        var legacy = new TerminalHeartbeatRequest("1.1.120", 120, null, null, null, null, null);
        var request = new TerminalInstallationListRequest(110, null, null, null, null, 1, Attention: "pending");
        var measured = legacy with
        {
            AvailableStorageBytes = 0,
            Diagnostics = new TerminalDiagnosticsDto
            {
                ScreenWidthPx = 720, UsableWidthDp = 360, BatteryPercent = 0, IsCharging = false,
                PendingOfflineCount = 2, OldestPendingAtUtc = Now.AddDays(-2),
                LastUpdateErrorCode = "INVALID_APK", LastUpdateErrorAtUtc = Now
            }
        };
        var first = await service.RecordHeartbeatAsync(measured, context, default);
        await service.RecordHeartbeatAsync(legacy, context, default);
        await service.RecordHeartbeatAsync(legacy, context with { DeviceId = "b" }, default);
        await service.RecordHeartbeatAsync(measured, context with { DeviceId = "c", WarehouseNo = 120 }, default);
        var list = await service.ListAsync(request, default);
        Assert.Equal(first.Diagnostics, Assert.Single(list).Diagnostics);
        Assert.Equal(Now, (await service.GetAsync(first.Id, 110, default)).DiagnosticsMeasuredAtUtc);
        var summary = await service.GetSummaryAsync(110, default);
        Assert.Equal(1, summary.DiagnosedCount);
        Assert.Equal(1, summary.LowStorageCount);
        Assert.Equal(1, summary.UpdateErrorCount);
        Assert.Equal(1, summary.AttentionCount);
        Assert.Equal(2, summary.PendingOfflineTotal);
        var next = await service.RecordHeartbeatAsync(legacy with
        {
            Diagnostics = new TerminalDiagnosticsDto { PendingOfflineCount = 0, OldestPendingAtUtc = Now }
        }, context, default);
        Assert.Null(next.Diagnostics!.OldestPendingAtUtc);
        Assert.Null(next.Diagnostics.LastUpdateErrorCode);
        Assert.Empty(await service.ListAsync(request, default));
        Assert.Empty(await service.ListAsync(request with { Attention = "update" }, default));
        var moved = await service.RecordHeartbeatAsync(legacy, context with { WarehouseNo = 120 }, default);
        Assert.Null(moved.Diagnostics);
    }

    [Fact]
    public void RecordHeartbeat_TracksVersionAndWarehouseChanges()
    {
        var userId = Guid.NewGuid();
        var firstSeen = new DateTime(2026, 10, 8, 5, 0, 0, DateTimeKind.Utc);
        var installation = new TerminalInstallation(
            Guid.NewGuid(),
            "terminal-test",
            "1.1.90",
            91,
            110,
            userId,
            "Zebra",
            "TC21",
            "13",
            33,
            "arm64-v8a",
            "10.0.0.10",
            firstSeen);

        var changedAt = firstSeen.AddHours(1);
        installation.RecordHeartbeat(
            "1.1.91",
            92,
            120,
            userId,
            "Zebra",
            "TC21",
            "13",
            33,
            "arm64-v8a",
            "10.0.0.11",
            changedAt);

        Assert.Equal(120, installation.WarehouseNo);
        Assert.Equal(110, installation.PreviousWarehouseNo);
        Assert.Equal(1, installation.WarehouseChangeCount);
        Assert.Equal(changedAt, installation.WarehouseChangedAtUtc);
        Assert.Equal(changedAt, installation.VersionChangedAtUtc);
        Assert.Equal(92, installation.BuildNumber);
        Assert.Equal("10.0.0.11", installation.LastIpAddress);
    }

    [Fact]
    public void RecordHeartbeat_DoesNotMoveLastSeenBackwards()
    {
        var now = DateTime.UtcNow;
        var installation = new TerminalInstallation(
            Guid.NewGuid(), "terminal-test", "1.1.90", 91, 110, Guid.NewGuid(),
            null, null, null, null, string.Empty, null, now);

        installation.RecordHeartbeat(
            "1.1.90", 91, 110, installation.UserId,
            null, null, null, null, string.Empty, null, now.AddMinutes(-5));

        Assert.Equal(now, installation.LastSeenAtUtc);
    }

    [Fact]
    public void BuildListQuery_TranslatesOrderingAndUserSearchToSql()
    {
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=(local);Database=TerminalInstallationQueryTest;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;
        using var dbContext = new AuthDbContext(options);
        var request = new TerminalInstallationListRequest(110, "terminal", null, false, 7, 25);

        var sql = TerminalInstallationService.BuildListQuery(
                dbContext,
                request,
                new DateTime(2026, 10, 8, 6, 0, 0, DateTimeKind.Utc))
            .ToQueryString();

        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("last_seen_at_utc", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("EXISTS", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Storage_UnknownIsNotZeroAndOlderClientsKeepLastMeasurement()
    {
        using var services = CreateServices("{}");
        using var scope = services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<TerminalInstallationService>();
        var context = new TerminalHeartbeatContext("a", Guid.NewGuid(), 110, null);
        var legacy = new TerminalHeartbeatRequest("1.1.120", 120, null, null, null, null, null);
        var request = new TerminalInstallationListRequest(110, null, null, null, null, AvailableStorageBelowBytes: 500);
        var first = await service.RecordHeartbeatAsync(legacy, context, default);
        Assert.Null(first.StorageMeasuredAtUtc);
        Assert.Empty(await service.ListAsync(request, default));
        await service.RecordHeartbeatAsync(legacy with
        {
            TotalStorageBytes = 68719476736L, AvailableStorageBytes = 0, AllocatableStorageBytes = 1024
        }, context, default);
        await service.RecordHeartbeatAsync(legacy, context, default);
        var item = Assert.Single(await service.ListAsync(request, default));
        Assert.Equal(0L, item.AvailableStorageBytes);
        Assert.Equal(68719476736L, item.TotalStorageBytes);
        Assert.Equal(Now, item.StorageMeasuredAtUtc);
        var detail = await service.GetAsync(item.Id, 110, default);
        Assert.Equal(1024L, detail.AllocatableStorageBytes);
        await service.RecordHeartbeatAsync(legacy with { AvailableStorageBytes = 500 }, context, default);
        Assert.Empty(await service.ListAsync(request, default));
    }

    [SqlServerFact]
    public async Task Diagnostics_SqlServerStoresSnapshotAndEvaluatesAttentionAcrossLegacyRows()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var services = CreateServices("{}", database.ConnectionString);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await db.Database.EnsureCreatedAsync();
        var user = Guid.NewGuid();
        db.Users.Add(new AppUser(user, "test-terminal", "terminal@test.invalid", "Test", "Terminal", "110",
            "Test", "test-hash", true, Now));
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<TerminalInstallationService>();
        var context = new TerminalHeartbeatContext("a", user, 110, null);
        var legacy = new TerminalHeartbeatRequest("1.1.121", 121, null, null, null, null, null);
        await service.RecordHeartbeatAsync(legacy, context with { DeviceId = "b" }, default);
        await service.RecordHeartbeatAsync(legacy with
        {
            Diagnostics = new TerminalDiagnosticsDto
            {
                SecurityPatch = new DateOnly(2026, 11, 1), PendingOfflineCount = 2,
                BatteryPercent = 0, IsCharging = false, LastSuccessfulSyncAtUtc = Now.AddDays(-2)
            }
        }, context, default);
        db.ChangeTracker.Clear();
        var request = new TerminalInstallationListRequest(110, null, null, null, null, 1, Attention: "any");
        var item = Assert.Single(await service.ListAsync(request, default));
        Assert.Equal(0, item.Diagnostics!.BatteryPercent);
        Assert.False(item.Diagnostics.IsCharging);
        Assert.Equal(1, (await service.GetSummaryAsync(110, default)).AttentionCount);
        await service.RecordHeartbeatAsync(legacy with
        {
            Diagnostics = new TerminalDiagnosticsDto { PendingOfflineCount = 0 }
        }, context, default);
        db.ChangeTracker.Clear();
        Assert.Empty(await service.ListAsync(request, default));
        Assert.Equal(0, (await service.GetAsync(item.Id, 110, default)).Diagnostics!.PendingOfflineCount);
    }

    private static readonly DateTime Now = new(2026, 10, 8, 6, 0, 0, DateTimeKind.Utc);

    private static TerminalInstallation Installation(string version, int build, int warehouse, int minutesAgo) =>
        new(Guid.NewGuid(), $"device-{build}", version, build, warehouse, Guid.NewGuid(),
            null, null, null, null, string.Empty, null, Now.AddMinutes(-minutesAgo));

    private static ServiceProvider CreateServices(string json, string? connection = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<AuthDbContext>(options =>
        {
            if (connection == null) options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else options.UseSqlServer(connection);
        });
        services.AddSingleton<IClock>(new FixedClock());
        services.AddMemoryCache();
        services.Configure<TerminalInstallationOptions>(options => options.VersionManifestUrl = "https://test.invalid/version.json");
        services.AddHttpClient(Options.DefaultName).ConfigurePrimaryHttpMessageHandler(() => new ManifestHandler(json));
        services.AddSingleton<TerminalVersionManifestProvider>();
        services.AddScoped<TerminalInstallationService>();
        return services.BuildServiceProvider();
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Now;
    }

    private sealed class ManifestHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
    }
}
