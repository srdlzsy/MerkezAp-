using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using Npgsql;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoBranchPosBatchTests
{
    [Theory]
    [InlineData(true, 30, 1)]
    [InlineData(false, 30, 30)]
    [InlineData(false, 2, 10)]
    public void Worker_OnlyShortensDelayAfterBusyCycle(bool busy, int configured, int expected)
    {
        Assert.Equal(TimeSpan.FromSeconds(expected), TrendyolGoBranchPosPriceSyncWorker.NextDelay(busy, configured));
    }

    [LocalPosFact]
    public async Task Batch_WritesNewerFieldsOncePerKey_AndRollsBackEarlierChunksOnFailure()
    {
        var dbName = $"pos_test_{Guid.NewGuid():N}";
        var config = new TrendyolGoBranchPosPriceSyncOptions
        {
            Port = int.Parse(Environment.GetEnvironmentVariable("FURPA_POS_TEST_PORT")!),
            Database = dbName,
            Username = "postgres",
            Password = Environment.GetEnvironmentVariable("PGPASSWORD") ?? "",
            WriteBatchSize = 2
        };
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = config.Port, Username = config.Username,
            Password = config.Password, Database = "postgres", Pooling = false, SslMode = SslMode.Disable
        };
        await using var admin = new NpgsqlConnection(connection.ConnectionString);
        await admin.OpenAsync();
        await new NpgsqlCommand($"CREATE DATABASE {dbName}", admin).ExecuteNonQueryAsync();
        try
        {
            connection.Database = dbName;
            await using var db = new NpgsqlConnection(connection.ConnectionString);
            await db.OpenAsync();
            await new NpgsqlCommand("""
                CREATE TABLE public.stoksatisfiyat (
                    sdp_depo_no int, sfiyat_stokkod varchar(25), sfiyat_listesirano int,
                    sto_birim_ad text, fiyati numeric CHECK (fiyati >= 0),
                    sdp_satisdursun int, sdp_sipdursun int, sdp_malkabuldursun int,
                    sfiyat_lastup_date timestamp, sdp_lastup_date timestamp, fiyat_tip_kodu int);
                CREATE TABLE public.sync (
                    sync_type text PRIMARY KEY, sync_key text, created_at timestamp, updated_at timestamp);
                """, db).ExecuteNonQueryAsync();

            var now = DateTime.UtcNow.Date;
            var first = new BranchPosPriceItem("A", 10m, 1, "AD", 0, 0, 0, now, now, 3);
            var otherList = first with { PriceListNo = 4 };
            var last = first with { StockCode = "B" };
            Task<int> Write(Guid id, params BranchPosPriceItem[] items) =>
                TrendyolGoBranchPosPriceSyncService.WriteToPosAsync(config, connection.Host!, 143, id, now, items, default);
            async Task<object?> Scalar(string sql) => await new NpgsqlCommand(sql, db).ExecuteScalarAsync();

            Assert.Equal(3, await Write(Guid.NewGuid(), first with { Price = 999 }, otherList, last, first));
            Assert.Equal(0, await Write(Guid.NewGuid(), first with { Price = 20 }, otherList, last));
            Assert.Equal(10m, await Scalar("SELECT fiyati FROM public.stoksatisfiyat WHERE sfiyat_stokkod='A' AND sfiyat_listesirano=3"));

            // Older stores may have duplicate rows and no unique stock index.
            await new NpgsqlCommand("INSERT INTO public.stoksatisfiyat SELECT * FROM public.stoksatisfiyat WHERE sfiyat_stokkod='B'", db)
                .ExecuteNonQueryAsync();
            var success = Guid.NewGuid();
            Assert.Equal(2, await Write(success,
                first with { Price = 15, PriceUpdatedAtUtc = now.AddDays(1), SalesBlocked = 1, WarehouseUpdatedAtUtc = now.AddDays(-1) },
                last with { Price = 5, PriceUpdatedAtUtc = now.AddDays(-1), SalesBlocked = 1, WarehouseUpdatedAtUtc = now.AddDays(1) }));
            Assert.Equal(1L, await Scalar("SELECT count(*) FROM public.stoksatisfiyat WHERE fiyati=15 AND sdp_satisdursun=0"));
            Assert.Equal(2L, await Scalar("SELECT count(*) FROM public.stoksatisfiyat WHERE fiyati=10 AND sdp_satisdursun=1"));

            await Assert.ThrowsAsync<PostgresException>(() => Write(Guid.NewGuid(),
                first with { StockCode = "C" }, first with { StockCode = "D" }, first with { StockCode = "E", Price = -1 }));
            Assert.Equal(4L, await Scalar("SELECT count(*) FROM public.stoksatisfiyat"));
            Assert.Equal($"FurpaMerkezApi_{success:N}", await Scalar("SELECT sync_key FROM public.sync"));

            var shared = first with { StockCode = "NEW" };
            var concurrent = await Task.WhenAll(Write(Guid.NewGuid(), shared), Write(Guid.NewGuid(), shared));
            Assert.Equal(1, concurrent.Sum());
            Assert.Equal(1L, await Scalar("SELECT count(*) FROM public.stoksatisfiyat WHERE sfiyat_stokkod='NEW'"));
        }
        finally
        {
            await new NpgsqlCommand($"DROP DATABASE {dbName} WITH (FORCE)", admin).ExecuteNonQueryAsync();
        }
    }

    private sealed class LocalPosFactAttribute : FactAttribute
    {
        public LocalPosFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FURPA_POS_TEST_PORT")))
                Skip = "Set FURPA_POS_TEST_PORT and PGPASSWORD for a disposable local PostgreSQL test cluster.";
        }
    }
}
