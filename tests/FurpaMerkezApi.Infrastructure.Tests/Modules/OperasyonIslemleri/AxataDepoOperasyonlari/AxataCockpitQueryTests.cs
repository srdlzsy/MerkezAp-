using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;
using FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.OperasyonIslemleri.AxataDepoOperasyonlari;

public sealed class AxataCockpitQueryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Order")]
    [InlineData("Shipment")]
    [InlineData("Receiving")]
    public void DocumentQuery_FiltersAndCountsBeforePaging_WithoutSilentCaps(string? type)
    {
        var sql = AxataWarehouseDocumentQuery.Build(type);
        Assert.DoesNotContain("TOP (5000)", sql);
        Assert.DoesNotContain("NOLOCK", sql);
        Assert.Contains("SELECT COUNT(1) FROM Filtered", sql);
        Assert.Contains("OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY", sql);
        Assert.True(sql.IndexOf("CHARINDEX(@search", StringComparison.Ordinal) < sql.IndexOf("OFFSET @skip", StringComparison.Ordinal));
        Assert.True(sql.IndexOf("@status='in-transit'", StringComparison.Ordinal) < sql.IndexOf("OFFSET @skip", StringComparison.Ordinal));
        Assert.True(sql.IndexOf("OFFSET @skip", StringComparison.Ordinal) < sql.IndexOf("COUNT(d.SDKALN)", StringComparison.Ordinal));
        Assert.Contains("COLLATE Latin1_General_100_BIN2 DESC", sql);
        Assert.Contains("@movement", sql);
        // Literal %, _ and [ in search terms must not become LIKE patterns.
        Assert.DoesNotContain(" LIKE ", sql);
        Assert.Equal(type is null or "Order", sql.Contains("FROM dbo.SIPMASTER sm", StringComparison.Ordinal));
        Assert.Equal(type is null or "Shipment", sql.Contains("FROM dbo.SEVK_MASTER m", StringComparison.Ordinal));
        Assert.Equal(type is null or "Receiving", sql.Contains("FROM dbo.GSIPMST m", StringComparison.Ordinal));
    }

    [Fact]
    public void DocumentQuery_RejectsUnrecognizedTypes()
    {
        Assert.Throws<ArgumentException>(() => AxataWarehouseDocumentQuery.Build("untrusted"));
    }

    [Fact]
    public void FillRate_UsesOneOrderLineRelationAndPreservesShipmentCapAndGrouping()
    {
        var sql = AxataFillRateQuery.Sql;
        Assert.Equal(1, sql.Split("FROM dbo.SIPMASTER sm", StringSplitOptions.None).Length - 1);
        Assert.Contains("THEN sd.SDMIKI ELSE", sql);
        Assert.Contains("GROUPING SETS((),(SDSIRK,SMBAYK),(SDSIRK,SDSTKD))", sql);
        Assert.Contains("COUNT(DISTINCT SDSIPN)", sql);
        Assert.Contains("sm.SM_ISCANCEL=0 AND sm.SMSPST<>9", sql);
        Assert.Contains("a.Position<=@take", sql);
        Assert.DoesNotContain("NOLOCK", sql);
        Assert.DoesNotContain("INTO #", sql);
    }

    [Fact]
    public async Task Reports_CacheHitsDoNotOpenAnyDatabaseConnection()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        await using var db = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var service = new AxataWarehouseOperationsService(new ConfigurationBuilder().Build(), cache, db);
        var date = new DateOnly(2026, 12, 22);
        var metadata = new AxataOperationsMetadata(DateTimeOffset.UtcNow, "test", "cached", 50, date);
        var fill = new AxataFillRateDto(metadata, 100, 0, 0, 0, 0, [], []);
        var picking = new AxataPickingPerformanceDto(metadata, [], []);
        cache.Set(("axata-fill-rate", "01", "01", 50, date, date, (string?)null, 50), fill);
        cache.Set(("axata-picking", "01", "01", 50, date, date, 50), picking);
        Assert.Same(fill, await service.GetFillRateAsync(date, date, null, 50, 50, CancellationToken.None));
        Assert.Same(picking, await service.GetPickingPerformanceAsync(date, date, 50, 50, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetFillRateAsync(date, date, "another-store", 50, 50, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetFillRateAsync(date, date, null, 116, 50, CancellationToken.None));
    }
}
