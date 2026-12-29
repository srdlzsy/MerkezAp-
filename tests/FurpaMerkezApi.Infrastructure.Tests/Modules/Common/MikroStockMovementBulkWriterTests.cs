using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Common;

public sealed class MikroStockMovementBulkWriterTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    public void BuildDataTable_MapsWholeDocumentAndUsesSingleRowTriggerBatches(int lineCount)
    {
        using var dbContext = CreateDbContext();
        var movements = Enumerable.Range(0, lineCount)
            .Select(CreateMovement)
            .ToArray();

        using var table = MikroStockMovementBulkWriter.BuildDataTable(dbContext, movements);

        Assert.Equal(lineCount, table.Rows.Count);
        Assert.Equal(
            typeof(STOK_HAREKETLERI).GetProperties().Length,
            table.Columns.Count);
        Assert.Equal(1, MikroStockMovementBulkWriter.TriggerBatchSize);

        for (var rowNo = 0; rowNo < lineCount; rowNo++)
        {
            Assert.Equal(movements[rowNo].sth_Guid, table.Rows[rowNo][nameof(STOK_HAREKETLERI.sth_Guid)]);
            Assert.Equal(rowNo, table.Rows[rowNo][nameof(STOK_HAREKETLERI.sth_satirno)]);
            Assert.Equal("F110", table.Rows[rowNo][nameof(STOK_HAREKETLERI.sth_evrakno_seri)]);
            Assert.Equal("FR-BULK-TEST", table.Rows[rowNo][nameof(STOK_HAREKETLERI.sth_eticaret_kanal_kodu)]);
        }
    }

    [Theory]
    [InlineData(17, 2, 6, 0, "F110")]
    [InlineData(13, 0, 0, 0, "A110")]
    [InlineData(1, 1, 0, 1, "F110")]
    public void BuildDataTable_PreservesFlowSpecificMovementFields(
        byte documentType,
        byte movementType,
        byte movementGenre,
        byte returnType,
        string documentSerie)
    {
        using var dbContext = CreateDbContext();
        var movements = Enumerable.Range(0, 3)
            .Select(rowNo => CreateMovementForFlow(
                rowNo,
                documentType,
                movementType,
                movementGenre,
                returnType,
                documentSerie))
            .ToArray();

        using var table = MikroStockMovementBulkWriter.BuildDataTable(dbContext, movements);

        Assert.Equal(3, table.Rows.Count);
        for (var rowNo = 0; rowNo < movements.Length; rowNo++)
        {
            var row = table.Rows[rowNo];
            Assert.Equal(documentType, row[nameof(STOK_HAREKETLERI.sth_evraktip)]);
            Assert.Equal(movementType, row[nameof(STOK_HAREKETLERI.sth_tip)]);
            Assert.Equal(movementGenre, row[nameof(STOK_HAREKETLERI.sth_cins)]);
            Assert.Equal(returnType, row[nameof(STOK_HAREKETLERI.sth_normal_iade)]);
            Assert.Equal(documentSerie, row[nameof(STOK_HAREKETLERI.sth_evrakno_seri)]);
            Assert.Equal(rowNo, row[nameof(STOK_HAREKETLERI.sth_satirno)]);
        }
    }

    [Fact]
    public void RequiredOptions_PreserveMikroTriggerAndConstraintsWithoutTableLock()
    {
        var options = MikroStockMovementBulkWriter.RequiredOptions;

        Assert.True(options.HasFlag(SqlBulkCopyOptions.FireTriggers));
        Assert.True(options.HasFlag(SqlBulkCopyOptions.CheckConstraints));
        Assert.False(options.HasFlag(SqlBulkCopyOptions.TableLock));
        Assert.False(options.HasFlag(SqlBulkCopyOptions.UseInternalTransaction));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void WriteCoordinator_AcceptsSuccessfulApplicationLockResults(int result) =>
        MikroStockMovementWriteCoordinator.ThrowIfAcquireFailed(result, 120);

    [Fact]
    public void WriteCoordinator_MapsApplicationLockTimeoutToRetryableQueueConflict()
    {
        var exception = Assert.Throws<FurpaMerkezApi.Application.Common.Errors.OperationConflictException>(() =>
            MikroStockMovementWriteCoordinator.ThrowIfAcquireFailed(-1, 120));

        Assert.Equal(
            FurpaMerkezApi.Application.Common.Errors.OperationConflictErrorCodes.MikroWriteQueueBusy,
            exception.ErrorCode);
        Assert.True(exception.Retryable);
        Assert.Contains("120", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-999)]
    public void WriteCoordinator_RejectsOtherApplicationLockFailures(int result)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            MikroStockMovementWriteCoordinator.ThrowIfAcquireFailed(result, 120));

        Assert.Contains(result.ToString(), exception.Message, StringComparison.Ordinal);
    }

    [MikroBulkSqlServerTheory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    public async Task WriteAsync_WritesSingleRowTriggerBatchesAndRollsBack(int lineCount)
    {
        var connectionString = Environment.GetEnvironmentVariable("FURPA_MIKRO_BULK_TEST_CONNECTION")!;
        var options = new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        await using var dbContext = new MikroWriteDbContext(options);
        var template = await dbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .Where(movement =>
                movement.sth_iptal == false &&
                movement.sth_evraktip == 17 &&
                movement.sth_tip == 2 &&
                movement.sth_cins == 6)
            .OrderByDescending(movement => movement.sth_create_date)
            .FirstAsync();
        var documentSerie = "BTST";
        var documentOrderNo = Random.Shared.Next(1_500_000_000, 2_000_000_000);
        var traceKey = "FR" + Guid.NewGuid().ToString("N")[..22];
        var movements = Enumerable.Range(0, lineCount)
            .Select(rowNo => CloneForTest(
                template,
                documentSerie,
                documentOrderNo,
                traceKey,
                rowNo))
            .ToArray();

        await dbContext.Database.OpenConnectionAsync();
        await using var transaction = await dbContext.Database.BeginTransactionAsync();
        var probeSuffix = Guid.NewGuid().ToString("N");
        var probeTableName = $"__FurpaBulkProbe_{probeSuffix}";
        var probeTriggerName = $"__FurpaBulkTrigger_{probeSuffix}";

        try
        {
            await CreateTriggerProbeAsync(dbContext, probeTableName, probeTriggerName);
            await MikroStockMovementBulkWriter.WriteAsync(
                dbContext,
                movements,
                timeoutSeconds: 300,
                lockWaitTimeoutSeconds: 30,
                CancellationToken.None);

            var insertedLineCount = await dbContext.STOK_HAREKETLERIs
                .AsNoTracking()
                .CountAsync(movement =>
                    movement.sth_evrakno_seri == documentSerie &&
                    movement.sth_evrakno_sira == documentOrderNo &&
                    movement.sth_eticaret_kanal_kodu == traceKey);
            var probe = await ReadTriggerProbeAsync(dbContext, probeTableName);

            Assert.Equal(lineCount, insertedLineCount);
            Assert.Equal(lineCount, probe.ExecutionCount);
            Assert.Equal(lineCount, probe.InsertedLineCount);
        }
        finally
        {
            await transaction.RollbackAsync();
        }

        var persistedLineCount = await dbContext.STOK_HAREKETLERIs
            .AsNoTracking()
            .CountAsync(movement =>
                movement.sth_evrakno_seri == documentSerie &&
                movement.sth_evrakno_sira == documentOrderNo &&
                movement.sth_eticaret_kanal_kodu == traceKey);

        Assert.Equal(0, persistedLineCount);
    }

    [Fact]
    public void Extras_BulkRequiresOptInParentAndThreshold()
    {
        var options = new MikroWriteBatchingOptions { MovementExtraBulkEnabled = true };
        Assert.False(MikroStockMovementBulkWriter.ShouldBulkWriteExtras(new(), true, 120));
        Assert.False(MikroStockMovementBulkWriter.ShouldBulkWriteExtras(options, false, 120));
        Assert.False(MikroStockMovementBulkWriter.ShouldBulkWriteExtras(options, true, 29));
        Assert.True(MikroStockMovementBulkWriter.ShouldBulkWriteExtras(options, true, 30));
    }

    [SqlServerFact]
    public async Task Extras_KeepAllMappingsAndRollbackAcrossBatches()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString).Options);
        var create = db.Database.GenerateCreateScript().Split("\nGO", StringSplitOptions.RemoveEmptyEntries)
            .Single(sql => sql.Contains("CREATE TABLE [STOK_HAREKETLERI_EK]"));
        await db.Database.ExecuteSqlRawAsync(create);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.STOK_HAREKETLERI_EK ADD FutureColumn int NULL");
        var rows = Enumerable.Range(0, 131).Select(_ => AutomaticWarehouseOrderFactory.CreateMovementExtra(
            Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 12, 29))).ToArray();
        var options = new MikroWriteBatchingOptions { MovementExtraBulkEnabled = true };
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await MikroStockMovementBulkWriter.WriteExtrasAsync(db, rows, options, default);
            var actual = await db.STOK_HAREKETLERI_EKs.AsNoTracking().ToDictionaryAsync(x => x.sthek_Guid);
            Assert.Equal(rows.Length, actual.Count);
            foreach (var row in rows)
                foreach (var prop in typeof(STOK_HAREKETLERI_EK).GetProperties())
                    Assert.Equal(prop.GetValue(row), prop.GetValue(actual[row.sthek_Guid]));
            await tx.RollbackAsync();
        }
        Assert.Empty(await db.STOK_HAREKETLERI_EKs.ToArrayAsync());
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<SqlException>(() => MikroStockMovementBulkWriter.WriteExtrasAsync(
                db, rows.Append(rows[0]).ToArray(), options, default));
            await tx.RollbackAsync();
        }
        Assert.Empty(await db.STOK_HAREKETLERI_EKs.ToArrayAsync());
    }

    private static MikroWriteDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer("Server=(local);Database=MikroBulkWriterModelTest;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;

        return new MikroWriteDbContext(options);
    }

    private static STOK_HAREKETLERI CreateMovement(int rowNo) =>
        new()
        {
            sth_Guid = Guid.NewGuid(),
            sth_DBCno = 0,
            sth_create_date = new DateTime(2026, 10, 12, 10, 30, 0),
            sth_evraktip = 17,
            sth_tip = 2,
            sth_cins = 6,
            sth_evrakno_seri = "F110",
            sth_evrakno_sira = 1001,
            sth_satirno = rowNo,
            sth_stok_kod = $"STK-{rowNo:000}",
            sth_miktar = rowNo + 1,
            sth_birim_pntr = 1,
            sth_cikis_depo_no = 110,
            sth_giris_depo_no = 1,
            sth_nakliyedeposu = 116,
            sth_eticaret_kanal_kodu = "FR-BULK-TEST"
        };

    private static STOK_HAREKETLERI CreateMovementForFlow(
        int rowNo,
        byte documentType,
        byte movementType,
        byte movementGenre,
        byte returnType,
        string documentSerie)
    {
        var movement = CreateMovement(rowNo);
        movement.sth_evraktip = documentType;
        movement.sth_tip = movementType;
        movement.sth_cins = movementGenre;
        movement.sth_normal_iade = returnType;
        movement.sth_evrakno_seri = documentSerie;
        return movement;
    }

    private static STOK_HAREKETLERI CloneForTest(
        STOK_HAREKETLERI template,
        string documentSerie,
        int documentOrderNo,
        string traceKey,
        int rowNo)
    {
        var movement = new STOK_HAREKETLERI();
        foreach (var property in typeof(STOK_HAREKETLERI).GetProperties()
                     .Where(property => property.CanRead && property.CanWrite))
        {
            property.SetValue(movement, property.GetValue(template));
        }

        movement.sth_Guid = Guid.NewGuid();
        movement.sth_create_date = DateTime.Now;
        movement.sth_lastup_date = DateTime.Now;
        movement.sth_evrakno_seri = documentSerie;
        movement.sth_evrakno_sira = documentOrderNo;
        movement.sth_satirno = rowNo;
        movement.sth_eticaret_kanal_kodu = traceKey;
        return movement;
    }

    private static async Task CreateTriggerProbeAsync(
        MikroWriteDbContext dbContext,
        string tableName,
        string triggerName)
    {
        var connection = (SqlConnection)dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = (SqlTransaction?)dbContext.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = $"""
            CREATE TABLE [dbo].[{tableName}]
            (
                [InsertedLineCount] int NOT NULL
            );

            EXEC(N'
                CREATE TRIGGER [dbo].[{triggerName}]
                ON [dbo].[STOK_HAREKETLERI]
                AFTER INSERT
                AS
                BEGIN
                    SET NOCOUNT ON;
                    INSERT INTO [dbo].[{tableName}] ([InsertedLineCount])
                    SELECT COUNT(*) FROM inserted;
                END');
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(int ExecutionCount, int InsertedLineCount)> ReadTriggerProbeAsync(
        MikroWriteDbContext dbContext,
        string tableName)
    {
        var connection = (SqlConnection)dbContext.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = (SqlTransaction?)dbContext.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = $"""
            SELECT COUNT(*) AS ExecutionCount,
                   COALESCE(SUM([InsertedLineCount]), 0) AS InsertedLineCount
            FROM [dbo].[{tableName}];
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetInt32(0), reader.GetInt32(1));
    }
}

public sealed class MikroBulkSqlServerTheoryAttribute : TheoryAttribute
{
    public MikroBulkSqlServerTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("FURPA_MIKRO_BULK_TEST_CONNECTION")))
        {
            Skip = "Set FURPA_MIKRO_BULK_TEST_CONNECTION to a disposable Mikro test database.";
        }
    }
}
