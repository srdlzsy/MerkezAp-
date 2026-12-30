using System.Diagnostics;
using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal sealed class TrendyolGoBranchPosPriceSyncService(
    AuthDbContext authDbContext,
    FurpaDbContext furpaDbContext,
    IClock clock,
    IOptionsMonitor<TrendyolGoOptions> options,
    TrendyolGoRuntimeSettingsProvider runtimeSettingsProvider,
    ILogger<TrendyolGoBranchPosPriceSyncService> logger) : ITrendyolGoDirectPosWriter
{
    public async Task EnqueueAsync(long storeId, int warehouseNo, IReadOnlyCollection<BranchPosPriceItem> items, CancellationToken cancellationToken)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        if (!runtime.BranchPosPriceSyncEnabled || items.Count == 0)
        {
            return;
        }

        try
        {
            await EnqueueCoreAsync(storeId, warehouseNo, items, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Branch POS price synchronization could not be queued. StoreId={StoreId}, WarehouseNo={WarehouseNo}", storeId, warehouseNo);
        }
    }

    public async Task<bool> EnqueueRequiredAsync(
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<BranchPosPriceItem> items,
        CancellationToken cancellationToken)
    {
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        if (!runtime.BranchPosPriceSyncEnabled || items.Count == 0)
        {
            return false;
        }

        await EnqueueCoreAsync(storeId, warehouseNo, items, cancellationToken);
        return true;
    }

    // A source batch has at most one POS delivery. Persist both states in the processor's
    // single SaveChanges transaction. The existing primary key also protects concurrent retries.
    internal async Task<bool> StageForBatchAsync(TrendyolGoBatchFollowUpTask source,
        IReadOnlyCollection<BranchPosPriceItem> items, CancellationToken token)
    {
        if (items.Count == 0 || !await runtimeSettingsProvider.GetBranchPosPriceSyncEnabledAsync(token))
            return false;
        if (await authDbContext.TrendyolGoBranchPosPriceSyncTasks.AnyAsync(item => item.Id == source.Id, token))
            return true;
        await StageAsync(source.Id, source.StoreId, source.WarehouseNo, items, token);
        return true;
    }

    private async Task EnqueueCoreAsync(
        long storeId,
        int warehouseNo,
        IReadOnlyCollection<BranchPosPriceItem> items,
        CancellationToken cancellationToken)
    {
        using var persistenceTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        persistenceTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        await StageAsync(Guid.NewGuid(), storeId, warehouseNo, items, persistenceTimeout.Token);
        await authDbContext.SaveChangesAsync(persistenceTimeout.Token);
    }

    private async Task StageAsync(Guid id, long storeId, int warehouseNo,
        IReadOnlyCollection<BranchPosPriceItem> items, CancellationToken token)
    {
        var task = new TrendyolGoBranchPosPriceSyncTask(id, storeId, warehouseNo, SerializeItems(items), clock.UtcNow);
        var cooldown = await GetBranchCooldownAsync(warehouseNo, token);
        if (cooldown.HasValue) task.PostponeUntil(cooldown.Value);
        authDbContext.TrendyolGoBranchPosPriceSyncTasks.Add(task);
    }

    internal static string SerializeItems(IReadOnlyCollection<BranchPosPriceItem> items)
    {
        // Preserve the array contract for existing POS consumers. SQL reads the two counters
        // from the first row instead of enumerating every item on every dashboard request.
        var blocked = items.Count(item => item.SalesBlocked != 0);
        return JsonSerializer.Serialize(items.Select((item, index) => index == 0
            ? item with { ItemCount = items.Count, BlockedItemCount = blocked } : item));
    }

    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var config = options.CurrentValue.BranchPosPriceSync;
        var runtime = await runtimeSettingsProvider.GetAsync(cancellationToken);
        if (!runtime.BranchPosPriceSyncEnabled)
        {
            return 0;
        }

        var now = clock.UtcNow;
        var cooldowns = TrendyolGoBranchPosFailure.ConnectionCooldowns(authDbContext.TrendyolGoBranchPosPriceSyncTasks, now)
            .Where(_ => config.BranchFailureCooldownEnabled);
        var ready = authDbContext.TrendyolGoBranchPosPriceSyncTasks
            .AsNoTracking()
            .Where(item =>
                (item.Status == TrendyolGoBranchPosPriceSyncStatus.Pending ||
                 item.Status == TrendyolGoBranchPosPriceSyncStatus.Processing) &&
                item.NextAttemptAtUtc <= now &&
                !cooldowns.Any(other => other.WarehouseNo == item.WarehouseNo));
        var branches = await ready.GroupBy(item => item.WarehouseNo)
            .Select(group => new { WarehouseNo = group.Key, CreatedAtUtc = group.Min(item => item.CreatedAtUtc) })
            .OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.WarehouseNo).Take(20)
            .ToArrayAsync(cancellationToken);
        foreach (var branch in branches)
        {
            await using var lease = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(
                authDbContext, branch.WarehouseNo, cancellationToken);
            if (lease is null) continue;
            var cooldown = await GetBranchCooldownAsync(branch.WarehouseNo, lease.Token);
            if (cooldown > clock.UtcNow) continue;
            var candidate = await ready.Where(item => item.WarehouseNo == branch.WarehouseNo)
                .OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id)
                .Select(item => new { item.Id, item.Status }).FirstOrDefaultAsync(lease.Token);
            if (candidate is null) continue;
            var processed = await ProcessClaimedAsync(candidate.Id, candidate.Status, config, lease.Token);
            if (processed != 0) return processed;
        }
        return 0;
    }

    private Task<DateTime?> GetBranchCooldownAsync(int warehouseNo, CancellationToken cancellationToken) =>
        !options.CurrentValue.BranchPosPriceSync.BranchFailureCooldownEnabled ? Task.FromResult<DateTime?>(null) :
        TrendyolGoBranchPosFailure.ConnectionCooldowns(authDbContext.TrendyolGoBranchPosPriceSyncTasks, clock.UtcNow)
            .Where(item => item.WarehouseNo == warehouseNo)
            .MaxAsync(item => (DateTime?)item.NextAttemptAtUtc, cancellationToken);

    private async Task<int> ProcessClaimedAsync(Guid taskId, TrendyolGoBranchPosPriceSyncStatus expectedStatus,
        TrendyolGoBranchPosPriceSyncOptions config, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var leaseExpiresAtUtc = now.AddSeconds(Math.Clamp(config.CommandTimeoutSeconds, 30, 120) + 60);
        var claimed = await authDbContext.TrendyolGoBranchPosPriceSyncTasks
            .Where(item => item.Id == taskId && item.Status == expectedStatus && item.NextAttemptAtUtc <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, TrendyolGoBranchPosPriceSyncStatus.Processing)
                .SetProperty(item => item.NextAttemptAtUtc, leaseExpiresAtUtc), cancellationToken);
        if (claimed == 0)
        {
            return 0;
        }

        var task = await authDbContext.TrendyolGoBranchPosPriceSyncTasks
            .SingleAsync(item => item.Id == taskId, cancellationToken);

        string? endpoint = null;
        try
        {
            var host = await ResolveHostAsync(config, task.WarehouseNo, cancellationToken);
            if (string.IsNullOrWhiteSpace(host))
            {
                throw new InvalidOperationException($"Warehouse {task.WarehouseNo} has no configured PostgreSQL host.");
            }
            endpoint = $"{host}:{Math.Clamp(config.Port, 1, 65535)}";

            var items = JsonSerializer.Deserialize<BranchPosPriceItem[]>(task.PayloadJson)
                ?? throw new InvalidOperationException("Branch POS price task payload is invalid.");
            var started = Stopwatch.GetTimestamp();
            var written = await WriteToPosAsync(config, host, task.WarehouseNo, task.Id, task.CreatedAtUtc, items, cancellationToken);
            var elapsed = Stopwatch.GetElapsedTime(started);
            var compact = options.CurrentValue.QueueMaintenance.Enabled;
            items[0] = items[0] with { WrittenItemCount = written };
            task.MarkSucceeded(clock.UtcNow, compact ? null : SerializeItems(items));
            if (compact)
                task.CompactSucceededPayload(items.Length, items.Count(item => item.SalesBlocked != 0), written);
            await authDbContext.SaveChangesAsync(cancellationToken);
            logger.LogInformation(
                "Branch POS price synchronization completed. WarehouseNo={WarehouseNo}, TaskId={TaskId}, ItemCount={ItemCount}, WrittenItemCount={WrittenItemCount}, BatchSize={BatchSize}, PosElapsedMs={PosElapsedMs}",
                task.WarehouseNo, task.Id, items.Length, written, BatchSize(config), (long)elapsed.TotalMilliseconds);
            return items.Length;
        }
        // A committed POS write with a failed acknowledgement must retain the original payload.
        // Leave the processing lease in SQL to expire instead of persisting a compacted retry.
        catch (Exception exception) when (task.Status != TrendyolGoBranchPosPriceSyncStatus.Succeeded &&
            (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            var failureTime = clock.UtcNow;
            var error = endpoint is null ? exception.Message : $"POS hedefi {endpoint}; {exception.Message}";
            var repeatedConnectionFailure = task.AttemptCount > 0 &&
                TrendyolGoBranchPosFailure.IsConnectionError(error) &&
                string.Equals(task.LastError, error[..Math.Min(error.Length, 2000)], StringComparison.Ordinal);
            var maxAttempts = Math.Clamp(config.MaxAttempts, 1, 100);
            if (task.AttemptCount + 1 >= maxAttempts)
            {
                task.MarkFailed(error, failureTime);
            }
            else
            {
                var retryDelay = Math.Clamp(config.RetryDelaySeconds, 30, 3600);
                task.ScheduleRetry(error, failureTime.AddSeconds(retryDelay));
            }
            if (config.BranchFailureCooldownEnabled && TrendyolGoBranchPosFailure.IsConnectionError(error))
                task.PostponeUntil(failureTime.AddSeconds(Math.Clamp(config.BranchFailureCooldownSeconds, 30, 3600)));
            await authDbContext.SaveChangesAsync(cancellationToken);
            if (task.Status == TrendyolGoBranchPosPriceSyncStatus.Failed)
            {
                logger.LogError(
                    exception,
                    "Branch POS price synchronization stopped after {AttemptCount} attempts. WarehouseNo={WarehouseNo}, TaskId={TaskId}",
                    task.AttemptCount,
                    task.WarehouseNo,
                    task.Id);
            }
            else if (repeatedConnectionFailure)
            {
                logger.LogDebug("Branch POS retry deferred for unchanged connection failure. Attempt={AttemptCount}, WarehouseNo={WarehouseNo}, TaskId={TaskId}",
                    task.AttemptCount, task.WarehouseNo, task.Id);
            }
            else
            {
                logger.LogWarning(
                    exception,
                    "Branch POS price synchronization failed and will retry. Attempt={AttemptCount}/{MaxAttempts}, WarehouseNo={WarehouseNo}, TaskId={TaskId}",
                    task.AttemptCount,
                    maxAttempts,
                    task.WarehouseNo,
                    task.Id);
            }
            // The task was claimed and its retry/failure state was persisted. Let the
            // worker continue draining other branches in the same cycle.
            return 1;
        }
    }

    public async Task WriteDirectAsync(int warehouseNo, DateTime submittedAtUtc, BranchPosPriceItem[] items, CancellationToken token)
    {
        var config = options.CurrentValue.BranchPosPriceSync;
        if (!config.Enabled) throw new InvalidOperationException("Şube kasa aktarımı kapalı.");
        var host = await ResolveHostAsync(config, warehouseNo, token);
        if (string.IsNullOrWhiteSpace(host)) throw new InvalidOperationException("Şube kasa adresi tanımlı değil.");
        await WriteToPosAsync(config, host, warehouseNo, Guid.NewGuid(), submittedAtUtc, items, token);
    }

    internal static async Task<int> WriteToPosAsync(TrendyolGoBranchPosPriceSyncOptions config, string host,
        int warehouseNo, Guid taskId, DateTime createdAtUtc, BranchPosPriceItem[] items, CancellationToken cancellationToken)
    {
        if (items.Length == 0)
        {
            throw new InvalidOperationException("Branch POS price task has no items.");
        }

        if (items.Any(x => x.UnitPointer != 1))
            throw new InvalidOperationException("Ana birim dışında fiyat içeren eski kasa görevi. Birim eşleşmesini kontrol edin.");

        var connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = Math.Clamp(config.Port, 1, 65535),
            Database = config.Database.Trim(),
            Username = config.Username.Trim(),
            Password = config.Password,
            SslMode = SslMode.Disable,
            Timeout = Math.Clamp(config.ConnectionTimeoutSeconds, 1, 60),
            CommandTimeout = Math.Clamp(config.CommandTimeoutSeconds, 1, 120),
            Pooling = true
        }.ConnectionString;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var distinctItems = items
            .GroupBy(item => new { item.StockCode, item.PriceListNo })
            .Select(group => group.Last())
            .OrderBy(item => item.StockCode, StringComparer.Ordinal)
            .ThenBy(item => item.PriceListNo)
            .ToArray();
        var written = 0;
        foreach (var batch in distinctItems.Chunk(BatchSize(config)))
        {
            await using var command = CreateUpsertCommand(connection, transaction, warehouseNo, batch, createdAtUtc);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            // Skip the lock statement. The second statement takes a fresh snapshot after any wait.
            if (!await reader.NextResultAsync(cancellationToken) || !await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Kasa yazım sonucu alınamadı.");
            written += reader.GetInt32(0);
        }

        await AdvanceOnlinePriceSyncKeyAsync(
            connection,
            transaction,
            taskId,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return written;
    }

    private async Task<string?> ResolveHostAsync(
        TrendyolGoBranchPosPriceSyncOptions config,
        int warehouseNo,
        CancellationToken cancellationToken)
    {
        var configured = ConfiguredHost(config, warehouseNo);
        return configured.Host ?? await furpaDbContext.BranchDetails
            .Where(item => item.BranchNo == warehouseNo)
            .Select(item => item.BranchIpAddress)
            .SingleOrDefaultAsync(cancellationToken);
    }

    internal static (string? Host, string Source) ConfiguredHost(TrendyolGoBranchPosPriceSyncOptions config, int warehouseNo)
    {
        if (config.WarehouseHosts.TryGetValue(warehouseNo.ToString(), out var host) && !string.IsNullOrWhiteSpace(host))
            return (host.Trim(), "Warehouse");
        return !string.IsNullOrWhiteSpace(config.Host) ? (config.Host.Trim(), "Shared") : (null, "Branch");
    }

    private static int BatchSize(TrendyolGoBranchPosPriceSyncOptions config) =>
        Math.Clamp(config.WriteBatchSize, 1, 250);

    // Lock the same keys in the same ordinal order as older writers. Keep the lock and
    // write as separate statements in one round-trip, even without a unique POS index.
    internal const string UpsertCommandText = """
        SELECT pg_advisory_xact_lock(
            hashtextextended(CONCAT(@sdp_depo_no, '|', k.code, '|', k.list_no, '|1'), 0))
        FROM unnest(@codes, @lists) WITH ORDINALITY AS k(code, list_no, seq)
        ORDER BY k.seq;

        WITH incoming AS
        (
            SELECT * FROM unnest(@codes, @lists, @units, @prices, @sales, @orders, @receipts,
                                 @price_versions, @warehouse_versions) WITH ORDINALITY
                AS i(code, list_no, unit_name, price, sales_block, order_block, receipt_block,
                     price_version, warehouse_version, seq)
        ),
        updated AS
        (
            UPDATE public.stoksatisfiyat AS p
            SET fiyati = CASE
                    WHEN sfiyat_lastup_date IS NULL OR i.price_version > sfiyat_lastup_date
                        THEN i.price ELSE fiyati END,
                sto_birim_ad = CASE
                    WHEN sfiyat_lastup_date IS NULL OR i.price_version > sfiyat_lastup_date
                        THEN i.unit_name ELSE sto_birim_ad END,
                sdp_satisdursun = CASE
                    WHEN sdp_lastup_date IS NULL OR i.warehouse_version > sdp_lastup_date
                        THEN i.sales_block ELSE sdp_satisdursun END,
                sdp_sipdursun = CASE
                    WHEN sdp_lastup_date IS NULL OR i.warehouse_version > sdp_lastup_date
                        THEN i.order_block ELSE sdp_sipdursun END,
                sdp_malkabuldursun = CASE
                    WHEN sdp_lastup_date IS NULL OR i.warehouse_version > sdp_lastup_date
                        THEN i.receipt_block ELSE sdp_malkabuldursun END,
                sfiyat_lastup_date = CASE
                    WHEN sfiyat_lastup_date IS NULL OR i.price_version > sfiyat_lastup_date
                        THEN i.price_version ELSE sfiyat_lastup_date END,
                sdp_lastup_date = CASE
                    WHEN sdp_lastup_date IS NULL OR i.warehouse_version > sdp_lastup_date
                        THEN i.warehouse_version ELSE sdp_lastup_date END
            FROM incoming i
            WHERE p.sdp_depo_no = @sdp_depo_no
              AND p.sfiyat_stokkod = i.code
              AND p.sfiyat_listesirano = i.list_no
              AND p.fiyat_tip_kodu = 1
              AND (sfiyat_lastup_date IS NULL OR i.price_version > sfiyat_lastup_date
                   OR sdp_lastup_date IS NULL OR i.warehouse_version > sdp_lastup_date)
            RETURNING i.seq
        ),
        inserted AS
        (
            INSERT INTO public.stoksatisfiyat (
                sdp_depo_no, sfiyat_stokkod, sfiyat_listesirano,
                sto_birim_ad, fiyati, sdp_satisdursun, sdp_sipdursun,
                sdp_malkabuldursun, sfiyat_lastup_date, sdp_lastup_date, fiyat_tip_kodu
            )
            SELECT @sdp_depo_no, i.code, i.list_no, i.unit_name, i.price, i.sales_block,
                   i.order_block, i.receipt_block, i.price_version, i.warehouse_version, 1
            FROM incoming i
            WHERE NOT EXISTS
            (
                SELECT 1 FROM public.stoksatisfiyat p
                WHERE p.sdp_depo_no = @sdp_depo_no
                  AND p.sfiyat_stokkod = i.code
                  AND p.sfiyat_listesirano = i.list_no
                  AND p.fiyat_tip_kodu = 1
            )
            RETURNING 1
        )
        SELECT ((SELECT COUNT(DISTINCT seq) FROM updated) + (SELECT COUNT(*) FROM inserted))::int;
        """;

    internal const string AdvanceSyncKeyCommandText = """
        INSERT INTO public.sync (sync_type, sync_key, created_at, updated_at)
        VALUES ('online_satis_fiyatlari_sync', @sync_key, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
        ON CONFLICT (sync_type) DO UPDATE
        SET sync_key = EXCLUDED.sync_key,
            updated_at = CURRENT_TIMESTAMP;
        """;

    private static NpgsqlCommand CreateUpsertCommand(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        int warehouseNo,
        BranchPosPriceItem[] items,
        DateTime taskCreatedAtUtc)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = UpsertCommandText;
        command.Parameters.AddWithValue("sdp_depo_no", warehouseNo);
        command.Parameters.AddWithValue("codes", items.Select(x => x.StockCode).ToArray());
        command.Parameters.AddWithValue("lists", items.Select(x => x.PriceListNo).ToArray());
        command.Parameters.AddWithValue("units", items.Select(x => x.UnitName).ToArray());
        command.Parameters.AddWithValue("prices", items.Select(x => x.Price).ToArray());
        command.Parameters.AddWithValue("sales", items.Select(x => x.SalesBlocked).ToArray());
        command.Parameters.AddWithValue("orders", items.Select(x => x.OrderBlocked).ToArray());
        command.Parameters.AddWithValue("receipts", items.Select(x => x.GoodsAcceptanceBlocked).ToArray());
        command.Parameters.AddWithValue("price_versions",
            items.Select(x => ResolveSourceVersion(x.PriceUpdatedAtUtc, taskCreatedAtUtc)).ToArray());
        command.Parameters.AddWithValue("warehouse_versions",
            items.Select(x => ResolveSourceVersion(x.WarehouseUpdatedAtUtc, taskCreatedAtUtc)).ToArray());
        return command;
    }

    private static async Task AdvanceOnlinePriceSyncKeyAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid taskId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = AdvanceSyncKeyCommandText;
        command.Parameters.AddWithValue("sync_key", $"FurpaMerkezApi_{taskId:N}");
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static DateTime ResolveSourceVersion(DateTime? sourceUpdatedAtUtc, DateTime taskCreatedAtUtc) =>
        NormalizeUtc(sourceUpdatedAtUtc ?? taskCreatedAtUtc);

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
}

internal sealed record BranchPosPriceItem(
    string StockCode,
    decimal Price,
    int UnitPointer,
    string UnitName,
    int SalesBlocked,
    int OrderBlocked,
    int GoodsAcceptanceBlocked,
    DateTime? PriceUpdatedAtUtc,
    DateTime? WarehouseUpdatedAtUtc,
    int PriceListNo)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ItemCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? BlockedItemCount { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? WrittenItemCount { get; init; }
}
