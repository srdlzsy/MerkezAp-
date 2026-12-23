using System.Data;
using System.Data.Common;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal static class TrendyolGoBatchProcessingLock
{
    private static readonly SemaphoreSlim[] LocalLocks = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static readonly SemaphoreSlim[] BranchPosLocks = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static readonly SemaphoreSlim[] MaintenanceLocks = [new(1, 1)];

    internal static Task<Lease?> TryAcquireAsync(AuthDbContext db, Guid taskId, CancellationToken cancellationToken) =>
        TryAcquireCoreAsync(db, $"FurpaMerkezApi:TrendyolBatch:{taskId:N}", taskId.GetHashCode(), LocalLocks, cancellationToken);

    internal static Task<Lease?> TryAcquireBranchPosAsync(AuthDbContext db, int warehouseNo, CancellationToken cancellationToken) =>
        TryAcquireCoreAsync(db, $"FurpaMerkezApi:TrendyolBranchPos:{warehouseNo}", warehouseNo, BranchPosLocks, cancellationToken);

    internal static Task<Lease?> TryAcquireMaintenanceAsync(AuthDbContext db, CancellationToken cancellationToken) =>
        TryAcquireCoreAsync(db, "FurpaMerkezApi:TrendyolQueueMaintenance", 0, MaintenanceLocks, cancellationToken);

    private static async Task<Lease?> TryAcquireCoreAsync(AuthDbContext db, string resource, int partitionKey,
        SemaphoreSlim[] locks, CancellationToken cancellationToken)
    {
        var local = locks[(uint)partitionKey % (uint)locks.Length];
        if (!await local.WaitAsync(0, cancellationToken)) return null;
        if (!db.Database.IsSqlServer()) return new Lease(local, null, false, string.Empty, cancellationToken);

        var connection = db.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;
        try
        {
            if (closeConnection) await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 5;
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = @resource,
                    @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
                SELECT @result;
                """;
            AddResource(command, resource);
            var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (result >= 0)
            {
                var lease = new Lease(local, connection, closeConnection, resource, cancellationToken);
                lease.ObserveConnection();
                return lease;
            }
            if (result != -1) throw new InvalidOperationException($"Trendyol batch lock failed: {result}.");
            if (closeConnection) await connection.CloseAsync();
            local.Release();
            return null;
        }
        catch
        {
            try
            {
                if (closeConnection) await connection.CloseAsync();
            }
            finally { local.Release(); }
            throw;
        }
    }

    private static void AddResource(DbCommand command, string resource)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resource";
        parameter.DbType = DbType.String;
        parameter.Value = resource;
        command.Parameters.Add(parameter);
    }

    internal sealed class Lease(
        SemaphoreSlim local, DbConnection? connection, bool closeConnection, string resource, CancellationToken stoppingToken) : IAsyncDisposable
    {
        private readonly CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        public CancellationToken Token => lifetime.Token;

        internal void ObserveConnection()
        {
            if (connection is not null) connection.StateChange += OnConnectionStateChanged;
        }

        private void OnConnectionStateChanged(object? sender, StateChangeEventArgs change)
        {
            if (change.OriginalState == ConnectionState.Open && change.CurrentState != ConnectionState.Open)
                lifetime.Cancel();
        }

        public async ValueTask DisposeAsync()
        {
            if (connection is not null) connection.StateChange -= OnConnectionStateChanged;
            try
            {
                if (connection?.State == ConnectionState.Open)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandTimeout = 5;
                    command.CommandText = "EXEC sys.sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';";
                    AddResource(command, resource);
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
            finally
            {
                try
                {
                    if (closeConnection && connection is not null) await connection.CloseAsync();
                }
                finally
                {
                    lifetime.Dispose();
                    local.Release();
                }
            }
        }
    }
}
