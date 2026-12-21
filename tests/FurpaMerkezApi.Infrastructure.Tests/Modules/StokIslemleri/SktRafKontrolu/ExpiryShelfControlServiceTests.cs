using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
        var old = Check("001", 10, Today.AddDays(6), Now.AddDays(-8));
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
    public async Task List_KeepsDifferentDatesAndReplacesOnlyTheRecheckedDate()
    {
        await using var db = CreateDb();
        var first = Check("001", 10, Today.AddDays(2), Now.AddDays(-2));
        first.AddBatch(Guid.NewGuid(), Today.AddDays(5), 8);
        var next = Check("001", 6, Today.AddDays(5), Now);
        db.AddRange(first, next);
        await db.SaveChangesAsync();

        var result = await Service(db).ListAsync(new(116, null, null, null, null, 20), CancellationToken.None);

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(10, result.Items.Single(item => item.ExpiryDate == Today.AddDays(2)).Quantity);
        Assert.Equal(6, result.Items.Single(item => item.ExpiryDate == Today.AddDays(5)).Quantity);
    }

    [Fact]
    public async Task List_MovementEstimateRequiresOneSharedObservation_AndIsOptionalForExistingClients()
    {
        await using var db = CreateDb();
        var first = Check("001", 10, Today.AddDays(2), Now.AddDays(-2));
        var second = Check("001", 15, Today.AddDays(5), Now);
        db.AddRange(first, second);
        await db.SaveChangesAsync();

        var legacy = await Service(db).ListAsync(new(116, null, null, null, null, 20), CancellationToken.None);
        var requested = await Service(db).ListAsync(new(116, null, null, null, null, 20, true), CancellationToken.None);

        Assert.Null(legacy.MovementEstimates);
        var estimate = Assert.Single(requested.MovementEstimates!);
        Assert.Equal(25, estimate.ObservedQuantity);
        Assert.Equal("DifferentCheckTimes", estimate.Status);
        Assert.Null(estimate.EstimatedRemaining);
        Assert.Equal(2, requested.Items.Count);
    }

    [Theory]
    [InlineData(ExpiryShelfActionType.TrackingClosed)]
    [InlineData(ExpiryShelfActionType.RecordCancelled)]
    public async Task Closing_HidesOnlySelectedDateAndRetainsHistoryWithoutResurrectingOlderChecks(ExpiryShelfActionType type)
    {
        await using var db = CreateDb();
        var old = Check("001", 10, Today.AddDays(2), Now.AddDays(-2));
        var current = Check("001", 6, Today.AddDays(2), Now.AddDays(-1));
        current.AddBatch(Guid.NewGuid(), Today.AddDays(5), 3);
        var user = User();
        db.AddRange(old, current, user);
        await db.SaveChangesAsync();
        var service = Service(db);
        var request = new ExpiryShelfActionRequest(current.Id, current.Batches.First().Id, type, null, "Raf kontrol edildi", user.Id, 116);

        await service.AddActionAsync(request, CancellationToken.None);
        await service.AddActionAsync(request, CancellationToken.None);
        var result = await service.ListAsync(new(116, null, null, null, null, 20), CancellationToken.None);
        Assert.Equal(Today.AddDays(5), Assert.Single(result.Items).ExpiryDate);
        Assert.Equal(1, result.TotalCount);
        Assert.Equal(1, await db.ExpiryShelfActions.CountAsync());
        Assert.Equal(2, (await service.HistoryAsync(116, "001", 10, CancellationToken.None)).Count);

        db.Add(Check("001", 2, Today.AddDays(2), Now));
        await db.SaveChangesAsync();
        var rechecked = await service.ListAsync(new(116, null, null, null, null, 20), CancellationToken.None);
        Assert.Equal(2, rechecked.TotalCount);
        Assert.Equal(2, rechecked.Items.Single(item => item.ExpiryDate == Today.AddDays(2)).Quantity);
    }

    [Fact]
    public async Task Action_RejectsSupersededRowAndWrongWarehouse()
    {
        await using var db = CreateDb();
        var old = Check("001", 10, Today.AddDays(2), Now.AddDays(-2));
        var current = Check("001", 6, Today.AddDays(2));
        db.AddRange(old, current, User());
        await db.SaveChangesAsync();
        var service = Service(db);
        var request = new ExpiryShelfActionRequest(old.Id, old.Batches.Single().Id,
            ExpiryShelfActionType.RecordCancelled, null, "Hatali kayit", User().Id, 116);
        var error = await Assert.ThrowsAsync<OperationConflictException>(() => service.AddActionAsync(request, CancellationToken.None));
        Assert.Equal(OperationConflictErrorCodes.ExpiryShelfBatchChanged, error.ErrorCode);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.AddActionAsync(request with { AllowedWarehouseNo = 117 }, CancellationToken.None));
        Assert.Empty(db.ExpiryShelfActions);
    }

    [Fact]
    public async Task List_ResolvesEqualTimestampsToOneRowPerDate()
    {
        await using var db = CreateDb();
        db.AddRange(Check("001", 10, Today.AddDays(2)), Check("001", 3, Today.AddDays(2)));
        await db.SaveChangesAsync();
        var result = await Service(db).ListAsync(new(116, null, null, null, null, 20), CancellationToken.None);
        Assert.Single(result.Items);
    }

    private static AppUser User() => new(Guid.Parse("b308046c-7398-44aa-af3c-f211593d88a8"),
        "skt-test", "skt@example.test", "Test", "Kullanici", "116", "Test", "test", true, Now);

    [Fact]
    public async Task OtherWarehousesDoNotReplaceObservationsAndNormalActionsAreInserted()
    {
        await using var db = CreateDb();
        var check = Check("001", 6, Today.AddDays(2));
        var otherWarehouse = new ExpiryShelfCheck(Guid.NewGuid(), Guid.NewGuid().ToString(), 117, "001", "Test",
            "ADET", true, null, null, User().Id, "Test", Now.AddMinutes(1), Now.AddMinutes(1));
        otherWarehouse.AddBatch(Guid.NewGuid(), Today.AddDays(2), 4);
        db.AddRange(check, otherWarehouse, User());
        await db.SaveChangesAsync();
        var service = Service(db);
        await service.AddActionAsync(new(check.Id, check.Batches.Single().Id, ExpiryShelfActionType.RemovedFromShelf,
            2, "Kismi kaldirma", User().Id, 116), CancellationToken.None);
        var result = await service.ListAsync(new(116, null, null, null, null, 20), CancellationToken.None);
        Assert.Equal(6, Assert.Single(result.Items).Quantity);
        Assert.Equal("RemovedFromShelf", Assert.Single(result.Items).LatestAction);
        Assert.Equal(1, await db.ExpiryShelfActions.CountAsync());
    }

    [Fact]
    public void ListQuery_TranslatesStatusFiltersSummaryAndPageToSqlServer()
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .ConfigureWarnings(warnings => warnings.Throw(RelationalEventId.MultipleCollectionIncludeWarning))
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
