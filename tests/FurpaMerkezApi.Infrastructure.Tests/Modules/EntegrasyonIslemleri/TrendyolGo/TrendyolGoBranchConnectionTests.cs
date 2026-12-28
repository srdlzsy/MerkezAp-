using System.Collections.Concurrent;
using System.Net;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoBranchConnectionTests
{
    [Fact]
    public async Task Scopes_UseBulkEligibilityOrAllBranches_AndOnlyAcceptRegisteredNumbers()
    {
        await using var furpa = new FurpaDbContext(new DbContextOptionsBuilder<FurpaDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await using var mikro = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        furpa.BranchDetails.Add(new() { BranchNo = 103, BranchIpAddress = "192.168.3.2" });
        furpa.BranchDetails.Add(new() { BranchNo = 109, BranchIpAddress = "192.168.9.2" });
        mikro.DEPOLARs.Add(new() { dep_Guid = Guid.NewGuid(), dep_no = 109, dep_adi = "Diğer şube" });
        await furpa.SaveChangesAsync();
        await mikro.SaveChangesAsync();
        var probe = new FakeProbe();
        var stores = new EligibleStores();
        var check = new TrendyolGoBranchConnectionCheck(furpa, mikro, stores, new Settings(), probe,
            new Clock(), NullLogger<TrendyolGoBranchConnectionCheck>.Instance);

        var scope = await check.CheckAsync(new(), default);
        var online = Assert.Single(scope);
        Assert.Equal(103, online.WarehouseNo);
        Assert.Equal("192.168.3.2", online.BranchHost);
        Assert.Equal("10.1.1.3", online.PosHost);
        Assert.Equal("Warehouse", online.PosSource);
        Assert.Equal("Timeout", online.PingStatus);
        Assert.Equal("Ok", online.TcpStatus);
        Assert.Contains(("10.1.1.3", 6432), probe.Calls);

        var all = await check.CheckAsync(new() { Scope = "all" }, default);
        Assert.Equal(2, all.Count);
        var other = all.Single(r => r.WarehouseNo == 109);
        Assert.Equal("Diğer şube", other.BranchName);
        Assert.Equal("Branch", other.PosSource);
        Assert.Equal(other.BranchHost, other.PosHost);
        Assert.Single(await check.CheckAsync(new() { Scope = "all", WarehouseNos = [109] }, default));
        Assert.Equal(1, stores.Calls);

        probe.Calls.Clear();
        await Assert.ThrowsAsync<ArgumentException>(() => check.CheckAsync(new() { WarehouseNos = [109] }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => check.CheckAsync(new() { Scope = "all", WarehouseNos = [999] }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => check.CheckAsync(new() { Scope = "other" }, default));
        Assert.Empty(probe.Calls);
    }

    [Fact]
    public async Task SharedHost_DoesNotMaskMissingBranch_AndIsCheckedOnce()
    {
        var config = new TrendyolGoBranchPosPriceSyncOptions { Host = "10.0.0.100", WarehouseHosts = { ["103"] = "10.0.0.3" } };
        Assert.Equal(("10.0.0.3", "Warehouse"), TrendyolGoBranchPosPriceSyncService.ConfiguredHost(config, 103));
        var (host, source) = TrendyolGoBranchPosPriceSyncService.ConfiguredHost(config, 109);
        Assert.Equal("Shared", source);
        var probe = new FakeProbe();
        var rows = await TrendyolGoBranchConnectionCheck.ProbeAsync(
            [new(109, "A", null, host, source), new(142, "B", "192.168.42.2", host, source)],
            5432, probe, new Clock(), default);
        Assert.Equal("Missing", rows[0].PingStatus);
        Assert.Equal("Ok", rows[0].TcpStatus);
        Assert.Single(probe.Calls, x => x.Port == 5432);
        Assert.Equal(2, probe.Calls.Count);
    }

    [Theory]
    [InlineData("192.168.9.2", true)]
    [InlineData("10.0.0.100", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("203.0.113.12", false)]
    public void Probe_OnlyAcceptsInternalHosts(string ip, bool valid) =>
        Assert.Equal(valid, TrendyolGoBranchProbe.IsPrivate(IPAddress.Parse(ip)));

    private sealed class FakeProbe : ITrendyolGoBranchProbe
    {
        public ConcurrentBag<(string Host, int Port)> Calls { get; } = [];
        public Task<BranchProbeResult> CheckAsync(string host, int port, CancellationToken token)
        {
            Calls.Add((host, port));
            return Task.FromResult<BranchProbeResult>(port == 0 ? new("Timeout", null) : new("Ok", 4));
        }
    }

    private sealed class Clock : IClock { public DateTime UtcNow => DateTime.UtcNow; }
    private sealed class EligibleStores : ITrendyolGoBulkDispatchStores
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyCollection<TrendyolGoStoreMappingDto>> ListAsync(CancellationToken token)
        {
            Calls++;
            return Task.FromResult<IReadOnlyCollection<TrendyolGoStoreMappingDto>>([new(402529, 103, "Online")]);
        }
    }

    private sealed class Settings : IOptionsMonitor<TrendyolGoOptions>
    {
        public TrendyolGoOptions CurrentValue { get; } = new()
        {
            BranchPosPriceSync = new() { Port = 6432, WarehouseHosts = { ["103"] = "10.1.1.3" } }
        };
        public TrendyolGoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TrendyolGoOptions, string?> listener) => null;
    }
}
