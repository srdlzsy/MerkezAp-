using System.Data;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace FurpaMerkezApi.Infrastructure.Modules.Common;

internal static class MikroStockMovementBulkWriter
{
    // Mikro's trigger has a much cheaper single-row branch. Larger batches make
    // it scan and update the multi-million-row STOK_HAREKETLERI_OZET table by page.
    internal const int TriggerBatchSize = 1;
    internal const SqlBulkCopyOptions RequiredOptions =
        SqlBulkCopyOptions.CheckConstraints |
        SqlBulkCopyOptions.FireTriggers;

    public static Task WriteAsync(
        MikroWriteDbContext dbContext,
        IReadOnlyCollection<STOK_HAREKETLERI> movements,
        int timeoutSeconds,
        int lockWaitTimeoutSeconds,
        CancellationToken cancellationToken) =>
        WriteRowsAsync(dbContext, movements, timeoutSeconds, lockWaitTimeoutSeconds,
            "[dbo].[STOK_HAREKETLERI]", TriggerBatchSize, RequiredOptions, cancellationToken);

    internal static bool ShouldBulkWriteExtras(MikroWriteBatchingOptions options, bool bulkMovements, int count) =>
        bulkMovements && options.MovementExtraBulkEnabled &&
        count >= Math.Max(1, options.MovementExtraBulkThreshold);

    internal static Task WriteExtrasAsync(MikroWriteDbContext dbContext,
        IReadOnlyCollection<STOK_HAREKETLERI_EK> extras, MikroWriteBatchingOptions options,
        CancellationToken cancellationToken) =>
        WriteRowsAsync(dbContext, extras, options.BulkCopyTimeoutSeconds, options.LockWaitTimeoutSeconds,
            "[dbo].[STOK_HAREKETLERI_EK]", 100, RequiredOptions | SqlBulkCopyOptions.KeepNulls, cancellationToken);

    private static async Task WriteRowsAsync<T>(MikroWriteDbContext dbContext, IReadOnlyCollection<T> movements,
        int timeoutSeconds, int lockWaitTimeoutSeconds, string destination, int batchSize,
        SqlBulkCopyOptions copyOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(movements);

        if (movements.Count == 0)
        {
            return;
        }

        if (!dbContext.Database.IsSqlServer())
        {
            throw new InvalidOperationException("Mikro stock movement bulk writing requires SQL Server.");
        }

        var connection = dbContext.Database.GetDbConnection() as SqlConnection
            ?? throw new InvalidOperationException("Mikro write connection is not a SQL Server connection.");
        var transaction = dbContext.Database.CurrentTransaction?.GetDbTransaction() as SqlTransaction
            ?? throw new InvalidOperationException("Mikro stock movement bulk writing requires an active SQL transaction.");

        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("Mikro stock movement bulk writing requires an open SQL connection.");
        }

        using var dataTable = BuildDataTable(dbContext, movements);
        await SetLockTimeoutAsync(
            connection,
            transaction,
            lockWaitTimeoutSeconds,
            cancellationToken);
        using var bulkCopy = new SqlBulkCopy(connection, copyOptions, transaction)
        {
            DestinationTableName = destination,
            BatchSize = batchSize,
            BulkCopyTimeout = Math.Clamp(timeoutSeconds, 1, 1_800)
        };

        foreach (DataColumn column in dataTable.Columns)
        {
            bulkCopy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await bulkCopy.WriteToServerAsync(dataTable, cancellationToken);
    }

    private static async Task SetLockTimeoutAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var timeoutMilliseconds = checked(Math.Clamp(timeoutSeconds, 1, 300) * 1000);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SET LOCK_TIMEOUT {timeoutMilliseconds};";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static DataTable BuildDataTable<T>(
        MikroWriteDbContext dbContext,
        IReadOnlyCollection<T> movements)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(movements);

        var entityType = dbContext.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} metadata was not found.");
        var storeObject = StoreObjectIdentifier.Table(
            entityType.GetTableName() ?? typeof(T).Name,
            entityType.GetSchema());
        var properties = entityType
            .GetProperties()
            .Where(property =>
                !property.IsShadowProperty() &&
                property.PropertyInfo is not null &&
                property.GetBeforeSaveBehavior() == PropertySaveBehavior.Save)
            .Select(property => new BulkProperty(
                property.GetColumnName(storeObject)
                    ?? throw new InvalidOperationException($"Column mapping was not found for {property.Name}."),
                Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType,
                property.PropertyInfo!))
            .ToArray();

        var table = new DataTable(entityType.GetTableName() ?? typeof(T).Name);
        foreach (var property in properties)
        {
            table.Columns.Add(property.ColumnName, property.DataType);
        }

        foreach (var movement in movements)
        {
            var row = table.NewRow();
            foreach (var property in properties)
            {
                row[property.ColumnName] = property.PropertyInfo.GetValue(movement) ?? DBNull.Value;
            }

            table.Rows.Add(row);
        }

        return table;
    }

    private sealed record BulkProperty(
        string ColumnName,
        Type DataType,
        System.Reflection.PropertyInfo PropertyInfo);
}
