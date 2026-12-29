using System.Data;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.Common;

// Only the observer opens a connection. It never borrows the application's transaction or timeout.
public sealed class MikroWaitDiagnostics(
    string readConnection,
    string writeConnection,
    IOptionsMonitor<DatabaseMonitoringOptions> options,
    ILogger<MikroWaitDiagnostics> logger)
{
    private readonly SemaphoreSlim slots = new(2, 2);
    private long nextFailureLog;

    internal IDisposable? WatchRead(MikroDbContext context, string operation, int warehouseNo)
    {
        if (!context.Database.IsSqlServer() || context.Database.GetDbConnection() is not SqlConnection sql)
            return null;
        return Watch(sql, operation, warehouseNo, false);
    }

    internal IDisposable? Watch(SqlConnection connection, string operation, int? warehouseNo, bool write)
    {
        try
        {
            return options.CurrentValue.Enabled
                ? new Observation(this, connection, operation, warehouseNo, write)
                : null;
        }
        catch (Exception error)
        {
            LogFailure(error);
            return null;
        }
    }

    private sealed class Observation : IDisposable
    {
        private readonly SqlConnection connection;
        private readonly bool write;
        private readonly Timer timer;
        private readonly int threshold;
        private int session;
        private int sampled;

        internal Observation(MikroWaitDiagnostics owner, SqlConnection connection, string operation,
            int? warehouseNo, bool write)
        {
            this.connection = connection;
            this.write = write;
            threshold = write ? 5000 : 2000;
            timer = new Timer(state =>
            {
                var spid = Volatile.Read(ref session);
                if (spid > 0 && Interlocked.Exchange(ref sampled, 1) == 0)
                    _ = owner.SampleAsync(spid, operation, warehouseNo, write, this);
            });
            connection.StateChange += OnStateChange;
            if (connection.State == ConnectionState.Open) Start();
        }

        internal bool IsCurrent(int spid) => Volatile.Read(ref session) == spid;

        private void Start()
        {
            if (Volatile.Read(ref sampled) != 0) return;
            try
            {
                Volatile.Write(ref session, connection.ServerProcessId);
                timer.Change(threshold, Timeout.Infinite);
            }
            catch (InvalidOperationException)
            {
                // The connection may already have closed while handling an earlier error.
                Dispose();
            }
        }

        private void OnStateChange(object sender, StateChangeEventArgs args)
        {
            if (args.CurrentState == ConnectionState.Open) Start();
            else if (write) Dispose();
            else
            {
                Volatile.Write(ref session, 0);
                timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref sampled, 1);
            Volatile.Write(ref session, 0);
            connection.StateChange -= OnStateChange;
            timer.Dispose();
        }
    }

    private async Task SampleAsync(int session, string operation, int? warehouseNo, bool write, Observation observation)
    {
        if (!slots.Wait(0)) return;
        try
        {
            if (!observation.IsCurrent(session) || !options.CurrentValue.Enabled) return;
            var builder = new SqlConnectionStringBuilder(write ? writeConnection : readConnection)
            {
                ApplicationName = "FurpaMerkezApi.WaitDiagnostics", Enlist = false, ConnectTimeout = 2,
                MinPoolSize = 0, MaxPoolSize = 2, ConnectRetryCount = 0
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await using var observer = new SqlConnection(builder.ConnectionString);
            await observer.OpenAsync(timeout.Token);
            if (!observation.IsCurrent(session)) return;
            await using var cmd = observer.CreateCommand();
            cmd.CommandTimeout = 2;
            cmd.CommandText = SnapshotSql;
            cmd.Parameters.Add("@session", SqlDbType.Int).Value = session;
            await using var row = await cmd.ExecuteReaderAsync(CommandBehavior.SingleRow, timeout.Token);
            if (!await row.ReadAsync(timeout.Token) || !observation.IsCurrent(session)) return;
            logger.LogWarning(
                "Mikro SQL bekleme örneği. İşlem={Operation} Depo={WarehouseNo} SQL={Session} Komut={Command} " +
                "Kaynak={Source} SüreMs={ElapsedMs} Bekleme={WaitType} BeklemeMs={WaitMs} " +
                "EngelleyenSQL={Blocker} Uygulama={Program} Bilgisayar={Host} CPUms={CpuMs} Okuma={Reads} MantıksalOkuma={LogicalReads}",
                operation, warehouseNo, session, row["command"], row["source_name"], row["total_elapsed_time"],
                row["wait_type"], row["wait_time"], row["blocking_session_id"], row["program_name"],
                row["host_name"], row["cpu_time"], row["reads"], row["logical_reads"]);
        }
        catch (Exception error)
        {
            LogFailure(error);
        }
        finally
        {
            slots.Release();
        }
    }

    private void LogFailure(Exception error)
    {
        var now = Environment.TickCount64;
        var next = Interlocked.Read(ref nextFailureLog);
        if (now >= next && Interlocked.CompareExchange(ref nextFailureLog, now + 60000, next) == next)
            logger.LogInformation("Mikro bekleme örneği alınamadı. Tür={Type} SqlNo={Number}",
                error.GetType().Name, (error as SqlException)?.Number);
    }

    // Return only known table names, never command text, parameter values or connection strings.
    internal const string SnapshotSql = """
        SET LOCK_TIMEOUT 500;
        SET DEADLOCK_PRIORITY LOW;
        SELECT r.command, r.total_elapsed_time, r.wait_type, r.wait_time, r.blocking_session_id,
               REPLACE(REPLACE(b.program_name, CHAR(13), ' '), CHAR(10), ' ') AS program_name,
               REPLACE(REPLACE(b.host_name, CHAR(13), ' '), CHAR(10), ' ') AS host_name,
               r.cpu_time, r.reads, r.logical_reads,
               CASE WHEN t.text LIKE '%sp_getapplock%' THEN 'sp_getapplock'
                    WHEN t.text LIKE '%STOK_HAREKETLERI_EK%' THEN 'STOK_HAREKETLERI_EK'
                    WHEN t.text LIKE '%STOK_HAREKETLERI%' THEN 'STOK_HAREKETLERI'
                    WHEN t.text LIKE '%STOKLAR%' THEN 'STOKLAR'
                    WHEN t.text LIKE '%BARKOD_TANIMLARI%' THEN 'BARKOD_TANIMLARI'
                    ELSE '-' END AS source_name
        FROM sys.dm_exec_requests r
        LEFT JOIN sys.dm_exec_sessions b ON b.session_id = r.blocking_session_id
        OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) t
        WHERE r.session_id = @session AND r.database_id = DB_ID() AND r.session_id <> @@SPID
        ORDER BY r.wait_time DESC, r.total_elapsed_time DESC;
        """;
}
