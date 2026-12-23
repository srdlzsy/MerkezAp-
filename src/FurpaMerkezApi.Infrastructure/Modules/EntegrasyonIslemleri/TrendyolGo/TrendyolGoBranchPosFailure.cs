using FurpaMerkezApi.Domain.Entities;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal static class TrendyolGoBranchPosFailure
{
    internal static IQueryable<TrendyolGoBranchPosPriceSyncTask> ConnectionCooldowns(
        IQueryable<TrendyolGoBranchPosPriceSyncTask> tasks, DateTime now) =>
        tasks.Where(item => item.LastError != null && item.NextAttemptAtUtc > now &&
            (item.Status == TrendyolGoBranchPosPriceSyncStatus.Pending || item.Status == TrendyolGoBranchPosPriceSyncStatus.Failed) &&
            (item.LastError.Contains("pg_hba.conf") || item.LastError.Contains("28000") ||
             item.LastError.Contains("28P01") || item.LastError.Contains("password authentication") ||
             item.LastError.Contains("Failed to connect") || item.LastError.Contains("connection refused") ||
             item.LastError.Contains("timeout") || item.LastError.Contains("Timeout") || item.LastError.Contains("timed out") ||
             item.LastError.Contains("no route") || item.LastError.Contains("network") || item.LastError.Contains("socket") ||
             item.LastError.Contains("no configured PostgreSQL host")));

    internal static bool IsConnectionError(string error) =>
        new[] { "pg_hba.conf", "28000", "28P01", "password authentication", "failed to connect", "connection refused", "timeout", "timed out", "no route", "network", "socket", "no configured PostgreSQL host" }
            .Any(marker => error.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
