using FurpaMerkezApi.Application.Modules.StokIslemleri.SayimSonuclari;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.Common;

public sealed class InventoryCountListQueryExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_FiltersByWarehouseAndInclusiveDateRange()
    {
        await using var db = CreateDbContext();
        var date = new DateTime(2026, 11, 28);
        db.DEPOLARs.AddRange(Warehouse(111, "YESILOVA"), Warehouse(113, "BASARAN"));
        db.SAYIM_SONUCLARIs.AddRange(
            Result(date, 111, 7, 0, "Aksam", 2),
            Result(date, 111, 7, 1, "Sabah", 3),
            Result(date, 113, 8, 0, "Diger", 9),
            Result(date.AddDays(1), 111, 9, 0, "Yarin", 4));
        await db.SaveChangesAsync();

        var rows = await new InventoryCountListQueryExecutor(db).ExecuteAsync(
            new InventoryCountListRequest(111, date, date),
            CancellationToken.None);

        var row = Assert.Single(rows);
        Assert.Equal(7, row.DocumentNo);
        Assert.Equal(111, row.WarehouseNo);
        Assert.Equal("YESILOVA", row.WarehouseName);
        Assert.Equal("Aksam", row.Name);
        Assert.Equal(2, row.LineCount);
        Assert.Equal(5, row.TotalQuantity);
    }

    [Fact]
    public async Task ExecuteAsync_ListsAllWarehousesWhenScopeIsNotRestricted()
    {
        await using var db = CreateDbContext();
        var date = new DateTime(2026, 11, 28);
        db.DEPOLARs.AddRange(Warehouse(111, "YESILOVA"), Warehouse(113, "BASARAN"));
        db.SAYIM_SONUCLARIs.AddRange(
            Result(date, 111, 1, 0, string.Empty, 1),
            Result(date, 113, 2, 0, null, 2));
        await db.SaveChangesAsync();

        var rows = await new InventoryCountListQueryExecutor(db).ExecuteAsync(
            new InventoryCountListRequest(null, date, date),
            CancellationToken.None);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal(string.Empty, row.Name));
    }

    [Fact]
    public void BuildQuery_SqlServerQueryUsesDirectWarehousePredicateAndTag()
    {
        using var db = CreateSqlServerDbContext();
        var date = new DateTime(2026, 11, 28);
        var request = new InventoryCountListRequest(111, date, date);

        var sql = new InventoryCountListQueryExecutor(db)
            .BuildQuery(request, date, date.AddDays(1))
            .ToQueryString();

        Assert.Contains("FurpaApi.InventoryCountList", sql, StringComparison.Ordinal);
        Assert.Contains("[sym_depono] =", sql, StringComparison.Ordinal);
        Assert.Contains("int = 111", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("IS NULL OR", sql, StringComparison.OrdinalIgnoreCase);
    }

    private static MikroDbContext CreateDbContext() =>
        new(
            new DbContextOptionsBuilder<MikroDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);

    private static MikroDbContext CreateSqlServerDbContext() =>
        new(
            new DbContextOptionsBuilder<MikroDbContext>()
                .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=QueryTranslationOnly;Trusted_Connection=True")
                .Options);

    private static DEPOLAR Warehouse(int warehouseNo, string name) => new()
    {
        dep_no = warehouseNo,
        dep_adi = name
    };

    private static SAYIM_SONUCLARI Result(
        DateTime date,
        int warehouseNo,
        int documentNo,
        int lineNo,
        string? name,
        double quantity) => new()
    {
        sym_Guid = Guid.NewGuid(),
        sym_tarihi = date,
        sym_create_date = date.AddMinutes(lineNo),
        sym_depono = warehouseNo,
        sym_evrakno = documentNo,
        sym_satirno = lineNo,
        sym_parti_kodu = name,
        sym_miktar1 = quantity
    };
}
