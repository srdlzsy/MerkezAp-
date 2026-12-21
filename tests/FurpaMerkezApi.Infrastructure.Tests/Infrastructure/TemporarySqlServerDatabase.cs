using Microsoft.Data.SqlClient;

namespace FurpaMerkezApi.Infrastructure.Tests.Infrastructure;

internal sealed class TemporarySqlServerDatabase(string masterConnectionString, string databaseName) : IAsyncDisposable
{
    public string ConnectionString => new SqlConnectionStringBuilder(masterConnectionString)
        { InitialCatalog = databaseName, Pooling = false }.ConnectionString;

    internal static async Task<TemporarySqlServerDatabase> CreateAsync()
    {
        var master = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FURPA_SQLSERVER_TEST_CONNECTION") ??
            @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true")
            { InitialCatalog = "master", Pooling = false }.ConnectionString;
        var name = "FurpaTest_" + Guid.NewGuid().ToString("N");
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{name}]";
        await command.ExecuteNonQueryAsync();
        return new TemporarySqlServerDatabase(master, name);
    }

    public async ValueTask DisposeAsync()
    {
        await using var connection = new SqlConnection(masterConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]";
        await command.ExecuteNonQueryAsync();
    }
}
