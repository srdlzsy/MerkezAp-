using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FurpaMerkezApi.Infrastructure.Persistence.Mikro;

internal static class MikroQueryIsolation
{
    internal static Task<List<T>> ToCommittedListAsync<T>(
        this IQueryable<T> query, MikroDbContext db, CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlServer() && db.Database.CurrentTransaction is { } current)
        {
            if (current.GetDbTransaction().IsolationLevel == IsolationLevel.ReadUncommitted)
            {
                throw new InvalidOperationException("Sipariş, tamamlanmamış işlemleri okuyan bir işlem içinde alınamaz.");
            }

            return query.ToListAsync(cancellationToken);
        }

        return db.WithIsolationAsync(IsolationLevel.ReadCommitted,
            () => query.ToListAsync(cancellationToken), cancellationToken);
    }

    internal static Task<T> WithIsolationAsync<T>(
        this MikroDbContext db, IsolationLevel isolation, Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        if (!db.Database.IsSqlServer())
        {
            return operation();
        }

        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // Keep the session open through disposal so a pooled connection never inherits
            // a report's dirty reads or a writer's range locking policy.
            var reset = isolation != IsolationLevel.ReadCommitted;
            if (reset)
            {
                await db.Database.OpenConnectionAsync(cancellationToken);
            }

            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(isolation, cancellationToken);
                var result = await operation();
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            finally
            {
                if (reset)
                {
                    var connection = (SqlConnection)db.Database.GetDbConnection();
                    try
                    {
                        if (connection.State == ConnectionState.Open)
                        {
                            await using var command = connection.CreateCommand();
                            command.CommandText = "SET TRANSACTION ISOLATION LEVEL READ COMMITTED";
                            await command.ExecuteNonQueryAsync(CancellationToken.None);
                        }
                    }
                    catch
                    {
                        SqlConnection.ClearPool(connection);
                        throw;
                    }
                    finally
                    {
                        await db.Database.CloseConnectionAsync();
                    }
                }
            }
        });
    }
}
