using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.Common;

public sealed class CompanyProductOperationSqlServerTests
{
    [SqlServerFact]
    public async Task ReceivingAndOrderBlocks_UseTheirOwnFlagAndWarehouseOverride()
    {
        var databaseName = "FurpaProductRuleTest_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FURPA_SQLSERVER_TEST_CONNECTION") ??
            @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true")
            { InitialCatalog = "master", Pooling = false };
        await using var master = new SqlConnection(connection.ConnectionString);
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{databaseName}]";
        await command.ExecuteNonQueryAsync();
        try
        {
            connection.InitialCatalog = databaseName;
            await using var db = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
                .UseSqlServer(connection.ConnectionString).Options);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE STOKLAR (sto_kod nvarchar(25), sto_isim nvarchar(100), sto_sat_cari_kod nvarchar(25),
                    sto_pasif_fl bit, sto_malkabul_dursun tinyint, sto_siparis_dursun tinyint);
                CREATE TABLE STOK_DEPO_DETAYLARI (sdp_depo_kod nvarchar(25), sdp_depo_no int, sdp_sat_cari_kod nvarchar(25),
                    sdp_Pasif_fl bit, sdp_malkabuldursun tinyint, sdp_sipdursun tinyint);
                CREATE TABLE SATINALMA_SARTLARI (sas_stok_kod nvarchar(25), sas_cari_kod nvarchar(25), sas_iptal bit,
                    sas_depo_no int, sas_basla_tarih datetime, sas_bitis_tarih datetime);
                INSERT INTO STOKLAR VALUES ('000219', 'Test', '32003207', 0, 1, 0);
                """);
            await Assert.ThrowsAsync<CompanyProductAvailabilityException>(() => Validate(db, CompanyProductOperation.Receiving));
            await Validate(db, CompanyProductOperation.Order);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO STOK_DEPO_DETAYLARI VALUES ('000219', 116, NULL, 0, 0, 1)");
            await Validate(db, CompanyProductOperation.Receiving);
            await Assert.ThrowsAsync<CompanyProductAvailabilityException>(() => Validate(db, CompanyProductOperation.Order));
        }
        finally
        {
            command.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]";
            await command.ExecuteNonQueryAsync();
        }
    }

    private static Task Validate(MikroWriteDbContext db, CompanyProductOperation operation) =>
        CompanyProductCompatibilityValidator.ValidateAsync(db, 116, "32003207", ["000219"], "Test",
            CancellationToken.None, rejectUnavailableProducts: true, operation: operation);
}
