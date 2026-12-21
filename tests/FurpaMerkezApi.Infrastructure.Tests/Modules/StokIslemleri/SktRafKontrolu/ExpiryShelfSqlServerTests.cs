using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.StokIslemleri.SktRafKontrolu;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.SktRafKontrolu;

public sealed class ExpiryShelfSqlServerTests
{
    [SqlServerFact]
    public async Task List_ExecutesFilteredSummaryAndLimitedPageWithLatestAction_OnSqlServer()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .ConfigureWarnings(warnings => warnings.Throw(RelationalEventId.MultipleCollectionIncludeWarning))
            .UseSqlServer(database.ConnectionString).Options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE expiry_shelf_checks (
                id uniqueidentifier PRIMARY KEY, client_request_id nvarchar(100) NOT NULL, warehouse_no int NOT NULL,
                stock_code nvarchar(50) NOT NULL, stock_name nvarchar(200) NOT NULL, unit_name nvarchar(20) NOT NULL,
                requires_integer_quantity bit NOT NULL, barcode nvarchar(50) NULL, note nvarchar(500) NULL,
                checked_by_user_id uniqueidentifier NOT NULL, checked_by_name nvarchar(160) NOT NULL,
                checked_at_utc datetime2 NOT NULL, created_at_utc datetime2 NOT NULL);
            CREATE TABLE expiry_shelf_batches (
                id uniqueidentifier PRIMARY KEY, expiry_shelf_check_id uniqueidentifier NOT NULL,
                expiry_date date NOT NULL, quantity decimal(18,3) NOT NULL);
            CREATE TABLE expiry_shelf_actions (
                id uniqueidentifier PRIMARY KEY, expiry_shelf_check_id uniqueidentifier NOT NULL,
                expiry_shelf_batch_id uniqueidentifier NULL, type nvarchar(40) NOT NULL, quantity decimal(18,3) NULL,
                note nvarchar(500) NULL, performed_by_user_id uniqueidentifier NOT NULL,
                performed_by_name nvarchar(160) NOT NULL, performed_at_utc datetime2 NOT NULL);
            """);
        var today = new DateOnly(2026, 12, 21);
        var first = Check("001", today.AddDays(2));
        first.AddAction(Guid.NewGuid(), first.Batches.Single().Id, ExpiryShelfActionType.RemovedFromShelf,
            1, null, first.CheckedByUserId, "Test", new Clock().UtcNow);
        db.AddRange(first, Check("002", today.AddDays(5)), Check("003", today.AddDays(50)));
        await db.SaveChangesAsync();
        var service = new ExpiryShelfControlService(db, null!, new Clock());

        var result = await service.ListAsync(new ExpiryShelfListRequest(116, null, null, today, today.AddDays(7), 1), CancellationToken.None);

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(1, result.Summary.Critical);
        Assert.Equal(1, result.Summary.Approaching);
        Assert.Equal("RemovedFromShelf", Assert.Single(result.Items).LatestAction);

        // Separate saves for another date must not replace the first observation.
        var anotherDate = new ExpiryShelfCheck(Guid.NewGuid(), Guid.NewGuid().ToString(), 116, "001", "001",
            "ADET", true, null, null, Guid.NewGuid(), "Test", new Clock().UtcNow.AddMinutes(1), new Clock().UtcNow.AddMinutes(1));
        anotherDate.AddBatch(Guid.NewGuid(), today.AddDays(6), 8);
        db.Add(anotherDate);
        await db.SaveChangesAsync();
        var dates = await service.ListAsync(new(116, null, "001", null, null, 20), CancellationToken.None);
        Assert.Equal(2, dates.TotalCount);

        db.ExpiryShelfActions.Add(anotherDate.AddAction(Guid.NewGuid(), anotherDate.Batches.Single().Id, ExpiryShelfActionType.RecordCancelled,
            null, "Hatali kayit", first.CheckedByUserId, "Test", new Clock().UtcNow.AddMinutes(2)));
        await db.SaveChangesAsync();
        var remaining = await service.ListAsync(new(116, null, "001", null, null, 20), CancellationToken.None);
        Assert.Equal(first.Id, Assert.Single(remaining.Items).CheckId);

        var recheck = new ExpiryShelfCheck(Guid.NewGuid(), Guid.NewGuid().ToString(), 116, "001", "001",
            "ADET", true, null, null, Guid.NewGuid(), "Test", new Clock().UtcNow.AddMinutes(3), new Clock().UtcNow.AddMinutes(3));
        var recheckedBatch = recheck.AddBatch(Guid.NewGuid(), today.AddDays(2), 1);
        recheck.AddAction(Guid.NewGuid(), recheckedBatch.Id, ExpiryShelfActionType.TrackingClosed,
            null, "Rafta kalmadi", first.CheckedByUserId, "Test", new Clock().UtcNow.AddMinutes(4));
        db.Add(recheck);
        await db.SaveChangesAsync();
        Assert.Empty((await service.ListAsync(new(116, null, "001", null, null, 20), CancellationToken.None)).Items);
    }

    private static ExpiryShelfCheck Check(string stockCode, DateOnly expiry)
    {
        var check = new ExpiryShelfCheck(Guid.NewGuid(), Guid.NewGuid().ToString(), 116, stockCode, stockCode,
            "ADET", true, null, null, Guid.NewGuid(), "Test", new Clock().UtcNow, new Clock().UtcNow);
        check.AddBatch(Guid.NewGuid(), expiry, 3);
        return check;
    }
    private sealed class Clock : IClock { public DateTime UtcNow => new(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc); }
}
