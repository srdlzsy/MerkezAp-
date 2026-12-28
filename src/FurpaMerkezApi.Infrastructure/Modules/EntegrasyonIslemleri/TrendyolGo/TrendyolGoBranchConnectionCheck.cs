using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBranchConnectionCheck(
    FurpaDbContext furpa, MikroDbContext mikro, ITrendyolGoBulkDispatchStores stores,
    IOptionsMonitor<TrendyolGoOptions> options, ITrendyolGoBranchProbe probe, IClock clock,
    ILogger<TrendyolGoBranchConnectionCheck> logger) : ITrendyolGoBranchConnectionCheck
{
    private static readonly SemaphoreSlim Running = new(1, 1);

    public async Task<IReadOnlyCollection<TrendyolGoBranchConnectionResult>> CheckAsync(
        TrendyolGoBranchConnectionRequest request, CancellationToken token)
    {
        if (request.Scope is not ("trendyol" or "all") || request.WarehouseNos is { Length: 0 or > 500 } ||
            request.WarehouseNos?.Any(x => x <= 0) == true)
            throw new ArgumentException("Geçersiz şube kapsamı veya depo numarası.");

        if (!await Running.WaitAsync(0, token))
            throw new InvalidOperationException("Şube bağlantı kontrolü zaten sürüyor. Biraz sonra tekrar deneyin.");
        try
        {
            var config = options.CurrentValue.BranchPosPriceSync;
            var registered = await furpa.BranchDetails.AsNoTracking().Where(b => b.BranchNo > 0)
                .ToDictionaryAsync(b => b.BranchNo, b => b.BranchIpAddress, token);
            // All registered branches must remain available even if Trendyol settings are unavailable.
            var names = request.Scope == "trendyol"
                ? (await stores.ListAsync(token)).DistinctBy(s => s.WarehouseNo).ToDictionary(s => s.WarehouseNo, s => s.StoreName)
                : await ReadBranchNamesAsync(registered.Keys, token);
            IEnumerable<int> scope = request.Scope == "trendyol" ? names.Keys : registered.Keys;
            var selected = request.WarehouseNos?.ToHashSet();
            var targets = scope.Where(no => selected is null || selected.Contains(no))
                .Order().Select(no =>
                {
                    var branch = registered.GetValueOrDefault(no)?.Trim();
                    var (host, source) = TrendyolGoBranchPosPriceSyncService.ConfiguredHost(config, no);
                    return new Target(no, names.GetValueOrDefault(no) ?? $"Şube {no}", branch, host ?? branch, source);
                }).ToArray();
            if (selected is not null && targets.Length != selected.Count)
                throw new ArgumentException("Bazı şubeler seçilen kapsamda bulunmuyor. Listeyi yenileyin.");

            return await ProbeAsync(targets, Math.Clamp(config.Port, 1, 65535), probe, clock, token);
        }
        finally { Running.Release(); }
    }

    private async Task<Dictionary<int, string>> ReadBranchNamesAsync(IEnumerable<int> numbers, CancellationToken token)
    {
        try
        {
            var ids = numbers.ToArray();
            var rows = await mikro.DEPOLARs.AsNoTracking().Where(x => x.dep_no != null && ids.Contains(x.dep_no.Value))
                .Select(x => new { Number = x.dep_no!.Value, x.dep_adi }).ToArrayAsync(token);
            return rows.Where(x => !string.IsNullOrWhiteSpace(x.dep_adi)).DistinctBy(x => x.Number)
                .ToDictionary(x => x.Number, x => x.dep_adi!.Trim());
        }
        catch (Exception error) when (error is System.Data.Common.DbException or TimeoutException)
        {
            logger.LogWarning(error, "Şube adları Mikro'dan okunamadı. Bağlantılar depo numarasıyla gösterilecek.");
            return [];
        }
    }

    internal sealed record Target(int No, string Name, string? Branch, string? Pos, string Source);

    internal static async Task<TrendyolGoBranchConnectionResult[]> ProbeAsync(
        Target[] targets, int port, ITrendyolGoBranchProbe probe, IClock clock, CancellationToken token)
    {
        // A shared POS endpoint only needs one TCP connection per run.
        var endpoints = targets.SelectMany(t => new[] { (Host: t.Branch, Port: 0), (Host: t.Pos, Port: port) })
            .Distinct().ToArray();
        var results = new BranchProbeResult[endpoints.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, endpoints.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = token }, async (index, ct) =>
            {
                var (host, servicePort) = endpoints[index];
                results[index] = string.IsNullOrWhiteSpace(host)
                    ? new("Missing", null)
                    : await probe.CheckAsync(host, servicePort, ct);
            });
        var byEndpoint = endpoints.Zip(results).ToDictionary(pair => pair.First, pair => pair.Second);
        var checkedAt = clock.UtcNow;
        return targets.Select(t =>
        {
            var ping = byEndpoint[(t.Branch, 0)];
            var tcp = byEndpoint[(t.Pos, port)];
            return new TrendyolGoBranchConnectionResult(t.No, t.Name, t.Branch, ping.Status, ping.Milliseconds,
                t.Pos, port, t.Source, tcp.Status, tcp.Milliseconds, checkedAt);
        }).ToArray();
    }
}
