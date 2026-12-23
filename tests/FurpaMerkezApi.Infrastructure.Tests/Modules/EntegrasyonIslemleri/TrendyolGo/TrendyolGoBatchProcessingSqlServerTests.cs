using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoBatchProcessingSqlServerTests
{
    [SqlServerFact]
    public async Task BranchLock_ExcludesOtherSqlSessions_ButNotOtherBranches()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var externalOwner = new SqlConnection(database.ConnectionString);
        await externalOwner.OpenAsync();
        await using var command = externalOwner.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = N'FurpaMerkezApi:TrendyolBranchPos:103',
                @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
            SELECT @result;
            """;
        Assert.True(Convert.ToInt32(await command.ExecuteScalarAsync()) >= 0);
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(database.ConnectionString).Options);
        Assert.Null(await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, 103, CancellationToken.None));
        await using var other = await TrendyolGoBatchProcessingLock.TryAcquireBranchPosAsync(db, 116, CancellationToken.None);
        Assert.NotNull(other);
    }

    [SqlServerFact]
    public async Task SessionLock_ExcludesAnotherSqlOwner_AndCancelsProcessingWhenConnectionCloses()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var otherOwner = new SqlConnection(database.ConnectionString);
        await otherOwner.OpenAsync();
        var taskId = Guid.NewGuid();
        await using var command = otherOwner.CreateCommand();
        command.Parameters.AddWithValue("@resource", $"FurpaMerkezApi:TrendyolBatch:{taskId:N}");
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = @resource,
                @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
            SELECT @result;
            """;
        Assert.True(Convert.ToInt32(await command.ExecuteScalarAsync()) >= 0);
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer(database.ConnectionString).Options);

        Assert.Null(await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, CancellationToken.None));
        command.CommandText = "EXEC sys.sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';";
        await command.ExecuteNonQueryAsync();
        await using var lease = await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, CancellationToken.None);
        Assert.NotNull(lease);
        command.CommandText = "SELECT APPLOCK_TEST(N'public', @resource, N'Exclusive', N'Session');";
        Assert.Equal(0, Convert.ToInt32(await command.ExecuteScalarAsync()));

        await db.Database.GetDbConnection().CloseAsync();

        Assert.True(lease.Token.IsCancellationRequested);
        Assert.Equal(1, Convert.ToInt32(await command.ExecuteScalarAsync()));
    }
}
