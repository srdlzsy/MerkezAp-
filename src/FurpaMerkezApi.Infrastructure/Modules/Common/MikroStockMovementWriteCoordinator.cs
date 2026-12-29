using System.Data;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FurpaMerkezApi.Infrastructure.Modules.Common;

internal static class MikroStockMovementWriteCoordinator
{
    internal const string ResourceName = "Furpa:Mikro:STOK_HAREKETLERI:Write";

    public static async Task AcquireAsync(
        MikroWriteDbContext dbContext,
        MikroWriteBatchingOptions options,
        CancellationToken cancellationToken,
        [CallerFilePath] string caller = "",
        [CallerMemberName] string member = "")
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(options);

        if (!options.StockMovementWriteCoordinationEnabled)
        {
            return;
        }

        if (!dbContext.Database.IsSqlServer())
        {
            return;
        }

        var connection = dbContext.Database.GetDbConnection() as SqlConnection
            ?? throw new InvalidOperationException("Mikro write connection is not a SQL Server connection.");
        var transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction() as SqlTransaction
            ?? throw new InvalidOperationException("Mikro stock movement write coordination requires an active SQL transaction.");

        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("Mikro stock movement write coordination requires an open SQL connection.");
        }

        var timeoutMilliseconds = checked(
            Math.Clamp(options.StockMovementWriteCoordinationTimeoutSeconds, 5, 300) * 1000);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = Math.Clamp(
            options.StockMovementWriteCoordinationTimeoutSeconds + 5,
            10,
            305);
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = @lockTimeout,
                @DbPrincipal = 'public';
            SELECT @result;
            """;
        command.Parameters.Add(new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = ResourceName
        });
        command.Parameters.Add(new SqlParameter("@lockTimeout", SqlDbType.Int)
        {
            Value = timeoutMilliseconds
        });

        var operation = $"{Path.GetFileNameWithoutExtension(caller)}.{member}";
        var logger = dbContext.GetService<ILoggerFactory>().CreateLogger("Mikro.StockMovementWrite");
        var started = Stopwatch.GetTimestamp();
        var session = connection.ServerProcessId;
        int result;
        using (dbContext.WaitDiagnostics?.Watch(connection, operation + ".Kilit", null, true))
            result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        var elapsed = Stopwatch.GetElapsedTime(started);
        if (result < 0 || elapsed.TotalSeconds >= 1)
        {
            logger.LogWarning("Mikro stok yazma kilidi. İşlem={Operation} SQL={Session} BeklemeMs={WaitMs:F0} Sonuç={Result}",
                operation, session, elapsed.TotalMilliseconds, result);
        }
        ThrowIfAcquireFailed(result, options.StockMovementWriteCoordinationTimeoutSeconds);
        MikroStockMovementLockMonitor.Track(transaction, operation, session, logger,
            dbContext.WaitDiagnostics?.Watch(connection, operation, null, true));
    }

    internal static void ThrowIfAcquireFailed(int result, int timeoutSeconds)
    {
        if (result >= 0)
        {
            return;
        }

        if (result is -1 or -2 or -3)
        {
            throw new OperationConflictException(
                OperationConflictErrorCodes.MikroWriteQueueBusy,
                $"{OperationConflictMessages.MikroWriteQueueBusy} Bekleme siniri: {timeoutSeconds} saniye.",
                retryable: true);
        }

        throw new InvalidOperationException(
            $"Mikro stock movement write queue could not be acquired. SQL application lock result: {result}.");
    }
}
