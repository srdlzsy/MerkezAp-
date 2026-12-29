using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.Common;

// The SQL application lock belongs to the transaction, not to the request or DbContext.
internal sealed class MikroStockMovementLockMonitor : DbTransactionInterceptor
{
    private sealed record Owner(string Operation, int Session, ILogger Logger, long Started, IDisposable? Observation);
    private static readonly ConditionalWeakTable<DbTransaction, Owner> Owners = new();

    internal static void Track(DbTransaction transaction, string operation, int session, ILogger logger, IDisposable? observation = null)
    {
        if (!Owners.TryAdd(transaction, new Owner(operation, session, logger, Stopwatch.GetTimestamp(), observation)))
            observation?.Dispose();
    }

    private static void End(DbTransaction transaction, string outcome)
    {
        if (!Owners.TryGetValue(transaction, out var owner) || !Owners.Remove(transaction)) return;

        owner.Observation?.Dispose();
        var duration = Stopwatch.GetElapsedTime(owner.Started);
        if (duration.TotalSeconds >= 2)
            owner.Logger.LogWarning(
                "Mikro stok yazma kilidi uzun tutuldu. İşlem={Operation} SQL={Session} SüreMs={HeldMs:F0} Sonuç={Outcome}",
                owner.Operation, owner.Session, duration.TotalMilliseconds, outcome);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        End(transaction, "Commit");

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
        End(transaction, "Rollback");

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionCommitted(transaction, eventData);
        return Task.CompletedTask;
    }

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TransactionRolledBack(transaction, eventData);
        return Task.CompletedTask;
    }
}
