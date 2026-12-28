using System.ComponentModel.DataAnnotations;

namespace FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoBranchConnectionRequest
{
    [Required, RegularExpression("^(trendyol|all)$")]
    public string Scope { get; init; } = "trendyol";

    [MinLength(1), MaxLength(500)]
    public int[]? WarehouseNos { get; init; }
}

public sealed record TrendyolGoBranchConnectionResult(
    int WarehouseNo, string BranchName, string? BranchHost, string PingStatus, long? PingMs,
    string? PosHost, int PosPort, string PosSource, string TcpStatus, long? TcpMs, DateTime CheckedAtUtc);

public interface ITrendyolGoBranchConnectionCheck
{
    Task<IReadOnlyCollection<TrendyolGoBranchConnectionResult>> CheckAsync(
        TrendyolGoBranchConnectionRequest request, CancellationToken token);
}
