using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Services;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Services;

public sealed class EDespatchNumberQueryTests
{
    [SqlServerFact]
    public async Task LatestAsync_PreservesPrefixAndLengthAcrossYearBoundary()
    {
        await using var database = await TemporarySqlServerDatabase.CreateAsync();
        await using var db = new MikroWriteDbContext(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseSqlServer(database.ConnectionString)
            .ConfigureWarnings(w => w.Throw(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.FirstWithoutOrderByAndFilterWarning))
            .Options);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.STOK_HAREKETLERI(sth_belge_no nvarchar(50) COLLATE Turkish_CI_AS);
            CREATE INDEX IX_BelgeNo ON dbo.STOK_HAREKETLERI(sth_belge_no DESC);
            INSERT dbo.STOK_HAREKETLERI VALUES (NULL),('FRM2026000000001'),('FRM2026000000050'),
                ('FRM20269999999'),('FRM20269999999999'),('FRM2027000000002'),('ZZZ2026999999999');
            """);
        Assert.Equal("FRM2026000000050", await EDespatchNumberQuery.LatestAsync(db, "FRM", 2026, default));
        Assert.Equal("FRM2027000000002", await EDespatchNumberQuery.LatestAsync(db, "FRM", 2027, default));
        Assert.Null(await EDespatchNumberQuery.LatestAsync(db, "FRM", 2028, default));
    }
}
