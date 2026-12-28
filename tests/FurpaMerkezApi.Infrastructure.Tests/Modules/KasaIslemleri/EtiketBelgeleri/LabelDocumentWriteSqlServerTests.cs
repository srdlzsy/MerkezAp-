using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class LabelDocumentWriteSqlServerTests
{
    [SqlServerFact]
    public async Task SameSaveIsReplayed_WhileRepeatedProductsAndNewDocumentsRemainValid()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await PrepareAsync(database.ConnectionString);
        var options = new DbContextOptionsBuilder<FurpaDbContext>().UseSqlServer(database.ConnectionString).Options;
        async Task<CreateLabelDocumentResponse> Save(CreateLabelDocumentRequest request)
        {
            await using var db = new FurpaDbContext(options);
            return await new LabelDocumentWriteService(db).ExecuteAsync(request, default);
        }

        var request = new CreateLabelDocumentRequest(154, [new("A"), new("A"), new("B")],
            Guid.NewGuid(), Guid.NewGuid());
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Save(request)));
        var first = results[0];
        Assert.All(results, result => Assert.Equal(first, result));
        Assert.Equal(3, first.LineCount);
        Assert.Equal(first, await Save(request));

        await using var reader = new FurpaDbContext(options);
        Assert.Equal(2, await reader.LabelDocuments.CountAsync()); // Includes the pre-migration document.
        Assert.Equal(new[] { "A", "A", "B" }, await reader.LabelDocumentDetails.OrderBy(d => d.DetailId)
            .Select(d => d.ProductCode).ToArrayAsync());
        foreach (var changed in new[]
        {
            request with { WarehouseNo = 155 },
            request with { RequestedByUserId = Guid.NewGuid() },
            request with { Lines = [new("A"), new("B")] },
            request with { Lines = [new("A"), new("B"), new("A")] }
        })
        {
            var conflict = await Assert.ThrowsAsync<OperationConflictException>(() => Save(changed));
            Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, conflict.ErrorCode);
        }

        Assert.NotEqual(first.DocumentId, (await Save(request with { ClientRequestId = Guid.NewGuid() })).DocumentId);
        var legacy = request with { ClientRequestId = null, RequestedByUserId = null };
        Assert.NotEqual((await Save(legacy)).DocumentId, (await Save(legacy)).DocumentId);
        Assert.Equal(5, await reader.LabelDocuments.CountAsync());
        Assert.Equal(12, await reader.LabelDocumentDetails.CountAsync());
    }

    private static async Task PrepareAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        Assert.StartsWith("FurpaTest_", connection.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE dbo.LabelDocuments(Id int IDENTITY PRIMARY KEY, BranchNo int NOT NULL, CreateDate datetime NOT NULL);
            CREATE TABLE dbo.LabelDocumentDetails(DetailId int IDENTITY PRIMARY KEY,
                DocumentId int NOT NULL REFERENCES dbo.LabelDocuments(Id), ProductCode nvarchar(50) NOT NULL);
            INSERT dbo.LabelDocuments(BranchNo, CreateDate) VALUES(154, GETDATE());
            """;
        await command.ExecuteNonQueryAsync();

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "FurpaMerkezApi.sln")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        var sql = await File.ReadAllTextAsync(Path.Combine(root.FullName, "docs", "ETIKET_BELGESI_TEKRAR_KORUMASI.sql"));
        command.CommandText = sql.Replace("DB_NAME() <> N'Furpa'", $"DB_NAME() <> N'{connection.Database}'");
        await command.ExecuteNonQueryAsync();
        await command.ExecuteNonQueryAsync();
    }
}
