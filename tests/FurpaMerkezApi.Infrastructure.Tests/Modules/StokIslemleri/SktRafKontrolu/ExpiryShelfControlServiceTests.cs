using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.SktRafKontrolu;

public sealed class ExpiryShelfControlServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 21);

    [Fact]
    public async Task Replay_ReturnsExistingCheckWithoutMikroLookup_WhenContentMatches()
    {
        await using var db = CreateDb();
        var check = Check("000219", 2, Today.AddDays(2));
        db.Add(check);
        await db.SaveChangesAsync();
        var service = Service(db);

        var response = await service.CreateAsync(Request(check), CancellationToken.None);

        Assert.Equal(check.Id, response.Id);
        Assert.Equal(1, await db.ExpiryShelfChecks.CountAsync());
    }

    [Theory]
    [InlineData("warehouse")]
    [InlineData("user")]
    [InlineData("stock")]
    [InlineData("quantity")]
    public async Task Replay_RejectsDifferentScopeOrContent(string change)
    {
        await using var db = CreateDb();
        var check = Check("000219", 2, Today.AddDays(2));
        db.Add(check);
        await db.SaveChangesAsync();
        var request = Request(check);
        request = change switch
        {
            "warehouse" => request with { WarehouseNo = 118 },
            "user" => request with { UserId = Guid.NewGuid() },
            "stock" => request with { StockCode = "000220" },
            _ => request with { Batches = [new ExpiryShelfBatchInput(Today.AddDays(2), 3)] }
        };

        var error = await Assert.ThrowsAsync<OperationConflictException>(() => Service(db).CreateAsync(request, CancellationToken.None));
        Assert.Equal(OperationConflictErrorCodes.ClientRequestPayloadMismatch, error.ErrorCode);
    }

    [Fact]
    public async Task List_SummaryIncludesAllMatches_ButLoadsOnlyRequestedRowsAndLatestAction()
    {
        await using var db = CreateDb();
        var expired = Check("001", 2, Today.AddDays(-1));
        expired.AddAction(Guid.NewGuid(), expired.Batches.Single().Id, ExpiryShelfActionType.RemovedFromShelf,
            1, null, expired.CheckedByUserId, "Test", Now);
        db.AddRange(expired, Check("002", 3, Today.AddDays(2)), Check("003", 4, Today.AddDays(5)), Check("004", 5, Today.AddDays(50)));
        await db.SaveChangesAsync();

        var response = await Service(db).ListAsync(new ExpiryShelfListRequest(116, null, null, null, null, 2), CancellationToken.None);

        Assert.Equal(4, response.TotalCount);
        Assert.Equal(2, response.Items.Count);
        Assert.Equal(1, response.Summary.Expired);
        Assert.Equal(1, response.Summary.Critical);
        Assert.Equal(1, response.Summary.Approaching);
        Assert.Equal(1, response.Summary.Safe);
        Assert.Equal("RemovedFromShelf", response.Items.First().LatestAction);
    }

    [Fact]
    public async Task List_KeepsLatestCheckAndTurkeyDayRecheckBoundary_WhenFiltering()
    {
        await using var db = CreateDb();
        var old = Check("001", 10, Today.AddDays(5), Now.AddDays(-8));
        var latest = Check("001", 3, Today.AddDays(6));
        var due = Check("002", 2, Today.AddDays(6), new DateTime(2026, 12, 14, 20, 59, 59, DateTimeKind.Utc));
        var notDue = Check("003", 2, Today.AddDays(6), new DateTime(2026, 12, 14, 21, 0, 0, DateTimeKind.Utc));
        db.AddRange(old, latest, due, notDue);
        await db.SaveChangesAsync();

        var response = await Service(db).ListAsync(new ExpiryShelfListRequest(116, "recheckdue", null, Today, Today.AddDays(7), 20), CancellationToken.None);

        Assert.Equal(1, response.TotalCount);
        Assert.Equal(due.Id, Assert.Single(response.Items).CheckId);
        var all = await Service(db).ListAsync(new ExpiryShelfListRequest(116, null, "001", null, null, 20), CancellationToken.None);
        Assert.Equal(3, Assert.Single(all.Items).Quantity);
    }

    [Fact]
    public void ListQuery_TranslatesStatusFiltersSummaryAndPageToSqlServer()
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=.;Database=Unused;Integrated Security=true;TrustServerCertificate=true").Options);
        var rows = ExpiryShelfControlService.BuildListRowsQuery(db,
            new ExpiryShelfListRequest(116, "Critical", null, Today, Today.AddDays(7), 20), Today);
        var pageSql = rows.OrderBy(row => row.Batch.ExpiryDate).Take(20).Select(row => new
        {
            row.Batch.Id,
            LastAction = db.ExpiryShelfActions.Where(action => action.ExpiryShelfCheckId == row.Check.Id &&
                (!action.ExpiryShelfBatchId.HasValue || action.ExpiryShelfBatchId == row.Batch.Id))
                .OrderByDescending(action => action.PerformedAtUtc)
                .Select(action => new { action.Type, action.PerformedAtUtc }).FirstOrDefault()
        }).ToQueryString();
        var summarySql = rows.GroupBy(_ => 1).Select(group => new { Count = group.Count(), Critical = group.Count(row => row.Status == "Critical") }).ToQueryString();
        Assert.Contains("TOP(", pageSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CASE", pageSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COUNT", summarySql, StringComparison.OrdinalIgnoreCase);
    }

    private static ExpiryShelfCreateRequest Request(ExpiryShelfCheck check) => new(check.ClientRequestId, check.WarehouseNo,
        check.StockCode, check.Barcode, check.Note, check.CheckedByUserId,
        check.Batches.Select(batch => new ExpiryShelfBatchInput(batch.ExpiryDate, batch.Quantity)).ToArray());
    private static ExpiryShelfCheck Check(string stock, decimal quantity, DateOnly expiry, DateTime? checkedAt = null)
    {
        var check = new ExpiryShelfCheck(Guid.NewGuid(), Guid.NewGuid().ToString(), 116, stock, "Test " + stock,
            "ADET", true, null, null, Guid.NewGuid(), "Test", checkedAt ?? Now, checkedAt ?? Now);
        check.AddBatch(Guid.NewGuid(), expiry, quantity);
        return check;
    }
    private static AuthDbContext CreateDb() => new(new DbContextOptionsBuilder<AuthDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static ExpiryShelfControlService Service(AuthDbContext db) => new(db,
        new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options), new Clock());
    private sealed class Clock : IClock { public DateTime UtcNow => Now; }
}
